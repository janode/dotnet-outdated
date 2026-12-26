#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using DotNetOutdated.Core.Models;
using DotNetOutdated.Core.Services;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Licenses;
using NuGet.Versioning;
using Xunit;

namespace DotNetOutdated.Tests;

/// <summary>
/// Where the licenses of a package's two versions are read from: the global packages folder, a folder used as a
/// source, or a V3 feed, which serves a package's manifest on its own.
/// </summary>
public sealed class LicenseChangeLookupTests : IDisposable
{
    private const string Id = "Contoso.Widgets";
    private const string FreeTerms = "Use it for free.";
    private const string PaidTerms = "Pay for it.";

    private readonly string _root = Directory.CreateTempSubdirectory("dotnet-outdated-license-").FullName;
    private readonly NuGetPackageInfoService _service = new();

    public LicenseChangeLookupTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "feed"));
        Directory.CreateDirectory(Path.Combine(_root, "packages"));
        File.WriteAllText(Path.Combine(_root, "NuGet.Config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{System.Security.SecurityElement.Escape(Path.Combine(_root, "packages"))}" />
              </config>
              <packageSources>
                <clear />
              </packageSources>
            </configuration>
            """);
    }

    public void Dispose()
    {
        _service.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("1.0.0", "1.1.0", null)]
    [InlineData("1.0.0", "2.0.0", "MIT -> LICENSE.md (file)")]
    [InlineData("2.0.0", "2.1.0", null)]
    [InlineData("2.0.0", "3.0.0", "LICENSE.md (file) -> docs/LICENSE.md (file), different text")]
    [InlineData("0.1.0", "1.0.0", "none -> MIT")]
    [InlineData("0.2.0", "2.0.0", "https://contoso.com/license -> LICENSE.md (file)")]
    [InlineData("1.0.0", "9.0.0", "MIT -> unknown")]
    public async Task ReadsBothVersionsFromTheSource(string resolved, string latest, string? expected)
    {
        AddToFeed("0.1.0");
        AddToFeed("0.2.0", url: "https://contoso.com/license");
        AddToFeed("1.0.0", expression: "MIT");
        AddToFeed("1.1.0", expression: "MIT");
        AddToFeed("2.0.0", file: ("LICENSE.md", FreeTerms));
        AddToFeed("2.1.0", file: ("LICENSE", FreeTerms + "\r\n"));
        AddToFeed("3.0.0", file: ("docs/LICENSE.md", PaidTerms));

        var change = await _service.FindLicenseChangeAsync(Query(resolved, latest), TestContext.Current.CancellationToken);

        Assert.Equal(expected, change?.Description);
    }

    [Fact]
    public async Task ReadsTheResolvedVersionFromTheGlobalPackagesFolder()
    {
        // As after restore: the resolved version is extracted, and may no longer be on any source.
        Extract("1.0.0", ("LICENSE.md", FreeTerms));
        AddToFeed("2.0.0", file: ("LICENSE.md", PaidTerms));
        AddToFeed("3.0.0", file: ("LICENSE.md", FreeTerms));

        Assert.Equal(LicenseChangeKind.Changed, (await _service.FindLicenseChangeAsync(Query("1.0.0", "2.0.0"), TestContext.Current.CancellationToken))?.Kind);
        Assert.Null(await _service.FindLicenseChangeAsync(Query("1.0.0", "3.0.0"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IgnoresAPackageThatIsNotFullyExtracted()
    {
        Extract("1.0.0", ("LICENSE.md", FreeTerms), complete: false);
        AddToFeed("1.0.0", expression: "MIT");
        AddToFeed("2.0.0", expression: "MIT");

        Assert.Null(await _service.FindLicenseChangeAsync(Query("1.0.0", "2.0.0"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AsksTheNextSourceWhenOneFails()
    {
        var broken = Directory.CreateDirectory(Path.Combine(_root, "broken")).FullName;
        File.WriteAllText(Path.Combine(broken, "contoso.widgets.2.0.0.nupkg"), "not a zip file");
        AddToFeed("1.0.0", expression: "MIT");
        AddToFeed("2.0.0", expression: "GPL-3.0-only");

        var change = await _service.FindLicenseChangeAsync(
            Query("1.0.0", "2.0.0") with { Sources = [new Uri(broken + Path.DirectorySeparatorChar), FeedUri] }, TestContext.Current.CancellationToken);

        Assert.Equal("MIT -> GPL-3.0-only", change?.Description);
    }

    [Fact]
    public async Task ReadsOnlyTheManifestFromAV3Feed()
    {
        using var feed = new V3Feed();
        feed.Add("1.0.0", Pack("1.0.0", expression: "MIT"));
        feed.Add("2.0.0", Pack("2.0.0", file: ("LICENSE.md", PaidTerms)));

        var change = await _service.FindLicenseChangeAsync(Query("1.0.0", "2.0.0") with { Sources = [feed.Uri] }, TestContext.Current.CancellationToken);

        Assert.Equal("MIT -> LICENSE.md (file)", change?.Description);
        Assert.DoesNotContain(feed.Requests, request => request.EndsWith(".nupkg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DownloadsThePackagesFromAV3Feed_ToCompareTwoLicenseFiles()
    {
        using var feed = new V3Feed();
        feed.Add("1.0.0", Pack("1.0.0", file: ("LICENSE.md", FreeTerms)));
        feed.Add("2.0.0", Pack("2.0.0", file: ("LICENSE.md", PaidTerms)));

        var change = await _service.FindLicenseChangeAsync(Query("1.0.0", "2.0.0") with { Sources = [feed.Uri] }, TestContext.Current.CancellationToken);

        Assert.Equal("LICENSE.md (file) -> LICENSE.md (file), different text", change?.Description);
        Assert.Equal(2, feed.Requests.Count(request => request.EndsWith(".nupkg", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task UsesTheExpressionsThatCameWithTheListOfVersions()
    {
        AddToFeed("1.0.0", expression: "MIT");
        AddToFeed("2.0.0", expression: "GPL-3.0-only");
        await _service.GetAllVersionsAsync(new PackageVersionsQuery
        {
            PackageId = Id,
            Sources = [FeedUri],
            TargetFramework = NuGetFramework.Parse("net9.0"),
            ProjectFilePath = Path.Combine(_root, "App.csproj"),
        }, TestContext.Current.CancellationToken);

        // Nothing is left to read, so the answer can only come from the listing.
        foreach (var package in Directory.GetFiles(Path.Combine(_root, "feed")))
        {
            File.Delete(package);
        }

        var change = await _service.FindLicenseChangeAsync(Query("1.0.0", "2.0.0"), TestContext.Current.CancellationToken);

        Assert.Equal("MIT -> GPL-3.0-only", change?.Description);
    }

    private Uri FeedUri => new(Path.Combine(_root, "feed") + Path.DirectorySeparatorChar);

    private LicenseChangeQuery Query(string resolved, string latest) => new()
    {
        PackageId = Id,
        ResolvedVersion = NuGetVersion.Parse(resolved),
        LatestVersion = NuGetVersion.Parse(latest),
        Sources = [FeedUri],
        ProjectFilePath = Path.Combine(_root, "App.csproj"),
    };

    private void AddToFeed(string version, string? expression = null, (string Path, string Text)? file = null, string? url = null) =>
        File.WriteAllBytes(Path.Combine(_root, "feed", $"{Id}.{version}.nupkg".ToLowerInvariant()), Pack(version, expression, file, url));

    // The files of the package that matter here, laid out as restore extracts them.
    private void Extract(string version, (string Path, string Text) license, bool complete = true)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "packages", Id.ToLowerInvariant(), version)).FullName;
        File.WriteAllBytes(Path.Combine(folder, $"{Id}.nuspec".ToLowerInvariant()), Manifest(Pack(version, file: license)));
        File.WriteAllText(Path.Combine(folder, license.Path), license.Text);
        if (complete)
        {
            File.WriteAllText(Path.Combine(folder, ".nupkg.metadata"), """{"version": 2, "contentHash": "", "source": null}""");
        }
    }

    private static byte[] Pack(string version, string? expression = null, (string Path, string Text)? file = null, string? url = null)
    {
        var builder = new PackageBuilder(deterministic: true)
        {
            Id = Id,
            Version = NuGetVersion.Parse(version),
            Description = "A fake package.",
            LicenseUrl = url == null ? null : new Uri(url),
        };
        builder.Authors.Add("dotnet-outdated");
        builder.Files.Add(new PhysicalPackageFile(new MemoryStream([])) { TargetPath = "lib/netstandard2.0/_._" });
        if (expression != null)
        {
            builder.LicenseMetadata = new LicenseMetadata(LicenseType.Expression, expression, NuGetLicenseExpression.Parse(expression), null, LicenseMetadata.EmptyVersion);
        }

        if (file is { } license)
        {
            builder.LicenseMetadata = new LicenseMetadata(LicenseType.File, license.Path, null, null, LicenseMetadata.EmptyVersion);
            builder.Files.Add(new PhysicalPackageFile(new MemoryStream(Encoding.UTF8.GetBytes(license.Text))) { TargetPath = license.Path });
        }

        using var stream = new MemoryStream();
        builder.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Manifest(byte[] package)
    {
        using var reader = new PackageArchiveReader(new MemoryStream(package));
        using var manifest = reader.GetNuspec();
        using var copy = new MemoryStream();
        manifest.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>A V3 feed that serves packages and their manifests, and records what is asked for.</summary>
    private sealed class V3Feed : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly ConcurrentDictionary<string, byte[]> _content = [];
        private readonly List<string> _versions = [];
        private readonly string _baseAddress;

        public V3Feed()
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                _baseAddress = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            }

            _content["/index.json"] = Encoding.UTF8.GetBytes(
                $$"""{"version": "3.0.0", "resources": [{"@id": "{{_baseAddress}}packages/", "@type": "PackageBaseAddress/3.0.0"}]}""");
            _listener.Prefixes.Add(_baseAddress);
            _listener.Start();
            _ = ServeAsync();
        }

        public Uri Uri => new(_baseAddress + "index.json");

        public ConcurrentQueue<string> Requests { get; } = [];

        public void Add(string version, byte[] package)
        {
            var id = Id.ToLowerInvariant();
            _versions.Add($"\"{version}\"");
            _content[$"/packages/{id}/index.json"] = Encoding.UTF8.GetBytes($$"""{"versions": [{{string.Join(", ", _versions)}}]}""");
            _content[$"/packages/{id}/{version}/{id}.{version}.nupkg"] = package;
            _content[$"/packages/{id}/{version}/{id}.nuspec"] = Manifest(package);
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                var path = context.Request.Url!.AbsolutePath;
                Requests.Enqueue(path);
                using var response = context.Response;
                if (_content.TryGetValue(path, out var content))
                {
                    response.ContentLength64 = content.Length;
                    await response.OutputStream.WriteAsync(content);
                }
                else
                {
                    response.StatusCode = 404;
                }
            }
        }

        public void Dispose() => _listener.Close();
    }
}

using DotNetOutdated.Core.Models;
using NuGet.Client;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.ContentModel;
using NuGet.Credentials;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.RuntimeModel;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DotNetOutdated.Core.Services
{
    using System.Collections.Concurrent;

    internal sealed class NuGetPackageInfoService : INuGetPackageInfoService, IDisposable
    {
        // The enabled sources and the package source mapping come from the same settings and are published together,
        // so a concurrent first call never sees sources without their mapping (which would query unmapped sources).
        private SourceSettings? _sourceSettings;

        private readonly SourceCacheContext _context;

        private readonly ConcurrentDictionary<string, Task<PackageMetadataResource?>> _metadataResourceRequests = [];

        // The result of checking a package version against a target framework, null when the source doesn't have it.
        private readonly ConcurrentDictionary<(string Source, string Id, NuGetVersion Version, NuGetFramework Framework, bool IsDependency), Task<bool?>> _supportChecks = [];

        private readonly ConcurrentDictionary<string, SourceRepository> _repositories = [];

        // The license expressions of the versions GetAllVersionsAsync has listed, which come with the listing. The
        // listing gives no more than a link for a package that has a license file.
        private readonly ConcurrentDictionary<(string Source, string Id, NuGetVersion Version), PackageLicense> _listedExpressions = [];

        private readonly ConcurrentDictionary<(string Id, NuGetVersion ResolvedVersion, NuGetVersion LatestVersion, string Sources), Lazy<Task<LicenseChange?>>> _licenseChanges = [];

        private readonly ILogger _logger;

        public NuGetPackageInfoService() : this(NullLogger.Instance)
        {
        }

        /// <param name="logger">Where NuGet's credential providers log.</param>
        public NuGetPackageInfoService(ILogger logger)
        {
            _logger = logger;
            _context = new SourceCacheContext()
            {
                NoCache = true
            };
        }

        private static readonly object CredentialServiceLock = new();

        /// <summary>
        /// Sets up NuGet's credential service (credential providers, such as for Azure Artifacts) once for the process,
        /// non-interactively, so authenticated feeds can be read whichever host runs the lookups. A credential service
        /// the host set up itself is kept.
        /// </summary>
        private void EnsureCredentialService()
        {
            if (HttpHandlerResourceV3.CredentialService != null)
            {
                return;
            }

            lock (CredentialServiceLock)
            {
                if (HttpHandlerResourceV3.CredentialService == null)
                {
                    DefaultCredentialServiceUtility.SetupDefaultCredentialService(_logger, nonInteractive: true);
                }
            }
        }

        private sealed record SourceSettings(IEnumerable<PackageSource> EnabledSources, PackageSourceMapping PackageSourceMapping, string GlobalPackagesFolder);

        private SourceSettings GetSourceSettings(string? root)
        {
            if (_sourceSettings == null)
            {
                var settings = Settings.LoadDefaultSettings(root);
                _sourceSettings = new SourceSettings(
                    SettingsUtility.GetEnabledSources(settings),
                    PackageSourceMapping.GetPackageSourceMapping(settings),
                    SettingsUtility.GetGlobalPackagesFolder(settings));
            }

            return _sourceSettings;
        }

        /// <summary>
        /// The repository for a source, created from the enabled sources in the NuGet settings when it is one of them,
        /// so that its credentials apply; <see langword="null"/> when package source mapping doesn't map the package to it.
        /// </summary>
        private SourceRepository? GetSourceRepository(Uri source, string? projectFilePath, string packageId)
        {
            EnsureCredentialService();

            var sourceSettings = GetSourceSettings(projectFilePath);
            var enabledSource = sourceSettings.EnabledSources.FirstOrDefault(s => s.SourceUri == source);

            if (enabledSource != null && sourceSettings.PackageSourceMapping.IsEnabled)
            {
                var mappedSources = sourceSettings.PackageSourceMapping.GetConfiguredPackageSources(packageId);
                if (mappedSources != null && !mappedSources.Any(s => string.Equals(s, enabledSource.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    // Skip package sources that are not mapped to the package
                    return null;
                }
            }

            // Shared, as a repository keeps the service index it has read.
            return _repositories.GetOrAdd(source.AbsoluteUri, _ => enabledSource != null
                       ? new SourceRepository(enabledSource, Repository.Provider.GetCoreV3())
                       : Repository.Factory.GetCoreV3(source.AbsoluteUri));
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "This method is supposed to fail silently")]
        private async Task<PackageMetadataResource?> FindMetadataResourceForSource(Uri source, string? projectFilePath, string packageId, CancellationToken cancellationToken)
        {
            try
            {
                string resourceUrl = source.AbsoluteUri;
                var sourceRepository = GetSourceRepository(source, projectFilePath, packageId);
                if (sourceRepository == null)
                {
                    return null;
                }

                // The discovery request is cached per source and shared, so it doesn't take this caller's token; the caller
                // only stops waiting for it.
                var metadataResourceRequest = _metadataResourceRequests.GetOrAdd(resourceUrl, _ => sourceRepository.GetResourceAsync<PackageMetadataResource>());

                return await metadataResourceRequest.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public async Task<IReadOnlyList<NuGetVersion>> GetAllVersionsAsync(PackageVersionsQuery query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            var package = query.PackageId;
            var sources = query.Sources;
            var includePrerelease = query.IncludePrerelease;
            var targetFramework = query.TargetFramework;
            var projectFilePath = query.ProjectFilePath;
            var isDevelopmentDependency = query.IsDevelopmentDependency;
            var olderThanDays = query.OlderThanDays;
            var ignoreFailedSources = query.IgnoreFailedSources;

            var allVersions = new List<NuGetVersion>();
            foreach (var source in sources)
            {
                try
                {
                    var metadata = await FindMetadataResourceForSource(source, projectFilePath, package, cancellationToken).ConfigureAwait(false);
                    if (metadata != null)
                    {
                        var compatibleMetadataList = await metadata.GetMetadataAsync(package, includePrerelease, false, _context, NullLogger.Instance, cancellationToken).ConfigureAwait(false);

                        if (olderThanDays > 0)
                        {
                            compatibleMetadataList = compatibleMetadataList.Where(c => !c.Published.HasValue ||
                                                                                       c.Published <= DateTimeOffset.UtcNow.AddDays(-olderThanDays));
                        }

                        // We need to ensure that we only get package versions which are compatible with the requested target framework.
                        // For development dependencies, we do not perform this check
                        if (!isDevelopmentDependency)
                        {
                            var reducer = new FrameworkReducer();

                            compatibleMetadataList = compatibleMetadataList
                                .Where(meta => meta.DependencySets?.Any() != true ||
                                               reducer.GetNearest(targetFramework, meta.DependencySets.Select(ds => ds.TargetFramework)) != null);
                        }

                        foreach (var m in compatibleMetadataList)
                        {
                            if (m.LicenseMetadata is { Type: LicenseType.Expression } license)
                            {
                                _listedExpressions[(source.AbsoluteUri, package.ToUpperInvariant(), m.Identity.Version)] =
                                    new PackageLicense { Type = PackageLicenseType.Expression, Value = license.License };
                            }

                            if (m is PackageSearchMetadata packageSearchMetadata)
                            {
                                allVersions.Add(packageSearchMetadata.Version);
                            }
                            else if (m is PackageSearchMetadataV2Feed packageSearchMetadataV2Feed)
                            {
                                allVersions.Add(packageSearchMetadataV2Feed.Version);
                            }
                            else if (m is LocalPackageSearchMetadata localPackageSearchMetadata)
                            {
                                allVersions.Add(localPackageSearchMetadata.Identity.Version);
                            }
                            else
                            {
                                allVersions.Add(m.Identity.Version);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (HttpRequestException)
                {
                    // Suppress HTTP errors when connecting to NuGet sources
                }
                catch (Exception ex) when (ignoreFailedSources || ex.InnerException is HttpRequestException)
                {
                    // Like `dotnet restore --ignore-failed-sources`, the option skips a source that fails and lets the
                    // others answer. Without it, a failure is an error rather than a silently incomplete list of versions,
                    // except for HTTP errors (NuGet wraps them in a FatalProtocolException), which are always suppressed
                    // like the HttpRequestException above.
                }
            }

            return allVersions;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A source that fails is skipped, like one that doesn't have the package")]
        public async Task<bool> DeclaresTargetFrameworkUnsupportedAsync(TargetFrameworkSupportQuery query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (query.TargetFramework.Framework != FrameworkConstants.FrameworkIdentifiers.NetCoreApp)
            {
                return false;
            }

            foreach (var source in query.Sources)
            {
                SourceRepository? repository;
                try
                {
                    repository = GetSourceRepository(source, query.ProjectFilePath, query.PackageId);
                }
                catch (Exception)
                {
                    continue;
                }

                if (repository == null)
                {
                    continue;
                }

                var unsupported = await CheckAsync(repository, new PackageIdentity(query.PackageId, query.Version), query.TargetFramework, isDependency: false)
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
                if (unsupported != null)
                {
                    return unsupported.Value;
                }
            }

            return false;
        }

        // Shared by every caller with the same key, so it doesn't take one caller's cancellation token.
        private Task<bool?> CheckAsync(SourceRepository repository, PackageIdentity identity, NuGetFramework targetFramework, bool isDependency) =>
            _supportChecks.GetOrAdd(
                (repository.PackageSource.Source, identity.Id.ToUpperInvariant(), identity.Version, targetFramework, isDependency),
                _ => ReadDeclaresUnsupportedAsync(repository, identity, targetFramework, isDependency));

        /// <summary>
        /// Whether the package declares <paramref name="targetFramework"/> unsupported, or <see langword="null"/> when
        /// the source doesn't have it or fails, so that the next source is asked. A dependency (<paramref name="isDependency"/>) is checked on its own MSBuild
        /// files only, which it imports through <c>buildTransitive</c>; the package itself also through <c>build</c>,
        /// and through the dependencies it brings in for the framework (at their minimum versions, one level deep):
        /// packages such as Microsoft.Extensions.Diagnostics.HealthChecks have no targets of their own but depend on
        /// ones that warn.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A source that fails is skipped, like one that doesn't have the package")]
        private async Task<bool?> ReadDeclaresUnsupportedAsync(SourceRepository repository, PackageIdentity identity, NuGetFramework targetFramework, bool isDependency)
        {
            try
            {
                var resource = await repository.GetResourceAsync<FindPackageByIdResource>().ConfigureAwait(false);
                if (resource == null)
                {
                    return null;
                }

                var info = await resource.GetDependencyInfoAsync(identity.Id, identity.Version, _context, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);
                if (info == null)
                {
                    return null;
                }

                // Only a version that has assets for some .NET versions but reaches this one through netstandard can
                // have dropped it, so only such a version is downloaded.
                if (!FallsBackToNetStandard(targetFramework, info.DependencyGroups))
                {
                    return false;
                }

                using var package = new MemoryStream();
                if (!await resource.CopyNupkgToStreamAsync(identity.Id, identity.Version, package, _context, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false))
                {
                    return null;
                }

                package.Position = 0;
                if (await TargetsDeclareUnsupportedAsync(package, targetFramework, includeBuild: !isDependency).ConfigureAwait(false))
                {
                    return true;
                }

                if (isDependency)
                {
                    return false;
                }

                var dependencies = NuGetFrameworkUtility.GetNearest(info.DependencyGroups, targetFramework, group => group.TargetFramework);
                var dependencyChecks = await Task.WhenAll((dependencies?.Packages ?? [])
                    .Where(dependency => dependency.VersionRange.MinVersion != null)
                    .Select(dependency => CheckAsync(repository, new PackageIdentity(dependency.Id, dependency.VersionRange.MinVersion), targetFramework, isDependency: true)))
                    .ConfigureAwait(false);
                return dependencyChecks.Any(unsupported => unsupported == true);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool FallsBackToNetStandard(NuGetFramework targetFramework, IEnumerable<PackageDependencyGroup> dependencyGroups)
        {
            var frameworks = dependencyGroups.Select(group => group.TargetFramework).ToList();
            var nearest = new FrameworkReducer().GetNearest(targetFramework, frameworks);
            return nearest?.Framework == FrameworkConstants.FrameworkIdentifiers.NetStandard &&
                   frameworks.Any(framework => framework.Framework == FrameworkConstants.FrameworkIdentifiers.NetCoreApp);
        }

        // Whether the .targets files restore selects for the framework hold the NETStandardCompatError_* target the
        // .NET runtime packages generate to warn that it isn't supported. Restore takes buildTransitive when the
        // package has it for the framework, and build otherwise (for a direct reference only).
        private static async Task<bool> TargetsDeclareUnsupportedAsync(Stream package, NuGetFramework targetFramework, bool includeBuild)
        {
            using var reader = new PackageArchiveReader(package, leaveStreamOpen: true);
            var conventions = new ManagedCodeConventions(new RuntimeGraph());
            var items = new ContentItemCollection();
            items.Load(reader.GetFiles());

            var criteria = conventions.Criteria.ForFramework(targetFramework);
            var group = items.FindBestItemGroup(criteria, conventions.Patterns.MSBuildTransitiveFiles)
                        ?? (includeBuild ? items.FindBestItemGroup(criteria, conventions.Patterns.MSBuildFiles) : null);
            foreach (var item in group?.Items.Where(i => i.Path.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)) ?? [])
            {
                using var file = new StreamReader(reader.GetStream(item.Path));
                if ((await file.ReadToEndAsync().ConfigureAwait(false)).Contains("NETStandardCompatError_", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public async Task<LicenseChange?> FindLicenseChangeAsync(LicenseChangeQuery query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);

            // Shared by every caller with the same key, so it doesn't take one caller's cancellation token.
            var comparison = _licenseChanges.GetOrAdd(
                (query.PackageId.ToUpperInvariant(), query.ResolvedVersion, query.LatestVersion, string.Join('|', query.Sources)),
                _ => new Lazy<Task<LicenseChange?>>(() => CompareLicensesAsync(query)));
            return await comparison.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<LicenseChange?> CompareLicensesAsync(LicenseChangeQuery query)
        {
            var licenses = await Task.WhenAll(
                ReadLicenseAsync(query, query.ResolvedVersion, needsText: false),
                ReadLicenseAsync(query, query.LatestVersion, needsText: false)).ConfigureAwait(false);

            // The text of a license file is in the package itself, so it is only read when there are two to compare.
            if (licenses.All(license => license.License.Type == PackageLicenseType.File))
            {
                licenses = await Task.WhenAll(
                    licenses[0].Text != null ? Task.FromResult(licenses[0]) : ReadLicenseAsync(query, query.ResolvedVersion, needsText: true),
                    licenses[1].Text != null ? Task.FromResult(licenses[1]) : ReadLicenseAsync(query, query.LatestVersion, needsText: true)).ConfigureAwait(false);
            }

            return LicenseComparer.Compare(licenses[0].License, licenses[1].License, licenses[0].Text, licenses[1].Text);
        }

        /// <summary>A package version's license, with the text of its license file when that was at hand.</summary>
        private sealed record DeclaredLicense(PackageLicense License, string? Text = null);

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A source that fails is skipped, like one that doesn't have the package")]
        private async Task<DeclaredLicense> ReadLicenseAsync(LicenseChangeQuery query, NuGetVersion version, bool needsText)
        {
            if (ReadExtractedLicense(query, version) is { } extracted)
            {
                return extracted;
            }

            foreach (var source in query.Sources)
            {
                if (!needsText && _listedExpressions.TryGetValue((source.AbsoluteUri, query.PackageId.ToUpperInvariant(), version), out var expression))
                {
                    return new DeclaredLicense(expression);
                }

                try
                {
                    var repository = GetSourceRepository(source, query.ProjectFilePath, query.PackageId);
                    if (repository == null)
                    {
                        continue;
                    }

                    var identity = new PackageIdentity(query.PackageId, version);
                    var license = needsText ? null : await ReadManifestLicenseAsync(repository, identity).ConfigureAwait(false);
                    license ??= await ReadPackageLicenseAsync(repository, identity).ConfigureAwait(false);
                    if (license != null)
                    {
                        return license;
                    }
                }
                catch (Exception)
                {
                    // Ask the next source.
                }
            }

            return new DeclaredLicense(new PackageLicense { Type = PackageLicenseType.Unknown });
        }

        // From the global packages folder, where restore has extracted the resolved version; null when it isn't there.
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "The license is read from a source instead")]
        private DeclaredLicense? ReadExtractedLicense(LicenseChangeQuery query, NuGetVersion version)
        {
            try
            {
                var folder = new VersionFolderPathResolver(GetSourceSettings(query.ProjectFilePath).GlobalPackagesFolder);

                // NuGet writes this file last, so a package without it may not be fully extracted.
                if (!File.Exists(folder.GetNupkgMetadataPath(query.PackageId, version)))
                {
                    return null;
                }

                using var package = new PackageFolderReader(folder.GetInstallPath(query.PackageId, version));
                return ReadLicense(package);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // From the manifest alone, which a V3 feed serves next to the package; null for a source that doesn't.
        private async Task<DeclaredLicense?> ReadManifestLicenseAsync(SourceRepository repository, PackageIdentity identity)
        {
            var serviceIndex = await repository.GetResourceAsync<ServiceIndexResourceV3>().ConfigureAwait(false);
            var packages = serviceIndex?.GetServiceEntryUri(ServiceTypes.PackageBaseAddress);
            if (packages == null)
            {
                return null;
            }

            var id = identity.Id.ToLowerInvariant();
            var version = identity.Version.ToNormalizedString().ToLowerInvariant();
            var http = await repository.GetResourceAsync<HttpSourceResource>().ConfigureAwait(false);
            if (http == null)
            {
                return null;
            }

            return await http.HttpSource.ProcessStreamAsync(
                new HttpSourceRequest($"{packages.AbsoluteUri.TrimEnd('/')}/{id}/{version}/{id}.nuspec", NullLogger.Instance) { IgnoreNotFounds = true },
                manifest => Task.FromResult(manifest == null ? null : new DeclaredLicense(ReadLicense(new NuspecReader(manifest)))),
                NullLogger.Instance,
                CancellationToken.None).ConfigureAwait(false);
        }

        // From the whole package, through a temporary file as some packages are hundreds of megabytes; null when the
        // source doesn't have it.
        private async Task<DeclaredLicense?> ReadPackageLicenseAsync(SourceRepository repository, PackageIdentity identity)
        {
            var resource = await repository.GetResourceAsync<FindPackageByIdResource>().ConfigureAwait(false);
            if (resource == null)
            {
                return null;
            }

            var file = new FileStream(
                Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            await using (file.ConfigureAwait(false))
            {
                if (!await resource.CopyNupkgToStreamAsync(identity.Id, identity.Version, file, _context, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false))
                {
                    return null;
                }

                file.Position = 0;
                using var package = new PackageArchiveReader(file, leaveStreamOpen: true);
                return ReadLicense(package);
            }
        }

        private static DeclaredLicense ReadLicense(PackageReaderBase package)
        {
            var license = ReadLicense(package.NuspecReader);
            if (license.Type != PackageLicenseType.File)
            {
                return new DeclaredLicense(license);
            }

            try
            {
                using var text = new StreamReader(package.GetStream(license.Value));
                return new DeclaredLicense(license, text.ReadToEnd());
            }
            catch (FileNotFoundException)
            {
                return new DeclaredLicense(license);
            }
        }

        private static PackageLicense ReadLicense(NuspecReader manifest)
        {
            // NuGet adds a link for older clients to a package that declares an expression or a file, so those come first.
            if (manifest.GetLicenseMetadata() is { } license)
            {
                return license.Type == LicenseType.File
                    ? new PackageLicense { Type = PackageLicenseType.File, Value = license.License.Replace('\\', '/') }
                    : new PackageLicense { Type = PackageLicenseType.Expression, Value = license.License };
            }

            return manifest.GetLicenseUrl() is { Length: > 0 } url
                ? new PackageLicense { Type = PackageLicenseType.Url, Value = url }
                : new PackageLicense { Type = PackageLicenseType.None };
        }

        public void Dispose()
        {
            _context?.Dispose();
        }
    }
}

#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Abstractions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DotNetOutdated.Core.Models;
using DotNetOutdated.Core.Services;
using DotNetOutdated.Formatters;
using NSubstitute;
using NuGet.Frameworks;
using NuGet.Versioning;
using Xunit;

namespace DotNetOutdated.Tests;

/// <summary>How the console and the report files show a license that isn't confirmed to be the same.</summary>
public class LicenseChangeReportTests
{
    private const string Hint = "Packages with a license change shown in red are not upgraded by -u unless you also pass --allow-license-changes.";

    private static readonly OutdatedDependency Unchanged = Outdated("Contoso.Same", null);
    private static readonly OutdatedDependency Changed = Outdated("Contoso.Paid", Change(LicenseChangeKind.Changed, "Apache-2.0", Expression("Contoso-Commercial")));
    private static readonly OutdatedDependency Noted = Outdated("Contoso.Moved", new LicenseChange
    {
        Kind = LicenseChangeKind.NotComparable,
        ResolvedLicense = new PackageLicense { Type = PackageLicenseType.Url, Value = "https://contoso.com/license" },
        LatestLicense = Expression("MIT"),
    });

    [Fact]
    public async Task TheConsoleShowsAChangeThatNeedsAReviewInRed()
    {
        var output = await Console(Unchanged, Changed, Noted);

        Assert.Contains("  [fg:Red]License: Apache-2.0 -> Contoso-Commercial[fg:Gray]\n", output, StringComparison.Ordinal);
        Assert.Contains("  License: https://contoso.com/license -> MIT\n", output, StringComparison.Ordinal);
        Assert.Contains(Hint, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheConsoleDoesNotMentionLicenses_WhenNoneChange()
    {
        Assert.DoesNotContain("icense", await Console(Unchanged), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheConsoleDoesNotMentionTheOption_WhenNoChangeNeedsAReview()
    {
        Assert.DoesNotContain(Hint, await Console(Unchanged, Noted), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheJsonReportHasALicenseChangeOnlyWhereThereIsOne()
    {
        using var report = JsonDocument.Parse(await Format(new JsonFormatter(), Unchanged, Changed));

        var dependencies = report.RootElement.GetProperty("Projects")[0].GetProperty("TargetFrameworks")[0].GetProperty("Dependencies");
        Assert.Equal(
            """[{"Name":"Contoso.Same","ResolvedVersion":"1.0.0","LatestVersion":"2.0.0","UpgradeSeverity":"Major"},""" +
            """{"Name":"Contoso.Paid","ResolvedVersion":"1.0.0","LatestVersion":"2.0.0","UpgradeSeverity":"Major","LicenseChange":""" +
            """{"Kind":"Changed","RequiresReview":true,"ResolvedLicense":"Apache-2.0","LatestLicense":"Contoso-Commercial"}}]""",
            JsonSerializer.Serialize(dependencies));
    }

    [Fact]
    public async Task TheCsvReportHasTheLicensesInTheLastColumns()
    {
        var csv = await Format(new CsvFormatter(), Unchanged, Changed);

        Assert.Equal(
            "ProjectName,TargetFrameworkName,DependencyName,ResolvedVersion,LatestVersion,UpgradeSeverity,LicenseChange,ResolvedLicense,LatestLicense,LicenseRequiresReview\r\n" +
            "App,\".NETStandard,Version=v2.0\",Contoso.Same,1.0.0,2.0.0,Major,,,,\r\n" +
            "App,\".NETStandard,Version=v2.0\",Contoso.Paid,1.0.0,2.0.0,Major,Changed,Apache-2.0,Contoso-Commercial,True\r\n",
            csv);
    }

    [Fact]
    public async Task TheMarkdownReportHasALicenseColumn_WhenALicenseChanges()
    {
        var lines = (await Format(new MarkdownFormatter(), Unchanged, Changed, Noted)).ReplaceLineEndings("\n").Split('\n');

        Assert.Contains("|Package|Transitive|Current|Last|Severity|License|", lines);
        Assert.Contains("|-|-|-:|-:|-:|-|", lines);
        Assert.Contains(lines, line => line.StartsWith("|Contoso.Same|", StringComparison.Ordinal) && line.EndsWith("|Major||", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.EndsWith("|Major|⚠️ Apache-2.0 → Contoso-Commercial|", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.EndsWith("|Major|https://contoso.com/license → MIT|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheMarkdownReportHasNoLicenseColumn_WhenNoneChange()
    {
        var lines = (await Format(new MarkdownFormatter(), Unchanged)).ReplaceLineEndings("\n").Split('\n');

        Assert.Contains("|Package|Transitive|Current|Last|Severity|", lines);
        Assert.Contains("|-|-|-:|-:|-:|", lines);
        Assert.Contains(lines, line => line.StartsWith("|Contoso.Same|", StringComparison.Ordinal) && line.EndsWith("|Major", StringComparison.Ordinal));
    }

    private static PackageLicense Expression(string expression) => new() { Type = PackageLicenseType.Expression, Value = expression };

    private static LicenseChange Change(LicenseChangeKind kind, string resolved, PackageLicense latest) =>
        new() { Kind = kind, ResolvedLicense = Expression(resolved), LatestLicense = latest };

    private static OutdatedDependency Outdated(string name, LicenseChange? change) => new()
    {
        Dependency = new Dependency { Name = name, VersionRange = VersionRange.Parse("1.0.0"), ResolvedVersion = NuGetVersion.Parse("1.0.0") },
        LatestVersion = NuGetVersion.Parse("2.0.0"),
        LicenseChange = change,
    };

    private static List<OutdatedProject> Projects(OutdatedDependency[] dependencies) =>
    [
        new()
        {
            Name = "App",
            FilePath = "/src/App/App.csproj",
            TargetFrameworks = [new OutdatedTargetFramework { Name = NuGetFramework.Parse("netstandard2.0"), Dependencies = dependencies }],
        },
    ];

    private static async Task<string> Format(IOutputFormatter formatter, params OutdatedDependency[] dependencies)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            using var writer = new StringWriter();
            await formatter.FormatAsync(Projects(dependencies), writer);
            return writer.ToString();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static async Task<string> Console(params OutdatedDependency[] dependencies)
    {
        var outdated = Substitute.For<IOutdatedDependencyService>();
        outdated.FindOutdatedAsync(Arg.Any<string>(), Arg.Any<OutdatedOptions>(), Arg.Any<IProgress<OutdatedReportStage>>(), Arg.Any<CancellationToken>())
            .Returns(new OutdatedReport { Projects = Projects(dependencies) });
        var program = new Program(
            new FileSystem(), Substitute.For<IReporter>(), outdated, Substitute.For<IReferenceUpgrader>(),
            Substitute.For<INuGetPackageInfoService>(), new DotNetRunnerOptions())
        {
            Path = "/src/App/App.csproj",
        };

        var console = new RecordingConsole();
        Assert.Equal(0, await program.OnExecute(console));
        return console.Transcript;
    }
}

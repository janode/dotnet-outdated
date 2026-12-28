#nullable enable

using DotNetOutdated.Core.Models;
using DotNetOutdated.Core.Services;
using Xunit;

namespace DotNetOutdated.Tests;

/// <summary>Which license changes are reported, and which of them need a review before upgrading.</summary>
public class LicenseComparerTests
{
    private const string Link = "https://contoso.com/license";

    [Theory]
    [InlineData(PackageLicenseType.Expression, "MIT", PackageLicenseType.Expression, "MIT")]
    [InlineData(PackageLicenseType.Expression, "MIT", PackageLicenseType.Expression, "mit")]
    [InlineData(PackageLicenseType.Url, Link, PackageLicenseType.Url, Link)]
    // Serilog 2.7.1 moved its link to https.
    [InlineData(PackageLicenseType.Url, "http://contoso.com/license", PackageLicenseType.Url, "https://contoso.com/license/")]
    [InlineData(PackageLicenseType.None, "", PackageLicenseType.None, "")]
    public void TheSameLicense_IsNoChange(PackageLicenseType resolvedType, string resolved, PackageLicenseType latestType, string latest)
    {
        Assert.Null(LicenseComparer.Compare(License(resolvedType, resolved), License(latestType, latest)));
    }

    [Theory]
    [InlineData(PackageLicenseType.Expression, "MIT", PackageLicenseType.Expression, "GPL-3.0-only", LicenseChangeKind.Changed, true)]
    // FluentAssertions 8, AutoMapper 15, MediatR 13 and ImageSharp 3.
    [InlineData(PackageLicenseType.Expression, "Apache-2.0", PackageLicenseType.File, "LICENSE.md", LicenseChangeKind.Changed, true)]
    [InlineData(PackageLicenseType.Expression, "MIT", PackageLicenseType.Url, Link, LicenseChangeKind.Changed, true)]
    [InlineData(PackageLicenseType.Expression, "MIT", PackageLicenseType.None, "", LicenseChangeKind.Changed, true)]
    [InlineData(PackageLicenseType.File, "LICENSE.txt", PackageLicenseType.Expression, "MIT", LicenseChangeKind.Changed, true)]
    [InlineData(PackageLicenseType.File, "LICENSE.txt", PackageLicenseType.None, "", LicenseChangeKind.Changed, true)]
    // A link says nothing certain about the terms, but most packages replaced theirs with an expression.
    [InlineData(PackageLicenseType.Url, Link, PackageLicenseType.Expression, "MIT", LicenseChangeKind.NotComparable, false)]
    [InlineData(PackageLicenseType.None, "", PackageLicenseType.Expression, "MIT", LicenseChangeKind.NotComparable, false)]
    [InlineData(PackageLicenseType.Url, Link, PackageLicenseType.File, "LICENSE.md", LicenseChangeKind.NotComparable, true)]
    [InlineData(PackageLicenseType.Url, Link, PackageLicenseType.Url, "https://contoso.com/eula", LicenseChangeKind.NotComparable, true)]
    [InlineData(PackageLicenseType.Url, Link, PackageLicenseType.None, "", LicenseChangeKind.NotComparable, true)]
    [InlineData(PackageLicenseType.None, "", PackageLicenseType.File, "LICENSE.md", LicenseChangeKind.NotComparable, true)]
    [InlineData(PackageLicenseType.Unknown, "", PackageLicenseType.File, "LICENSE.md", LicenseChangeKind.NotComparable, false)]
    [InlineData(PackageLicenseType.Expression, "MIT", PackageLicenseType.Unknown, "", LicenseChangeKind.NotComparable, false)]
    public void AnotherLicense_IsAChange(
        PackageLicenseType resolvedType, string resolved, PackageLicenseType latestType, string latest, LicenseChangeKind kind, bool requiresReview)
    {
        var change = LicenseComparer.Compare(License(resolvedType, resolved), License(latestType, latest));

        Assert.NotNull(change);
        Assert.Equal(kind, change.Kind);
        Assert.Equal(requiresReview, change.RequiresReview);
        Assert.Equal(License(resolvedType, resolved), change.ResolvedLicense);
        Assert.Equal(License(latestType, latest), change.LatestLicense);
    }

    [Theory]
    // AutoMapper 15 to 17: only the line endings and wrapping differ.
    [InlineData("Terms of use.\r\nPay for it.\r\n", "Terms of use.\nPay\nfor it.")]
    // NUnit 3.12 to 3.14: only the copyright years differ.
    [InlineData("Copyright (c) 2019 Contoso\nPay for it.", "Copyright (c) 2022 Contoso\nPay for it.")]
    [InlineData("© 2004-2014 Contoso", "© 2004 - 2026 Contoso")]
    [InlineData("Copyright 2014 Contoso", "Copyright 2014-present Contoso")]
    public void LicenseFilesWithTheSameTerms_AreNoChange(string resolvedText, string latestText)
    {
        // The file's name doesn't matter: FluentAssertions 8 renamed LICENSE.md to LICENSE.
        Assert.Null(LicenseComparer.Compare(File("LICENSE.md"), File("LICENSE"), resolvedText, latestText));
    }

    [Theory]
    [InlineData("Use it for free.", "Pay for it.")]
    [InlineData("Copyright 2019 Contoso", "Copyright 2019 Fabrikam")]
    // Not a copyright notice, but a date in the terms.
    [InlineData("Change Date: 2027-01-01", "Change Date: 2029-01-01")]
    public void LicenseFilesWithOtherTerms_AreAChange(string resolvedText, string latestText)
    {
        var change = LicenseComparer.Compare(File("LICENSE"), File("LICENSE"), resolvedText, latestText);

        Assert.NotNull(change);
        Assert.Equal(LicenseChangeKind.Changed, change.Kind);
        Assert.True(change.RequiresReview);
        Assert.Equal("LICENSE (file) -> LICENSE (file), different text", change.Description);
    }

    [Theory]
    [InlineData(null, "Pay for it.", "unknown -> LICENSE (file)")]
    [InlineData("Pay for it.", null, "LICENSE (file) -> unknown")]
    public void ALicenseFileThatCouldNotBeRead_IsNotComparable(string? resolvedText, string? latestText, string expected)
    {
        var change = LicenseComparer.Compare(File("LICENSE"), File("LICENSE"), resolvedText, latestText);

        Assert.NotNull(change);
        Assert.Equal(LicenseChangeKind.NotComparable, change.Kind);
        Assert.False(change.RequiresReview);
        Assert.Equal(expected, change.Description);
    }

    [Fact]
    public void TheDescription_NamesBothLicenses()
    {
        Assert.Equal("Apache-2.0 -> LICENSE.md (file)", LicenseComparer.Compare(License(PackageLicenseType.Expression, "Apache-2.0"), File("LICENSE.md"))!.Description);
        Assert.Equal($"{Link} -> none", LicenseComparer.Compare(License(PackageLicenseType.Url, Link), License(PackageLicenseType.None))!.Description);
    }

    private static PackageLicense File(string path) => License(PackageLicenseType.File, path);

    private static PackageLicense License(PackageLicenseType type, string value = "") => new() { Type = type, Value = value };
}

namespace DotNetOutdated.Core.Models;

/// <summary>How a package version declares its license.</summary>
public enum PackageLicenseType
{
    /// <summary>The license couldn't be read, such as when no source has the version.</summary>
    Unknown,

    /// <summary>The package declares no license.</summary>
    None,

    /// <summary>A link to the license (the deprecated <c>licenseUrl</c>), whose text may differ from version to version.</summary>
    Url,

    /// <summary>An SPDX license expression, such as <c>MIT</c>.</summary>
    Expression,

    /// <summary>A license file in the package.</summary>
    File,
}

/// <summary>The license a package version declares.</summary>
public sealed record PackageLicense
{
    public required PackageLicenseType Type { get; init; }

    /// <summary>The expression, the link or the file's path in the package; empty when there is none.</summary>
    public string Value { get; init; } = string.Empty;

    /// <summary>The license as shown to the user, such as <c>MIT</c> or <c>LICENSE.md (file)</c>.</summary>
    public string Description => Type switch
    {
        PackageLicenseType.Unknown => "unknown",
        PackageLicenseType.None => "none",
        PackageLicenseType.File => $"{Value} (file)",
        _ => Value,
    };
}

/// <summary>What is known about a license that isn't confirmed to be the same in two versions.</summary>
public enum LicenseChangeKind
{
    /// <summary>The licenses differ: another expression, another license file text, or another way to declare it.</summary>
    Changed,

    /// <summary>
    /// The licenses can't be compared, because the resolved version only links to its license or declares none, or
    /// because one of them couldn't be read.
    /// </summary>
    NotComparable,
}

/// <summary>A license that isn't confirmed to be the same in a dependency's resolved and latest version.</summary>
public sealed record LicenseChange
{
    public required LicenseChangeKind Kind { get; init; }

    /// <summary>The license of the resolved version.</summary>
    public required PackageLicense ResolvedLicense { get; init; }

    /// <summary>The license of the latest version.</summary>
    public required PackageLicense LatestLicense { get; init; }

    /// <summary>
    /// Whether the latest version's license should be reviewed before upgrading. It should when the license
    /// <see cref="LicenseChangeKind.Changed"/>, and when it can't be compared and the latest version doesn't declare an
    /// SPDX expression, as the terms could be anything. Packages that only moved from a link to an expression, which
    /// most did when NuGet deprecated links, and licenses that couldn't be read, don't need it.
    /// </summary>
    public bool RequiresReview =>
        Kind == LicenseChangeKind.Changed ||
        (ResolvedLicense.Type != PackageLicenseType.Unknown &&
         LatestLicense.Type is not (PackageLicenseType.Unknown or PackageLicenseType.Expression));

    /// <summary>The change as shown to the user, such as <c>Apache-2.0 -> LICENSE.md (file)</c>.</summary>
    public string Description =>
        $"{ResolvedLicense.Description} -> {LatestLicense.Description}" +
        (Kind == LicenseChangeKind.Changed && ResolvedLicense.Type == PackageLicenseType.File && LatestLicense.Type == PackageLicenseType.File
            ? ", different text"
            : string.Empty);
}

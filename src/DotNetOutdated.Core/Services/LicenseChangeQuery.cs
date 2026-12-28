using System;
using System.Collections.Generic;
using NuGet.Versioning;

namespace DotNetOutdated.Core.Services;

/// <summary>The two versions of a package whose licenses <see cref="INuGetPackageInfoService.FindLicenseChangeAsync"/> compares.</summary>
public sealed record LicenseChangeQuery
{
    /// <summary>The package id.</summary>
    public required string PackageId { get; init; }

    /// <summary>The version the project resolves today.</summary>
    public required NuGetVersion ResolvedVersion { get; init; }

    /// <summary>The version it may move to.</summary>
    public required NuGetVersion LatestVersion { get; init; }

    /// <summary>The package sources to read a version from when it isn't in the global packages folder.</summary>
    public required IReadOnlyList<Uri> Sources { get; init; }

    /// <summary>
    /// The project whose NuGet settings (global packages folder, source credentials and package source mapping) apply;
    /// <see langword="null"/> for the user's and machine's settings only.
    /// </summary>
    public string? ProjectFilePath { get; init; }
}

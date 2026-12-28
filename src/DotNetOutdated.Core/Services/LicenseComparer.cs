using System;
using System.Text.RegularExpressions;
using DotNetOutdated.Core.Models;

namespace DotNetOutdated.Core.Services;

/// <summary>Compares the licenses two versions of a package declare.</summary>
internal static partial class LicenseComparer
{
    /// <param name="resolved">The resolved version's license.</param>
    /// <param name="latest">The latest version's license.</param>
    /// <param name="resolvedText">The text of the resolved version's license file, if it has one that could be read.</param>
    /// <param name="latestText">The text of the latest version's license file, if it has one that could be read.</param>
    /// <returns><see langword="null"/> when the license is the same.</returns>
    public static LicenseChange? Compare(PackageLicense resolved, PackageLicense latest, string? resolvedText = null, string? latestText = null)
    {
        LicenseChange Change(LicenseChangeKind kind) => new() { Kind = kind, ResolvedLicense = resolved, LatestLicense = latest };

        switch (resolved.Type, latest.Type)
        {
            case (PackageLicenseType.Unknown, _) or (_, PackageLicenseType.Unknown):
                return Change(LicenseChangeKind.NotComparable);

            case (PackageLicenseType.Expression, PackageLicenseType.Expression):
                // SPDX license identifiers are case-insensitive.
                return string.Equals(resolved.Value, latest.Value, StringComparison.OrdinalIgnoreCase) ? null : Change(LicenseChangeKind.Changed);

            // Files are compared by their text, not by name: FluentAssertions 8 renamed LICENSE.md to LICENSE.
            case (PackageLicenseType.File, PackageLicenseType.File) when resolvedText != null && latestText != null:
                return NormalizeText(resolvedText) == NormalizeText(latestText) ? null : Change(LicenseChangeKind.Changed);

            case (PackageLicenseType.File, PackageLicenseType.File):
                resolved = resolvedText == null ? new PackageLicense { Type = PackageLicenseType.Unknown } : resolved;
                latest = latestText == null ? new PackageLicense { Type = PackageLicenseType.Unknown } : latest;
                return Change(LicenseChangeKind.NotComparable);

            case (PackageLicenseType.Expression or PackageLicenseType.File, _):
                return Change(LicenseChangeKind.Changed);

            case (PackageLicenseType.None, PackageLicenseType.None):
                return null;

            case (PackageLicenseType.Url, PackageLicenseType.Url) when NormalizeUrl(resolved.Value) == NormalizeUrl(latest.Value):
                return null;

            // A link says nothing certain about the terms.
            default:
                return Change(LicenseChangeKind.NotComparable);
        }
    }

    // Leaves out what changes from release to release without changing the terms: line endings and wrapping, and the
    // years of a copyright notice. Other years are kept, such as the change date of a Business Source License.
    private static string NormalizeText(string text)
    {
        var withoutCopyrightYears = CopyrightLine().Replace(text, line => Years().Replace(line.Value, "YEAR"));
        return Whitespace().Replace(withoutCopyrightYears, " ").Trim();
    }

    private static string NormalizeUrl(string url) => UrlScheme().Replace(url, string.Empty).TrimEnd('/');

    [GeneratedRegex(@"^.*(?:copyright|\(c\)|©).*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyrightLine();

    [GeneratedRegex(@"\b(?:19|20)\d\d\b(?:\s*[-–—,]\s*(?:(?:19|20)\d\d|present)\b)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Years();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlScheme();
}

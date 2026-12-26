using DotNetOutdated.Core.Models;
using DotNetOutdated.Core.Services;
using DotNetOutdated.Models;
using NuGet.Versioning;
using System.Collections.Generic;

namespace DotNetOutdated
{
    public class ConsolidatedPackage
    {
        public string Description
        {
            get
            {
                string title = Name;

                if (IsAutoReferenced)
                    title += " [A]";
                else if (IsTransitive)
                    title += " [T]";

                return title;
            }
        }

        public bool IsAutoReferenced { get; set; }

        public bool IsTransitive { get; set; }

        public ReferenceKind Kind { get; set; }

        public NuGetVersion LatestVersion { get; set; }

        /// <summary>The newest version with the resolved version's major, when that was looked up.</summary>
        public NuGetVersion LatestVersionInMajor { get; set; }

        public string Name { get; set; }

        public List<PackageProjectReference> Projects { get; set; } = new();

        public NuGetVersion ResolvedVersion { get; set; }

        public DependencyUpgradeSeverity? UpgradeSeverity { get; set; }

        /// <summary>This package in the same projects, with another version to upgrade to.</summary>
        internal ConsolidatedPackage WithLatestVersion(NuGetVersion version)
        {
            var package = (ConsolidatedPackage)MemberwiseClone();
            package.LatestVersion = version;
            package.UpgradeSeverity = OutdatedDependency.GetUpgradeSeverity(ResolvedVersion, version);
            return package;
        }
    }
}

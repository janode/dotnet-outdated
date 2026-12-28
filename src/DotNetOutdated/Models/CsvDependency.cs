using CsvHelper;

namespace DotNetOutdated.Models
{
    /// <summary>A row of the CSV report.</summary>
    [CsvRecord]
    public partial class CsvDependency
    {
        public string ProjectName { get; set; }
        public string TargetFrameworkName { get; set; }
        public string DependencyName { get; set; }
        public string ResolvedVersion { get; set; }
        public string LatestVersion { get; set; }
        public string UpgradeSeverity { get; set; }

        /// <summary>The license columns are empty unless the license isn't confirmed to be the same.</summary>
        public string LicenseChange { get; set; }
        public string ResolvedLicense { get; set; }
        public string LatestLicense { get; set; }
        public string LicenseRequiresReview { get; set; }
    }
}

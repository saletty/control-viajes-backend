namespace Control_de_viajes.Models
{
    public sealed class PhotoRequirementsOptions
    {
        public const string SectionName = "PhotoRequirements";

        public int ActiveVersion { get; set; } = PhotoRequirementCatalog.OriginalVersion;

        public bool HasSupportedVersion =>
            PhotoRequirementCatalog.IsSupportedVersion(ActiveVersion);
    }
}

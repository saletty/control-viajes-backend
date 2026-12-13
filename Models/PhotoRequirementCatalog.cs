namespace Control_de_viajes.Models
{
    public sealed record PhotoStageRequirement(string Type, int RequiredCount);

    public sealed record PhotoRequirementsDefinition(
        int Version,
        IReadOnlyList<PhotoStageRequirement> Stages);

    public sealed record EvidenceCodeDefinition(string Code, string Type);

    public sealed record PhotoEvidenceStageSummary(
        string Type,
        int RequiredCount,
        int PhotoCount,
        int RegisteredCount,
        int MissingCount,
        IReadOnlyList<string> RequiredEvidenceCodes,
        IReadOnlyList<string> RegisteredEvidenceCodes,
        IReadOnlyList<string> MissingEvidenceCodes);

    public sealed record PhotoEvidenceSummary(
        int Version,
        IReadOnlyList<PhotoEvidenceStageSummary> Stages);

    public static class PhotoRequirementCatalog
    {
        public const int OriginalVersion = 1;
        public const int ExpandedVersion = 2;

        public const string SalidaType = "SALIDA";
        public const string LlegadaType = "LLEGADA";
        public const string FronteraType = "FRONTERA";

        public const string AgesaFront = "AGESA_FRONT";
        public const string AgesaRear = "AGESA_REAR";
        public const string AgesaSide = "AGESA_SIDE";
        public const string AgesaSeal = "AGESA_SEAL";
        public const string AduanaEntry = "ADUANA_ENTRY";

        public const string NovelisFront = "NOVELIS_FRONT";
        public const string NovelisRear = "NOVELIS_REAR";
        public const string NovelisSeal = "NOVELIS_SEAL";
        public const string NovelisOpenSide = "NOVELIS_OPEN_SIDE";
        public const string NovelisReceipt = "NOVELIS_RECEIPT";

        private static readonly IReadOnlyDictionary<int, PhotoRequirementsDefinition> Versions =
            new Dictionary<int, PhotoRequirementsDefinition>
            {
                [OriginalVersion] = new(
                    OriginalVersion,
                    Array.AsReadOnly(new[]
                    {
                        new PhotoStageRequirement(SalidaType, 3),
                        new PhotoStageRequirement(LlegadaType, 3)
                    })),
                [ExpandedVersion] = new(
                    ExpandedVersion,
                    Array.AsReadOnly(new[]
                    {
                        new PhotoStageRequirement(FronteraType, 1),
                        new PhotoStageRequirement(SalidaType, 4),
                        new PhotoStageRequirement(LlegadaType, 5)
                    }))
            };

        public static IReadOnlyList<EvidenceCodeDefinition> EvidenceCodes { get; } =
            Array.AsReadOnly(new[]
            {
                new EvidenceCodeDefinition(AduanaEntry, FronteraType),
                new EvidenceCodeDefinition(AgesaFront, SalidaType),
                new EvidenceCodeDefinition(AgesaRear, SalidaType),
                new EvidenceCodeDefinition(AgesaSide, SalidaType),
                new EvidenceCodeDefinition(AgesaSeal, SalidaType),
                new EvidenceCodeDefinition(NovelisFront, LlegadaType),
                new EvidenceCodeDefinition(NovelisRear, LlegadaType),
                new EvidenceCodeDefinition(NovelisSeal, LlegadaType),
                new EvidenceCodeDefinition(NovelisOpenSide, LlegadaType),
                new EvidenceCodeDefinition(NovelisReceipt, LlegadaType)
            });

        public static IReadOnlyList<string> EvidenceCodesFor(int? version, string type)
        {
            if (version != ExpandedVersion)
            {
                return Array.Empty<string>();
            }

            return EvidenceCodes
                .Where(evidence => string.Equals(evidence.Type, type, StringComparison.Ordinal))
                .Select(evidence => evidence.Code)
                .ToArray();
        }

        public static PhotoEvidenceSummary Summarize(
            int? version,
            IEnumerable<TripPhoto>? photos)
        {
            var requirements = ForVersion(version);
            var registeredPhotos = photos?.ToArray() ?? Array.Empty<TripPhoto>();
            var stages = requirements.Stages.Select(stage =>
            {
                var stagePhotos = registeredPhotos
                    .Where(photo => string.Equals(
                        photo.Type,
                        stage.Type,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var requiredCodes = EvidenceCodesFor(version, stage.Type);
                var registeredCodes = requiredCodes
                    .Where(code => stagePhotos.Any(photo => string.Equals(
                        photo.EvidenceCode,
                        code,
                        StringComparison.Ordinal)))
                    .ToArray();
                var missingCodes = requiredCodes
                    .Except(registeredCodes, StringComparer.Ordinal)
                    .ToArray();
                var usesEvidenceCodes = version == ExpandedVersion;
                var registeredCount = usesEvidenceCodes ? registeredCodes.Length : stagePhotos.Length;
                var missingCount = usesEvidenceCodes
                    ? missingCodes.Length
                    : Math.Max(0, stage.RequiredCount - stagePhotos.Length);

                return new PhotoEvidenceStageSummary(
                    stage.Type,
                    stage.RequiredCount,
                    stagePhotos.Length,
                    registeredCount,
                    missingCount,
                    requiredCodes,
                    registeredCodes,
                    missingCodes);
            }).ToArray();

            return new PhotoEvidenceSummary(requirements.Version, stages);
        }

        public static bool IsSupportedVersion(int version) => Versions.ContainsKey(version);

        public static PhotoRequirementsDefinition ForVersion(int? version)
        {
            var effectiveVersion = version ?? OriginalVersion;
            if (Versions.TryGetValue(effectiveVersion, out var requirements))
            {
                return requirements;
            }

            throw new ArgumentOutOfRangeException(
                nameof(version),
                version,
                $"Versión fotográfica no soportada: {version}.");
        }

        public static void AssignVersionToNewTrip(Trip trip, int activeVersion)
        {
            ArgumentNullException.ThrowIfNull(trip);

            if (!IsSupportedVersion(activeVersion))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(activeVersion),
                    activeVersion,
                    "La versión fotográfica activa debe ser 1 o 2.");
            }

            trip.PhotoRequirementVersion = activeVersion;
        }
    }
}

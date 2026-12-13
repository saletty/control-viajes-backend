using Control_de_viajes.Models;

namespace Control_de_viajes.Services;

public sealed record EvidenceUploadValidation(
    bool IsValid,
    string? ErrorCode,
    string? Message,
    string? CanonicalType,
    IReadOnlyList<string> AllowedEvidenceCodes);

public static class PhotoEvidencePolicy
{
    public static string? CanonicalStage(string? type)
    {
        if (string.Equals(type?.Trim(), PhotoRequirementCatalog.SalidaType, StringComparison.OrdinalIgnoreCase))
        {
            return PhotoRequirementCatalog.SalidaType;
        }

        if (string.Equals(type?.Trim(), PhotoRequirementCatalog.LlegadaType, StringComparison.OrdinalIgnoreCase))
        {
            return PhotoRequirementCatalog.LlegadaType;
        }

        if (string.Equals(type?.Trim(), PhotoRequirementCatalog.FronteraType, StringComparison.OrdinalIgnoreCase))
        {
            return PhotoRequirementCatalog.FronteraType;
        }

        return null;
    }

    public static EvidenceUploadValidation ValidateUpload(
        Trip trip,
        string? type,
        string? evidenceCode,
        IEnumerable<TripPhoto> existingStagePhotos,
        IEnumerable<TripPhoto>? existingTripPhotos = null)
    {
        var canonicalType = CanonicalStage(type);
        if (trip.PhotoRequirementVersion != PhotoRequirementCatalog.ExpandedVersion
            || canonicalType is null)
        {
            return new EvidenceUploadValidation(true, null, null, canonicalType, Array.Empty<string>());
        }

        var allowedCodes = PhotoRequirementCatalog.EvidenceCodesFor(
            trip.PhotoRequirementVersion,
            canonicalType);
        if (string.IsNullOrWhiteSpace(evidenceCode) || !allowedCodes.Contains(evidenceCode, StringComparer.Ordinal))
        {
            return new EvidenceUploadValidation(
                false,
                "invalid_evidence_code",
                $"EvidenceCode es obligatorio y debe corresponder a la etapa {canonicalType}.",
                canonicalType,
                allowedCodes);
        }

        var photos = existingStagePhotos.ToArray();
        if (canonicalType == PhotoRequirementCatalog.SalidaType
            && !(existingTripPhotos ?? photos).Any(photo =>
                string.Equals(photo.Type, PhotoRequirementCatalog.FronteraType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(photo.EvidenceCode, PhotoRequirementCatalog.AduanaEntry, StringComparison.Ordinal)))
        {
            return new EvidenceUploadValidation(
                false,
                "customs_evidence_required",
                "Registra primero la fotografía obligatoria de Ingreso a Aduana.",
                canonicalType,
                allowedCodes);
        }

        if (photos.Any(photo => string.Equals(photo.EvidenceCode, evidenceCode, StringComparison.Ordinal)))
        {
            return new EvidenceUploadValidation(
                false,
                "duplicate_evidence",
                $"La evidencia {evidenceCode} ya está registrada para {canonicalType}.",
                canonicalType,
                allowedCodes);
        }

        var registeredCodes = photos
            .Select(photo => photo.EvidenceCode)
            .Where(code => code is not null && allowedCodes.Contains(code, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Count();
        if (registeredCodes >= allowedCodes.Count)
        {
            return new EvidenceUploadValidation(
                false,
                "evidence_limit_reached",
                $"La etapa {canonicalType} ya contiene todas las evidencias requeridas.",
                canonicalType,
                allowedCodes);
        }

        return new EvidenceUploadValidation(true, null, null, canonicalType, allowedCodes);
    }

    public static IReadOnlyList<string> MissingEvidenceCodes(
        Trip trip,
        string type,
        IEnumerable<TripPhoto> photos)
    {
        if (trip.PhotoRequirementVersion != PhotoRequirementCatalog.ExpandedVersion)
        {
            return Array.Empty<string>();
        }

        var canonicalType = CanonicalStage(type);
        if (canonicalType is null)
        {
            return Array.Empty<string>();
        }

        var registeredCodes = photos
            .Where(photo => string.Equals(
                photo.Type,
                canonicalType,
                StringComparison.OrdinalIgnoreCase))
            .Select(photo => photo.EvidenceCode)
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .ToHashSet(StringComparer.Ordinal);

        return PhotoRequirementCatalog.EvidenceCodesFor(trip.PhotoRequirementVersion, canonicalType)
            .Where(code => !registeredCodes.Contains(code))
            .ToArray();
    }
}

namespace Control_de_viajes.Services;

public sealed record TripPhotoStoredAsset(string Url, string PublicId);

public enum PhotoStorageDeleteResult
{
    Deleted,
    NotFound,
    NotManaged
}

public interface ITripPhotoStorage
{
    Task<TripPhotoStoredAsset?> UploadPhotoAsync(IFormFile file);

    Task<PhotoStorageDeleteResult> DeletePhotoAsync(string url);

    Task<PhotoStorageDeleteResult> DeleteUploadedPhotoAsync(TripPhotoStoredAsset asset);

    string? GetStorageResourceIdentifier(string url);
}

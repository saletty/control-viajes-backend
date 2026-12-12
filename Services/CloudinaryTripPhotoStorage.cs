using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using System.Text.RegularExpressions;

namespace Control_de_viajes.Services;

public sealed class CloudinaryTripPhotoStorage : ITripPhotoStorage
{
    private readonly Cloudinary _cloudinary;
    private readonly string? _cloudName;

    public CloudinaryTripPhotoStorage(Cloudinary cloudinary, IConfiguration configuration)
    {
        _cloudinary = cloudinary;
        _cloudName = configuration["Cloudinary:CloudName"];
    }

    public async Task<TripPhotoStoredAsset?> UploadPhotoAsync(IFormFile file)
    {
        var publicId = $"trips/photos/{Guid.NewGuid():N}";
        ImageUploadResult result;
        try
        {
            await using var stream = file.OpenReadStream();
            var uploadParams = new ImageUploadParams
            {
                File = new FileDescription(file.FileName, stream),
                PublicId = publicId,
                Overwrite = false,
                UniqueFilename = false,
                UseFilename = false
            };
            result = await _cloudinary.UploadAsync(uploadParams);
        }
        catch (Exception uploadError)
        {
            try
            {
                // The provider may have stored the asset even if the response was lost.
                await DeleteManagedPublicIdAsync(publicId);
            }
            catch (Exception cleanupError)
            {
                throw new PhotoStorageUploadException(
                    "Cloudinary upload failed and its unreferenced asset could not be cleaned up.",
                    new AggregateException(uploadError, cleanupError));
            }

            throw;
        }

        var secureUrl = result.SecureUrl?.ToString();
        if (result.StatusCode != System.Net.HttpStatusCode.OK
            || string.IsNullOrWhiteSpace(secureUrl)
            || !string.Equals(result.PublicId, publicId, StringComparison.Ordinal)
            || !string.Equals(TryGetManagedPublicId(secureUrl), publicId, StringComparison.Ordinal))
        {
            try
            {
                // The requested identifier is unique to this attempt, so cleanup cannot
                // remove an existing trip photo even if the provider response is malformed.
                await DeleteManagedPublicIdAsync(publicId);
            }
            catch (Exception cleanupError)
            {
                throw new PhotoStorageUploadException(
                    "Cloudinary returned an invalid upload result and its reserved asset could not be cleaned up.",
                    cleanupError);
            }

            return null;
        }

        return new TripPhotoStoredAsset(secureUrl, result.PublicId);
    }

    public async Task<PhotoStorageDeleteResult> DeletePhotoAsync(string url)
    {
        var publicId = TryGetManagedPublicId(url);
        return publicId is null
            ? PhotoStorageDeleteResult.NotManaged
            : await DeleteManagedPublicIdAsync(publicId);
    }

    public async Task<PhotoStorageDeleteResult> DeleteUploadedPhotoAsync(TripPhotoStoredAsset asset)
    {
        var publicIdFromUrl = TryGetManagedPublicId(asset.Url);
        if (publicIdFromUrl is null
            || !string.Equals(publicIdFromUrl, asset.PublicId, StringComparison.Ordinal)
            || !IsAllowedPublicId(asset.PublicId))
        {
            return PhotoStorageDeleteResult.NotManaged;
        }

        return await DeleteManagedPublicIdAsync(asset.PublicId);
    }

    public string? GetStorageResourceIdentifier(string url) => TryGetManagedPublicId(url);

    private async Task<PhotoStorageDeleteResult> DeleteManagedPublicIdAsync(string publicId)
    {
        var result = await _cloudinary.DestroyAsync(new DeletionParams(publicId)
        {
            ResourceType = ResourceType.Image
        });

        return result.Result?.ToLowerInvariant() switch
        {
            "ok" => PhotoStorageDeleteResult.Deleted,
            "not found" => PhotoStorageDeleteResult.NotFound,
            _ => throw new InvalidOperationException(
                $"Cloudinary did not confirm deletion of the managed photo resource (result: {result.Result ?? "empty"}).")
        };
    }

    private string? TryGetManagedPublicId(string url)
    {
        if (string.IsNullOrWhiteSpace(_cloudName)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, "res.cloudinary.com", StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 7
            || !string.Equals(Uri.UnescapeDataString(segments[0]), _cloudName, StringComparison.Ordinal)
            || !string.Equals(segments[1], "image", StringComparison.Ordinal)
            || !string.Equals(segments[2], "upload", StringComparison.Ordinal))
        {
            return null;
        }

        var versionIndex = Array.FindIndex(
            segments,
            3,
            segment => Regex.IsMatch(segment, "^v[0-9]+$", RegexOptions.CultureInvariant));
        if (versionIndex < 3
            || versionIndex + 4 != segments.Length
            || segments.Skip(3).Take(versionIndex - 3)
                .Any(segment => !Regex.IsMatch(segment, "^[A-Za-z0-9_,.=:-]+$", RegexOptions.CultureInvariant))
            || !string.Equals(segments[versionIndex + 1], "trips", StringComparison.Ordinal)
            || !string.Equals(segments[versionIndex + 2], "photos", StringComparison.Ordinal))
        {
            return null;
        }

        var fileName = Uri.UnescapeDataString(segments[versionIndex + 3]);
        if (!string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal)
            || fileName.Contains('/')
            || fileName.Contains('\\'))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(name)
            || !Regex.IsMatch(name, "^[A-Za-z0-9_.-]{1,128}$", RegexOptions.CultureInvariant)
            || name is "." or "..")
        {
            return null;
        }

        return $"trips/photos/{name}";
    }

    private static bool IsAllowedPublicId(string publicId) =>
        Regex.IsMatch(
            publicId,
            "^trips/photos/[A-Za-z0-9_-]{1,128}$",
            RegexOptions.CultureInvariant);
}

public sealed class PhotoStorageUploadException : Exception
{
    public PhotoStorageUploadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

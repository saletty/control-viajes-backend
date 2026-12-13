using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Control_de_viajes.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
[Authorize]
    public class TripPhotosController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ITripPhotoStorage _photoStorage;
        private readonly TripMutationCoordinator _tripMutationCoordinator;
    private readonly TripAccessService _tripAccess;
        private readonly ILogger<TripPhotosController> _logger;

        public TripPhotosController(
            AppDbContext context,
            ITripPhotoStorage photoStorage,
            TripMutationCoordinator tripMutationCoordinator,
            TripAccessService tripAccess,
            ILogger<TripPhotosController>? logger = null)
        {
            _context = context;
            _photoStorage = photoStorage;
            _tripMutationCoordinator = tripMutationCoordinator;
        _tripAccess = tripAccess;
            _logger = logger ?? NullLogger<TripPhotosController>.Instance;
        }

        // Uploads and other photo mutations for one trip are serialized by its row lock.
        [HttpPost("{tripId}")]
        [Authorize(Roles = "Conductor,Operaciones,Admin")]
        [DisableRequestSizeLimit]
        public async Task<IActionResult> UploadPhoto(
            int tripId,
            IFormFile file,
            [FromQuery] string type,
            [FromForm] double? latitude,
            [FromForm] double? longitude,
            [FromForm] DateTime? captureDate,
            [FromForm] string? evidenceCode)
        {
            if (!IsDriver() && !IsStaff()) return Forbid();
            if (IsDriver() && !await _tripAccess.CanDriverAccessTripAsync(User, tripId)) return Forbid();

            if (file == null || file.Length == 0)
            {
                return BadRequest("No se envió ningún archivo");
            }

            LockedTripMutation? lockedTrip = null;
            TripPhotoStoredAsset? storedAsset = null;
            try
            {
                lockedTrip = await _tripMutationCoordinator.LockTripAsync(tripId);
                if (lockedTrip is null)
                {
                    return NotFound("Viaje no encontrado");
                }

                if (IsDriver() && !await _tripAccess.CanDriverAccessTripAsync(User, tripId))
                    return Forbid();

                var canonicalType = PhotoEvidencePolicy.CanonicalStage(type);
                var isVersionTwoStage = lockedTrip.Trip.PhotoRequirementVersion
                    == PhotoRequirementCatalog.ExpandedVersion && canonicalType is not null;

                if (isVersionTwoStage)
                {
                    var existingTripPhotos = await _context.TripPhotos
                        .Where(photo => photo.TripId == tripId)
                        .ToListAsync();
                    var existingStagePhotos = existingTripPhotos
                        .Where(photo => string.Equals(photo.Type, canonicalType, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    var validation = PhotoEvidencePolicy.ValidateUpload(
                        lockedTrip.Trip,
                        type,
                        evidenceCode,
                        existingStagePhotos,
                        existingTripPhotos);
                    if (!validation.IsValid)
                    {
                        var error = new
                        {
                            error = validation.ErrorCode,
                            message = validation.Message,
                            tripId,
                            photoRequirementVersion = lockedTrip.Trip.PhotoRequirementVersion,
                            type = validation.CanonicalType,
                            evidenceCode,
                            allowedEvidenceCodes = validation.AllowedEvidenceCodes
                        };
                        return validation.ErrorCode == "duplicate_evidence"
                            || validation.ErrorCode == "evidence_limit_reached"
                            || validation.ErrorCode == "customs_evidence_required"
                            ? Conflict(error)
                            : BadRequest(error);
                    }
                }

                storedAsset = await _photoStorage.UploadPhotoAsync(file);
                if (storedAsset is null)
                {
                    return StatusCode(500, "No se pudo almacenar la fotografía.");
                }

                var uploadedAt = DateTime.UtcNow;
                var photo = new TripPhoto
                {
                    TripId = tripId,
                    Url = storedAsset.Url,
                    Type = isVersionTwoStage ? canonicalType! : type,
                    EvidenceCode = evidenceCode,
                    CreatedAt = uploadedAt,
                    Latitude = latitude,
                    Longitude = longitude,
                    CaptureDate = captureDate ?? uploadedAt
                };

                _context.TripPhotos.Add(photo);
                await _context.SaveChangesAsync();
                await _context.Entry(photo).ReloadAsync();
                await lockedTrip.CommitAsync();

                return Ok(photo);
            }
            catch (Exception ex)
            {
                var rollbackConfirmed = await TryRollbackAsync(lockedTrip, "photo upload");
                if (storedAsset is not null && rollbackConfirmed)
                {
                    await CleanupUploadedAssetIfUnreferencedAsync(storedAsset, "failed photo upload");
                }

                _logger.LogError(ex, "Failed to upload photo for trip {TripId}.", tripId);
                return StatusCode(500, "No se pudo guardar la fotografía.");
            }
            finally
            {
                await DisposeMutationAsync(lockedTrip, "photo upload");
            }
        }

        [HttpGet("{tripId}")]
        [Authorize(Roles = "Conductor,Operaciones,Admin")]
        public async Task<IActionResult> GetPhotosByTrip(int tripId)
        {
            if (!IsDriver() && !IsStaff()) return Forbid();
            if (IsDriver() && !await _tripAccess.CanDriverAccessTripAsync(User, tripId)) return Forbid();

            var photos = await _context.TripPhotos
                .AsNoTracking()
                .Where(photo => photo.TripId == tripId)
                .OrderBy(photo => photo.CreatedAt)
                .ToListAsync();

            return Ok(photos);
        }

        [HttpDelete("{id}")]
        [Authorize(Roles = "Operaciones,Admin")]
        public async Task<IActionResult> DeletePhoto(int id, [FromBody] DeleteTripPhotoDto? request = null)
        {
            if (!IsStaff()) return Forbid();

            var photoTripId = await _context.TripPhotos
                .AsNoTracking()
                .Where(photo => photo.Id == id)
                .Select(photo => (int?)photo.TripId)
                .SingleOrDefaultAsync();
            if (photoTripId is null)
            {
                return NotFound();
            }

            LockedTripMutation? lockedTrip = null;
            try
            {
                lockedTrip = await _tripMutationCoordinator.LockTripAsync(photoTripId.Value);
                if (lockedTrip is null)
                {
                    return NotFound("Viaje no encontrado");
                }

                var photo = await _context.TripPhotos.SingleOrDefaultAsync(item => item.Id == id);
                if (photo is null)
                {
                    return NotFound();
                }

                var deletedUrl = photo.Url;
                _context.TripPhotos.Remove(photo);
                await _context.SaveChangesAsync();
                await lockedTrip.CommitAsync();

                // PostgreSQL is authoritative. A provider failure can leave an orphan, but
                // never a row whose image was deleted before the database commit.
                await DeleteUrlIfUnreferencedAsync(deletedUrl, "authorized photo deletion");
                return Ok("Foto eliminada definitivamente");
            }
            catch (Exception ex)
            {
                await TryRollbackAsync(lockedTrip, "photo deletion");
                _logger.LogError(ex, "Failed to delete photo {PhotoId}.", id);
                return StatusCode(500, "No se pudo eliminar la fotografía.");
            }
            finally
            {
                await DisposeMutationAsync(lockedTrip, "photo deletion");
            }
        }

        [HttpPut("update/{id}")]
        [Authorize(Roles = "Conductor,Operaciones,Admin")]
        public async Task<IActionResult> UpdatePhoto(int id, [FromForm] IFormFile file)
        {
            if (!IsDriver() && !IsStaff()) return Forbid();

            if (file == null || file.Length == 0)
            {
                return BadRequest("No se recibió el archivo.");
            }

            var photoTripId = await _context.TripPhotos
                .AsNoTracking()
                .Where(photo => photo.Id == id)
                .Select(photo => (int?)photo.TripId)
                .SingleOrDefaultAsync();
            if (photoTripId is null)
            {
                return NotFound("La foto no existe.");
            }

            LockedTripMutation? lockedTrip = null;
            TripPhotoStoredAsset? replacementAsset = null;
            try
            {
                lockedTrip = await _tripMutationCoordinator.LockTripAsync(photoTripId.Value);
                if (lockedTrip is null)
                {
                    return NotFound("El viaje de la foto no existe.");
                }

                // Re-read after taking the trip lock so concurrent replacements/deletes
                // never operate on a stale tracked entity.
                var photo = await _context.TripPhotos.SingleOrDefaultAsync(item => item.Id == id);
                if (photo is null)
                {
                    return NotFound("La foto no existe.");
                }

                if (IsDriver() && !await _tripAccess.CanDriverAccessTripAsync(User, photo.TripId))
                    return Forbid();

                var oldUrl = photo.Url;
                var oldCreatedAt = photo.CreatedAt;
                replacementAsset = await _photoStorage.UploadPhotoAsync(file);
                if (replacementAsset is null)
                {
                    return StatusCode(500, "No se pudo almacenar la fotografía de reemplazo.");
                }

                photo.Url = replacementAsset.Url;
                photo.CreatedAt = NextPersistableUploadTime(oldCreatedAt);

                await _context.SaveChangesAsync();
                await _context.Entry(photo).ReloadAsync();
                await lockedTrip.CommitAsync();

                await DeleteUrlIfUnreferencedAsync(oldUrl, "successful photo replacement");
                return Ok(new
                {
                    message = "Foto corregida",
                    url = photo.Url,
                    id = photo.Id,
                    tripId = photo.TripId,
                    type = photo.Type,
                    evidenceCode = photo.EvidenceCode,
                    createdAt = photo.CreatedAt
                });
            }
            catch (Exception ex)
            {
                var rollbackConfirmed = await TryRollbackAsync(lockedTrip, "photo replacement");
                if (replacementAsset is not null && rollbackConfirmed)
                {
                    await CleanupUploadedAssetIfUnreferencedAsync(
                        replacementAsset,
                        "failed photo replacement");
                }

                _logger.LogError(ex, "Failed to replace photo {PhotoId}.", id);
                return StatusCode(500, "No se pudo guardar el reemplazo de la fotografía.");
            }
            finally
            {
                await DisposeMutationAsync(lockedTrip, "photo replacement");
            }
        }

        private bool IsDriver() => User.IsInRole("Conductor");

        private bool IsStaff() => User.IsInRole("Operaciones") || User.IsInRole("Admin");

        private static DateTime NextPersistableUploadTime(DateTime previousTime)
        {
            var minimumNextTime = previousTime.AddMilliseconds(1);
            var now = DateTime.UtcNow;
            return now > minimumNextTime ? now : minimumNextTime;
        }

        private async Task<bool> TryRollbackAsync(LockedTripMutation? mutation, string operation)
        {
            if (mutation is null)
            {
                return true;
            }

            try
            {
                await mutation.RollbackAsync();
                return true;
            }
            catch (Exception rollbackError)
            {
                _logger.LogError(rollbackError, "Could not confirm rollback after {Operation}.", operation);
                return false;
            }
        }

        private async Task DisposeMutationAsync(LockedTripMutation? mutation, string operation)
        {
            if (mutation is null)
            {
                return;
            }

            try
            {
                await mutation.DisposeAsync();
            }
            catch (Exception disposeError)
            {
                _logger.LogError(disposeError, "Could not dispose the trip lock after {Operation}.", operation);
            }
        }

        private async Task CleanupUploadedAssetIfUnreferencedAsync(
            TripPhotoStoredAsset asset,
            string operation)
        {
            try
            {
                if (await IsPhotoAssetReferencedAsync(asset.Url, asset.PublicId))
                {
                    _logger.LogWarning(
                        "Kept newly stored asset {PublicId} because a photo row references it after {Operation}.",
                        asset.PublicId,
                        operation);
                    return;
                }

                var result = await _photoStorage.DeleteUploadedPhotoAsync(asset);
                if (result is not PhotoStorageDeleteResult.Deleted and not PhotoStorageDeleteResult.NotFound)
                {
                    _logger.LogWarning(
                        "Could not safely clean up unreferenced photo asset {PublicId} after {Operation}.",
                        asset.PublicId,
                        operation);
                }
            }
            catch (Exception cleanupError)
            {
                _logger.LogError(
                    cleanupError,
                    "Failed to clean up unreferenced photo asset {PublicId} after {Operation}.",
                    asset.PublicId,
                    operation);
            }
        }

        private async Task<bool> IsPhotoAssetReferencedAsync(string url, string? resourceIdentifier)
        {
            if (await _context.TripPhotos.AsNoTracking().AnyAsync(photo => photo.Url == url))
            {
                return true;
            }

            if (resourceIdentifier is null)
            {
                return false;
            }

            var cloudinaryPhotoUrls = await _context.TripPhotos
                .AsNoTracking()
                .Where(photo => photo.Url.Contains("/trips/photos/"))
                .Select(photo => photo.Url)
                .ToListAsync();

            return cloudinaryPhotoUrls.Any(storedUrl => string.Equals(
                _photoStorage.GetStorageResourceIdentifier(storedUrl),
                resourceIdentifier,
                StringComparison.Ordinal));
        }

        private async Task DeleteUrlIfUnreferencedAsync(string url, string operation)
        {
            try
            {
                if (await IsPhotoAssetReferencedAsync(
                        url,
                        _photoStorage.GetStorageResourceIdentifier(url)))
                {
                    _logger.LogWarning(
                        "Kept photo storage URL because another database row still references it during {Operation}.",
                        operation);
                    return;
                }

                var result = await _photoStorage.DeletePhotoAsync(url);
                if (result == PhotoStorageDeleteResult.NotManaged)
                {
                    _logger.LogInformation(
                        "Skipped external cleanup for an unmanaged or historical photo URL during {Operation}.",
                        operation);
                }
                else if (result == PhotoStorageDeleteResult.NotFound)
                {
                    _logger.LogWarning(
                        "The photo row was removed, but its managed storage resource was already missing during {Operation}.",
                        operation);
                }
            }
            catch (Exception cleanupError)
            {
                _logger.LogError(
                    cleanupError,
                    "Database mutation succeeded, but photo storage cleanup failed during {Operation}.",
                    operation);
            }
        }
    }
}

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;

namespace Control_de_viajes.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class TripEventsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly Cloudinary _cloudinary;
        private readonly TripAccessService _tripAccess;
        private readonly ILogger<TripEventsController> _logger;


        public TripEventsController(
            AppDbContext context,
            Cloudinary cloudinary,
            TripAccessService tripAccess,
            ILogger<TripEventsController> logger)
        {
            _context = context;
            _cloudinary = cloudinary;
            _tripAccess = tripAccess;
            _logger = logger;
        }

        //  SUBIR AUDIO

        [HttpPost("{tripId}")]
        [Authorize(Roles = "Conductor")]
        public async Task<IActionResult> UploadAudio(
        int tripId,
        IFormFile? audio,
        IFormFile? photo,
        [FromForm] string? reason,
        [FromForm] string? observation,
        [FromForm] double? latitude,
        [FromForm] double? longitude,
        [FromForm] DateTime? captureDate)
            {
            if (!User.IsInRole("Conductor")
                || !await _tripAccess.CanDriverAccessTripAsync(User, tripId))
            {
                return Forbid();
            }

            try
            {
                // Debe existir al menos uno
                if (
                    (audio == null || audio.Length == 0) &&
                    (photo == null || photo.Length == 0)
                )
                {
                    return BadRequest(
                        "Debe enviar audio o foto"
                    );
                }

                string? audioUrl = null;
                string? photoUrl = null;

                // ===== AUDIO =====
                if (audio != null && audio.Length > 0)
                {
                    await using var stream =
                        audio.OpenReadStream();

                    var uploadParams =
                        new VideoUploadParams()
                        {
                            File = new FileDescription(
                                audio.FileName,
                                stream
                            ),
                            Folder = "trips/audios",
                            Format = "mp3"
                        };

                    var uploadResult =
                        await _cloudinary.UploadAsync(
                            uploadParams
                        );

                    audioUrl =
                        uploadResult.SecureUrl.ToString();
                }

                // ===== FOTO =====
                if (photo != null && photo.Length > 0)
                {
                    await using var photoStream =
                        photo.OpenReadStream();

                    var imageParams =
                        new ImageUploadParams()
                        {
                            File = new FileDescription(
                                photo.FileName,
                                photoStream
                            ),
                            Folder = "trips/eventos"
                        };

                    var imageResult =
                        await _cloudinary.UploadAsync(
                            imageParams
                        );

                    photoUrl =
                        imageResult.SecureUrl.ToString();
                }

                var ev = new TripEvent
                {
                    TripId = tripId,
                    AudioUrl = audioUrl,
                    PhotoUrl = photoUrl,
                    Reason = reason,
                    Observation = observation,
                    Latitude = latitude,
                    Longitude = longitude,
                    CaptureDate = captureDate,
                    CreatedAt = DateTime.UtcNow
                };

                _context.TripEvents.Add(ev);

                await _context.SaveChangesAsync();

                return Ok(ev);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to store a trip event for trip {TripId}.", tripId);
                return StatusCode(500, new { message = "No se pudo guardar el evento." });
            }
        }

        //  OBTENER EVENTOS
        [HttpGet("{tripId}")]
        [Authorize(Roles = "Conductor,Operaciones,Admin")]
        public async Task<IActionResult> GetEvents(int tripId)
        {
            if (User.IsInRole("Conductor")
                && !await _tripAccess.CanDriverAccessTripAsync(User, tripId))
            {
                return Forbid();
            }
            if (!User.IsInRole("Conductor")
                && !User.IsInRole("Operaciones")
                && !User.IsInRole("Admin"))
            {
                return Forbid();
            }

            var eventsList = await _context.TripEvents
                .AsNoTracking()
                .Where(e => e.TripId == tripId)
                .OrderBy(e => e.CreatedAt)
                .ToListAsync();

            return Ok(eventsList);
        }
    }
}

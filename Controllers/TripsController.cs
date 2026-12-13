using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Control_de_viajes.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class TripsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IOptionsMonitor<PhotoRequirementsOptions> _photoRequirementsOptions;
        private readonly TripMutationCoordinator _tripMutationCoordinator;
        private readonly TripAccessService _tripAccess;
        private readonly ILogger<TripsController> _logger;

        public TripsController(
            AppDbContext context,
            IOptionsMonitor<PhotoRequirementsOptions> photoRequirementsOptions,
            TripMutationCoordinator tripMutationCoordinator,
            TripAccessService tripAccess,
            ILogger<TripsController> logger)
        {
            _context = context;
            _photoRequirementsOptions = photoRequirementsOptions;
            _tripMutationCoordinator = tripMutationCoordinator;
            _tripAccess = tripAccess;
            _logger = logger;
        }

        // =========================
        // CREAR VIAJE
        // =========================
        [HttpPost]
        [Authorize(Roles = "Operaciones")]
        public async Task<IActionResult> CreateTrip([FromBody] Trip trip)
        {
            if (!User.IsInRole("Operaciones")) return Forbid();

            try
            {
                var assignedDriver = await _tripAccess.ResolveUnambiguousDriverNameAsync(trip.DriverName);
                if (assignedDriver is null)
                    return BadRequest(new { message = "El conductor asignado no existe o su nombre no es unico." });

                // Aseguramos UTC para PostgreSQL
                trip.Id = 0;
                trip.DriverName = assignedDriver.Name;
                trip.CreatedAt = DateTime.UtcNow;
                trip.Status = "Pendiente";
                PhotoRequirementCatalog.AssignVersionToNewTrip(
                    trip,
                    _photoRequirementsOptions.CurrentValue.ActiveVersion);

                var tracto = await _context.Trucks.FindAsync(trip.TractoId);
                var semi = await _context.Trucks.FindAsync(trip.SemiremolqueId);

                if (tracto == null || semi == null)
                    return BadRequest("Camión o Semiremolque no válido");

                if (tracto.Estado == "EnUso" || semi.Estado == "EnUso")
                    return BadRequest("Una de las unidades ya está en uso");

                // Actualizar estado de unidades
                tracto.Estado = "EnUso";
                semi.Estado = "EnUso";

                _context.Trips.Add(trip);
                await _context.SaveChangesAsync();

                return Ok(trip);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create a trip.");
                return StatusCode(500, new { message = "No se pudo guardar el viaje." });
            }
        }

        // =========================
        // LISTAR VIAJES (Filtros Admin + Paginación)
        // =========================
        [HttpGet]
        [Authorize(Roles = "Operaciones,Admin")]
        public async Task<IActionResult> GetTrips(
            string? nro,
            string? driver,
            string? status,
            string? tracto,
            string? semiremolque,
            int page = 1,
            int pageSize = 10)
        {
            var query = _context.Trips
                .Include(t => t.Tracto)
                .Include(t => t.Semiremolque)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(nro))
            {
                var filter = nro.Trim();
                query = query.Where(t => EF.Functions.ILike(t.Nro, $"%{filter}%"));
            }

            if (!string.IsNullOrWhiteSpace(driver))
            {
                var filter = driver.Trim();
                query = query.Where(t => EF.Functions.ILike(t.DriverName, $"%{filter}%"));
            }

            if (!string.IsNullOrWhiteSpace(tracto))
            {
                var filter = tracto.Trim();
                query = query.Where(t => t.Tracto != null && EF.Functions.ILike(t.Tracto.Placa, $"%{filter}%"));
            }

            if (!string.IsNullOrWhiteSpace(semiremolque))
            {
                var filter = semiremolque.Trim();
                query = query.Where(t => t.Semiremolque != null && EF.Functions.ILike(t.Semiremolque.Placa, $"%{filter}%"));
            }

            if (!string.IsNullOrEmpty(status) && status != "all")
                query = query.Where(t => t.Status == status);

            // Conteo total para calcular páginas en React
            var totalItems = await query.CountAsync();
            var totalPages = (int)Math.Ceiling((double)totalItems / pageSize);

            
           var tripsPage = await query
            .OrderByDescending(t => Convert.ToInt32(t.Nro))
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(t => new
            {
                t.Id,
                t.Nro,
                t.DriverName,
                t.Origin,
                t.Destination,
                t.Status,
                t.StartDate,
                t.PhotoRequirementVersion,
                t.Tracto,
                t.Semiremolque,
                HasEvents = _context.TripEvents.Any(e => e.TripId == t.Id)
            })
            .ToListAsync();

            var tripIds = tripsPage.Select(t => t.Id).ToArray();
            var evidencePhotos = await _context.TripPhotos
                .Where(photo => tripIds.Contains(photo.TripId))
                .Select(photo => new TripPhoto
                {
                    TripId = photo.TripId,
                    Type = photo.Type,
                    EvidenceCode = photo.EvidenceCode
                })
                .ToListAsync();
            var photosByTrip = evidencePhotos.GroupBy(photo => photo.TripId)
                .ToDictionary(group => group.Key, group => (IEnumerable<TripPhoto>)group.ToArray());

            var result = tripsPage.Select(t => new
            {
                t.Id,
                t.Nro,
                t.DriverName,
                t.Origin,
                t.Destination,
                t.Status,
                t.StartDate,
                t.PhotoRequirementVersion,
                PhotoRequirements = PhotoRequirementCatalog.ForVersion(t.PhotoRequirementVersion),
                PhotoEvidence = PhotoRequirementCatalog.Summarize(
                    t.PhotoRequirementVersion,
                    photosByTrip.GetValueOrDefault(t.Id) ?? Array.Empty<TripPhoto>()),
                t.Tracto,
                t.Semiremolque,
                t.HasEvents
            });

            return Ok(new
            {
                TotalItems = totalItems,
                TotalPages = totalPages,
                CurrentPage = page,
                Items = result
            });
        }

        // =========================
        // INICIAR VIAJE (Chofer)
        // =========================
        [HttpPut("{id}/start")]
        [Authorize(Roles = "Conductor")]
        public async Task<IActionResult> StartTrip(int id)
        {
            if (!User.IsInRole("Conductor")) return Forbid();
            if (!await _tripAccess.CanDriverAccessTripAsync(User, id)) return Forbid();

            var tripInfo = await _context.Trips.AsNoTracking()
                .Where(item => item.Id == id)
                .Select(item => new { item.PhotoRequirementVersion })
                .SingleOrDefaultAsync();
            if (tripInfo == null) return NotFound("Viaje no encontrado");

            if (tripInfo.PhotoRequirementVersion == PhotoRequirementCatalog.ExpandedVersion)
            {
                await using var lockedTrip = await _tripMutationCoordinator.LockTripAsync(id);
                if (lockedTrip == null) return NotFound("Viaje no encontrado");

                var trip = lockedTrip.Trip;
                if (trip.Status is "Aprobado" or "Revision")
                    return Conflict(new { error = "trip_finalized", message = "El viaje ya está finalizado." });

                var photos = await _context.TripPhotos
                    .Where(photo => photo.TripId == id
                        && (photo.Type.ToUpper() == PhotoRequirementCatalog.FronteraType
                            || photo.Type.ToUpper() == PhotoRequirementCatalog.SalidaType
                            || photo.Type.ToUpper() == PhotoRequirementCatalog.LlegadaType))
                    .ToListAsync();
                var missingEvidenceCodes = PhotoEvidencePolicy.MissingEvidenceCodes(
                        trip,
                        PhotoRequirementCatalog.FronteraType,
                        photos)
                    .Concat(PhotoEvidencePolicy.MissingEvidenceCodes(
                        trip,
                        PhotoRequirementCatalog.SalidaType,
                        photos))
                    .ToArray();
                if (missingEvidenceCodes.Length > 0)
                {
                    return Conflict(new
                    {
                        error = "missing_evidence",
                        message = "No se puede iniciar el viaje: faltan evidencias obligatorias de Ingreso a Aduana o AGESA.",
                        tripId = id,
                        photoRequirementVersion = trip.PhotoRequirementVersion,
                        type = PhotoRequirementCatalog.SalidaType,
                        missingEvidenceCodes
                    });
                }

                trip.Status = "EnRuta";
                trip.StartDate = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                await lockedTrip.CommitAsync();
                return Ok("Viaje iniciado correctamente.");
            }

            var legacyTrip = await _context.Trips.FindAsync(id);
            if (legacyTrip == null) return NotFound("Viaje no encontrado");
            if (legacyTrip.Status is "Aprobado" or "Revision")
                return Conflict(new { error = "trip_finalized", message = "El viaje ya está finalizado." });
            legacyTrip.Status = "EnRuta";
            legacyTrip.StartDate = DateTime.UtcNow; // UTC obligatorio

            await _context.SaveChangesAsync();
            return Ok("Viaje iniciado correctamente.");
        }

        // ==========================================
        // FINALIZAR VIAJE (Chofer -> Revisión)
        // ==========================================
        [HttpPut("{id}/finish")]
        [Authorize(Roles = "Conductor")]
        public async Task<IActionResult> FinishTrip(int id)
        {
            if (!User.IsInRole("Conductor")) return Forbid();
            if (!await _tripAccess.CanDriverAccessTripAsync(User, id)) return Forbid();

            var tripInfo = await _context.Trips.AsNoTracking()
                .Where(item => item.Id == id)
                .Select(item => new { item.PhotoRequirementVersion })
                .SingleOrDefaultAsync();
            if (tripInfo == null) return NotFound("Viaje no encontrado");

            if (tripInfo.PhotoRequirementVersion == PhotoRequirementCatalog.ExpandedVersion)
            {
                await using var lockedTrip = await _tripMutationCoordinator.LockTripAsync(id);
                if (lockedTrip == null) return NotFound("Viaje no encontrado");

                var trip = lockedTrip.Trip;
                if (string.Equals(trip.Status, "Aprobado", StringComparison.Ordinal))
                    return Conflict(new { error = "trip_finalized", message = "El viaje ya está finalizado." });

                var photos = await _context.TripPhotos
                    .Where(photo => photo.TripId == id
                        && (photo.Type.ToUpper() == PhotoRequirementCatalog.SalidaType
                            || photo.Type.ToUpper() == PhotoRequirementCatalog.LlegadaType))
                    .ToListAsync();
                var missingEvidenceCodes = PhotoEvidencePolicy.MissingEvidenceCodes(
                    trip,
                    PhotoRequirementCatalog.LlegadaType,
                    photos);
                if (missingEvidenceCodes.Count > 0)
                {
                    return Conflict(new
                    {
                        error = "missing_evidence",
                        message = "No se puede finalizar el viaje: faltan evidencias obligatorias de LLEGADA.",
                        tripId = id,
                        photoRequirementVersion = trip.PhotoRequirementVersion,
                        type = PhotoRequirementCatalog.LlegadaType,
                        missingEvidenceCodes
                    });
                }

                trip.Status = "Revision";
                trip.EndDate = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                await lockedTrip.CommitAsync();
                return Ok("Evidencias enviadas. El viaje está en revisión.");
            }

            var legacyTrip = await _context.Trips.FindAsync(id);
            if (legacyTrip == null) return NotFound("Viaje no encontrado");
            if (string.Equals(legacyTrip.Status, "Aprobado", StringComparison.Ordinal))
                return Conflict(new { error = "trip_finalized", message = "El viaje ya está finalizado." });
            legacyTrip.Status = "Revision";
            legacyTrip.EndDate = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            return Ok("Evidencias enviadas. El viaje está en revisión.");
        }

        // ==========================================
        // APROBAR VIAJE (Admin -> Libera Camiones)
        // ==========================================
        [HttpPut("{id}/approve")]
        [Authorize(Roles = "Operaciones")]
        public async Task<IActionResult> ApproveTrip(int id)
        {
            if (!User.IsInRole("Operaciones")) return Forbid();
            var trip = await _context.Trips.FindAsync(id);
            if (trip == null) return NotFound("Viaje no encontrado");

            trip.Status = "Aprobado";
            if (trip.EndDate == null) trip.EndDate = DateTime.UtcNow;

            // Liberación de Unidades para Cobramet
            var tracto = await _context.Trucks.FindAsync(trip.TractoId);
            var semi = await _context.Trucks.FindAsync(trip.SemiremolqueId);

            if (tracto != null) tracto.Estado = "Disponible";
            if (semi != null) semi.Estado = "Disponible";

            await _context.SaveChangesAsync();
            return Ok("Viaje aprobado y unidades liberadas.");
        }

        // ==========================================
        // RECHAZAR VIAJE (Admin -> Chofer corrige)
        // ==========================================
        [HttpPut("{id}/reject")]
        [Authorize(Roles = "Operaciones")]
        public async Task<IActionResult> RejectTrip(int id)
        {
            if (!User.IsInRole("Operaciones")) return Forbid();
            var trip = await _context.Trips.FindAsync(id);
            if (trip == null) return NotFound("Viaje no encontrado");

            trip.Status = "Rechazado";

            // Liberación de Unidades
            var tracto = await _context.Trucks.FindAsync(trip.TractoId);
            var semi = await _context.Trucks.FindAsync(trip.SemiremolqueId);

            if (tracto != null) tracto.Estado = "Disponible";
            if (semi != null) semi.Estado = "Disponible";

            await _context.SaveChangesAsync();
            return Ok("Viaje rechazado para corrección. Unidades liberadas.");
        }
        // =========================
        // EDITAR VIAJE
        // =========================
        [HttpPut("{id}")]
        [Authorize(Roles = "Operaciones")]
        public async Task<IActionResult> UpdateTrip(int id, [FromBody] Trip updatedTrip)
        {
            if (!User.IsInRole("Operaciones")) return Forbid();
            var assignedDriver = await _tripAccess.ResolveUnambiguousDriverNameAsync(updatedTrip.DriverName);
            if (assignedDriver is null)
                return BadRequest(new { message = "El conductor asignado no existe o su nombre no es unico." });

            var trip = await _context.Trips.FindAsync(id);
            if (trip == null) return NotFound("Viaje no encontrado");

            trip.DriverName = assignedDriver.Name;
            trip.Origin = updatedTrip.Origin;
            trip.Destination = updatedTrip.Destination;
            trip.TractoId = updatedTrip.TractoId;
            trip.SemiremolqueId = updatedTrip.SemiremolqueId;
            trip.Nro = updatedTrip.Nro;

            await _context.SaveChangesAsync();
            return Ok("Viaje actualizado correctamente.");
        }

        // =========================
        // ELIMINAR VIAJE (Libera camiones si estaban asignados)
        // =========================
        [HttpDelete("{id}")]
        [Authorize(Roles = "Operaciones")]
        public async Task<IActionResult> DeleteTrip(int id)
        {
            if (!User.IsInRole("Operaciones")) return Forbid();
            var trip = await _context.Trips.FindAsync(id);
            if (trip == null) return NotFound("Viaje no encontrado");

            // Liberar unidades si el viaje no estaba finalizado/aprobado
            if (trip.Status != "Aprobado")
            {
                var tracto = await _context.Trucks.FindAsync(trip.TractoId);
                var semi = await _context.Trucks.FindAsync(trip.SemiremolqueId);

                if (tracto != null) tracto.Estado = "Disponible";
                if (semi != null) semi.Estado = "Disponible";
            }

            _context.Trips.Remove(trip);
            await _context.SaveChangesAsync();
            return Ok("Viaje eliminado correctamente.");
        }

        [HttpGet("{id}")]
        [Authorize(Roles = "Conductor,Operaciones,Admin")]
        public async Task<IActionResult> GetTripById(int id)
        {
            if (User.IsInRole("Conductor")
                && !await _tripAccess.CanDriverAccessTripAsync(User, id))
            {
                return Forbid();
            }

            var trip = await _context.Trips
                .Include(t => t.Tracto)
                .Include(t => t.Semiremolque)
                .Include(t => t.Photos)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (trip == null) return NotFound("Viaje no encontrado");

            return Ok(trip);
        }

        // =========================
        // VIAJES DEL CHOFER
        // =========================
        [HttpGet("driver/{name}")]
        [Authorize(Roles = "Conductor")]
        public async Task<IActionResult> GetDriverTrips(string name)
        {
            var driver = await _tripAccess.GetUnambiguousCurrentDriverAsync(User);
            if (driver is null) return Forbid();

            var trips = await _context.Trips
                .Include(t => t.Tracto)
                .Include(t => t.Semiremolque)
                .Include(t => t.Photos)
                .Where(t => t.DriverName == driver.Name && t.Status != "Aprobado")
                .OrderByDescending(t => t.CreatedAt)
                .ToListAsync();

            return Ok(trips);
        }
    }
}

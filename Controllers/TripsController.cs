using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Control_de_viajes.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class TripsController : ControllerBase
    {
        private readonly AppDbContext _context;

        public TripsController(AppDbContext context)
        {
            _context = context;
        }

        // =========================
        // CREAR VIAJE
        // =========================
        [HttpPost]
        public async Task<IActionResult> CreateTrip([FromBody] Trip trip)
        {
            try
            {
                // Aseguramos UTC para PostgreSQL
                trip.CreatedAt = DateTime.UtcNow;
                trip.Status = "Pendiente";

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
                var innerError = ex.InnerException?.Message ?? ex.Message;
                return StatusCode(500, $"Error al guardar en PostgreSQL: {innerError}");
            }
        }

        // =========================
        // LISTAR VIAJES (Filtros Admin + Paginación)
        // =========================
        [HttpGet]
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

            
           var result = await query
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
                t.Tracto,
                t.Semiremolque,
                HasEvents = _context.TripEvents.Any(e => e.TripId == t.Id)
            })
            .ToListAsync();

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
        public async Task<IActionResult> StartTrip(int id)
        {
            var trip = await _context.Trips.FindAsync(id);
            if (trip == null) return NotFound("Viaje no encontrado");

            trip.Status = "EnRuta";
            trip.StartDate = DateTime.UtcNow; // UTC obligatorio

            await _context.SaveChangesAsync();
            return Ok("Viaje iniciado correctamente.");
        }

        // ==========================================
        // FINALIZAR VIAJE (Chofer -> Revisión)
        // ==========================================
        [HttpPut("{id}/finish")]
        public async Task<IActionResult> FinishTrip(int id)
        {
            var trip = await _context.Trips.FindAsync(id);
            if (trip == null) return NotFound("Viaje no encontrado");

            trip.Status = "Revision";
            trip.EndDate = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            return Ok("Evidencias enviadas. El viaje está en revisión.");
        }

        // ==========================================
        // APROBAR VIAJE (Admin -> Libera Camiones)
        // ==========================================
        [HttpPut("{id}/approve")]
        public async Task<IActionResult> ApproveTrip(int id)
        {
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
        public async Task<IActionResult> RejectTrip(int id)
        {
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
        public async Task<IActionResult> UpdateTrip(int id, [FromBody] Trip updatedTrip)
        {
            var trip = await _context.Trips.FindAsync(id);
            if (trip == null) return NotFound("Viaje no encontrado");

            trip.DriverName = updatedTrip.DriverName;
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
        public async Task<IActionResult> DeleteTrip(int id)
        {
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
        public async Task<IActionResult> GetTripById(int id)
        {
            var trip = await _context.Trips
                .Include(t => t.Tracto)
                .Include(t => t.Semiremolque)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (trip == null) return NotFound("Viaje no encontrado");

            return Ok(trip);
        }

        // =========================
        // VIAJES DEL CHOFER
        // =========================
        [HttpGet("driver/{name}")]
        public async Task<IActionResult> GetDriverTrips(string name)
        {
            var trips = await _context.Trips
                .Include(t => t.Tracto)
                .Include(t => t.Semiremolque)
                .Where(t => t.DriverName == name && t.Status != "Aprobado")
                .OrderByDescending(t => t.CreatedAt)
                .ToListAsync();

            return Ok(trips);
        }
    }
}

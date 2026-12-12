using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Control_de_viajes.Data; 
using Control_de_viajes.Models;

namespace Control_de_viajes.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = "Operaciones")]
    public class TrucksController : ControllerBase
    {
        private readonly AppDbContext _context;

        public TrucksController(AppDbContext context)
        {
            _context = context;
        }

        //  GET: api/trucks
        [HttpGet]
        public async Task<IActionResult> GetTrucks()
        {
            if (!User.IsInRole("Operaciones")) return Forbid();
            var trucks = await _context.Trucks.ToListAsync();
            return Ok(trucks);
        }

        [HttpPost]
        public async Task<IActionResult> CreateTruck([FromBody] CreateTruckDto dto)
        {
            if (!User.IsInRole("Operaciones")) return Forbid();
            var exists = await _context.Trucks.AnyAsync(t => t.Placa.ToLower() == dto.Placa.ToLower());
            if (exists) return BadRequest(new { message = "La placa ya está registrada." });

            var newTruck = new Truck
            {
                Placa = dto.Placa.ToUpper(),
                Tipo = dto.Tipo,
                Estado = "Disponible"
            };

            _context.Trucks.Add(newTruck);
            await _context.SaveChangesAsync();

            return Ok(newTruck);
        }
    }
}

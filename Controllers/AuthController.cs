using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Control_de_viajes.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AuthController : ControllerBase
{
    private static readonly HashSet<string> SupportedRoles = new(StringComparer.Ordinal)
    {
        "Conductor", "Operaciones", "Admin"
    };

    private readonly AppDbContext _context;
    private readonly JwtTokenService _tokens;
    private readonly LoginAttemptLimiter _loginAttemptLimiter;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        AppDbContext context,
        JwtTokenService tokens,
        LoginAttemptLimiter loginAttemptLimiter,
        ILogger<AuthController> logger)
    {
        _context = context;
        _tokens = tokens;
        _loginAttemptLimiter = loginAttemptLimiter;
        _logger = logger;
    }

    [HttpPost("create-driver")]
    [Authorize(Roles = "Operaciones")]
    public async Task<IActionResult> CreateDriver([FromBody] CreateDriverDto dto)
    {
        var fullName = dto.FullName?.Trim();
        var carnet = dto.Carnet?.Trim();
        if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(carnet))
            return BadRequest(new { message = "Completa el nombre y el carnet del conductor." });

        try
        {
            if (await _context.Users.AnyAsync(user => user.Password == carnet))
                return BadRequest(new { message = "Ya existe un conductor registrado con este carnet." });

            if (await _context.Users.AnyAsync(user => user.Role == "Conductor" && user.Name == fullName))
                return Conflict(new { message = "Ya existe un conductor con ese nombre. Verifica la asignacion antes de continuar." });

            var firstName = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(firstName))
                return BadRequest(new { message = "Completa el nombre del conductor." });

            var newUser = new User
            {
                Username = firstName,
                Password = carnet,
                Name = fullName,
                Role = "Conductor"
            };

            _context.Users.Add(newUser);
            await _context.SaveChangesAsync();

            return Ok(new
            {
                message = "Conductor registrado con exito.",
                user = new
                {
                    newUser.Id,
                    newUser.Username,
                    newUser.Name,
                    newUser.Role
                }
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Driver registration failed.");
            return StatusCode(500, new { message = "No se pudo registrar el conductor." });
        }
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest loginUser)
    {
        var username = loginUser?.Username?.Trim() ?? string.Empty;
        var accountScope = $"staff:{username}";
        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        if (_loginAttemptLimiter.IsBlocked(accountScope, remoteIp))
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new { message = "Demasiados intentos. Espera antes de volver a intentar." });

        try
        {
            var password = loginUser?.Password ?? string.Empty;
            var matches = await _context.Users.AsNoTracking()
                .Where(user => user.Username == username && user.Password == password)
                .OrderBy(user => user.Id)
                .Take(2)
                .ToListAsync();
            var user = matches.Count == 1 && SupportedRoles.Contains(matches[0].Role)
                ? matches[0]
                : null;

            if (user is null)
            {
                _loginAttemptLimiter.RecordFailure(accountScope, remoteIp);
                return Unauthorized(new { message = "Credenciales incorrectas." });
            }

            _loginAttemptLimiter.RecordSuccess(accountScope);
            return Ok(CreateLoginResponse(user));
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Staff login request failed.");
            return StatusCode(500, new { message = "No se pudo completar el inicio de sesion." });
        }
    }

    [HttpGet("conductors")]
    [Authorize(Roles = "Operaciones")]
    public async Task<IActionResult> GetConductors()
    {
        try
        {
            var conductors = await _context.Users
                .AsNoTracking()
                .Where(user => user.Role == "Conductor")
                .OrderBy(user => user.Name)
                .Select(user => new { user.Id, user.Name })
                .ToListAsync();

            var activeDriverNames = await _context.Trips
                .AsNoTracking()
                .Where(trip => trip.Status == "Pendiente" || trip.Status == "EnRuta" || trip.Status == "Revision")
                .Select(trip => trip.DriverName)
                .Distinct()
                .ToListAsync();

            return Ok(conductors.Select(conductor => new
            {
                conductor.Id,
                conductor.Name,
                InUse = activeDriverNames.Contains(conductor.Name)
            }));
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not load the conductor list.");
            return StatusCode(500, new { message = "No se pudo consultar la lista de conductores." });
        }
    }

    [HttpPost("login-driver")]
    [AllowAnonymous]
    public async Task<IActionResult> LoginDriver([FromBody] DriverLoginRequest request)
    {
        var carnet = request?.Carnet?.Trim() ?? string.Empty;
        var accountScope = $"driver:{carnet}";
        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        if (_loginAttemptLimiter.IsBlocked(accountScope, remoteIp))
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new { message = "Demasiados intentos. Espera antes de volver a intentar." });

        try
        {
            var matches = string.IsNullOrWhiteSpace(carnet)
                ? []
                : await _context.Users.AsNoTracking()
                    .Where(user => user.Password == carnet && user.Role == "Conductor")
                    .OrderBy(user => user.Id)
                    .Take(2)
                    .ToListAsync();
            var user = matches.Count == 1 ? matches[0] : null;

            if (user is null)
            {
                _loginAttemptLimiter.RecordFailure(accountScope, remoteIp);
                return Unauthorized(new { message = "Credenciales incorrectas." });
            }

            _loginAttemptLimiter.RecordSuccess(accountScope);
            return Ok(CreateLoginResponse(user));
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Driver login request failed.");
            return StatusCode(500, new { message = "No se pudo completar el inicio de sesion." });
        }
    }

    private object CreateLoginResponse(User user) => new
    {
        id = user.Id,
        username = user.Username,
        name = user.Name,
        role = user.Role,
        token = _tokens.CreateToken(user)
    };
}

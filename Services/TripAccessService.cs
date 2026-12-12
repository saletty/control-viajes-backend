using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Microsoft.EntityFrameworkCore;

namespace Control_de_viajes.Services;

public sealed class TripAccessService
{
    private readonly AppDbContext _context;

    public TripAccessService(AppDbContext context)
    {
        _context = context;
    }

    public async Task<User?> GetUnambiguousCurrentDriverAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(
                principal.FindFirstValue(JwtRegisteredClaimNames.Sub),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var userId))
        {
            return null;
        }

        var user = await _context.Users.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == userId, cancellationToken);
        if (user is null || user.Role != "Conductor" || string.IsNullOrWhiteSpace(user.Name))
            return null;

        var matchingDriverCount = await _context.Users.AsNoTracking()
            .CountAsync(item => item.Role == "Conductor" && item.Name == user.Name, cancellationToken);
        return matchingDriverCount == 1 ? user : null;
    }

    public async Task<bool> CanDriverAccessTripAsync(
        ClaimsPrincipal principal,
        int tripId,
        CancellationToken cancellationToken = default)
    {
        var driver = await GetUnambiguousCurrentDriverAsync(principal, cancellationToken);
        if (driver is null) return false;

        return await _context.Trips.AsNoTracking()
            .AnyAsync(trip => trip.Id == tripId && trip.DriverName == driver.Name, cancellationToken);
    }

    public async Task<User?> ResolveUnambiguousDriverNameAsync(
        string? name,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = name?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedName)) return null;

        var matches = await _context.Users.AsNoTracking()
            .Where(user => user.Role == "Conductor" && user.Name == normalizedName)
            .OrderBy(user => user.Id)
            .Take(2)
            .ToListAsync(cancellationToken);
        return matches.Count == 1 ? matches[0] : null;
    }
}

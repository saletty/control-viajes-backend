using System.Security.Claims;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using Microsoft.EntityFrameworkCore;

public static class DriverOwnershipIntegrationChecks
{
    public static async Task<int> RunAsync(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var uniqueName = $"Exact Driver {suffix}";
        var caseName = $"Case Driver {suffix}";
        var spacesName = $"Space Driver {suffix}";
        var renamedName = $"Renamed Driver {suffix}";
        var oldName = $"Previous Driver {suffix}";
        var missingName = $"Unmatched Driver {suffix}";
        var duplicateName = $"Duplicate Driver {suffix}";
        var users = new[]
        {
            NewUser($"exact-{suffix}", uniqueName),
            NewUser($"case-{suffix}", caseName),
            NewUser($"spaces-{suffix}", spacesName),
            NewUser($"renamed-{suffix}", renamedName),
            NewUser($"duplicate-a-{suffix}", duplicateName),
            NewUser($"duplicate-b-{suffix}", duplicateName)
        };

        await using (var setup = new AppDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Users.AddRange(users);
            var tractor = new Truck { Placa = $"D-{suffix}", Tipo = "Tracto", Estado = "Disponible" };
            var trailer = new Truck { Placa = $"S-{suffix}", Tipo = "Semiremolque", Estado = "Disponible" };
            setup.Trucks.AddRange(tractor, trailer);
            await setup.SaveChangesAsync();

            setup.Trips.AddRange(
                NewTrip($"OWN-{suffix}-1", uniqueName, "Pendiente", tractor.Id, trailer.Id),
                NewTrip($"OWN-{suffix}-2", caseName.ToLowerInvariant(), "Aprobado", tractor.Id, trailer.Id),
                NewTrip($"OWN-{suffix}-3", spacesName + " ", "Rechazado", tractor.Id, trailer.Id),
                NewTrip($"OWN-{suffix}-4", oldName, "EnRuta", tractor.Id, trailer.Id),
                NewTrip($"OWN-{suffix}-5", missingName, "Pendiente", tractor.Id, trailer.Id),
                NewTrip($"OWN-{suffix}-6", duplicateName, "Pendiente", tractor.Id, trailer.Id),
                NewTrip($"OWN-{suffix}-7", duplicateName, "EnRuta", tractor.Id, trailer.Id),
                NewTrip($"OWN-{suffix}-8", uniqueName, "Revision", tractor.Id, trailer.Id));
            await setup.SaveChangesAsync();
        }

        var trips = await ReadTripsAsync(options, suffix);
        var passed = 0;

        async Task<bool> CanAccessAsync(User user, Trip trip)
        {
            await using var context = new AppDbContext(options);
            return await new TripAccessService(context).CanDriverAccessTripAsync(PrincipalFor(user), trip.Id);
        }

        async Task<bool> IsResolvedAsync(User user)
        {
            await using var context = new AppDbContext(options);
            return await new TripAccessService(context).GetUnambiguousCurrentDriverAsync(PrincipalFor(user)) is not null;
        }

        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException($"FAIL: driver ownership: {description}");
            passed++;
            Console.WriteLine($"PASS: driver ownership: {description}");
        }

        Check(await CanAccessAsync(users[0], Find(trips, "-1")),
            "a unique exact name grants access to its pending trip");
        Check(!await CanAccessAsync(users[1], Find(trips, "-2")),
            "a case-only name difference does not grant access to an approved trip");
        Check(!await CanAccessAsync(users[2], Find(trips, "-3")),
            "extra whitespace in a stored trip name does not grant access to a rejected trip");
        Check(!await CanAccessAsync(users[3], Find(trips, "-4")),
            "a renamed account cannot access an in-route trip under its previous name");
        Check(!await CanAccessAsync(users[0], Find(trips, "-5")),
            "a trip with no corresponding conductor remains inaccessible");
        Check(!await IsResolvedAsync(users[4]) && !await IsResolvedAsync(users[5])
            && !await CanAccessAsync(users[4], Find(trips, "-6"))
            && !await CanAccessAsync(users[5], Find(trips, "-7")),
            "duplicate exact conductor names deny both pending and in-route assignments");
        Check(await CanAccessAsync(users[0], Find(trips, "-8")),
            "ownership authorization remains independent of the historical Revision status");

        await using (var verify = new AppDbContext(options))
        {
            var storedNames = await verify.Trips.AsNoTracking()
                .Where(trip => trip.Nro.StartsWith($"OWN-{suffix}-"))
                .OrderBy(trip => trip.Nro)
                .Select(trip => trip.DriverName)
                .ToArrayAsync();
            Check(storedNames.SequenceEqual(new[]
            {
                uniqueName, caseName.ToLowerInvariant(), spacesName + " ", oldName, missingName,
                duplicateName, duplicateName, uniqueName
            }), "authorization checks do not normalize or modify driver names or trip assignments");
        }

        return passed;
    }

    private static User NewUser(string username, string name) => new()
    {
        Username = username,
        Password = "synthetic-only",
        Name = name,
        Role = "Conductor"
    };

    private static Trip NewTrip(string nro, string driverName, string status, int tractorId, int trailerId) => new()
    {
        Nro = nro,
        Origin = "Origen sintético",
        Destination = "Destino sintético",
        DriverName = driverName,
        Status = status,
        TractoId = tractorId,
        SemiremolqueId = trailerId,
        CreatedAt = DateTime.UtcNow
    };

    private static ClaimsPrincipal PrincipalFor(User user) => new(new ClaimsIdentity(
        new[] { new Claim("sub", user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
        "synthetic-driver-check"));

    private static Trip Find(IEnumerable<Trip> trips, string suffix) =>
        trips.Single(trip => trip.Nro.EndsWith(suffix, StringComparison.Ordinal));

    private static async Task<Trip[]> ReadTripsAsync(DbContextOptions<AppDbContext> options, string suffix)
    {
        await using var context = new AppDbContext(options);
        return await context.Trips.AsNoTracking().Where(trip => trip.Nro.StartsWith($"OWN-{suffix}-"))
            .OrderBy(trip => trip.Nro).ToArrayAsync();
    }
}

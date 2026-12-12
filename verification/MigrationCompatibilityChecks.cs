using System.Security.Claims;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

public static class MigrationCompatibilityChecks
{
    private const string PhotoMigrationSuffix = "_AddPhotoRequirementVersionAndEvidenceCode";
    private static readonly DateTime BaseTime = new(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);

    public static async Task<int> RunAsync(string sourceConnectionString)
    {
        var source = new NpgsqlConnectionStringBuilder(sourceConnectionString);
        if (!IsLoopback(source.Host ?? string.Empty)
            || !(source.Database ?? string.Empty).StartsWith("photo_requirements_phase4_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Migration checks require the configured local disposable photo_requirements_phase4_<run-id> database.");
        }

        var migrationDatabase = new NpgsqlConnectionStringBuilder(source.ConnectionString)
        {
            Database = "postgres",
            Pooling = false
        };
        var databaseName = $"photo_requirements_phase4_migration_{Guid.NewGuid():N}";
        var disposableConnection = new NpgsqlConnectionStringBuilder(source.ConnectionString)
        {
            Database = databaseName,
            Pooling = false
        };
        var databaseCreated = false;
        var passed = 0;

        void Check(bool condition, string name)
        {
            if (!condition)
                throw new InvalidOperationException($"FAIL: migration compatibility: {name}");
            passed++;
            Console.WriteLine($"PASS: migration compatibility: {name}");
        }

        try
        {
            await using (var admin = new NpgsqlConnection(migrationDatabase.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
                databaseCreated = true;
            }

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(disposableConnection.ConnectionString)
                .Options;
            string previousMigration;
            string photoMigration;
            await using (var context = new AppDbContext(options))
            {
                var migrations = context.Database.GetMigrations().ToArray();
                var photoIndex = Array.FindIndex(migrations, migration =>
                    migration.EndsWith(PhotoMigrationSuffix, StringComparison.Ordinal));
                if (photoIndex <= 0)
                    throw new InvalidOperationException("The photo requirement migration or its predecessor was not found.");

                previousMigration = migrations[photoIndex - 1];
                photoMigration = migrations[photoIndex];
                var migrator = context.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(previousMigration);
            }

            var seeded = await SeedHistoricalDataAsync(disposableConnection.ConnectionString);
            var beforeIndexes = await ReadUserIndexesAsync(disposableConnection.ConnectionString);

            await using (var context = new AppDbContext(options))
            {
                await context.Database.GetService<IMigrator>().MigrateAsync(photoMigration);
            }

            var afterIndexes = await ReadUserIndexesAsync(disposableConnection.ConnectionString);
            var after = await ReadHistoricalDataAsync(disposableConnection.ConnectionString);
            Check(beforeIndexes.SequenceEqual(afterIndexes, StringComparer.Ordinal),
                "official prior migration indexes remain unchanged by the photo migration");
            Check(seeded.Trips.SequenceEqual(after.Trips),
                "all five historical trip IDs, numbers, states, names, and dates are unchanged");
            Check(seeded.Photos.SequenceEqual(after.Photos),
                "historical photo IDs, trip links, URLs, types, upload/capture times, and GPS remain unchanged");
            Check(after.TripCount == 5 && after.PhotoCount == seeded.Photos.Count,
                "historical trip and photo row counts are unchanged");
            Check(after.NullVersionCount == 5 && after.NullEvidenceCodeCount == after.PhotoCount,
                "every historical trip version and photo EvidenceCode remains null");
            Check(seeded.UserRoles.SequenceEqual(after.UserRoles),
                "synthetic Admin, Operaciones, and Conductor records remain unchanged");
            Check(after.StatusCounts.OrderBy(item => item.Key).SequenceEqual(seeded.StatusCounts.OrderBy(item => item.Key)),
                "Aprobado, Rechazado, Pendiente, EnRuta, and Revision status counts remain unchanged");

            var model = new AppDbContext(options);
            var tripVersion = model.Model.FindEntityType(typeof(Trip))!.FindProperty(nameof(Trip.PhotoRequirementVersion));
            var evidenceCode = model.Model.FindEntityType(typeof(TripPhoto))!.FindProperty(nameof(TripPhoto.EvidenceCode));
            Check(tripVersion?.IsNullable == true && evidenceCode?.IsNullable == true,
                "both migration columns are nullable in the live EF model");
            await model.DisposeAsync();

            var newTripVersions = await VerifyNewTripVersionPersistenceAsync(options, after.TruckIds);
            Check(newTripVersions.SequenceEqual(new int?[] { 1, 2 }) && newTripVersions[1] == 2,
                "new trips persist their assigned V1 or isolated-test V2 while prior null-version trips stay historical");
            Check(PhotoRequirementCatalog.ForVersion(null).Stages.Single(stage => stage.Type == "SALIDA").RequiredCount == 3
                && PhotoRequirementCatalog.ForVersion(null).Stages.Single(stage => stage.Type == "LLEGADA").RequiredCount == 3,
                "historical null versions continue to resolve to the original 3/3 requirements");

            Console.WriteLine("PASS: migration compatibility: scenario A completed using official prior migrations");
            passed += await RunPreIndexedScenarioAsync(source.ConnectionString);
            return passed;
        }
        finally
        {
            if (databaseCreated)
            {
                NpgsqlConnection.ClearAllPools();
                await using var admin = new NpgsqlConnection(migrationDatabase.ConnectionString);
                await admin.OpenAsync();
                await using var terminate = new NpgsqlCommand(
                    "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()",
                    admin);
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", admin);
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task<int> RunPreIndexedScenarioAsync(string sourceConnectionString)
    {
        var source = new NpgsqlConnectionStringBuilder(sourceConnectionString);
        if (!IsLoopback(source.Host ?? string.Empty)
            || !(source.Database ?? string.Empty).StartsWith("photo_requirements_phase4_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Scenario B requires the guarded local disposable verification database.");
        }

        var maintenanceConnection = new NpgsqlConnectionStringBuilder(source.ConnectionString)
        {
            Database = "postgres",
            Pooling = false
        };
        var databaseName = $"photo_requirements_phase4_indexed_{Guid.NewGuid():N}";
        var testConnection = new NpgsqlConnectionStringBuilder(source.ConnectionString)
        {
            Database = databaseName,
            Pooling = false
        };
        var databaseCreated = false;
        var passed = 0;

        void Check(bool condition, string description)
        {
            if (!condition)
                throw new InvalidOperationException($"FAIL: migration compatibility scenario B: {description}");
            passed++;
            Console.WriteLine($"PASS: migration compatibility scenario B: {description}");
        }

        try
        {
            await using (var admin = new NpgsqlConnection(maintenanceConnection.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
                databaseCreated = true;
            }

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(testConnection.ConnectionString)
                .Options;
            string photoMigration;
            string previousMigration;
            string[] candidateMigrations;
            await using (var context = new AppDbContext(options))
            {
                candidateMigrations = context.Database.GetMigrations().ToArray();
                var photoIndex = Array.FindIndex(candidateMigrations, migration =>
                    migration.EndsWith(PhotoMigrationSuffix, StringComparison.Ordinal));
                if (photoIndex <= 0)
                    throw new InvalidOperationException("Scenario B could not find the photo migration boundary.");

                previousMigration = candidateMigrations[photoIndex - 1];
                photoMigration = candidateMigrations[photoIndex];
                await context.Database.GetService<IMigrator>().MigrateAsync(previousMigration);
            }

            var indexesBeforeSimulation = await ReadNamedUserIndexesAsync(testConnection.ConnectionString);
            Check(indexesBeforeSimulation.Length == 0,
                "the official migration chain has no AddUsersIndex indexes before the isolated simulation");

            await ExecuteIndexDdlAsync(
                testConnection.ConnectionString,
                "CREATE INDEX \"IX_Users_Role_Password\" ON \"Users\" (\"Role\", \"Password\")");
            await ExecuteIndexDdlAsync(
                testConnection.ConnectionString,
                "CREATE INDEX \"IX_Users_Username\" ON \"Users\" (\"Username\")");

            var seeded = await SeedHistoricalDataAsync(testConnection.ConnectionString);
            var beforeIndexes = await ReadUserIndexesAsync(testConnection.ConnectionString);
            var beforeLegacyIndexes = await ReadNamedUserIndexesAsync(testConnection.ConnectionString);
            Check(beforeLegacyIndexes.Length == 2
                && HasIndexDefinition(beforeLegacyIndexes, "IX_Users_Username", "Username")
                && HasIndexDefinition(beforeLegacyIndexes, "IX_Users_Role_Password", "Role", "Password"),
                "the two indexes match the original AddUsersIndex definitions before migration");

            await using (var context = new AppDbContext(options))
            {
                await context.Database.GetService<IMigrator>().MigrateAsync(photoMigration);
            }

            var afterIndexes = await ReadUserIndexesAsync(testConnection.ConnectionString);
            var afterLegacyIndexes = await ReadNamedUserIndexesAsync(testConnection.ConnectionString);
            var after = await ReadHistoricalDataAsync(testConnection.ConnectionString);
            Check(beforeIndexes.SequenceEqual(afterIndexes, StringComparer.Ordinal)
                && beforeLegacyIndexes.SequenceEqual(afterLegacyIndexes, StringComparer.Ordinal),
                "all pre-existing index names and definitions remain byte-for-byte identical after migration");
            Check(seeded.Trips.SequenceEqual(after.Trips)
                && after.TripCount == seeded.Trips.Count
                && seeded.StatusCounts.OrderBy(item => item.Key).SequenceEqual(after.StatusCounts.OrderBy(item => item.Key)),
                "trip rows, IDs, statuses, dates, and counts remain unchanged");
            Check(seeded.Photos.SequenceEqual(after.Photos) && after.PhotoCount == seeded.Photos.Count,
                "photo rows, IDs, URLs, types, dates, GPS, and counts remain unchanged");
            Check(after.NullVersionCount == seeded.Trips.Count
                && after.NullEvidenceCodeCount == seeded.Photos.Count,
                "all historical PhotoRequirementVersion and EvidenceCode values remain null");

            string[] appliedMigrations;
            bool hasPendingModelChanges;
            await using (var context = new AppDbContext(options))
            {
                appliedMigrations = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
                hasPendingModelChanges = context.Database.HasPendingModelChanges();
            }
            Check(candidateMigrations.All(migration => !migration.Contains("AddUsersIndex", StringComparison.Ordinal))
                && appliedMigrations.All(migration => !migration.Contains("AddUsersIndex", StringComparison.Ordinal))
                && appliedMigrations.Contains(photoMigration, StringComparer.Ordinal),
                "the project and database migration history contain no AddUsersIndex migration and do contain the photo migration");
            Check(appliedMigrations.SequenceEqual(candidateMigrations, StringComparer.Ordinal),
                "the disposable database contains exactly the candidate migrations through the photo migration");
            Check(!hasPendingModelChanges,
                "the model has no pending changes after scenario B migration");

            var truckIds = after.TruckIds;
            var newVersions = await VerifyNewTripVersionPersistenceAsync(options, truckIds);
            var remainingHistoricalVersions = await ReadNullPhotoVersionCountAsync(testConnection.ConnectionString);
            Check(newVersions.SequenceEqual(new int?[] { 1, 2 })
                && remainingHistoricalVersions == seeded.Trips.Count,
                "new trips persist configured V1/V2 while all pre-migration trips remain null-version");

            return passed;
        }
        finally
        {
            if (databaseCreated)
            {
                NpgsqlConnection.ClearAllPools();
                await using var admin = new NpgsqlConnection(maintenanceConnection.ConnectionString);
                await admin.OpenAsync();
                await using var terminate = new NpgsqlCommand(
                    "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()",
                    admin);
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", admin);
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task<SeedResult> SeedHistoricalDataAsync(string connectionString)
    {
        var trips = new List<TripRow>();
        var photos = new List<PhotoRow>();
        var statuses = new[] { "Aprobado", "Rechazado", "Pendiente", "EnRuta", "Revision" };
        var salidaCounts = new[] { 0, 1, 3, 4, 5 };
        var llegadaCounts = new[] { 1, 2, 0, 3, 4 };
        var roles = new[] { "Admin", "Operaciones", "Conductor" };
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var driverName = $"Conductor migración {suffix}";
        var truckIds = new List<int>();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        foreach (var (plate, type) in new[] { ($"T-{suffix}", "Tracto"), ($"S-{suffix}", "Semiremolque") })
        {
            await using var command = new NpgsqlCommand(
                "INSERT INTO \"Trucks\" (\"Placa\", \"Tipo\", \"Estado\") VALUES (@plate, @type, 'Disponible') RETURNING \"Id\"",
                connection);
            command.Parameters.AddWithValue("plate", plate);
            command.Parameters.AddWithValue("type", type);
            truckIds.Add((int)(await command.ExecuteScalarAsync())!);
        }

        foreach (var role in roles)
        {
            await using var command = new NpgsqlCommand(
                "INSERT INTO \"Users\" (\"Username\", \"Password\", \"Name\", \"Role\") VALUES (@username, 'synthetic-only', @name, @role)",
                connection);
            command.Parameters.AddWithValue("username", $"phase7d-{role}-{suffix}");
            command.Parameters.AddWithValue("name", role == "Conductor" ? driverName : $"Synthetic {role}");
            command.Parameters.AddWithValue("role", role);
            await command.ExecuteNonQueryAsync();
        }

        for (var index = 0; index < statuses.Length; index++)
        {
            var nro = $"MIG-{suffix}-{index}";
            var createdAt = BaseTime.AddDays(index);
            var startDate = BaseTime.AddDays(index).AddHours(1);
            var endDate = index % 2 == 0 ? BaseTime.AddDays(index).AddHours(9) : (DateTime?)null;
            await using var command = new NpgsqlCommand(
                "INSERT INTO \"Trips\" (\"Nro\", \"Origin\", \"Destination\", \"DriverName\", \"Status\", \"TractoId\", \"SemiremolqueId\", \"CreatedAt\", \"StartDate\", \"EndDate\") " +
                "VALUES (@nro, 'Origen sintético', 'Destino sintético', @driver, @status, @tractor, @trailer, @created, @start, @end) RETURNING \"Id\"",
                connection);
            command.Parameters.AddWithValue("nro", nro);
            command.Parameters.AddWithValue("driver", driverName);
            command.Parameters.AddWithValue("status", statuses[index]);
            command.Parameters.AddWithValue("tractor", truckIds[0]);
            command.Parameters.AddWithValue("trailer", truckIds[1]);
            command.Parameters.AddWithValue("created", createdAt);
            command.Parameters.AddWithValue("start", startDate);
            command.Parameters.AddWithValue("end", (object?)endDate ?? DBNull.Value);
            var tripId = (int)(await command.ExecuteScalarAsync())!;
            trips.Add(new TripRow(tripId, nro, driverName, statuses[index], createdAt, startDate, endDate));

            var counts = new[] { (Type: "SALIDA", Count: salidaCounts[index]), (Type: "LLEGADA", Count: llegadaCounts[index]) };
            foreach (var (type, count) in counts)
            {
                for (var photoIndex = 0; photoIndex < count; photoIndex++)
                {
                    var url = $"https://synthetic.invalid/phase7d/{index}/{type.ToLowerInvariant()}/{photoIndex}.jpg";
                    var uploaded = createdAt.AddMinutes(photoIndex + 1);
                    var captured = uploaded.AddMinutes(-2);
                    var latitude = 0.5 + index + photoIndex / 10d;
                    var longitude = -60.5 - index - photoIndex / 10d;
                    await using var photoCommand = new NpgsqlCommand(
                        "INSERT INTO \"TripPhotos\" (\"TripId\", \"Url\", \"Type\", \"CreatedAt\", \"CaptureDate\", \"Latitude\", \"Longitude\") " +
                        "VALUES (@trip, @url, @type, @uploaded, @captured, @latitude, @longitude) RETURNING \"Id\"",
                        connection);
                    photoCommand.Parameters.AddWithValue("trip", tripId);
                    photoCommand.Parameters.AddWithValue("url", url);
                    photoCommand.Parameters.AddWithValue("type", type);
                    photoCommand.Parameters.AddWithValue("uploaded", uploaded);
                    photoCommand.Parameters.AddWithValue("captured", captured);
                    photoCommand.Parameters.AddWithValue("latitude", latitude);
                    photoCommand.Parameters.AddWithValue("longitude", longitude);
                    var photoId = (int)(await photoCommand.ExecuteScalarAsync())!;
                    photos.Add(new PhotoRow(photoId, tripId, url, type, uploaded, captured, latitude, longitude));
                }
            }
        }

        var statusCounts = statuses.ToDictionary(status => status, status => trips.Count(trip => trip.Status == status));
        var userRoles = roles.OrderBy(role => role, StringComparer.Ordinal)
            .Select(role => (role, $"phase7d-{role}-{suffix}")).ToArray();
        return new SeedResult(trips, photos, statusCounts, userRoles, truckIds);
    }

    private static async Task<HistoricalResult> ReadHistoricalDataAsync(string connectionString)
    {
        var trips = new List<TripRow>();
        var photos = new List<PhotoRow>();
        var statusCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var userRoles = new List<(string Role, string Username)>();
        var truckIds = new List<int>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using (var command = new NpgsqlCommand(
            "SELECT \"Id\", \"Nro\", \"DriverName\", \"Status\", \"CreatedAt\", \"StartDate\", \"EndDate\", \"PhotoRequirementVersion\" FROM \"Trips\" ORDER BY \"Nro\"",
            connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                trips.Add(new TripRow(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetDateTime(4), reader.GetDateTime(5), reader.IsDBNull(6) ? null : reader.GetDateTime(6)));
                if (!reader.IsDBNull(7))
                    throw new InvalidOperationException("Historical trip received a non-null photo requirement version.");
                statusCounts[reader.GetString(3)] = statusCounts.GetValueOrDefault(reader.GetString(3)) + 1;
            }
        }

        await using (var command = new NpgsqlCommand(
            "SELECT \"Id\", \"TripId\", \"Url\", \"Type\", \"CreatedAt\", \"CaptureDate\", \"Latitude\", \"Longitude\", \"EvidenceCode\" FROM \"TripPhotos\" ORDER BY \"Id\"",
            connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                if (!reader.IsDBNull(8))
                    throw new InvalidOperationException("Historical photo received a non-null EvidenceCode.");
                photos.Add(new PhotoRow(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                    reader.GetDateTime(4), reader.GetDateTime(5), reader.GetDouble(6), reader.GetDouble(7)));
            }
        }

        await using (var command = new NpgsqlCommand(
            "SELECT \"Role\", \"Username\" FROM \"Users\" ORDER BY \"Role\", \"Username\"",
            connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) userRoles.Add((reader.GetString(0), reader.GetString(1)));
        }

        await using (var command = new NpgsqlCommand("SELECT \"Id\" FROM \"Trucks\" ORDER BY \"Id\"", connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) truckIds.Add(reader.GetInt32(0));
        }

        return new HistoricalResult(trips, photos, trips.Count, photos.Count, trips.Count, photos.Count, statusCounts,
            userRoles.ToArray(), truckIds);
    }

    private static async Task<string[]> ReadUserIndexesAsync(string connectionString)
    {
        var names = new List<string>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT indexname || E'\\t' || indexdef FROM pg_indexes WHERE schemaname = current_schema() ORDER BY indexname",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names.ToArray();
    }

    private static async Task<string[]> ReadNamedUserIndexesAsync(string connectionString)
    {
        var indexes = new List<string>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT indexname || E'\\t' || indexdef FROM pg_indexes WHERE schemaname = current_schema() AND tablename = 'Users' AND indexname IN ('IX_Users_Username', 'IX_Users_Role_Password') ORDER BY indexname",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) indexes.Add(reader.GetString(0));
        return indexes.ToArray();
    }

    private static bool HasIndexDefinition(IEnumerable<string> definitions, string name, params string[] columns)
    {
        var match = definitions.SingleOrDefault(definition => definition.StartsWith(name + "\t", StringComparison.Ordinal));
        if (match is null) return false;
        var indexDefinition = match[(match.IndexOf('\t') + 1)..];
        var expectedColumns = string.Join(", ", columns.Select(column => $"\"{column}\""));
        return indexDefinition.Contains(
            $"ON public.\"Users\" USING btree ({expectedColumns})",
            StringComparison.Ordinal);
    }

    private static async Task ExecuteIndexDdlAsync(string connectionString, string statement)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ReadNullPhotoVersionCountAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT COUNT(*)::int FROM \"Trips\" WHERE \"Nro\" LIKE 'MIG-%' AND \"PhotoRequirementVersion\" IS NULL",
            connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int?[]> VerifyNewTripVersionPersistenceAsync(DbContextOptions<AppDbContext> options, IReadOnlyList<int> truckIds)
    {
        await using (var context = new AppDbContext(options))
        {
            var v1 = new Trip
            {
                Nro = $"NEW-V1-{Guid.NewGuid():N}", Origin = "Origen", Destination = "Destino", DriverName = "Nuevo V1",
                Status = "Pendiente", TractoId = truckIds[0], SemiremolqueId = truckIds[1], CreatedAt = BaseTime
            };
            PhotoRequirementCatalog.AssignVersionToNewTrip(v1, 1);
            var v2 = new Trip
            {
                Nro = $"NEW-V2-{Guid.NewGuid():N}", Origin = "Origen", Destination = "Destino", DriverName = "Nuevo V2",
                Status = "Pendiente", TractoId = truckIds[0], SemiremolqueId = truckIds[1], CreatedAt = BaseTime
            };
            PhotoRequirementCatalog.AssignVersionToNewTrip(v2, 2);
            context.Trips.AddRange(v1, v2);
            await context.SaveChangesAsync();
        }

        await using (var context = new AppDbContext(options))
        {
            var persisted = await context.Trips.AsNoTracking().Where(trip => trip.Nro.StartsWith("NEW-V"))
                .OrderBy(trip => trip.Nro).Select(trip => trip.PhotoRequirementVersion).ToArrayAsync();
            await context.Trips.Where(trip => trip.Nro.StartsWith("NEW-V2")).ExecuteUpdateAsync(update =>
                update.SetProperty(trip => trip.Status, "Revision"));
            var persistedV2 = await context.Trips.AsNoTracking().SingleAsync(trip => trip.Nro.StartsWith("NEW-V2"));
            if (persistedV2.PhotoRequirementVersion != 2 || persistedV2.Status != "Revision")
                throw new InvalidOperationException("Changing unrelated trip fields altered its persisted requirements version.");
            return persisted;
        }
    }

    private static bool IsLoopback(string host) =>
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);

    private sealed record TripRow(int Id, string Nro, string DriverName, string Status, DateTime CreatedAt, DateTime StartDate, DateTime? EndDate);
    private sealed record PhotoRow(int Id, int TripId, string Url, string Type, DateTime CreatedAt, DateTime CaptureDate,
        double Latitude, double Longitude);
    private sealed record SeedResult(IReadOnlyList<TripRow> Trips, IReadOnlyList<PhotoRow> Photos,
        IReadOnlyDictionary<string, int> StatusCounts, IReadOnlyList<(string Role, string Username)> UserRoles, IReadOnlyList<int> TruckIds);
    private sealed record HistoricalResult(IReadOnlyList<TripRow> Trips, IReadOnlyList<PhotoRow> Photos,
        int TripCount, int PhotoCount, int NullVersionCount, int NullEvidenceCodeCount,
        IReadOnlyDictionary<string, int> StatusCounts, IReadOnlyList<(string Role, string Username)> UserRoles, IReadOnlyList<int> TruckIds);
}

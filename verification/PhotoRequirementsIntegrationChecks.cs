using System.Text.Json;
using System.Collections.Concurrent;
using System.Security.Claims;
using CloudinaryDotNet;
using Control_de_viajes.Controllers;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

public static class PhotoRequirementsIntegrationChecks
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTime InitialTimestamp = new(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    public static int RunPureCorrectionsChecks()
    {
        var passed = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"FAIL: {name}");
            passed++;
            Console.WriteLine($"PASS: {name}");
        }

        var v2Stages = PhotoRequirementCatalog.ForVersion(2).Stages;
        Check(v2Stages.Select(stage => stage.Type).SequenceEqual(new[] { "FRONTERA", "SALIDA", "LLEGADA" })
            && v2Stages.Select(stage => stage.RequiredCount).SequenceEqual(new[] { 1, 4, 5 }),
            "V2 orders one Aduana photo before the four AGESA and five NOVELIS photos");

        var v2Trip = new Trip { PhotoRequirementVersion = 2 };
        var none = Array.Empty<TripPhoto>();
        var blockedAgesa = PhotoEvidencePolicy.ValidateUpload(
            v2Trip,
            "SALIDA",
            "AGESA_FRONT",
            none,
            none);
        Check(!blockedAgesa.IsValid && blockedAgesa.ErrorCode == "customs_evidence_required",
            "V2 AGESA policy rejects upload until Aduana evidence exists");

        var legacyFrontera = new TripPhoto { Type = "FRONTERA", EvidenceCode = null };
        var unclassifiedCustomsDoesNotUnlockAgesa = PhotoEvidencePolicy.ValidateUpload(
            v2Trip,
            "SALIDA",
            "AGESA_FRONT",
            none,
            new[] { legacyFrontera });
        Check(!unclassifiedCustomsDoesNotUnlockAgesa.IsValid
            && unclassifiedCustomsDoesNotUnlockAgesa.ErrorCode == "customs_evidence_required",
            "an old unclassified FRONTERA photo does not satisfy the V2 Aduana prerequisite");

        var customsValidation = PhotoEvidencePolicy.ValidateUpload(
            v2Trip,
            "FRONTERA",
            "ADUANA_ENTRY",
            none,
            none);
        Check(customsValidation.IsValid && customsValidation.CanonicalType == "FRONTERA",
            "V2 accepts the required Aduana code using the existing FRONTERA type");
        var customsPhoto = new TripPhoto { Type = "FRONTERA", EvidenceCode = "ADUANA_ENTRY" };
        var agesaAfterCustoms = PhotoEvidencePolicy.ValidateUpload(
            v2Trip,
            "SALIDA",
            "AGESA_FRONT",
            none,
            new[] { customsPhoto });
        Check(agesaAfterCustoms.IsValid,
            "V2 allows AGESA after the coded Aduana photo exists");
        var invalidCustomsCode = PhotoEvidencePolicy.ValidateUpload(
            v2Trip,
            "FRONTERA",
            "NOVELIS_RECEIPT",
            none,
            none);
        Check(!invalidCustomsCode.IsValid && invalidCustomsCode.ErrorCode == "invalid_evidence_code",
            "V2 rejects evidence codes that do not belong to FRONTERA");

        var v1Trip = new Trip { PhotoRequirementVersion = 1 };
        var v1Upload = PhotoEvidencePolicy.ValidateUpload(v1Trip, "SALIDA", null, none);
        var v1Stages = PhotoRequirementCatalog.ForVersion(null).Stages;
        Check(v1Upload.IsValid
            && v1Stages.Select(stage => stage.RequiredCount).SequenceEqual(new[] { 3, 3 }),
            "V1 uploads need no Aduana or EvidenceCode and historical trips keep 3/3 requirements");

        var summary = PhotoRequirementCatalog.Summarize(2, new[] { customsPhoto });
        Check(summary.Stages[0].Type == "FRONTERA"
            && summary.Stages[0].RegisteredEvidenceCodes.SequenceEqual(new[] { "ADUANA_ENTRY" })
            && summary.Stages[0].MissingCount == 0,
            "V2 evidence summary marks the Aduana stage complete from the FRONTERA photo");

        Console.WriteLine($"Completed {passed} focused V1/V2 photo policy checks without a database connection.");
        return passed;
    }

    public static async Task<int> RunCorrectionsAsync(string connectionString)
    {
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        var databaseName = connection.Database ?? string.Empty;
        if (!(string.Equals(connection.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
              || string.Equals(connection.Host, "localhost", StringComparison.OrdinalIgnoreCase)
              || string.Equals(connection.Host, "::1", StringComparison.OrdinalIgnoreCase))
            || !databaseName.StartsWith("photo_requirements_phase4_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Focused photo correction checks require a local disposable photo_requirements_phase4_<run-id> database.");
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connection.ConnectionString)
            .Options;
        await using (var setup = new AppDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
        }

        var passed = 0;
        var storage = new FakeTripPhotoStorage();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var driver = new User
        {
            Username = $"photo-correction-driver-{suffix}",
            Password = "synthetic-only",
            Name = $"Chofer de corrección {suffix}",
            Role = "Conductor"
        };

        await using (var context = new AppDbContext(options))
        {
            context.Users.Add(driver);
            await context.SaveChangesAsync();
        }

        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"FAIL: {name}");
            passed++;
            Console.WriteLine($"PASS: {name}");
        }

        static int StatusCode(IActionResult result) => result switch
        {
            OkObjectResult => 200,
            ConflictObjectResult => 409,
            BadRequestObjectResult => 400,
            ObjectResult { StatusCode: int status } => status,
            StatusCodeResult status => status.StatusCode,
            _ => 0
        };

        ClaimsPrincipal DriverPrincipal()
        {
            var claims = new[]
            {
                new Claim("sub", driver.Id.ToString()),
                new Claim("role", driver.Role),
                new Claim("name", driver.Name)
            };
            return new ClaimsPrincipal(new ClaimsIdentity(
                claims,
                "verification",
                nameType: "name",
                roleType: "role"));
        }

        async Task<Trip> CreateTripAsync(int version, string status = "Pendiente")
        {
            await using var context = new AppDbContext(options);
            var number = Guid.NewGuid().ToString("N")[..8];
            var tractor = new Truck { Placa = $"T-{number}", Tipo = "Tracto" };
            var trailer = new Truck { Placa = $"S-{number}", Tipo = "Semiremolque" };
            context.Trucks.AddRange(tractor, trailer);
            await context.SaveChangesAsync();
            var trip = new Trip
            {
                Nro = number,
                Origin = "Origen de prueba",
                Destination = "Destino de prueba",
                DriverName = driver.Name,
                Status = status,
                PhotoRequirementVersion = version,
                TractoId = tractor.Id,
                SemiremolqueId = trailer.Id,
                CreatedAt = DateTime.UtcNow,
                StartDate = DateTime.UtcNow
            };
            context.Trips.Add(trip);
            await context.SaveChangesAsync();
            return trip;
        }

        async Task<IActionResult> UploadAsync(int tripId, string type, string? code)
        {
            await using var context = new AppDbContext(options);
            var controller = new TripPhotosController(
                context,
                storage,
                new TripMutationCoordinator(context),
                new TripAccessService(context));
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = DriverPrincipal() }
            };
            using var stream = new MemoryStream(new byte[] { 4, 3, 2, 1 });
            IFormFile file = new FormFile(stream, 0, stream.Length, "file", "evidence.jpg");
            return await controller.UploadPhoto(tripId, file, type, null, null, null, code);
        }

        async Task<IActionResult> StartAsync(int tripId)
        {
            await using var context = new AppDbContext(options);
            var controller = new TripsController(
                context,
                new StaticOptionsMonitor<PhotoRequirementsOptions>(new PhotoRequirementsOptions()),
                new TripMutationCoordinator(context),
                new TripAccessService(context),
                NullLogger<TripsController>.Instance);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = DriverPrincipal() }
            };
            return await controller.StartTrip(tripId);
        }

        async Task<IActionResult> FinishAsync(int tripId)
        {
            await using var context = new AppDbContext(options);
            var controller = new TripsController(
                context,
                new StaticOptionsMonitor<PhotoRequirementsOptions>(new PhotoRequirementsOptions()),
                new TripMutationCoordinator(context),
                new TripAccessService(context),
                NullLogger<TripsController>.Instance);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = DriverPrincipal() }
            };
            return await controller.FinishTrip(tripId);
        }

        var v2Stages = PhotoRequirementCatalog.ForVersion(2).Stages;
        Check(v2Stages.Select(stage => stage.Type).SequenceEqual(new[] { "FRONTERA", "SALIDA", "LLEGADA" })
            && v2Stages.Select(stage => stage.RequiredCount).SequenceEqual(new[] { 1, 4, 5 }),
            "V2 requires Aduana first, followed by four AGESA and five NOVELIS photos");
        Check(PhotoRequirementCatalog.ForVersion(1).Stages.Select(stage => stage.RequiredCount)
                .SequenceEqual(new[] { 3, 3 })
            && PhotoRequirementCatalog.ForVersion(null).Version == 1,
            "V1 and unversioned historical trips keep the original 3/3 requirements");

        var v2Trip = await CreateTripAsync(PhotoRequirementCatalog.ExpandedVersion);
        var uploadsBeforeGate = storage.UploadCount;
        var blockedAgesa = await UploadAsync(v2Trip.Id, "SALIDA", "AGESA_FRONT");
        Check(StatusCode(blockedAgesa) == 409
            && storage.UploadCount == uploadsBeforeGate,
            "backend rejects V2 AGESA before Aduana and never sends the file to storage");

        var invalidCustoms = await UploadAsync(v2Trip.Id, "FRONTERA", "NOVELIS_RECEIPT");
        Check(StatusCode(invalidCustoms) == 400 && storage.UploadCount == uploadsBeforeGate,
            "FRONTERA accepts only the V2 Aduana evidence code");
        Check(StatusCode(await UploadAsync(v2Trip.Id, "FRONTERA", "ADUANA_ENTRY")) == 200,
            "driver can register the required V2 Aduana photo");
        Check(StatusCode(await UploadAsync(v2Trip.Id, "SALIDA", "AGESA_FRONT")) == 200,
            "V2 AGESA registration is allowed after Aduana exists");
        Check(StatusCode(await UploadAsync(v2Trip.Id, "FRONTERA", "ADUANA_ENTRY")) == 409,
            "V2 Aduana evidence cannot be duplicated");

        var incompleteV2Start = await StartAsync(v2Trip.Id);
        Check(StatusCode(incompleteV2Start) == 409,
            "V2 trip cannot start until every Aduana and AGESA evidence is registered");
        var incompleteStartJson = JsonSerializer.SerializeToElement(
            ((ConflictObjectResult)incompleteV2Start).Value,
            WebJson);
        Check(incompleteStartJson.GetProperty("missingEvidenceCodes").EnumerateArray()
                .Select(code => code.GetString())
                .SequenceEqual(new[] { "AGESA_REAR", "AGESA_SIDE", "AGESA_SEAL" })
            && (await ReadTripStatusAsync(v2Trip.Id)) == "Pendiente",
            "V2 start reports remaining AGESA codes and preserves the pending state");

        var v2WithoutCustoms = await CreateTripAsync(PhotoRequirementCatalog.ExpandedVersion);
        await using (var context = new AppDbContext(options))
        {
            var agesaCodes = new[] { "AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE", "AGESA_SEAL" };
            context.TripPhotos.AddRange(agesaCodes.Select((code, index) => new TripPhoto
            {
                TripId = v2WithoutCustoms.Id,
                Url = $"https://test.invalid/seed/{v2WithoutCustoms.Id}/{index}.jpg",
                Type = "SALIDA",
                EvidenceCode = code,
                CreatedAt = InitialTimestamp.AddMinutes(index)
            }));
            await context.SaveChangesAsync();
        }
        var missingCustomsStart = await StartAsync(v2WithoutCustoms.Id);
        var missingCustomsJson = JsonSerializer.SerializeToElement(
            ((ConflictObjectResult)missingCustomsStart).Value,
            WebJson);
        Check(StatusCode(missingCustomsStart) == 409
            && missingCustomsJson.GetProperty("missingEvidenceCodes").EnumerateArray()
                .Select(code => code.GetString())
                .SequenceEqual(new[] { "ADUANA_ENTRY" })
            && (await ReadTripStatusAsync(v2WithoutCustoms.Id)) == "Pendiente",
            "V2 start remains blocked when AGESA photos exist but Aduana has not been recorded");

        await using (var context = new AppDbContext(options))
        {
            var photos = await context.TripPhotos.Where(photo => photo.TripId == v2Trip.Id).ToListAsync();
            var summary = PhotoRequirementCatalog.Summarize(v2Trip.PhotoRequirementVersion, photos);
            Check(summary.Stages.Select(stage => stage.Type).SequenceEqual(new[] { "FRONTERA", "SALIDA", "LLEGADA" })
                && summary.Stages.Select(stage => stage.RequiredCount).SequenceEqual(new[] { 1, 4, 5 })
                && summary.Stages[0].RegisteredEvidenceCodes.SequenceEqual(new[] { "ADUANA_ENTRY" }),
                "V2 API summary reports the ordered Aduana, AGESA, and NOVELIS evidence slots");
        }

        foreach (var code in new[] { "AGESA_REAR", "AGESA_SIDE", "AGESA_SEAL" })
        {
            Check(StatusCode(await UploadAsync(v2Trip.Id, "SALIDA", code)) == 200,
                $"the remaining V2 AGESA evidence {code} uploads after Aduana");
        }
        Check(StatusCode(await StartAsync(v2Trip.Id)) == 200
            && (await ReadTripStatusAsync(v2Trip.Id)) == "EnRuta",
            "the V2 trip proceeds from complete Aduana and AGESA evidence to NOVELIS");

        foreach (var code in new[]
        {
            "NOVELIS_FRONT", "NOVELIS_REAR", "NOVELIS_SEAL", "NOVELIS_OPEN_SIDE", "NOVELIS_RECEIPT"
        })
        {
            Check(StatusCode(await UploadAsync(v2Trip.Id, "LLEGADA", code)) == 200,
                $"the V2 NOVELIS evidence {code} uploads after AGESA");
        }
        Check(StatusCode(await FinishAsync(v2Trip.Id)) == 200
            && (await ReadTripStatusAsync(v2Trip.Id)) == "Revision",
            "the V2 flow completes from Aduana through AGESA and NOVELIS");
        await using (var context = new AppDbContext(options))
        {
            var completePhotos = await context.TripPhotos.Where(photo => photo.TripId == v2Trip.Id).ToListAsync();
            var completeSummary = PhotoRequirementCatalog.Summarize(v2Trip.PhotoRequirementVersion, completePhotos);
            Check(completeSummary.Stages.Select(stage => stage.RegisteredCount).SequenceEqual(new[] { 1, 4, 5 })
                && completeSummary.Stages.All(stage => stage.MissingCount == 0),
                "the completed V2 evidence summary reports 1 Aduana, 4 AGESA, and 5 NOVELIS photos");
        }

        var v1Trip = await CreateTripAsync(PhotoRequirementCatalog.OriginalVersion);
        Check(StatusCode(await UploadAsync(v1Trip.Id, "SALIDA", null)) == 200,
            "V1 SALIDA remains usable without Aduana or a V2 EvidenceCode");
        Check(StatusCode(await StartAsync(v1Trip.Id)) == 200
            && (await ReadTripStatusAsync(v1Trip.Id)) == "EnRuta",
            "V1 can still start under the original photo-count policy");
        await using (var context = new AppDbContext(options))
        {
            var v1Summary = PhotoRequirementCatalog.Summarize(
                v1Trip.PhotoRequirementVersion,
                await context.TripPhotos.Where(photo => photo.TripId == v1Trip.Id).ToListAsync());
            Check(v1Summary.Stages.Select(stage => stage.RequiredCount).SequenceEqual(new[] { 3, 3 })
                && v1Summary.Stages[0].MissingCount == 2,
                "V1 photo counts remain count-based and unchanged by the V2 Aduana requirement");
        }

        Console.WriteLine($"Completed {passed} focused photo correction checks against local disposable database {databaseName}.");
        return passed;

        async Task<string?> ReadTripStatusAsync(int tripId)
        {
            await using var context = new AppDbContext(options);
            return await context.Trips.Where(trip => trip.Id == tripId)
                .Select(trip => trip.Status)
                .SingleAsync();
        }
    }

    public static async Task<int> RunAsync(string connectionString)
    {
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        var databaseName = connection.Database ?? string.Empty;
        if (!(string.Equals(connection.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
              || string.Equals(connection.Host, "localhost", StringComparison.OrdinalIgnoreCase)
              || string.Equals(connection.Host, "::1", StringComparison.OrdinalIgnoreCase))
            || !databaseName.StartsWith("photo_requirements_phase4_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Integration checks require a local disposable database named photo_requirements_phase4_<run-id>.");
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connection.ConnectionString)
            .Options;
        await using (var setup = new AppDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
        }

        var passed = 0;
        var storage = new FakeTripPhotoStorage();
        var nextNumber = 0;
        var testUserSuffix = Guid.NewGuid().ToString("N")[..8];
        var checkDriver = new User
        {
            Username = $"photo-check-driver-{testUserSuffix}",
            Password = "synthetic-only",
            Name = $"Chofer de prueba {testUserSuffix}",
            Role = "Conductor"
        };
        await using (var context = new AppDbContext(options))
        {
            context.Users.Add(checkDriver);
            await context.SaveChangesAsync();
        }

        void SetPrincipal(ControllerBase controller, User user)
        {
            var claims = new[]
            {
                new Claim("sub", user.Id.ToString()),
                new Claim("role", user.Role),
                new Claim("name", user.Name)
            };
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        claims,
                        "verification",
                        nameType: "name",
                        roleType: "role"))
                }
            };
        }

        void Check(bool condition, string name)
        {
            if (!condition)
            {
                throw new InvalidOperationException($"FAIL: {name}");
            }

            passed++;
            Console.WriteLine($"PASS: {name}");
        }

        var isolatedCloudinary = new Cloudinary(new Account(
            "verification-cloud",
            "verification-only-key",
            "verification-only-secret"));
        var isolatedConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cloudinary:CloudName"] = "verification-cloud"
            })
            .Build();
        var cloudinaryStorage = new CloudinaryTripPhotoStorage(isolatedCloudinary, isolatedConfiguration);
        Check(await cloudinaryStorage.DeletePhotoAsync("/uploads/historic-photo.jpg")
                == PhotoStorageDeleteResult.NotManaged,
            "local historical paths are excluded from Cloudinary deletion without a provider call");
        Check(await cloudinaryStorage.DeletePhotoAsync(
                "https://unrelated.invalid/verification-cloud/image/upload/v123/trips/photos/photo.jpg")
                == PhotoStorageDeleteResult.NotManaged,
            "URLs outside the configured Cloudinary host are excluded from resource-id inference");
        Check(cloudinaryStorage.GetStorageResourceIdentifier(
                "https://res.cloudinary.com/verification-cloud/image/upload/v123/trips/photos/photo.jpg")
                == "trips/photos/photo"
            && cloudinaryStorage.GetStorageResourceIdentifier(
                "https://res.cloudinary.com/verification-cloud/image/upload/c_fill,w_300/v123/trips/photos/photo.jpg")
                == "trips/photos/photo",
            "Cloudinary URLs with or without image transformations resolve to the same managed resource id");

        AppDbContext NewContext() => new(options);

        async Task<Trip> CreateTripAsync(int? version, string status, DateTime? startDate = null, DateTime? endDate = null)
        {
            await using var context = NewContext();
            var suffix = Interlocked.Increment(ref nextNumber);
            var tractor = new Truck { Placa = $"TR-{suffix}", Tipo = "Tracto" };
            var trailer = new Truck { Placa = $"SR-{suffix}", Tipo = "Semiremolque" };
            context.Trucks.AddRange(tractor, trailer);
            await context.SaveChangesAsync();

            var trip = new Trip
            {
                Nro = suffix.ToString(),
                Origin = "Origen de prueba",
                Destination = "Destino de prueba",
                DriverName = checkDriver.Name,
                Status = status,
                PhotoRequirementVersion = version,
                TractoId = tractor.Id,
                SemiremolqueId = trailer.Id,
                CreatedAt = InitialTimestamp,
                StartDate = startDate ?? InitialTimestamp,
                EndDate = endDate
            };
            context.Trips.Add(trip);
            await context.SaveChangesAsync();
            return trip;
        }

        async Task AddPhotosAsync(Trip trip, params (string Type, string? Code)[] photos)
        {
            await using var context = NewContext();
            context.TripPhotos.AddRange(photos.Select((item, index) => new TripPhoto
            {
                TripId = trip.Id,
                Url = $"https://test.invalid/seed/{trip.Id}/{index}.jpg",
                Type = item.Type,
                EvidenceCode = item.Code,
                CreatedAt = InitialTimestamp.AddMinutes(index)
            }));
            await context.SaveChangesAsync();
        }

        async Task<IActionResult> UploadAsync(int tripId, string type, string? code)
        {
            await using var context = NewContext();
            var controller = new TripPhotosController(
                context,
                storage,
                new TripMutationCoordinator(context),
                new TripAccessService(context));
            SetPrincipal(controller, checkDriver);
            using var stream = new MemoryStream(new byte[] { 1, 2, 3, 4 });
            IFormFile file = new FormFile(stream, 0, stream.Length, "file", "evidence.jpg");
            return await controller.UploadPhoto(tripId, file, type, null, null, null, code);
        }

        async Task<IActionResult> ReplaceAsync(int photoId, byte[] contents, bool failDatabaseSave = false)
        {
            var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connection.ConnectionString);
            if (failDatabaseSave)
            {
                optionsBuilder.AddInterceptors(new FailOnceSaveChangesInterceptor());
            }

            await using var context = new AppDbContext(optionsBuilder.Options);
            var controller = new TripPhotosController(
                context,
                storage,
                new TripMutationCoordinator(context),
                new TripAccessService(context));
            SetPrincipal(controller, checkDriver);
            using var stream = new MemoryStream(contents);
            IFormFile replacementFile = new FormFile(stream, 0, stream.Length, "file", "replacement.jpg");
            return await controller.UpdatePhoto(photoId, replacementFile);
        }

        async Task<IActionResult> DeletePhotoAsync(int photoId, string username, bool failDatabaseSave = false)
        {
            var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connection.ConnectionString);
            if (failDatabaseSave)
            {
                optionsBuilder.AddInterceptors(new FailOnceSaveChangesInterceptor());
            }

            await using var context = new AppDbContext(optionsBuilder.Options);
            var controller = new TripPhotosController(
                context,
                storage,
                new TripMutationCoordinator(context),
                new TripAccessService(context));
            var user = await context.Users.SingleAsync(item => item.Username == username);
            SetPrincipal(controller, user);
            return await controller.DeletePhoto(photoId, new DeleteTripPhotoDto { Username = username });
        }

        async Task<IActionResult> StartAsync(int tripId)
        {
            await using var context = NewContext();
            return await NewTripsController(context, checkDriver).StartTrip(tripId);
        }

        async Task<IActionResult> FinishAsync(int tripId)
        {
            await using var context = NewContext();
            return await NewTripsController(context, checkDriver).FinishTrip(tripId);
        }

        TripsController NewTripsController(AppDbContext context, User? user = null)
        {
            var controller = new TripsController(
                context,
                new StaticOptionsMonitor<PhotoRequirementsOptions>(new PhotoRequirementsOptions()),
                new TripMutationCoordinator(context),
                new TripAccessService(context),
                NullLogger<TripsController>.Instance);
            SetPrincipal(controller, user ?? checkDriver);
            return controller;
        }

        async Task<Trip> ReadTripAsync(int tripId)
        {
            await using var context = NewContext();
            return await context.Trips.AsNoTracking().SingleAsync(trip => trip.Id == tripId);
        }

        async Task<List<TripPhoto>> ReadPhotosAsync(int tripId)
        {
            await using var context = NewContext();
            return await context.TripPhotos.AsNoTracking().Where(photo => photo.TripId == tripId).ToListAsync();
        }

        int StatusCode(IActionResult result) => result switch
        {
            OkResult or OkObjectResult => 200,
            ForbidResult => 403,
            ObjectResult objectResult => objectResult.StatusCode ?? 200,
            _ => -1
        };

        JsonElement Payload(IActionResult result)
        {
            if (result is not ObjectResult objectResult)
            {
                throw new InvalidOperationException("Expected an object response from the controller.");
            }

            return JsonSerializer.SerializeToElement(objectResult.Value, WebJson);
        }

        var historical = await CreateTripAsync(null, "Aprobado", InitialTimestamp, InitialTimestamp.AddDays(1));
        await AddPhotosAsync(historical,
            ("SALIDA", null), ("SALIDA", null), ("SALIDA", null));

        await using (var context = NewContext())
        {
            var action = await NewTripsController(context).GetTripById(historical.Id);
            Check(StatusCode(action) == 200, "historical approved trip remains queryable through its existing detail endpoint");
            var json = Payload(action);
            Check(json.GetProperty("status").GetString() == "Aprobado"
                && json.GetProperty("photoRequirementVersion").ValueKind == JsonValueKind.Null
                && json.GetProperty("photos").GetArrayLength() == 3
                && json.GetProperty("photoEvidence").GetProperty("stages")[0]
                    .GetProperty("photoCount").GetInt32() == 3
                && json.GetProperty("photoEvidence").GetProperty("stages")[0]
                    .GetProperty("registeredCount").GetInt32() == 3
                && json.GetProperty("photoEvidence").GetProperty("stages")[0]
                    .GetProperty("missingCount").GetInt32() == 0,
                "historical trip keeps its state, three unclassified photos, and original count-based summary");
        }

        var storedHistoricalPhotos = await ReadPhotosAsync(historical.Id);
        Check(storedHistoricalPhotos.All(photo => photo.EvidenceCode == null),
            "historical photos remain nullable and receive no EvidenceCode backfill");

        var historicalStart = historical.StartDate;
        var historicalEnd = historical.EndDate;
        Check(StatusCode(await StartAsync(historical.Id)) == 409
            && StatusCode(await FinishAsync(historical.Id)) == 409,
            "finalized historical trips cannot be reopened through start or finish");
        var historicalAfterCalls = await ReadTripAsync(historical.Id);
        Check(historicalAfterCalls.Status == "Aprobado"
            && historicalAfterCalls.StartDate == historicalStart
            && historicalAfterCalls.EndDate == historicalEnd,
            "failed attempts to reopen a historical trip leave status and timestamps unchanged");

        var historicalInReview = await CreateTripAsync(null, "Revision", InitialTimestamp, InitialTimestamp.AddDays(1));
        Check(StatusCode(await StartAsync(historicalInReview.Id)) == 409,
            "a historical trip already in review cannot be reopened by the start endpoint");
        var historicalReviewAfterStart = await ReadTripAsync(historicalInReview.Id);
        Check(historicalReviewAfterStart.Status == "Revision"
            && historicalReviewAfterStart.StartDate == InitialTimestamp
            && historicalReviewAfterStart.EndDate == InitialTimestamp.AddDays(1),
            "the blocked start leaves a historical review trip and its timestamps unchanged");

        var legacyInProgress = await CreateTripAsync(null, "EnRuta", InitialTimestamp, null);
        Check(StatusCode(await FinishAsync(legacyInProgress.Id)) == 200,
            "an in-progress historical trip can finish under the original version-1 behavior without coded photos");
        Check((await ReadTripAsync(legacyInProgress.Id)).Status == "Revision",
            "legacy finish retains the original transition to review");

        var legacyPending = await CreateTripAsync(1, "Pendiente", InitialTimestamp, null);
        Check(StatusCode(await StartAsync(legacyPending.Id)) == 200
            && (await ReadTripAsync(legacyPending.Id)).Status == "EnRuta",
            "version-1 start has no new photo-count or EvidenceCode validation");

        var legacyUploadTrip = await CreateTripAsync(1, "Pendiente");
        var legacyUpload = await UploadAsync(legacyUploadTrip.Id, "SALIDA", "not-a-v2-code");
        Check(StatusCode(legacyUpload) == 200
            && ((TripPhoto)((OkObjectResult)legacyUpload).Value!).EvidenceCode == "not-a-v2-code",
            "version-1 upload keeps optional EvidenceCode behavior without the version-2 catalog restrictions");

        var agesaTrip = await CreateTripAsync(2, "Pendiente", InitialTimestamp, null);
        var agesaBeforeCustomsCount = storage.UploadCount;
        Check(StatusCode(await UploadAsync(agesaTrip.Id, "SALIDA", "AGESA_FRONT")) == 409
            && storage.UploadCount == agesaBeforeCustomsCount,
            "version-2 AGESA upload is blocked until the Aduana evidence has been registered");
        Check(StatusCode(await UploadAsync(agesaTrip.Id, "FRONTERA", "ADUANA_ENTRY")) == 200,
            "version-2 Aduana evidence can be registered before AGESA");
        foreach (var code in new[] { "AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE" })
        {
            Check(StatusCode(await UploadAsync(agesaTrip.Id, "SALIDA", code)) == 200,
                $"version-2 SALIDA upload accepts {code}");
        }

        var uploadCallsBeforeInvalid = storage.UploadCount;
        var duplicateAgesa = await UploadAsync(agesaTrip.Id, "SALIDA", "AGESA_FRONT");
        Check(StatusCode(duplicateAgesa) == 409 && storage.UploadCount == uploadCallsBeforeInvalid,
            "duplicate SALIDA code is rejected before the file reaches storage");
        var invalidCode = await UploadAsync(agesaTrip.Id, "SALIDA", "AGESA_UNKNOWN");
        Check(StatusCode(invalidCode) == 400 && storage.UploadCount == uploadCallsBeforeInvalid,
            "unknown version-2 evidence code is rejected before upload");
        var wrongStageCode = await UploadAsync(agesaTrip.Id, "SALIDA", "NOVELIS_FRONT");
        Check(StatusCode(wrongStageCode) == 400 && storage.UploadCount == uploadCallsBeforeInvalid,
            "NOVELIS evidence cannot be registered in SALIDA");
        var missingCode = await UploadAsync(agesaTrip.Id, "SALIDA", null);
        Check(StatusCode(missingCode) == 400 && storage.UploadCount == uploadCallsBeforeInvalid,
            "version-2 SALIDA requires a non-empty EvidenceCode");
        var absentTripUpload = await UploadAsync(int.MaxValue, "SALIDA", "AGESA_FRONT");
        Check(StatusCode(absentTripUpload) == 403 && storage.UploadCount == uploadCallsBeforeInvalid,
            "an unassigned driver cannot distinguish a nonexistent trip and never reaches storage upload");

        var fronteraUpload = await UploadAsync(agesaTrip.Id, "FRONTERA", "NOVELIS_RECEIPT");
        Check(StatusCode(fronteraUpload) == 400,
            "version-2 FRONTERA accepts only the Aduana evidence code");
        await using (var context = NewContext())
        {
            context.TripEvents.Add(new TripEvent
            {
                TripId = agesaTrip.Id,
                Reason = "Pausa",
                Observation = "Evento de prueba",
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        var failedStart = await StartAsync(agesaTrip.Id);
        Check(StatusCode(failedStart) == 409
            && Payload(failedStart).GetProperty("missingEvidenceCodes").EnumerateArray()
                .Select(code => code.GetString()).SequenceEqual(new[] { "AGESA_SEAL" }),
            "incomplete version-2 start identifies the missing AGESA_SEAL code, ignoring FRONTERA and events");
        var tripAfterFailedStart = await ReadTripAsync(agesaTrip.Id);
        Check(tripAfterFailedStart.Status == "Pendiente"
            && tripAfterFailedStart.StartDate == InitialTimestamp,
            "failed version-2 start preserves status and StartDate");
        await using (var context = NewContext())
        {
            var detailResult = await NewTripsController(context).GetTripById(agesaTrip.Id);
            var evidence = Payload(detailResult).GetProperty("photoEvidence").GetProperty("stages")
                .EnumerateArray().Single(stage => stage.GetProperty("type").GetString() == "SALIDA");
            Check(evidence.GetProperty("missingCount").GetInt32() == 1
                && evidence.GetProperty("missingEvidenceCodes").EnumerateArray()
                    .Select(code => code.GetString()).SequenceEqual(new[] { "AGESA_SEAL" }),
                "trip response exposes the remaining V2 evidence and count for the frontend");
        }

        Check(StatusCode(await UploadAsync(agesaTrip.Id, "SALIDA", "AGESA_SEAL")) == 200,
            "the fourth required AGESA evidence registers successfully");
        Check(StatusCode(await StartAsync(agesaTrip.Id)) == 200,
            "version-2 start succeeds with all four distinct AGESA evidence codes");
        var startedAgesa = await ReadTripAsync(agesaTrip.Id);
        Check(startedAgesa.Status == "EnRuta" && startedAgesa.StartDate > InitialTimestamp,
            "successful V2 start updates status and StartDate only after validation");

        await using (var context = NewContext())
        {
            var photoController = new TripPhotosController(
                context,
                storage,
                new TripMutationCoordinator(context),
                new TripAccessService(context));
            SetPrincipal(photoController, checkDriver);
            var photosResult = (OkObjectResult)await photoController.GetPhotosByTrip(agesaTrip.Id);
            var photos = (List<TripPhoto>)photosResult.Value!;
            var responsePhoto = JsonSerializer.SerializeToElement(photos[0], WebJson);
            Check(responsePhoto.TryGetProperty("evidenceCode", out _)
                && responsePhoto.TryGetProperty("createdAt", out _)
                && responsePhoto.TryGetProperty("type", out _),
                "photo listing preserves its array contract and includes EvidenceCode, Type, and upload CreatedAt");

            var eventController = new TripEventsController(
                context,
                new Cloudinary(new Account("test", "test", "test")),
                new TripAccessService(context),
                NullLogger<TripEventsController>.Instance);
            SetPrincipal(eventController, checkDriver);
            var eventsResponse = (OkObjectResult)await eventController.GetEvents(agesaTrip.Id);
            Check(((IEnumerable<TripEvent>)eventsResponse.Value!).Count() == 1,
                "trip events continue to be retrievable and do not enter photo evidence counts");

            var detail = (OkObjectResult)await NewTripsController(context).GetTripById(agesaTrip.Id);
            var detailJson = JsonSerializer.SerializeToElement(detail.Value, WebJson);
            var salidaRequirements = detailJson.GetProperty("photoRequirements").GetProperty("stages")
                .EnumerateArray().Single(stage => stage.GetProperty("type").GetString() == "SALIDA");
            var salidaEvidence = detailJson.GetProperty("photoEvidence").GetProperty("stages")
                .EnumerateArray().Single(stage => stage.GetProperty("type").GetString() == "SALIDA");
            Check(detailJson.GetProperty("photoRequirementVersion").GetInt32() == 2
                && salidaRequirements.GetProperty("requiredCount").GetInt32() == 4
                && salidaEvidence.GetProperty("registeredEvidenceCodes").GetArrayLength() == 4
                && salidaEvidence.GetProperty("missingCount").GetInt32() == 0,
                "trip detail adds version, required stages, and registered evidence without removing existing properties");
        }

        var novelisTrip = await CreateTripAsync(2, "EnRuta", InitialTimestamp, InitialTimestamp);
        await AddPhotosAsync(novelisTrip,
            ("SALIDA", "AGESA_FRONT"),
            ("SALIDA", "AGESA_REAR"),
            ("SALIDA", "AGESA_SIDE"),
            ("SALIDA", "AGESA_SEAL"),
            ("FRONTERA", "ADUANA_ENTRY"));
        foreach (var code in new[] { "NOVELIS_FRONT", "NOVELIS_REAR", "NOVELIS_SEAL", "NOVELIS_OPEN_SIDE" })
        {
            Check(StatusCode(await UploadAsync(novelisTrip.Id, "LLEGADA", code)) == 200,
                $"version-2 LLEGADA upload accepts {code}");
        }

        var novelisCallsBeforeInvalid = storage.UploadCount;
        Check(StatusCode(await UploadAsync(novelisTrip.Id, "LLEGADA", "NOVELIS_FRONT")) == 409
            && storage.UploadCount == novelisCallsBeforeInvalid,
            "duplicate LLEGADA code is rejected before storage upload");
        Check(StatusCode(await UploadAsync(novelisTrip.Id, "LLEGADA", "NOVELIS_UNKNOWN")) == 400
            && storage.UploadCount == novelisCallsBeforeInvalid,
            "unknown NOVELIS code is rejected before storage upload");
        Check(StatusCode(await UploadAsync(novelisTrip.Id, "LLEGADA", "AGESA_FRONT")) == 400
            && storage.UploadCount == novelisCallsBeforeInvalid,
            "AGESA evidence cannot be registered in LLEGADA");

        var failedFinish = await FinishAsync(novelisTrip.Id);
        Check(StatusCode(failedFinish) == 409
            && Payload(failedFinish).GetProperty("missingEvidenceCodes").EnumerateArray()
                .Select(code => code.GetString()).SequenceEqual(new[] { "NOVELIS_RECEIPT" }),
            "incomplete version-2 finish identifies NOVELIS_RECEIPT despite five SALIDA/FRONTERA photos");
        var tripAfterFailedFinish = await ReadTripAsync(novelisTrip.Id);
        Check(tripAfterFailedFinish.Status == "EnRuta"
            && tripAfterFailedFinish.EndDate == InitialTimestamp,
            "failed version-2 finish preserves status and EndDate");

        Check(StatusCode(await UploadAsync(novelisTrip.Id, "LLEGADA", "NOVELIS_RECEIPT")) == 200,
            "the fifth required NOVELIS evidence registers successfully");
        Check(StatusCode(await FinishAsync(novelisTrip.Id)) == 200,
            "version-2 finish succeeds when all five NOVELIS codes are present");
        var finishedNovelis = await ReadTripAsync(novelisTrip.Id);
        Check(finishedNovelis.Status == "Revision" && finishedNovelis.EndDate > InitialTimestamp,
            "successful V2 finish enters the original review state and records EndDate");
        Check(StatusCode(await StartAsync(novelisTrip.Id)) == 409
            && (await ReadTripAsync(novelisTrip.Id)).Status == "Revision",
            "a completed V2 trip in review cannot be reopened by the start endpoint");

        var novelisPhotoBeforeReplace = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.EvidenceCode == "NOVELIS_FRONT");
        var replacement = await ReplaceAsync(
            novelisPhotoBeforeReplace.Id,
            new byte[] { 8, 7, 6, 5 });

        var replacedPhoto = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.Id == novelisPhotoBeforeReplace.Id);
        var replacementJson = Payload(replacement);
        Check(StatusCode(replacement) == 200
            && replacedPhoto.Id == novelisPhotoBeforeReplace.Id
            && replacedPhoto.TripId == novelisPhotoBeforeReplace.TripId
            && replacedPhoto.Type == novelisPhotoBeforeReplace.Type
            && replacedPhoto.EvidenceCode == novelisPhotoBeforeReplace.EvidenceCode
            && replacedPhoto.CreatedAt > novelisPhotoBeforeReplace.CreatedAt,
            "replacement retains photo identity, trip, type, and EvidenceCode while advancing CreatedAt");
        Check(replacementJson.GetProperty("evidenceCode").GetString() == "NOVELIS_FRONT"
            && replacementJson.GetProperty("createdAt").GetDateTime() == replacedPhoto.CreatedAt
            && replacementJson.GetProperty("url").GetString() == replacedPhoto.Url
            && replacementJson.GetProperty("id").GetInt32() == novelisPhotoBeforeReplace.Id
            && replacementJson.GetProperty("tripId").GetInt32() == novelisTrip.Id
            && replacementJson.GetProperty("type").GetString() == "LLEGADA"
            && replacementJson.GetProperty("message").GetString() == "Foto corregida"
            && storage.ContainsUrl(replacedPhoto.Url),
            "replacement persists the new URL and keeps the existing JSON response contract");
        Check(storage.Events.TakeLast(2).SequenceEqual(new[]
            {
                $"upload:{replacedPhoto.Url}",
                $"delete-url:{novelisPhotoBeforeReplace.Url}"
            }),
            "replacement uploads the independent asset before cleaning the old URL after persistence");

        var historicalPhotosBeforeReplace = await ReadPhotosAsync(historical.Id);
        var historicalTarget = historicalPhotosBeforeReplace[0];
        var historicalReplace = await ReplaceAsync(historicalTarget.Id, new byte[] { 3, 3, 3, 3 });
        var historicalPhotosAfterReplace = await ReadPhotosAsync(historical.Id);
        var historicalAfterReplace = await ReadTripAsync(historical.Id);
        Check(StatusCode(historicalReplace) == 200
            && historicalPhotosAfterReplace.Count == historicalPhotosBeforeReplace.Count
            && historicalPhotosAfterReplace.Single(photo => photo.Id == historicalTarget.Id).Url
                != historicalTarget.Url
            && historicalPhotosAfterReplace.Where(photo => photo.Id != historicalTarget.Id)
                .All(photo => historicalPhotosBeforeReplace.Single(before => before.Id == photo.Id).Url == photo.Url)
            && historicalPhotosAfterReplace.Single(photo => photo.Id == historicalTarget.Id).EvidenceCode is null,
            "authorized manual replacement changes only the selected historical V1 photo without adding evidence");
        Check(historicalAfterReplace.Status == "Aprobado"
            && historicalAfterReplace.StartDate == InitialTimestamp
            && historicalAfterReplace.EndDate == InitialTimestamp.AddDays(1),
            "manual replacement preserves the historical trip state and timestamps");

        var legacyPhoto = (await ReadPhotosAsync(legacyUploadTrip.Id)).Single();
        var legacyReplace = await ReplaceAsync(legacyPhoto.Id, new byte[] { 6, 6, 6 });
        var replacedLegacyPhoto = (await ReadPhotosAsync(legacyUploadTrip.Id)).Single();
        Check(StatusCode(legacyReplace) == 200
            && replacedLegacyPhoto.Id == legacyPhoto.Id
            && replacedLegacyPhoto.TripId == legacyPhoto.TripId
            && replacedLegacyPhoto.Type == legacyPhoto.Type
            && replacedLegacyPhoto.EvidenceCode == "not-a-v2-code"
            && (await ReadTripAsync(legacyUploadTrip.Id)).Status == "Pendiente",
            "version-1 replacement preserves its original optional code and trip status");

        var failedUploadPhotoBefore = await ReadPhotosAsync(novelisTrip.Id);
        var failedUploadTarget = failedUploadPhotoBefore.Single(photo => photo.Id == novelisPhotoBeforeReplace.Id);
        storage.FailNextUpload();
        var failedCloudUpload = await ReplaceAsync(failedUploadTarget.Id, new byte[] { 1, 1, 1 });
        var afterFailedCloudUpload = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.Id == failedUploadTarget.Id);
        Check(StatusCode(failedCloudUpload) == 500
            && afterFailedCloudUpload.Url == failedUploadTarget.Url
            && afterFailedCloudUpload.CreatedAt == failedUploadTarget.CreatedAt
            && afterFailedCloudUpload.EvidenceCode == failedUploadTarget.EvidenceCode
            && storage.ContainsUrl(failedUploadTarget.Url),
            "failed storage upload leaves the original URL, CreatedAt, EvidenceCode, and asset intact");

        var cleanupCountBeforeDbFailure = storage.UploadedCleanupCount;
        var storedUrlsBeforeDbFailure = storage.StoredUrls.ToHashSet(StringComparer.Ordinal);
        var failedDatabaseUpdate = await ReplaceAsync(
            failedUploadTarget.Id,
            new byte[] { 2, 2, 2 },
            failDatabaseSave: true);
        var afterFailedDatabaseUpdate = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.Id == failedUploadTarget.Id);
        Check(StatusCode(failedDatabaseUpdate) == 500
            && afterFailedDatabaseUpdate.Url == failedUploadTarget.Url
            && afterFailedDatabaseUpdate.CreatedAt == failedUploadTarget.CreatedAt
            && afterFailedDatabaseUpdate.EvidenceCode == failedUploadTarget.EvidenceCode
            && storage.ContainsUrl(failedUploadTarget.Url)
            && storage.UploadedCleanupCount == cleanupCountBeforeDbFailure + 1
            && storage.StoredUrls.ToHashSet(StringComparer.Ordinal).SetEquals(storedUrlsBeforeDbFailure),
            "database failure rolls back the photo row and cleans the unreferenced replacement asset");

        var storedUrlsBeforeCleanupFailure = storage.StoredUrls.ToHashSet(StringComparer.Ordinal);
        storage.FailNextUploadedCleanup();
        var failedCleanupAfterDatabaseError = await ReplaceAsync(
            failedUploadTarget.Id,
            new byte[] { 7, 7, 7 },
            failDatabaseSave: true);
        var afterCleanupFailure = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.Id == failedUploadTarget.Id);
        var simulatedOrphans = storage.StoredUrls
            .Except(storedUrlsBeforeCleanupFailure, StringComparer.Ordinal)
            .ToArray();
        Check(StatusCode(failedCleanupAfterDatabaseError) == 500
            && afterCleanupFailure.Url == failedUploadTarget.Url
            && afterCleanupFailure.CreatedAt == failedUploadTarget.CreatedAt
            && simulatedOrphans.Length == 1
            && simulatedOrphans[0] != afterCleanupFailure.Url,
            "failed orphan cleanup is reported while the original database row and image remain intact");
        storage.RemoveTestAsset(simulatedOrphans.Single());

        var storedUrlsBeforeRace = storage.StoredUrls.ToHashSet(StringComparer.Ordinal);
        var replacementRace = await Task.WhenAll(
            ReplaceAsync(failedUploadTarget.Id, new byte[] { 4, 4, 4 }),
            ReplaceAsync(failedUploadTarget.Id, new byte[] { 5, 5, 5 }));
        var afterReplacementRace = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.Id == failedUploadTarget.Id);
        Check(replacementRace.All(result => StatusCode(result) == 200)
            && afterReplacementRace.Id == failedUploadTarget.Id
            && afterReplacementRace.TripId == failedUploadTarget.TripId
            && afterReplacementRace.Type == failedUploadTarget.Type
            && afterReplacementRace.EvidenceCode == failedUploadTarget.EvidenceCode,
            "concurrent replacements serialize and preserve photo identity and classification");
        Check(storage.StoredUrls.Contains(afterReplacementRace.Url)
            && !storage.StoredUrls.Contains(failedUploadTarget.Url)
            && storage.StoredUrls.Except(storedUrlsBeforeRace, StringComparer.Ordinal)
                .SequenceEqual(new[] { afterReplacementRace.Url }),
            "concurrent replacements retain only the final referenced test asset");

        await using (var context = NewContext())
        {
            var listResponse = await NewTripsController(context).GetTrips(null, null, null, null, null, 1, 100);
            var listJson = JsonSerializer.SerializeToElement(((OkObjectResult)listResponse).Value, WebJson);
            var items = listJson.GetProperty("items");
            Check(listJson.TryGetProperty("totalItems", out _)
                && listJson.TryGetProperty("totalPages", out _)
                && listJson.TryGetProperty("currentPage", out _)
                && items.EnumerateArray().Any(item => item.GetProperty("id").GetInt32() == agesaTrip.Id
                    && item.TryGetProperty("photoEvidence", out _)),
                "paginated trip API preserves its envelope and adds the evidence summary");
            var legacyItem = items.EnumerateArray()
                .Single(item => item.GetProperty("id").GetInt32() == historical.Id);
            Check(legacyItem.GetProperty("status").GetString() == "Aprobado"
                && legacyItem.GetProperty("photoRequirementVersion").ValueKind == JsonValueKind.Null
                && legacyItem.GetProperty("photoRequirements").GetProperty("stages")[0]
                    .GetProperty("requiredCount").GetInt32() == 3
                && legacyItem.GetProperty("photoEvidence").GetProperty("stages")[0]
                    .GetProperty("photoCount").GetInt32() == 3,
                "version-1 paginated response keeps its original status and 3-photo contract");
        }

        var operationUser = new User
        {
            Username = $"ops-{testUserSuffix}",
            Password = "verification-only",
            Name = "Operations verification",
            Role = "Operaciones"
        };
        var driverUser = new User
        {
            Username = $"driver-{testUserSuffix}",
            Password = "verification-only",
            Name = "Driver verification",
            Role = "Conductor"
        };
        await using (var context = NewContext())
        {
            context.Users.AddRange(operationUser, driverUser);
            await context.SaveChangesAsync();
        }

        await using (var context = NewContext())
        {
            Check(StatusCode(await NewTripsController(context, operationUser).ApproveTrip(novelisTrip.Id)) == 200,
                "existing approve transition remains unchanged after successful V2 finish");
        }

        var photoToDelete = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.EvidenceCode == "NOVELIS_REAR");
        await using (var context = NewContext())
        {
            var controller = new TripPhotosController(
                context,
                storage,
                new TripMutationCoordinator(context),
                new TripAccessService(context));
            SetPrincipal(controller, driverUser);
            var forbiddenDelete = await controller.DeletePhoto(
                photoToDelete.Id,
                new DeleteTripPhotoDto { Username = driverUser.Username });
            Check(forbiddenDelete is ForbidResult,
                "existing delete permission still forbids driver-role users");
        }

        var deletesBefore = storage.DeleteCount;
        await using (var context = NewContext())
        {
            var controller = new TripPhotosController(
                context,
                storage,
                new TripMutationCoordinator(context),
                new TripAccessService(context));
            SetPrincipal(controller, operationUser);
            Check(StatusCode(await controller.DeletePhoto(
                photoToDelete.Id,
                new DeleteTripPhotoDto { Username = operationUser.Username })) == 200,
                "an existing Operations user can delete a photo through the authorized endpoint");
        }

        var photosAfterDelete = await ReadPhotosAsync(novelisTrip.Id);
        var tripAfterDelete = await ReadTripAsync(novelisTrip.Id);
        Check(storage.DeleteCount == deletesBefore + 1
            && photosAfterDelete.Count(photo => photo.Type == "LLEGADA") == 4
            && photosAfterDelete.All(photo => photo.EvidenceCode != "NOVELIS_REAR")
            && photosAfterDelete.Any(photo => photo.EvidenceCode == "NOVELIS_FRONT")
            && tripAfterDelete.Status == "Aprobado"
            && tripAfterDelete.EndDate == finishedNovelis.EndDate,
            "authorized deletion removes only its photo and leaves the approved trip state and dates unchanged");
        Check(PhotoRequirementCatalog.Summarize(2, photosAfterDelete).Stages
                .Single(stage => stage.Type == "LLEGADA").MissingEvidenceCodes
                .SequenceEqual(new[] { "NOVELIS_REAR" }),
            "deletion does not reassign remaining codes and reports the removed evidence as missing");
        Check(StatusCode(await StartAsync(novelisTrip.Id)) == 409
            && StatusCode(await FinishAsync(novelisTrip.Id)) == 409,
            "finalized V2 trip cannot be reopened after an authorized evidence deletion");

        var failedDeleteTrip = await CreateTripAsync(
            1,
            "Aprobado",
            InitialTimestamp,
            InitialTimestamp.AddDays(3));
        Check(StatusCode(await UploadAsync(failedDeleteTrip.Id, "SALIDA", null)) == 200,
            "isolated delete rollback setup adds a persistent fake-storage photo");
        var failedDeletePhoto = (await ReadPhotosAsync(failedDeleteTrip.Id)).Single();
        var deleteCallsBeforeDatabaseFailure = storage.DeleteCount;
        var failedDatabaseDelete = await DeletePhotoAsync(
            failedDeletePhoto.Id,
            operationUser.Username,
            failDatabaseSave: true);
        var photoAfterFailedDelete = (await ReadPhotosAsync(failedDeleteTrip.Id)).Single();
        Check(StatusCode(failedDatabaseDelete) == 500
            && photoAfterFailedDelete.Url == failedDeletePhoto.Url
            && photoAfterFailedDelete.CreatedAt == failedDeletePhoto.CreatedAt
            && storage.ContainsUrl(failedDeletePhoto.Url)
            && storage.DeleteCount == deleteCallsBeforeDatabaseFailure,
            "failed PostgreSQL deletion rolls back the row and never deletes its storage asset");

        var approvedV2Photo = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.EvidenceCode == "NOVELIS_FRONT");
        var approvedV2Replace = await ReplaceAsync(approvedV2Photo.Id, new byte[] { 9, 8, 7 });
        var approvedV2AfterReplace = (await ReadPhotosAsync(novelisTrip.Id))
            .Single(photo => photo.Id == approvedV2Photo.Id);
        Check(StatusCode(approvedV2Replace) == 200
            && approvedV2AfterReplace.Id == approvedV2Photo.Id
            && approvedV2AfterReplace.EvidenceCode == "NOVELIS_FRONT"
            && (await ReadTripAsync(novelisTrip.Id)).Status == "Aprobado",
            "manual V2 replacement on an approved trip preserves its evidence code and status");

        var sharedUrlTripA = await CreateTripAsync(1, "Aprobado");
        var sharedUrlTripB = await CreateTripAsync(1, "Pendiente");
        const string sharedPhotoUrl = "https://test.invalid/shared/historic.jpg";
        await using (var context = NewContext())
        {
            context.TripPhotos.AddRange(
                new TripPhoto
                {
                    TripId = sharedUrlTripA.Id,
                    Url = sharedPhotoUrl,
                    Type = "SALIDA",
                    CreatedAt = InitialTimestamp
                },
                new TripPhoto
                {
                    TripId = sharedUrlTripB.Id,
                    Url = sharedPhotoUrl,
                    Type = "SALIDA",
                    CreatedAt = InitialTimestamp
                });
            await context.SaveChangesAsync();
        }

        var sharedPhotoToDelete = (await ReadPhotosAsync(sharedUrlTripA.Id)).Single();
        var deleteCallsBeforeSharedUrl = storage.DeleteCount;
        var sharedDelete = await DeletePhotoAsync(sharedPhotoToDelete.Id, operationUser.Username);
        Check(StatusCode(sharedDelete) == 200
            && storage.DeleteCount == deleteCallsBeforeSharedUrl
            && (await ReadPhotosAsync(sharedUrlTripB.Id)).Single().Url == sharedPhotoUrl,
            "deleting one reference does not remove a storage resource still referenced by another row");

        var transformedUrlTripA = await CreateTripAsync(1, "Aprobado");
        Check(StatusCode(await UploadAsync(transformedUrlTripA.Id, "SALIDA", null)) == 200,
            "isolated transformed-URL setup creates a managed fake-storage asset");
        var transformedUrlPhotoA = (await ReadPhotosAsync(transformedUrlTripA.Id)).Single();
        var transformedUrlTripB = await CreateTripAsync(1, "Pendiente");
        var transformedAlias = transformedUrlPhotoA.Url.Replace(
            "/image/upload/v123/",
            "/image/upload/c_fill,w_300/v123/",
            StringComparison.Ordinal);
        await using (var context = NewContext())
        {
            context.TripPhotos.Add(new TripPhoto
            {
                TripId = transformedUrlTripB.Id,
                Url = transformedAlias,
                Type = transformedUrlPhotoA.Type,
                CreatedAt = InitialTimestamp
            });
            await context.SaveChangesAsync();
        }

        var deleteCallsBeforeTransformedAlias = storage.DeleteCount;
        var transformedAliasDelete = await DeletePhotoAsync(
            transformedUrlPhotoA.Id,
            operationUser.Username);
        Check(StatusCode(transformedAliasDelete) == 200
            && storage.DeleteCount == deleteCallsBeforeTransformedAlias
            && storage.ContainsUrl(transformedUrlPhotoA.Url)
            && (await ReadPhotosAsync(transformedUrlTripB.Id)).Single().Url == transformedAlias,
            "deletion preserves a Cloudinary asset referenced through a second transformed URL");

        var mutationRaceTrip = await CreateTripAsync(
            1,
            "Aprobado",
            InitialTimestamp,
            InitialTimestamp.AddDays(2));
        Check(StatusCode(await UploadAsync(mutationRaceTrip.Id, "SALIDA", null)) == 200,
            "isolated mutation race setup adds the existing version-1 photo");
        var mutationRacePhoto = (await ReadPhotosAsync(mutationRaceTrip.Id)).Single();
        var eventsBeforeDeleteRace = storage.Events.Count;
        var replaceDeleteRace = await Task.WhenAll(
            ReplaceAsync(mutationRacePhoto.Id, new byte[] { 2, 4, 6 }),
            DeletePhotoAsync(mutationRacePhoto.Id, operationUser.Username));
        var mutationRacePhotosAfter = await ReadPhotosAsync(mutationRaceTrip.Id);
        var mutationRaceTripAfter = await ReadTripAsync(mutationRaceTrip.Id);
        Check(StatusCode(replaceDeleteRace[1]) == 200
            && StatusCode(replaceDeleteRace[0]) is 200 or 404
            && mutationRacePhotosAfter.Count == 0
            && mutationRaceTripAfter.Status == "Aprobado"
            && mutationRaceTripAfter.StartDate == InitialTimestamp
            && mutationRaceTripAfter.EndDate == InitialTimestamp.AddDays(2),
            "concurrent replacement and authorized deletion serialize without changing historical trip state");
        var raceUploadedUrls = storage.Events.Skip(eventsBeforeDeleteRace)
            .Where(item => item.StartsWith("upload:", StringComparison.Ordinal))
            .Select(item => item["upload:".Length..])
            .ToArray();
        Check((StatusCode(replaceDeleteRace[0]) == 200 ? raceUploadedUrls.Length == 1 : raceUploadedUrls.Length == 0)
            && raceUploadedUrls.All(url => !storage.ContainsUrl(url)),
            "replacement/deletion race leaves no unreferenced newly uploaded test asset");

        var concurrentTrip = await CreateTripAsync(2, "Pendiente");
        Check(StatusCode(await UploadAsync(concurrentTrip.Id, "FRONTERA", "ADUANA_ENTRY")) == 200,
            "concurrency test fixture registers Aduana before its AGESA race");
        var competingUploads = await Task.WhenAll(
            UploadAsync(concurrentTrip.Id, "SALIDA", "AGESA_FRONT"),
            UploadAsync(concurrentTrip.Id, "SALIDA", "AGESA_FRONT"));
        var concurrentCodes = competingUploads.Select(StatusCode).OrderBy(code => code).ToArray();
        var concurrentStoredPhotos = await ReadPhotosAsync(concurrentTrip.Id);
        Check(concurrentCodes.SequenceEqual(new[] { 200, 409 })
            && concurrentStoredPhotos.Count(photo => photo.EvidenceCode == "AGESA_FRONT") == 1,
            "simultaneous same-code requests serialize on the PostgreSQL trip-row lock and persist one evidence");

        var transitionRaceTrip = await CreateTripAsync(2, "Pendiente", InitialTimestamp, null);
        Check(StatusCode(await UploadAsync(transitionRaceTrip.Id, "FRONTERA", "ADUANA_ENTRY")) == 200,
            "transition race fixture registers Aduana before AGESA evidence");
        foreach (var code in new[] { "AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE" })
        {
            Check(StatusCode(await UploadAsync(transitionRaceTrip.Id, "SALIDA", code)) == 200,
                $"transition race setup accepts {code}");
        }

        var raceResults = await Task.WhenAll(
            UploadAsync(transitionRaceTrip.Id, "SALIDA", "AGESA_SEAL"),
            StartAsync(transitionRaceTrip.Id));
        var sealRaceStatus = StatusCode(raceResults[0]);
        var startRaceStatus = StatusCode(raceResults[1]);
        var raceTripAfter = await ReadTripAsync(transitionRaceTrip.Id);
        var racePhotosAfter = await ReadPhotosAsync(transitionRaceTrip.Id);
        Check(sealRaceStatus == 200
            && (startRaceStatus == 200 || startRaceStatus == 409)
            && racePhotosAfter.Any(photo => photo.EvidenceCode == "AGESA_SEAL")
            && (startRaceStatus == 200
                ? raceTripAfter.Status == "EnRuta"
                : raceTripAfter.Status == "Pendiente" && raceTripAfter.StartDate == InitialTimestamp),
            "concurrent final upload and start are linearized: start succeeds with the code or rejects without changing state");

        Console.WriteLine($"Completed {passed} PostgreSQL controller integration checks against local disposable database {databaseName}.");
        return passed;
    }

    private sealed class FakeTripPhotoStorage : ITripPhotoStorage
    {
        private readonly ConcurrentDictionary<string, TripPhotoStoredAsset> _assets = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _events = new();
        private int _uploadCount;
        private int _deleteCount;
        private int _uploadedCleanupCount;
        private int _failNextUpload;
        private int _failNextUploadedCleanup;

        public int UploadCount => Volatile.Read(ref _uploadCount);
        public int DeleteCount => Volatile.Read(ref _deleteCount);
        public int UploadedCleanupCount => Volatile.Read(ref _uploadedCleanupCount);
        public IReadOnlyCollection<string> StoredUrls => _assets.Values.Select(asset => asset.Url).ToArray();
        public IReadOnlyCollection<string> Events => _events.ToArray();

        public bool ContainsUrl(string url) => _assets.Values.Any(asset => asset.Url == url);

        public string? GetStorageResourceIdentifier(string url)
        {
            var exactAsset = _assets.Values.FirstOrDefault(asset =>
                string.Equals(asset.Url, url, StringComparison.Ordinal));
            if (exactAsset is not null)
            {
                return exactAsset.PublicId;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Host, "test.invalid", StringComparison.Ordinal))
            {
                return null;
            }

            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length < 6
                || segments[0] != "image"
                || segments[1] != "upload")
            {
                return null;
            }

            var versionIndex = Array.FindIndex(segments, 2, segment => segment == "v123");
            if (versionIndex < 2
                || versionIndex + 4 != segments.Length
                || segments[versionIndex + 1] != "trips"
                || segments[versionIndex + 2] != "photos")
            {
                return null;
            }

            var name = Path.GetFileNameWithoutExtension(segments[versionIndex + 3]);
            return string.IsNullOrWhiteSpace(name) ? null : $"trips/photos/{name}";
        }

        public void FailNextUpload() => Interlocked.Exchange(ref _failNextUpload, 1);

        public void FailNextUploadedCleanup() => Interlocked.Exchange(ref _failNextUploadedCleanup, 1);

        public bool RemoveTestAsset(string url)
        {
            var match = _assets.FirstOrDefault(pair => pair.Value.Url == url);
            return match.Key is not null && _assets.TryRemove(match.Key, out _);
        }

        public async Task<TripPhotoStoredAsset?> UploadPhotoAsync(IFormFile file)
        {
            await Task.Delay(75);
            if (Interlocked.Exchange(ref _failNextUpload, 0) == 1)
            {
                throw new InvalidOperationException("Simulated isolated storage upload failure.");
            }

            var number = Interlocked.Increment(ref _uploadCount);
            var asset = new TripPhotoStoredAsset(
                $"https://test.invalid/image/upload/v123/trips/photos/{number}.jpg",
                $"trips/photos/{number}");
            _assets.TryAdd(asset.PublicId, asset);
            _events.Enqueue($"upload:{asset.Url}");
            return asset;
        }

        public Task<PhotoStorageDeleteResult> DeletePhotoAsync(string url)
        {
            Interlocked.Increment(ref _deleteCount);
            _events.Enqueue($"delete-url:{url}");
            var match = _assets.FirstOrDefault(pair => pair.Value.Url == url);
            if (match.Key is null)
            {
                return Task.FromResult(PhotoStorageDeleteResult.NotManaged);
            }

            return Task.FromResult(_assets.TryRemove(match.Key, out _)
                ? PhotoStorageDeleteResult.Deleted
                : PhotoStorageDeleteResult.NotFound);
        }

        public Task<PhotoStorageDeleteResult> DeleteUploadedPhotoAsync(TripPhotoStoredAsset asset)
        {
            Interlocked.Increment(ref _uploadedCleanupCount);
            _events.Enqueue($"delete-upload:{asset.Url}");
            if (Interlocked.Exchange(ref _failNextUploadedCleanup, 0) == 1)
            {
                throw new InvalidOperationException("Simulated isolated storage cleanup failure.");
            }

            if (!_assets.TryGetValue(asset.PublicId, out var stored)
                || !string.Equals(stored.Url, asset.Url, StringComparison.Ordinal))
            {
                return Task.FromResult(PhotoStorageDeleteResult.NotManaged);
            }

            return Task.FromResult(_assets.TryRemove(asset.PublicId, out _)
                ? PhotoStorageDeleteResult.Deleted
                : PhotoStorageDeleteResult.NotFound);
        }
    }

    private sealed class FailOnceSaveChangesInterceptor : SaveChangesInterceptor
    {
        private int _shouldFail = 1;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _shouldFail, 0) == 1)
            {
                throw new DbUpdateException("Simulated isolated PostgreSQL persistence failure.");
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T> where T : class
    {
        public StaticOptionsMonitor(T value) => CurrentValue = value;

        public T CurrentValue { get; }

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

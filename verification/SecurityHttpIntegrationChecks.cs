using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

[assembly: WebApplicationFactoryContentRootAttribute(
    "Control de viajes, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null",
    "../../../../",
    "Control de viajes.csproj",
    "1")]

public static class SecurityHttpIntegrationChecks
{
    private const string TestIssuer = "https://verification.invalid/issuer";
    private const string TestAudience = "https://verification.invalid/frontend";
    private const string TestSigningKey = "synthetic-only-test-key-at-least-32-bytes-long";

    public static async Task<int> RunAsync(string connectionString)
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        if (!(string.Equals(connection.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
              || string.Equals(connection.Host, "localhost", StringComparison.OrdinalIgnoreCase)
              || string.Equals(connection.Host, "::1", StringComparison.OrdinalIgnoreCase))
            || !(connection.Database ?? string.Empty).StartsWith("photo_requirements_phase4_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("HTTP security checks require the same local disposable verification database.");
        }

        var storage = new CountingTripPhotoStorage();
        SetSyntheticEnvironment(connection.ConnectionString);
        var applicationRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        using var factory = new SecurityWebApplicationFactory().WithWebHostBuilder(webBuilder =>
        {
            webBuilder.UseEnvironment("Testing");
            webBuilder.UseContentRoot(applicationRoot);
            webBuilder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddConsole();
                logging.SetMinimumLevel(LogLevel.Warning);
            });
            webBuilder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITripPhotoStorage>();
                services.AddSingleton<ITripPhotoStorage>(storage);
            });
        });

        using var anonymous = factory.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var admin = MakeUser($"http-admin-{suffix}", "Admin user", "Admin", "admin-pass");
        var operations = MakeUser($"http-ops-{suffix}", "Operations user", "Operaciones", "ops-pass");
        var driverA = MakeUser($"http-driver-a-{suffix}", $"Driver A {suffix}", "Conductor", $"carnet-a-{suffix}");
        var driverB = MakeUser($"http-driver-b-{suffix}", $"Driver B {suffix}", "Conductor", $"carnet-b-{suffix}");
        var unsupported = MakeUser($"http-unknown-{suffix}", "Unsupported user", "Auditor", "invalid-role-pass");

        int ownTripId;
        int otherTripId;
        int ownPhotoId;
        int otherPhotoId;
        int adminTripId;
        int opsTripId;
        int opsTruckId;
        int opsTrailerId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Users.AddRange(admin, operations, driverA, driverB, unsupported);
            var ownTractor = new Truck { Placa = $"HTA{suffix}", Tipo = "Tracto", Estado = "EnUso" };
            var ownTrailer = new Truck { Placa = $"HSA{suffix}", Tipo = "Semiremolque", Estado = "EnUso" };
            var otherTractor = new Truck { Placa = $"HTB{suffix}", Tipo = "Tracto", Estado = "EnUso" };
            var otherTrailer = new Truck { Placa = $"HSB{suffix}", Tipo = "Semiremolque", Estado = "EnUso" };
            var adminTractor = new Truck { Placa = $"HTC{suffix}", Tipo = "Tracto", Estado = "Disponible" };
            var adminTrailer = new Truck { Placa = $"HSC{suffix}", Tipo = "Semiremolque", Estado = "Disponible" };
            var opsTruck = new Truck { Placa = $"HTD{suffix}", Tipo = "Tracto", Estado = "Disponible" };
            var opsTrailer = new Truck { Placa = $"HSD{suffix}", Tipo = "Semiremolque", Estado = "Disponible" };
            db.Trucks.AddRange(ownTractor, ownTrailer, otherTractor, otherTrailer, adminTractor, adminTrailer, opsTruck, opsTrailer);
            await db.SaveChangesAsync();

            var seededOwnTrip = MakeTrip(91000001, driverA.Name, ownTractor.Id, ownTrailer.Id, "Pendiente", null);
            var otherTrip = MakeTrip(91000002, driverB.Name, otherTractor.Id, otherTrailer.Id, "Aprobado", null);
            var adminTrip = MakeTrip(91000003, driverA.Name, adminTractor.Id, adminTrailer.Id, "Pendiente", null);
            var opsTrip = MakeTrip(91000004, driverA.Name, adminTractor.Id, adminTrailer.Id, "Revision", null);
            db.Trips.AddRange(seededOwnTrip, otherTrip, adminTrip, opsTrip);
            await db.SaveChangesAsync();

            var ownPhoto = MakePhoto(seededOwnTrip.Id, "https://history.invalid/own.jpg", null);
            var otherPhoto = MakePhoto(otherTrip.Id, "https://history.invalid/other.jpg", null);
            db.TripPhotos.AddRange(ownPhoto, otherPhoto);
            await db.SaveChangesAsync();

            ownTripId = seededOwnTrip.Id;
            otherTripId = otherTrip.Id;
            ownPhotoId = ownPhoto.Id;
            otherPhotoId = otherPhoto.Id;
            adminTripId = adminTrip.Id;
            opsTripId = opsTrip.Id;
            opsTruckId = opsTruck.Id;
            opsTrailerId = opsTrailer.Id;
        }

        var passed = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"FAIL: {name}");
            passed++;
            Console.WriteLine($"PASS: HTTP security: {name}");
        }

        async Task<(HttpClient Client, string Token, JsonDocument Payload)> LoginAsync(string path, object body)
        {
            var response = await anonymous.PostAsJsonAsync(path, body);
            var json = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidOperationException($"Synthetic login failed with HTTP {(int)response.StatusCode}.");
            var payload = JsonDocument.Parse(json);
            var token = payload.RootElement.GetProperty("token").GetString();
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Successful synthetic login had no JWT.");
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return (client, token, payload);
        }

        var adminSession = await LoginAsync("/api/Auth/login", new { username = admin.Username, password = admin.Password });
        var operationsSession = await LoginAsync("/api/Auth/login", new { username = operations.Username, password = operations.Password });
        var driverSession = await LoginAsync("/api/Auth/login-driver", new { carnet = driverA.Password });
        var otherDriverSession = await LoginAsync("/api/Auth/login-driver", new { carnet = driverB.Password });
        using var adminClient = adminSession.Client;
        using var operationsClient = operationsSession.Client;
        using var driverClient = driverSession.Client;
        using var otherDriverClient = otherDriverSession.Client;
        Check(ReadRole(adminSession.Payload) == "Admin"
            && ReadRole(operationsSession.Payload) == "Operaciones"
            && ReadRole(driverSession.Payload) == "Conductor"
            && ReadRole(otherDriverSession.Payload) == "Conductor"
            && adminSession.Payload.RootElement.TryGetProperty("id", out _)
            && adminSession.Payload.RootElement.TryGetProperty("name", out _)
            && adminSession.Payload.RootElement.TryGetProperty("username", out _),
            "all existing roles receive compatible login fields and real signed JWTs");

        var invalidCredentials = await anonymous.PostAsJsonAsync("/api/Auth/login", new { username = admin.Username, password = "wrong" });
        var unknownCredentials = await anonymous.PostAsJsonAsync("/api/Auth/login", new { username = $"absent-{suffix}", password = "wrong" });
        Check(invalidCredentials.StatusCode == HttpStatusCode.Unauthorized
            && unknownCredentials.StatusCode == invalidCredentials.StatusCode
            && await invalidCredentials.Content.ReadAsStringAsync() == await unknownCredentials.Content.ReadAsStringAsync(),
            "invalid and unknown account credentials return the same generic response");
        var unsupportedLogin = await anonymous.PostAsJsonAsync("/api/Auth/login", new { username = unsupported.Username, password = unsupported.Password });
        Check(unsupportedLogin.StatusCode == HttpStatusCode.Unauthorized,
            "users with unsupported roles cannot obtain tokens");

        var limiterIdentity = $"limiter-{suffix}";
        var limitedStatuses = new List<HttpStatusCode>();
        for (var index = 0; index < 5; index++)
        {
            var response = await anonymous.PostAsJsonAsync("/api/Auth/login", new { username = limiterIdentity, password = "wrong" });
            limitedStatuses.Add(response.StatusCode);
        }
        var blockedResponse = await anonymous.PostAsJsonAsync("/api/Auth/login", new { username = limiterIdentity, password = "wrong" });
        Check(limitedStatuses.All(code => code == HttpStatusCode.Unauthorized)
            && blockedResponse.StatusCode == HttpStatusCode.TooManyRequests,
            "per-identity throttling limits repeated attempts without relying only on shared IP identity");

        var noToken = await anonymous.GetAsync($"/api/TripPhotos/{ownTripId}");
        using var fakeTokenClient = factory.CreateClient();
        fakeTokenClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "fake-jwt-token");
        var fakeToken = await fakeTokenClient.GetAsync($"/api/TripPhotos/{ownTripId}");
        var alteredTokenClient = factory.CreateClient();
        alteredTokenClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminSession.Token[..(adminSession.Token.LastIndexOf('.') + 1)] + "invalid-signature");
        var alteredToken = await alteredTokenClient.GetAsync($"/api/Trips/{ownTripId}");
        Check(noToken.StatusCode == HttpStatusCode.Unauthorized
            && fakeToken.StatusCode == HttpStatusCode.Unauthorized
            && alteredToken.StatusCode == HttpStatusCode.Unauthorized,
            "missing, legacy fake, and altered bearer tokens are rejected by HTTP middleware");

        using var expiredClient = factory.CreateClient();
        expiredClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MakeToken(TestSigningKey, TestIssuer, TestAudience, DateTime.UtcNow.AddMinutes(-2)));
        var expired = await expiredClient.GetAsync($"/api/Trips/{ownTripId}");
        var badSignatureClient = factory.CreateClient();
        badSignatureClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MakeToken("other-synthetic-signing-key-at-least-32-bytes", TestIssuer, TestAudience, DateTime.UtcNow.AddMinutes(10)));
        var badSignature = await badSignatureClient.GetAsync($"/api/Trips/{ownTripId}");
        var badIssuerClient = factory.CreateClient();
        badIssuerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MakeToken(TestSigningKey, "https://wrong.invalid", TestAudience, DateTime.UtcNow.AddMinutes(10)));
        var badIssuer = await badIssuerClient.GetAsync($"/api/Trips/{ownTripId}");
        var badAudienceClient = factory.CreateClient();
        badAudienceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MakeToken(TestSigningKey, TestIssuer, "https://wrong.invalid", DateTime.UtcNow.AddMinutes(10)));
        var badAudience = await badAudienceClient.GetAsync($"/api/Trips/{ownTripId}");
        Check(expired.StatusCode == HttpStatusCode.Unauthorized
            && badSignature.StatusCode == HttpStatusCode.Unauthorized
            && badIssuer.StatusCode == HttpStatusCode.Unauthorized
            && badAudience.StatusCode == HttpStatusCode.Unauthorized,
            "expired, wrongly signed, wrong-issuer, and wrong-audience JWTs are rejected");

        var ownTrip = await driverClient.GetAsync($"/api/Trips/{ownTripId}");
        var ownPhotos = await driverClient.GetAsync($"/api/TripPhotos/{ownTripId}");
        var pathSpoof = await driverClient.GetAsync($"/api/Trips/driver/{Uri.EscapeDataString(driverB.Name)}");
        var pathPayload = await pathSpoof.Content.ReadAsStringAsync();
        Check(ownTrip.StatusCode == HttpStatusCode.OK
            && ownPhotos.StatusCode == HttpStatusCode.OK
            && (await otherDriverClient.GetAsync($"/api/Trips/{otherTripId}")).StatusCode == HttpStatusCode.OK
            && pathSpoof.StatusCode == HttpStatusCode.OK
            && pathPayload.Contains(driverA.Name, StringComparison.Ordinal)
            && !pathPayload.Contains(driverB.Name, StringComparison.Ordinal),
            "driver reads own trip and route-name spoofing still returns only the authenticated driver's trips");

        var startOwn = await driverClient.PutAsync($"/api/Trips/{ownTripId}/start", null);
        var finishOwn = await driverClient.PutAsync($"/api/Trips/{ownTripId}/finish", null);
        var ownTripAfterTransitions = await ReadTripAsync(factory, ownTripId);
        var ownTransitionPhotos = await ReadPhotoCountAsync(factory, ownTripId);
        Check(startOwn.StatusCode == HttpStatusCode.OK
            && finishOwn.StatusCode == HttpStatusCode.OK
            && ownTripAfterTransitions.Status == "Revision"
            && ownTripAfterTransitions.PhotoRequirementVersion is null
            && ownTransitionPhotos == 1,
            "assigned driver can start and finish an existing null-version trip without changing its photo evidence");

        var storageUploadsBeforeDenied = storage.UploadCount;
        var storageDeletesBeforeDenied = storage.DeleteCount;
        var foreignTrip = await driverClient.GetAsync($"/api/Trips/{otherTripId}");
        var foreignPhotos = await driverClient.GetAsync($"/api/TripPhotos/{otherTripId}");
        using var foreignUpload = MakePhotoRequest("file", "spoofed-evidence.jpg");
        foreignUpload.Headers.Add("X-Username", operations.Username);
        var foreignUploadResponse = await driverClient.PostAsync($"/api/TripPhotos/{otherTripId}?type=SALIDA", foreignUpload);
        using var foreignReplacement = MakePhotoRequest("file", "replacement.jpg");
        var foreignReplacementResponse = await driverClient.PutAsync($"/api/TripPhotos/update/{otherPhotoId}", foreignReplacement);
        using var spoofedDeleteBody = JsonContent.Create(new { username = operations.Username, role = "Operaciones", name = driverB.Name });
        using var spoofedDeleteRequest = new HttpRequestMessage(HttpMethod.Delete, $"/api/TripPhotos/{otherPhotoId}")
        {
            Content = spoofedDeleteBody
        };
        var driverDeleteSpoof = await driverClient.SendAsync(spoofedDeleteRequest);
        var driverTripMutation = await driverClient.PutAsJsonAsync($"/api/Trips/{otherTripId}/start", new { role = "Operaciones", name = driverB.Name });
        var stateAfterDenied = await ReadTripAsync(factory, otherTripId);
        var photosAfterDenied = await ReadPhotoCountAsync(factory, otherTripId);
        Check(foreignTrip.StatusCode == HttpStatusCode.Forbidden
            && foreignPhotos.StatusCode == HttpStatusCode.Forbidden
            && foreignUploadResponse.StatusCode == HttpStatusCode.Forbidden
            && foreignReplacementResponse.StatusCode == HttpStatusCode.Forbidden
            && driverDeleteSpoof.StatusCode == HttpStatusCode.Forbidden
            && driverTripMutation.StatusCode == HttpStatusCode.Forbidden
            && storage.UploadCount == storageUploadsBeforeDenied
            && storage.DeleteCount == storageDeletesBeforeDenied
            && stateAfterDenied.Status == "Aprobado"
            && photosAfterDenied == 1,
            "foreign-trip reads, uploads, replacement, deletion, and state changes fail before storage/database mutation");

        var driverTrips = await driverClient.GetAsync("/api/Trips");
        var driverUsers = await driverClient.GetAsync("/api/Auth/conductors");
        var driverTrucks = await driverClient.GetAsync("/api/Trucks");
        var adminTrips = await adminClient.GetAsync("/api/Trips");
        var adminTripDetails = await adminClient.GetAsync($"/api/Trips/{otherTripId}");
        var adminCreateTrip = await adminClient.PostAsJsonAsync("/api/Trips", new { driverName = driverA.Name });
        var adminConductors = await adminClient.GetAsync("/api/Auth/conductors");
        var adminCreateTruck = await adminClient.PostAsJsonAsync("/api/Trucks", new { placa = $"X{suffix}", tipo = "Tracto" });
        Check(driverTrips.StatusCode == HttpStatusCode.Forbidden
            && driverUsers.StatusCode == HttpStatusCode.Forbidden
            && driverTrucks.StatusCode == HttpStatusCode.Forbidden
            && adminTrips.StatusCode == HttpStatusCode.OK
            && adminTripDetails.StatusCode == HttpStatusCode.OK
            && adminCreateTrip.StatusCode == HttpStatusCode.Forbidden
            && adminConductors.StatusCode == HttpStatusCode.Forbidden
            && adminCreateTruck.StatusCode == HttpStatusCode.Forbidden,
            "driver, Admin, and staff endpoints retain the intended least-privilege role matrix");

        var operationsTripList = await operationsClient.GetAsync("/api/Trips");
        var operationsConductors = await operationsClient.GetAsync("/api/Auth/conductors");
        var operationsTruckList = await operationsClient.GetAsync("/api/Trucks");
        var operationsApprove = await operationsClient.PutAsync($"/api/Trips/{opsTripId}/approve", null);
        var operationsCreateDriver = await operationsClient.PostAsJsonAsync("/api/Auth/create-driver", new { fullName = $"New Driver {suffix}", carnet = $"new-carnet-{suffix}" });
        var createdDriverBody = await operationsCreateDriver.Content.ReadAsStringAsync();
        var operationsCreateTruck = await operationsClient.PostAsJsonAsync("/api/Trucks", new { placa = $"HTX{suffix}", tipo = "Tracto" });
        var operationsDeletePhoto = await operationsClient.DeleteAsync($"/api/TripPhotos/{otherPhotoId}");
        var afterAuthorizedDelete = await ReadTripAsync(factory, otherTripId);
        Check(operationsTripList.StatusCode == HttpStatusCode.OK
            && operationsConductors.StatusCode == HttpStatusCode.OK
            && operationsTruckList.StatusCode == HttpStatusCode.OK
            && operationsApprove.StatusCode == HttpStatusCode.OK
            && operationsCreateDriver.StatusCode == HttpStatusCode.OK
            && !createdDriverBody.Contains($"new-carnet-{suffix}", StringComparison.Ordinal)
            && operationsCreateTruck.StatusCode == HttpStatusCode.OK
            && operationsDeletePhoto.StatusCode == HttpStatusCode.OK
            && afterAuthorizedDelete.Status == "Aprobado"
            && afterAuthorizedDelete.EndDate is not null,
            "Operations retains trip, user, unit, approval, and authorized photo-deletion operations without changing historical state");

        var createTripRequest = new
        {
            nro = "92000009",
            origin = "Synthetic origin",
            destination = "Synthetic destination",
            driverName = driverA.Name,
            tractoId = opsTruckId,
            semiremolqueId = opsTrailerId,
            status = "Aprobado",
            photoRequirementVersion = 2
        };
        using var createTripContent = JsonContent.Create(createTripRequest);
        var operationsCreateTrip = await operationsClient.PostAsync("/api/Trips", createTripContent);
        var createdTripJson = JsonDocument.Parse(await operationsCreateTrip.Content.ReadAsStringAsync());
        Check(operationsCreateTrip.StatusCode == HttpStatusCode.OK
            && createdTripJson.RootElement.GetProperty("status").GetString() == "Pendiente"
            && createdTripJson.RootElement.GetProperty("photoRequirementVersion").GetInt32() == 1,
            "Operations can create trips and the server assigns active V1 despite a client-supplied V2 value");

        var adminDeletePhoto = await adminClient.DeleteAsync($"/api/TripPhotos/{ownPhotoId}");
        Check(adminDeletePhoto.StatusCode == HttpStatusCode.OK,
            "Admin retains the existing staff photo-deletion permission");

        var opsUploadCountBefore = storage.UploadCount;
        using var ownUpload = MakePhotoRequest("file", "evidence.jpg");
        ownUpload.Add(new StringContent("AGESA_FRONT"), "evidenceCode");
        var operationsUpload = await operationsClient.PostAsync($"/api/TripPhotos/{adminTripId}?type=SALIDA", ownUpload);
        var uploadedPhoto = JsonDocument.Parse(await operationsUpload.Content.ReadAsStringAsync());
        var uploadedPhotoId = uploadedPhoto.RootElement.GetProperty("id").GetInt32();
        var uploadedAtBeforeReplacement = uploadedPhoto.RootElement.GetProperty("createdAt").GetDateTime();
        using var authorizedReplacement = MakePhotoRequest("file", "authorized-replacement.jpg");
        var operationsReplacement = await operationsClient.PutAsync($"/api/TripPhotos/update/{uploadedPhotoId}", authorizedReplacement);
        var replacementJson = JsonDocument.Parse(await operationsReplacement.Content.ReadAsStringAsync());
        var tripAfterStaffReplacement = await ReadTripAsync(factory, adminTripId);
        Check(operationsUpload.StatusCode == HttpStatusCode.OK
            && operationsReplacement.StatusCode == HttpStatusCode.OK
            && storage.UploadCount == opsUploadCountBefore + 2
            && replacementJson.RootElement.GetProperty("id").GetInt32() == uploadedPhotoId
            && replacementJson.RootElement.GetProperty("tripId").GetInt32() == adminTripId
            && replacementJson.RootElement.GetProperty("type").GetString() == "SALIDA"
            && replacementJson.RootElement.GetProperty("evidenceCode").GetString() == "AGESA_FRONT"
            && replacementJson.RootElement.GetProperty("createdAt").GetDateTime() > uploadedAtBeforeReplacement
            && tripAfterStaffReplacement.Status == "Pendiente",
            "authorized staff upload and replacement preserve photo identity, evidence metadata, and trip state in isolated storage");

        var approvedTripBeforeDelete = await ReadTripAsync(factory, otherTripId);
        var photoCountsBeforeDelete = await ReadPhotoCountAsync(factory, ownTripId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var historicalTrip = await db.Trips.SingleAsync(trip => trip.Id == otherTripId);
            var historicalPhoto = await db.TripPhotos.AsNoTracking().SingleOrDefaultAsync(photo => photo.Id == otherPhotoId);
            Check(historicalTrip.PhotoRequirementVersion is null
                && historicalTrip.Status == approvedTripBeforeDelete.Status
                && historicalTrip.EndDate == approvedTripBeforeDelete.EndDate
                && historicalPhoto is null
                && photoCountsBeforeDelete == 0,
                "authenticated operations preserve nullable historical version and state; only the explicitly authorized photo deletion removes its row");
        }

        Console.WriteLine($"Completed {passed} HTTP authentication and authorization integration checks using local synthetic records only.");
        return passed;
    }

    private static string ReadRole(JsonDocument payload) => payload.RootElement.GetProperty("role").GetString() ?? string.Empty;

    private static void SetSyntheticEnvironment(string testConnectionString)
    {
        var values = new Dictionary<string, string?>
        {
            ["Jwt__Issuer"] = TestIssuer,
            ["Jwt__Audience"] = TestAudience,
            ["Jwt__SigningKey"] = TestSigningKey,
            ["Jwt__LifetimeMinutes"] = "30",
            ["ConnectionStrings__DefaultConnection"] = testConnectionString,
            ["PhotoRequirements__ActiveVersion"] = "1",
            ["Cloudinary__CloudName"] = "verification-only",
            ["Cloudinary__ApiKey"] = "verification-only-key",
            ["Cloudinary__ApiSecret"] = "verification-only-secret",
            ["Cors__AllowedOrigins__0"] = "https://frontend.test.invalid"
        };
        foreach (var value in values)
            Environment.SetEnvironmentVariable(value.Key, value.Value);
    }

    private static User MakeUser(string username, string name, string role, string password) => new()
    {
        Username = username,
        Name = name,
        Role = role,
        Password = password
    };

    private static Trip MakeTrip(int number, string driverName, int tractorId, int trailerId, string status, int? version) => new()
    {
        Nro = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Origin = "Synthetic origin",
        Destination = "Synthetic destination",
        DriverName = driverName,
        TractoId = tractorId,
        SemiremolqueId = trailerId,
        Status = status,
        PhotoRequirementVersion = version,
        CreatedAt = DateTime.UtcNow,
        StartDate = DateTime.UtcNow,
        EndDate = status == "Aprobado" ? DateTime.UtcNow : null
    };

    private static TripPhoto MakePhoto(int tripId, string url, string? evidenceCode) => new()
    {
        TripId = tripId,
        Url = url,
        Type = "SALIDA",
        EvidenceCode = evidenceCode,
        CreatedAt = new DateTime(2024, 1, 5, 8, 0, 0, DateTimeKind.Utc)
    };

    private static MultipartFormDataContent MakePhotoRequest(string fieldName, string fileName)
    {
        var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent([1, 2, 3]), fieldName, fileName);
        return content;
    }

    private static string MakeToken(string signingKey, string issuer, string audience, DateTime expires)
    {
        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, "1"),
                new Claim("name", "Synthetic user"),
                new Claim("role", "Admin")
            ],
            notBefore: DateTime.UtcNow.AddMinutes(-5),
            expires: expires,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<Trip> ReadTripAsync(WebApplicationFactory<Program> factory, int tripId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Trips.AsNoTracking().SingleAsync(trip => trip.Id == tripId);
    }

    private static async Task<int> ReadPhotoCountAsync(WebApplicationFactory<Program> factory, int tripId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.TripPhotos.CountAsync(photo => photo.TripId == tripId);
    }

    private sealed class SecurityWebApplicationFactory : WebApplicationFactory<Program>
    {
        protected override IEnumerable<Assembly> GetTestAssemblies() =>
            [typeof(SecurityHttpIntegrationChecks).Assembly];

        protected override void ConfigureClient(HttpClient client)
        {
            base.ConfigureClient(client);
            client.BaseAddress = new Uri("https://localhost");
        }
    }

    private sealed class CountingTripPhotoStorage : ITripPhotoStorage
    {
        private int _uploadCount;
        private int _deleteCount;
        public int UploadCount => Volatile.Read(ref _uploadCount);
        public int DeleteCount => Volatile.Read(ref _deleteCount);

        public Task<TripPhotoStoredAsset?> UploadPhotoAsync(Microsoft.AspNetCore.Http.IFormFile file)
        {
            var number = Interlocked.Increment(ref _uploadCount);
            return Task.FromResult<TripPhotoStoredAsset?>(new TripPhotoStoredAsset(
                $"https://storage.test.invalid/{number}.jpg", $"synthetic/{number}"));
        }

        public Task<PhotoStorageDeleteResult> DeletePhotoAsync(string url)
        {
            Interlocked.Increment(ref _deleteCount);
            return Task.FromResult(PhotoStorageDeleteResult.Deleted);
        }

        public Task<PhotoStorageDeleteResult> DeleteUploadedPhotoAsync(TripPhotoStoredAsset asset)
        {
            Interlocked.Increment(ref _deleteCount);
            return Task.FromResult(PhotoStorageDeleteResult.Deleted);
        }

        public string? GetStorageResourceIdentifier(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host == "storage.test.invalid"
                ? uri.AbsolutePath.Trim('/')
                : null;
    }
}

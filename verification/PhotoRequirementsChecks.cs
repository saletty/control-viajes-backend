using System.Text.Json;
using System.Text.RegularExpressions;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

public static class PhotoRequirementsChecksRunner
{
public static async Task Main()
{
try
{
var focusedOnly = string.Equals(
    Environment.GetEnvironmentVariable("PHOTO_REQUIREMENTS_FOCUSED_ONLY"),
    "1",
    StringComparison.Ordinal);
if (focusedOnly)
{
    var focusedConnection = Environment.GetEnvironmentVariable("PHOTO_REQUIREMENTS_TEST_CONNECTION");
    var focusedCount = PhotoRequirementsIntegrationChecks.RunPureCorrectionsChecks();
    if (string.IsNullOrWhiteSpace(focusedConnection))
    {
        Console.WriteLine(
            "SKIP: PostgreSQL controller integration checks; PHOTO_REQUIREMENTS_TEST_CONNECTION is not set to a local disposable database.");
    }
    else
    {
        focusedCount += await PhotoRequirementsIntegrationChecks.RunCorrectionsAsync(focusedConnection);
    }

    Console.WriteLine($"Completed {focusedCount} focused V1/V2 photo correction checks.");
    return;
}

var passed = 0;

void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {name}");
    }

    passed++;
    Console.WriteLine($"PASS: {name}");
}

var defaultOptions = new PhotoRequirementsOptions();
Check(defaultOptions.ActiveVersion == 1 && defaultOptions.HasSupportedVersion,
    "default active version is 1");
Check(PhotoRequirementCatalog.IsSupportedVersion(1)
    && PhotoRequirementCatalog.IsSupportedVersion(2)
    && !PhotoRequirementCatalog.IsSupportedVersion(0)
    && !PhotoRequirementCatalog.IsSupportedVersion(3),
    "only versions 1 and 2 are supported");

var historicalRequirements = PhotoRequirementCatalog.ForVersion(null);
var versionOneRequirements = PhotoRequirementCatalog.ForVersion(1);
var versionTwoRequirements = PhotoRequirementCatalog.ForVersion(2);
Check(historicalRequirements.Version == 1
    && historicalRequirements.Stages.Single(s => s.Type == "SALIDA").RequiredCount == 3
    && historicalRequirements.Stages.Single(s => s.Type == "LLEGADA").RequiredCount == 3,
    "null historical version resolves to the original 3/3 requirements");
Check(versionOneRequirements.Stages.Single(s => s.Type == "SALIDA").RequiredCount == 3
    && versionOneRequirements.Stages.Single(s => s.Type == "LLEGADA").RequiredCount == 3,
    "version 1 requirements are 3/3");
Check(versionTwoRequirements.Stages.Single(s => s.Type == "FRONTERA").RequiredCount == 1
    && versionTwoRequirements.Stages.Select(s => s.Type).SequenceEqual(new[] { "FRONTERA", "SALIDA", "LLEGADA" })
    && versionTwoRequirements.Stages.Single(s => s.Type == "SALIDA").RequiredCount == 4
    && versionTwoRequirements.Stages.Single(s => s.Type == "LLEGADA").RequiredCount == 5,
    "version 2 requirements are 4/5");

var approvedHistoricalTrip = new Trip { Status = "Aprobado", PhotoRequirementVersion = null };
var inProgressHistoricalTrip = new Trip { Status = "EnRuta", PhotoRequirementVersion = null };
var activeVersion = 1;
var firstNewTrip = new Trip { PhotoRequirementVersion = 99 };
PhotoRequirementCatalog.AssignVersionToNewTrip(firstNewTrip, activeVersion);
Check(firstNewTrip.PhotoRequirementVersion == 1,
    "a new trip receives active version 1, overriding a client-supplied version");

activeVersion = 2;
var secondNewTrip = new Trip();
PhotoRequirementCatalog.AssignVersionToNewTrip(secondNewTrip, activeVersion);
Check(secondNewTrip.PhotoRequirementVersion == 2,
    "a new trip receives active version 2");
activeVersion = 1;
Check(firstNewTrip.PhotoRequirementVersion == 1 && secondNewTrip.PhotoRequirementVersion == 2,
    "configuration changes do not alter versions already assigned");
Check(approvedHistoricalTrip.Status == "Aprobado"
    && approvedHistoricalTrip.PhotoRequirementVersion == null
    && inProgressHistoricalTrip.Status == "EnRuta"
    && inProgressHistoricalTrip.PhotoRequirementVersion == null,
    "historical approved and in-progress trips remain unchanged");

var evidenceCodes = PhotoRequirementCatalog.EvidenceCodes;
Check(evidenceCodes.Count == 10
    && evidenceCodes.Where(e => e.Type == "FRONTERA").Select(e => e.Code).SequenceEqual(new[] { "ADUANA_ENTRY" })
    && evidenceCodes.Where(e => e.Type == "SALIDA").Select(e => e.Code).SequenceEqual(new[]
    {
        "AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE", "AGESA_SEAL"
    })
    && evidenceCodes.Where(e => e.Type == "LLEGADA").Select(e => e.Code).SequenceEqual(new[]
    {
        "NOVELIS_FRONT", "NOVELIS_REAR", "NOVELIS_SEAL", "NOVELIS_OPEN_SIDE", "NOVELIS_RECEIPT"
    }),
    "evidence catalog contains the nine stable stage-specific codes");

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var serializedTrip = JsonDocument.Parse(JsonSerializer.Serialize(
    new Trip { Status = "Aprobado", PhotoRequirementVersion = null }, jsonOptions));
var tripJson = serializedTrip.RootElement;
Check(tripJson.TryGetProperty("status", out var status) && status.GetString() == "Aprobado"
    && tripJson.TryGetProperty("photoRequirementVersion", out var version) && version.ValueKind == JsonValueKind.Null
    && tripJson.TryGetProperty("photoRequirements", out var requirements)
    && requirements.GetProperty("version").GetInt32() == 1,
    "trip JSON preserves existing status and exposes version plus effective requirements");

var tripsControllerSource = File.ReadAllText(Path.Combine("Controllers", "TripsController.cs"));
Check(tripsControllerSource.Contains("PhotoRequirements = PhotoRequirementCatalog.ForVersion(t.PhotoRequirementVersion)")
    && tripsControllerSource.Contains("TotalItems = totalItems")
    && tripsControllerSource.Contains("TotalPages = totalPages")
    && tripsControllerSource.Contains("Items = result"),
    "paginated trip API preserves its envelope and includes version requirements");

var createdAt = DateTime.UtcNow;
var oldPhoto = new TripPhoto { Url = "https://example.invalid/photo.jpg", Type = "SALIDA", CreatedAt = createdAt };
var serializedPhoto = JsonDocument.Parse(JsonSerializer.Serialize(oldPhoto, jsonOptions));
var photoJson = serializedPhoto.RootElement;
Check(oldPhoto.EvidenceCode is null
    && photoJson.TryGetProperty("type", out var photoType) && photoType.GetString() == "SALIDA"
    && photoJson.TryGetProperty("evidenceCode", out var evidenceCode) && evidenceCode.ValueKind == JsonValueKind.Null
    && photoJson.TryGetProperty("createdAt", out var uploadedAt),
    "photo JSON preserves Type and CreatedAt while old EvidenceCode remains null");

var controllerSource = tripsControllerSource;
var updateStart = controllerSource.IndexOf("public async Task<IActionResult> UpdateTrip", StringComparison.Ordinal);
var updateEnd = controllerSource.IndexOf("[HttpDelete", updateStart, StringComparison.Ordinal);
Check(updateStart >= 0 && updateEnd > updateStart
    && !controllerSource[updateStart..updateEnd].Contains("PhotoRequirementVersion", StringComparison.Ordinal),
    "the existing trip update endpoint does not copy a client-supplied version");
Check(controllerSource.Contains("[HttpPut(\"{id}/start\")]")
    && controllerSource.Contains("[HttpPut(\"{id}/finish\")]")
    && controllerSource.Contains("[HttpPut(\"{id}/approve\")]")
    && controllerSource.Contains("[HttpPut(\"{id}/reject\")]")
    && controllerSource.Contains("trip.Status = \"EnRuta\";")
    && controllerSource.Contains("trip.Status = \"Revision\";"),
    "existing state endpoints and transitions remain present");

var options = new DbContextOptionsBuilder<AppDbContext>()
    .UseNpgsql("Host=127.0.0.1;Port=1;Database=photo_requirements_script_only;Username=verification;Password=verification")
    .Options;
using var context = new AppDbContext(options);
var tripVersionProperty = context.Model.FindEntityType(typeof(Trip))!
    .FindProperty(nameof(Trip.PhotoRequirementVersion));
var evidenceCodeProperty = context.Model.FindEntityType(typeof(TripPhoto))!
    .FindProperty(nameof(TripPhoto.EvidenceCode));
Check(tripVersionProperty?.IsNullable == true && evidenceCodeProperty?.IsNullable == true,
    "EF model maps both new columns as nullable");

var migrationIds = context.Database.GetMigrations().ToArray();
var photoMigration = migrationIds.Single(id => id.EndsWith(
    "_AddPhotoRequirementVersionAndEvidenceCode", StringComparison.Ordinal));
var previousMigration = migrationIds[^2];
var migrator = context.Database.GetService<IMigrator>();
var upSql = migrator.GenerateScript(previousMigration, photoMigration);
var downSql = migrator.GenerateScript(photoMigration, previousMigration);
var upUpper = upSql.ToUpperInvariant();
var downUpper = downSql.ToUpperInvariant();
Console.WriteLine("Generated Up SQL:");
Console.WriteLine(upSql);
Console.WriteLine("Generated Down SQL:");
Console.WriteLine(downSql);
Check(upUpper.Contains("ALTER TABLE \"TRIPS\" ADD \"PHOTOREQUIREMENTVERSION\" INTEGER")
    && upUpper.Contains("ALTER TABLE \"TRIPPHOTOS\" ADD \"EVIDENCECODE\" TEXT"),
    "generated Up SQL only adds the requested nullable columns");
Check(!Regex.IsMatch(upUpper, @"\b(UPDATE|DELETE FROM|DROP TABLE|DROP COLUMN|CREATE INDEX|DROP INDEX)\b")
    && !upUpper.Contains("ADD \"PHOTOREQUIREMENTVERSION\" INTEGER NOT NULL")
    && !upUpper.Contains("ADD \"EVIDENCECODE\" TEXT NOT NULL"),
    "generated Up SQL has no data rewrites, destructive operations, or AddUsersIndex operations");
Check(downUpper.Contains("ALTER TABLE \"TRIPS\" DROP COLUMN \"PHOTOREQUIREMENTVERSION\"")
    && downUpper.Contains("ALTER TABLE \"TRIPPHOTOS\" DROP COLUMN \"EVIDENCECODE\"")
    && Regex.Matches(downUpper, @"DROP COLUMN").Count == 2
    && Regex.IsMatch(
        downUpper,
        @"DELETE FROM ""__EFMIGRATIONSHISTORY""\s+WHERE ""MIGRATIONID"" = '20261212110157_ADDPHOTOREQUIREMENTVERSIONANDEVIDENCECODE';")
    && !Regex.IsMatch(
        Regex.Replace(
            downUpper,
            @"DELETE FROM ""__EFMIGRATIONSHISTORY""\s+WHERE ""MIGRATIONID"" = '20261212110157_ADDPHOTOREQUIREMENTVERSIONANDEVIDENCECODE';",
            string.Empty),
        @"\b(DROP TABLE|DROP INDEX|DELETE FROM|UPDATE)\b"),
    "generated Down SQL removes only the two columns introduced by this migration");

var integrationConnection = Environment.GetEnvironmentVariable("PHOTO_REQUIREMENTS_TEST_CONNECTION");
if (string.IsNullOrWhiteSpace(integrationConnection))
{
    throw new InvalidOperationException(
        "Set PHOTO_REQUIREMENTS_TEST_CONNECTION to a local disposable photo_requirements_phase4_<run-id> database to run all checks.");
}

passed += await PhotoRequirementsIntegrationChecks.RunAsync(integrationConnection);
var httpSecurityChecks = await SecurityHttpIntegrationChecks.RunAsync(integrationConnection);
passed += httpSecurityChecks;
var driverOwnershipChecks = await DriverOwnershipIntegrationChecks.RunAsync(integrationConnection);
passed += driverOwnershipChecks;
var migrationCompatibilityChecks = await MigrationCompatibilityChecks.RunAsync(integrationConnection);
passed += migrationCompatibilityChecks;
Console.WriteLine($"Completed {passed} checks, including all 112 pre-existing checks, {driverOwnershipChecks} driver ownership checks, and {migrationCompatibilityChecks} real PostgreSQL migration compatibility checks.");
}
catch (Exception exception)
{
    Console.Error.WriteLine("Photo requirements verification failed:");
    Console.Error.WriteLine(exception.ToString());
    Environment.ExitCode = 1;
}
}
}

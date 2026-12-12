# Photo evidence API contract

This contract adds version-2 fields and validation errors while retaining existing routes, success status codes, pagination, trip states, and photo properties. JSON uses ASP.NET Core's camel-case naming policy.

## Upload a photo

```http
POST /api/TripPhotos/{tripId}?type=SALIDA
Content-Type: multipart/form-data
```

Form fields:

| Field | Required | Description |
| --- | --- | --- |
| `file` | yes | Image file. Existing file handling and Cloudinary storage remain in use. |
| `evidenceCode` | V2 `SALIDA`/`LLEGADA` only | Exact code listed below. Optional for historical and version-1 trips; not validated for `FRONTERA`. |
| `latitude` | no | Existing optional GPS value. |
| `longitude` | no | Existing optional GPS value. |
| `captureDate` | no | Existing optional capture time. |

`type` remains a query parameter. Version-2 codes:

- `SALIDA`: `AGESA_FRONT`, `AGESA_REAR`, `AGESA_SIDE`, `AGESA_SEAL`.
- `LLEGADA`: `NOVELIS_FRONT`, `NOVELIS_REAR`, `NOVELIS_SEAL`, `NOVELIS_OPEN_SIDE`, `NOVELIS_RECEIPT`.

Example request:

```bash
curl -X POST "https://backend.example/api/TripPhotos/42?type=SALIDA" \
  -F "file=@salida-frente.jpg" \
  -F "evidenceCode=AGESA_FRONT"
```

Success remains HTTP `200` with a `TripPhoto` object. `createdAt` is the persisted upload time, not the image capture time:

```json
{
  "id": 812,
  "tripId": 42,
  "url": "https://res.cloudinary.com/example/image/upload/photo.jpg",
  "type": "SALIDA",
  "evidenceCode": "AGESA_FRONT",
  "createdAt": "2026-12-12T12:30:00.123456Z",
  "latitude": null,
  "longitude": null,
  "captureDate": "2026-12-12T12:25:00Z"
}
```

Missing, invalid, or wrong-stage codes return HTTP `400` before storage is called. Duplicate codes return HTTP `409`, also before storage:

```json
{
  "error": "invalid_evidence_code",
  "message": "EvidenceCode es obligatorio y debe corresponder a la etapa SALIDA.",
  "tripId": 42,
  "photoRequirementVersion": 2,
  "type": "SALIDA",
  "evidenceCode": "NOVELIS_FRONT",
  "allowedEvidenceCodes": ["AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE", "AGESA_SEAL"]
}
```

The duplicate error uses `error: "duplicate_evidence"` and the same request context. A missing trip returns HTTP `404` before storage upload.

## Start and finish

The existing routes and success bodies are unchanged:

- `PUT /api/Trips/{id}/start` returns HTTP `200` and `"Viaje iniciado correctamente."`.
- `PUT /api/Trips/{id}/finish` returns HTTP `200` and `"Evidencias enviadas. El viaje está en revisión."`.

For V2, incomplete evidence returns HTTP `409` and leaves the corresponding status and date unchanged:

```json
{
  "error": "missing_evidence",
  "message": "No se puede iniciar el viaje: faltan evidencias obligatorias de SALIDA.",
  "tripId": 42,
  "photoRequirementVersion": 2,
  "type": "SALIDA",
  "missingEvidenceCodes": ["AGESA_SEAL"]
}
```

Finish uses `type: "LLEGADA"` and reports missing `NOVELIS_*` codes. Photos from the other stage, `FRONTERA`, or `TripEvents` do not satisfy a stage. Version `null` and version `1` keep the existing start/finish behavior without these new code checks. A trip already in review or approved returns HTTP `409` from `start` rather than being reopened.

## Trip and photo reads

`GET /api/Trips/{id}` and the existing driver/list endpoints preserve their current properties and add `photoRequirementVersion`, `photoRequirements`, and `photoEvidence`. The list retains `totalItems`, `totalPages`, `currentPage`, and `items`.

Example V2 stage summary (the actual response includes both stages):

```json
{
  "version": 2,
  "stages": [
    {
      "type": "SALIDA",
      "requiredCount": 4,
      "photoCount": 3,
      "registeredCount": 3,
      "missingCount": 1,
      "requiredEvidenceCodes": ["AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE", "AGESA_SEAL"],
      "registeredEvidenceCodes": ["AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE"],
      "missingEvidenceCodes": ["AGESA_SEAL"]
    }
  ]
}
```

For version 1 or a historical null version, `photoCount` and `registeredCount` report the existing photo count, `missingCount` is count-based, and evidence-code arrays are empty because legacy photos have no assigned identity.

`GET /api/TripPhotos/{tripId}` keeps its existing array response. Each photo includes `type`, nullable `evidenceCode`, and `createdAt`; the latter is the upload/replacement time.

## Replace and delete

- `PUT /api/TripPhotos/update/{id}` accepts the existing multipart `file` field. The response keeps `message` and `url`, and adds `id`, `tripId`, `type`, `evidenceCode`, and persisted `createdAt`.
- `DELETE /api/TripPhotos/{id}` keeps the existing `{ "username": "..." }` body and its `Admin`/`Operaciones` permission check.

Replacement preserves photo ID, trip, type, and evidence code. It still writes replacements to `wwwroot/uploads`, while normal uploads use Cloudinary. On ephemeral hosts the local replacement may not survive a restart or deploy; the replaced Cloudinary object is not removed. Deletion still derives a Cloudinary public ID from the URL, so a relative `/uploads/...` URL cannot be deleted through that path. This phase documents but does not refactor the existing storage mismatch.

Authorized deletion remains possible after review or approval and does not change trip state or other photos. It can leave a reviewed or approved trip with missing evidence; changing that permission or adding restoration is outside this phase.

## Concurrent requests

Version-2 upload, start, finish, and stage-photo deletion acquire a PostgreSQL row lock for the trip and hold it through validation and save. Requests for that trip serialize across backend instances using the same database. No index migration was added, preserving optional and unvalidated codes for version 1. Direct database writes that bypass these endpoints are outside the lock protocol.

## Local verification

The verification console requires `PHOTO_REQUIREMENTS_TEST_CONNECTION` and accepts only `localhost`/loopback plus a disposable database name beginning `photo_requirements_phase4_`. Create a fresh local database for each run and invoke `dotnet run --no-restore --project verification/PhotoRequirementsChecks.csproj`. The runner does not read the application's connection string. It catches failures, writes the full exception and stack trace to stderr, and exits with code `1`; it does not convert failed checks into passes.

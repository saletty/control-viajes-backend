# Photo requirements versioning

The backend defaults `PhotoRequirements:ActiveVersion` to `1`. Startup validation accepts only versions `1` and `2`. The setting is read when a trip is created and stored on that trip; later setting changes do not alter existing trips.

| Version | `SALIDA` | `LLEGADA` |
| --- | ---: | ---: |
| `null` (historical) or `1` | 3 | 3 |
| `2` | 4 | 5 |

The backend does not assign versions to existing trips. A null version resolves to the original requirements for API consumers. `FRONTERA` and `TripEvents` are not included in this catalog.

## Enabling version 2 in a future deployment

Keep the production value unset or set it to `1` while version 2 is not approved. After the additive database migration has been reviewed and applied as part of an authorized release, set this environment variable on the **backend** service:

```text
PhotoRequirements__ActiveVersion=2
```

ASP.NET Core maps the double underscore to the `PhotoRequirements:ActiveVersion` configuration section. Restart or redeploy the backend so startup validation reads the setting. Do not set this value before the backend and schema are ready. This repository change leaves the default at `1` and does not change Render configuration.

To stop assigning version 2 to future trips, set the environment variable back to `1` and restart/redeploy. Trips already created with version 2 remain version 2.

## Evidence codes

`TripPhoto.EvidenceCode` is optional. Existing photos keep a null code. New API uploads can provide a code while retaining the existing `Type` stage value (`SALIDA`, `LLEGADA`, or `FRONTERA`). The catalog currently defines:

- `SALIDA`: `AGESA_FRONT`, `AGESA_REAR`, `AGESA_SIDE`, `AGESA_SEAL`
- `LLEGADA`: `NOVELIS_FRONT`, `NOVELIS_REAR`, `NOVELIS_SEAL`, `NOVELIS_OPEN_SIDE`, `NOVELIS_RECEIPT`

Version 2 enforces evidence codes at upload and at the existing start/finish transitions. Version `null` and `1` keep the previous count-agnostic backend behavior and do not require evidence codes. No `FRONTERA` requirement or new trip-state transition is introduced.

For version-2 writes, the backend locks the corresponding `Trips` row in a PostgreSQL `READ COMMITTED` transaction (`SELECT ... FOR UPDATE`) while checking and saving evidence. Upload, start, finish, and authorized deletion use the same lock. This serializes requests across backend instances without adding an index that would change version-1 behavior. Writes that bypass these backend endpoints are outside this lock protocol.

Authorized photo deletion and replacement remain available after a trip has entered review or has been approved. A deletion does not change the trip state or reorder remaining evidence; it can leave a reviewed or approved version-2 trip with a missing required photo. That existing permission/integrity conflict is documented and not changed in this phase.

## Migration scope

`20261212110157_AddPhotoRequirementVersionAndEvidenceCode` adds nullable columns to `Trips` and `TripPhotos`. It does not update existing rows or manage the separate `AddUsersIndex` migration. During Phase 7D it was applied only to a newly created disposable local PostgreSQL database containing synthetic data; it was not applied to production or another shared environment.

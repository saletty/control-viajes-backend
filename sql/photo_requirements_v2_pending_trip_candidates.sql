-- Read-only preview: trips outside Pendiente that have no registered photos.
-- Review this result before any production update. These rows are never selected
-- by the promotion statement below.
BEGIN TRANSACTION READ ONLY;

SELECT
    t."Status",
    COUNT(*) AS "TripCount"
FROM "Trips" AS t
WHERE t."Status" IS DISTINCT FROM 'Pendiente'
  AND NOT EXISTS (
      SELECT 1
      FROM "TripPhotos" AS p
      WHERE p."TripId" = t."Id"
  )
GROUP BY t."Status"
ORDER BY t."Status";

-- Read-only preview: the only trips eligible for V2 promotion.
SELECT COUNT(*) AS "EligiblePendingWithoutPhotos"
FROM "Trips" AS t
WHERE t."Status" = 'Pendiente'
  AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
  AND NOT EXISTS (
      SELECT 1
      FROM "TripPhotos" AS p
      WHERE p."TripId" = t."Id"
  );

SELECT
    t."Id",
    t."Nro" AS "Invoice",
    t."Status",
    t."PhotoRequirementVersion"
FROM "Trips" AS t
WHERE t."Status" = 'Pendiente'
  AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
  AND NOT EXISTS (
      SELECT 1
      FROM "TripPhotos" AS p
      WHERE p."TripId" = t."Id"
  )
ORDER BY t."Id";

-- Verify the requested invoice without returning driver or other personal data.
SELECT
    t."Id",
    t."Nro" AS "Invoice",
    t."Status",
    t."PhotoRequirementVersion",
    NOT EXISTS (
        SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
    ) AS "HasNoPhotos",
    (
        t."Status" = 'Pendiente'
        AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
        AND NOT EXISTS (
            SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
        )
    ) AS "EligibleForV2"
FROM "Trips" AS t
WHERE t."Nro" = '1247'
ORDER BY t."Id";

ROLLBACK;

-- Production write, only after explicit authorization and review of both results:
-- BEGIN;
-- CREATE TEMP TABLE "PendingPhotoLessTripsToPromote" ON COMMIT DROP AS
-- SELECT t."Id"
-- FROM "Trips" AS t
-- WHERE t."Status" = 'Pendiente'
--   AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
--   AND NOT EXISTS (
--       SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
--   );
--
-- -- Serialize against the application's photo-upload row lock. The UPDATE below
-- -- checks the status, version, and photo absence again after these locks are held.
-- SELECT t."Id"
-- FROM "Trips" AS t
-- JOIN "PendingPhotoLessTripsToPromote" AS c ON c."Id" = t."Id"
-- FOR UPDATE OF t;
--
-- UPDATE "Trips" AS t
-- SET "PhotoRequirementVersion" = 2
-- WHERE t."Id" IN (SELECT c."Id" FROM "PendingPhotoLessTripsToPromote" AS c)
--   AND t."Status" = 'Pendiente'
--   AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
--   AND NOT EXISTS (
--       SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
--   )
-- RETURNING t."Id", t."Status", t."PhotoRequirementVersion";
--
-- -- Confirm the returned rows; COMMIT only if they match the reviewed preview.
-- COMMIT;

-- Promote only the nine Pendiente trips reviewed in the production read-only
-- preview. Any change to the candidate set aborts the whole transaction.
BEGIN ISOLATION LEVEL SERIALIZABLE;

CREATE TEMP TABLE "ExpectedPendingPhotoLessTripsToPromote" (
    "Id" integer PRIMARY KEY
) ON COMMIT DROP;

INSERT INTO "ExpectedPendingPhotoLessTripsToPromote" ("Id")
VALUES (64), (103), (124), (140), (150), (151), (155), (156), (157);

DO $$
DECLARE
    expected_count integer;
    current_count integer;
BEGIN
    SELECT COUNT(*) INTO expected_count
    FROM "ExpectedPendingPhotoLessTripsToPromote";

    SELECT COUNT(*) INTO current_count
    FROM "Trips" AS t
    WHERE t."Status" = 'Pendiente'
      AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
      AND NOT EXISTS (
          SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
      );

    IF expected_count <> 9 OR current_count <> expected_count THEN
        RAISE EXCEPTION 'Candidate count changed: expected %, current %; transaction aborted',
            expected_count, current_count;
    END IF;

    IF EXISTS (
        SELECT t."Id"
        FROM "Trips" AS t
        WHERE t."Status" = 'Pendiente'
          AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
          AND NOT EXISTS (
              SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
          )
        EXCEPT
        SELECT e."Id" FROM "ExpectedPendingPhotoLessTripsToPromote" AS e
    ) OR EXISTS (
        SELECT e."Id" FROM "ExpectedPendingPhotoLessTripsToPromote" AS e
        EXCEPT
        SELECT t."Id"
        FROM "Trips" AS t
        WHERE t."Status" = 'Pendiente'
          AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
          AND NOT EXISTS (
              SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
          )
    ) THEN
        RAISE EXCEPTION 'Reviewed candidate IDs or eligibility changed; transaction aborted';
    END IF;
END $$;

-- Match the trip-row lock used by photo uploads, then recheck all eligibility
-- conditions in the UPDATE itself while the rows remain locked.
SELECT t."Id"
FROM "Trips" AS t
JOIN "ExpectedPendingPhotoLessTripsToPromote" AS e ON e."Id" = t."Id"
FOR UPDATE OF t;

CREATE TEMP TABLE "PromotedPendingPhotoLessTrips" ON COMMIT DROP AS
WITH promoted AS (
    UPDATE "Trips" AS t
    SET "PhotoRequirementVersion" = 2
    WHERE t."Id" IN (
            SELECT e."Id" FROM "ExpectedPendingPhotoLessTripsToPromote" AS e
        )
      AND t."Status" = 'Pendiente'
      AND (t."PhotoRequirementVersion" IS NULL OR t."PhotoRequirementVersion" = 1)
      AND NOT EXISTS (
          SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
      )
    RETURNING t."Id", t."Status", t."PhotoRequirementVersion"
)
SELECT * FROM promoted;

DO $$
DECLARE
    promoted_count integer;
BEGIN
    SELECT COUNT(*) INTO promoted_count FROM "PromotedPendingPhotoLessTrips";

    IF promoted_count <> 9
       OR EXISTS (
           SELECT e."Id" FROM "ExpectedPendingPhotoLessTripsToPromote" AS e
           EXCEPT
           SELECT p."Id" FROM "PromotedPendingPhotoLessTrips" AS p
       )
       OR EXISTS (
           SELECT p."Id" FROM "PromotedPendingPhotoLessTrips" AS p
           EXCEPT
           SELECT e."Id" FROM "ExpectedPendingPhotoLessTripsToPromote" AS e
       ) THEN
        RAISE EXCEPTION 'Exactly the nine reviewed trips were not promoted; transaction aborted';
    END IF;

    IF EXISTS (
        SELECT 1
        FROM "Trips" AS t
        JOIN "ExpectedPendingPhotoLessTripsToPromote" AS e ON e."Id" = t."Id"
        WHERE t."Status" <> 'Pendiente'
           OR t."PhotoRequirementVersion" <> 2
           OR EXISTS (
               SELECT 1 FROM "TripPhotos" AS p WHERE p."TripId" = t."Id"
           )
    ) THEN
        RAISE EXCEPTION 'Post-update eligibility check failed; transaction aborted';
    END IF;
END $$;

SELECT "Id", "Status", "PhotoRequirementVersion"
FROM "PromotedPendingPhotoLessTrips"
ORDER BY "Id";

COMMIT;

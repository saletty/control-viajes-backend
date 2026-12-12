-- Ejecutar cada consulta por separado, solo con autorización y una sesión de lectura.
-- No devolver nombres, carnets, contraseñas, URLs de fotos ni datos de viajes individuales.

-- A0. Confirma nombre de base y esquema antes de seguir.
SELECT current_database() AS database_name, current_schema() AS schema_name;

-- A1. Confirma si existe la tabla de historial EF antes de ejecutar A2/A3.
SELECT to_regclass(format('%I.%I', current_schema(), '__EFMigrationsHistory')) AS migrations_history_table;

-- A2. Ejecutar solo si A1 devuelve una tabla.
SELECT "MigrationId", "ProductVersion"
FROM "__EFMigrationsHistory"
ORDER BY "MigrationId";

-- A3. Estado de AddUsersIndex y de la migración fotográfica en el historial.
SELECT
  COUNT(*) FILTER (WHERE "MigrationId" = '20260602041740_AddUsersIndex') AS add_users_index_migration_rows,
  COUNT(*) FILTER (WHERE "MigrationId" = '20261212110157_AddPhotoRequirementVersionAndEvidenceCode') AS photo_migration_rows
FROM "__EFMigrationsHistory";

-- A4. Estado y definición de los dos índices, sin mostrar datos de las tablas.
SELECT indexname, indexdef
FROM pg_indexes
WHERE schemaname = current_schema()
  AND indexname IN ('IX_Users_Username', 'IX_Users_Role_Password')
ORDER BY indexname;

-- A5. Presencia, tipo y nulabilidad de las dos columnas agregadas.
SELECT table_name, column_name, data_type, is_nullable
FROM information_schema.columns
WHERE table_schema = current_schema()
  AND (table_name, column_name) IN (
    ('Trips', 'PhotoRequirementVersion'),
    ('TripPhotos', 'EvidenceCode')
  )
ORDER BY table_name, column_name;

-- B1. Conteo total y conteo agrupado por estado.
SELECT COUNT(*) AS total_trips
FROM "Trips";

SELECT COALESCE("Status", '<NULL>') AS status, COUNT(*) AS trip_count
FROM "Trips"
GROUP BY "Status"
ORDER BY status;

-- B2. Viajes en estados de trabajo activo.
SELECT COALESCE("Status", '<NULL>') AS status, COUNT(*) AS trip_count
FROM "Trips"
WHERE "Status" IN ('Pendiente', 'EnRuta', 'Revision')
GROUP BY "Status"
ORDER BY status;

-- B3. Viajes que todavía no tienen versión persistida (ejecutar si A5 confirma la columna).
SELECT COUNT(*) AS null_version_trips
FROM "Trips"
WHERE "PhotoRequirementVersion" IS NULL;

-- B4. Fotografías agrupadas por tipo, sin devolver URLs.
SELECT "Type", COUNT(*) AS photo_count
FROM "TripPhotos"
GROUP BY "Type"
ORDER BY "Type";

-- B5. Fotos aún sin EvidenceCode (ejecutar si A5 confirma la columna).
SELECT COUNT(*) AS null_evidence_code_photos
FROM "TripPhotos"
WHERE "EvidenceCode" IS NULL;

-- C1. Cantidad de grupos de conductores duplicados y de cuentas dentro de esos grupos.
SELECT COUNT(*) AS duplicate_name_groups,
       COALESCE(SUM(conductor_count), 0) AS accounts_in_duplicate_groups
FROM (
  SELECT COUNT(*) AS conductor_count
  FROM "Users"
  WHERE "Role" = 'Conductor'
  GROUP BY "Name"
  HAVING COUNT(*) > 1
) AS duplicate_groups;

-- C2. Viajes agrupados por estado y cantidad de coincidencias literales exactas.
-- La comparación es sensible a mayúsculas/espacios según la collation de la columna.
WITH exact_matches AS (
  SELECT t."Id", t."Status", COUNT(u."Id") AS exact_match_count
  FROM "Trips" AS t
  LEFT JOIN "Users" AS u
    ON u."Role" = 'Conductor'
   AND u."Name" = t."DriverName"
  GROUP BY t."Id", t."Status"
)
SELECT COALESCE("Status", '<NULL>') AS status,
       exact_match_count,
       COUNT(*) AS trip_count
FROM exact_matches
GROUP BY "Status", exact_match_count
ORDER BY status, exact_match_count;

-- C3. Casos sin coincidencia o ambiguos entre viajes pendientes/en curso.
-- El resultado agregado evita mostrar nombres o identificadores individuales.
WITH exact_matches AS (
  SELECT t."Id", t."Status", COUNT(u."Id") AS exact_match_count
  FROM "Trips" AS t
  LEFT JOIN "Users" AS u
    ON u."Role" = 'Conductor'
   AND u."Name" = t."DriverName"
  GROUP BY t."Id", t."Status"
)
SELECT "Status",
       COUNT(*) FILTER (WHERE exact_match_count = 0) AS trips_without_match,
       COUNT(*) FILTER (WHERE exact_match_count > 1) AS trips_with_ambiguous_match,
       COUNT(*) FILTER (WHERE exact_match_count <> 1) AS trips_that_would_be_denied
FROM exact_matches
WHERE "Status" IN ('Pendiente', 'EnRuta', 'Revision')
GROUP BY "Status"
ORDER BY "Status";

-- D1. Resultado compacto de compatibilidad de esquema.
-- Un booleano false o una columna faltante requiere conciliación antes de aplicar la migración.
SELECT
  EXISTS (
    SELECT 1 FROM information_schema.columns
    WHERE table_schema = current_schema()
      AND table_name = 'Trips'
      AND column_name = 'PhotoRequirementVersion'
      AND is_nullable = 'YES'
  ) AS trip_version_column_is_nullable,
  EXISTS (
    SELECT 1 FROM information_schema.columns
    WHERE table_schema = current_schema()
      AND table_name = 'TripPhotos'
      AND column_name = 'EvidenceCode'
      AND is_nullable = 'YES'
  ) AS evidence_code_column_is_nullable,
  EXISTS (
    SELECT 1 FROM pg_indexes
    WHERE schemaname = current_schema()
      AND indexname = 'IX_Users_Username'
  ) AS username_index_exists,
  EXISTS (
    SELECT 1 FROM pg_indexes
    WHERE schemaname = current_schema()
      AND indexname = 'IX_Users_Role_Password'
  ) AS role_password_index_exists;

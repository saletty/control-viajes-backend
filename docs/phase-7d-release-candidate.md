# Fase 7D: candidata de versión y controles pendientes

## Estado de la revisión

La rama de trabajo es `feature/evidencias-fotograficas-v2` en el worktree independiente. La configuración del repositorio mantiene `PhotoRequirements:ActiveVersion=1`. No se cambió configuración de Render, Vercel, Cloudinary ni producción.

El backend y el verificador apuntan a `net10.0`. .NET 10 es LTS, está soportado hasta noviembre de 2028 y EF Core 10 requiere .NET 10. Npgsql EF Core 10 es compatible con EF Core 10. El contenedor usa imágenes oficiales `sdk:10.0` y `aspnet:10.0`; Render ejecuta el backend como Docker, y Vercel conserva el sitio estático del frontend. Fuentes: [soporte y ciclo de .NET](https://learn.microsoft.com/en-us/dotnet/core/releases-and-support), [EF Core 10](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-10.0/whatsnew), [Npgsql EF 10](https://www.npgsql.org/efcore/release-notes/10.0.html), [runtime de Render](https://render.com/docs/native-runtimes).

Versiones NuGet fijadas en el proyecto: ASP.NET Core JWT Bearer, EF Core, EF Design/Tools y `Microsoft.Bcl.Cryptography` 10.0.16; Npgsql EF Core 10.0.4; CloudinaryDotNet 1.29.3; Swashbuckle.AspNetCore 6.6.2. El verificador usa `Microsoft.AspNetCore.Mvc.Testing` 10.0.16 y `dotnet-ef` local está fijado a 10.0.16. Se fijó `Microsoft.Bcl.Cryptography` a la versión corregida después de encontrar el aviso de denegación de servicio `GHSA-jhxf-6qff-p2jg`; la auditoría posterior debe permanecer limpia. [Aviso de seguridad](https://github.com/dotnet/runtime/security/advisories/GHSA-jhxf-6qff-p2jg).

## Secretos y configuración

La revisión anterior encontró credenciales expuestas en `appsettings.json` y `Control de viajes.http`. Los valores se retiraron de las versiones actuales de esos archivos y se sustituyeron por valores vacíos o marcadores. Una búsqueda del historial local confirmó que los secretos también aparecieron en commits anteriores (entre ellos `b41b91c` y `5c69f9a`). Como el repositorio oficial es público, deben considerarse comprometidos. Esta fase no usó esos valores, no contactó servicios, no rotó credenciales y no reescribió historial.

Antes de cualquier despliegue coordinado, revocar y reemplazar la contraseña de base de datos y la clave/secret de Cloudinary expuestos; revisar el historial remoto y la actividad de acceso con el propietario. Crear además una nueva clave JWT aleatoria, pues la clave debe ser específica del entorno. No hacer force-push ni reescritura unilateral del historial.

Variables requeridas para Render/backend:

| Variable | Uso |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | Conexión PostgreSQL de producción, solo en el gestor de secretos |
| `Jwt__Issuer` | Emisor estable del JWT |
| `Jwt__Audience` | Audiencia exacta de la aplicación |
| `Jwt__SigningKey` | Secreto aleatorio de al menos 32 bytes UTF-8 |
| `Jwt__LifetimeMinutes` | Entero de 5 a 60; sugerido 30 |
| `Cors__AllowedOrigins__0` | Origen HTTPS exacto de Vercel, sin ruta ni comodín; añadir otros orígenes con índices consecutivos si aplican |
| `Cloudinary__CloudName` | Cuenta Cloudinary autorizada para el entorno |
| `Cloudinary__ApiKey` | Clave de API de esa cuenta |
| `Cloudinary__ApiSecret` | Secreto de API, solo en configuración secreta |
| `PhotoRequirements__ActiveVersion` | Mantener `1` hasta la activación posterior autorizada de V2 |
| `ASPNETCORE_ENVIRONMENT` | `Production` |

El `Dockerfile` configura el puerto HTTP interno `10000`. Variables para Vercel/frontend:

| Variable | Uso |
| --- | --- |
| `VITE_API_URL` | Origen HTTPS del backend, sin rutas de API adicionales |

Los archivos `.env.example` solo contienen marcadores. No cargar secretos desde archivos que se publiquen ni incluir valores reales en Git. La configuración de despliegue externo todavía debe verificarse y establecerse en una operación futura.

## Migraciones y compatibilidad histórica

La migración `20261212110157_AddPhotoRequirementVersionAndEvidenceCode` agrega únicamente `Trips.PhotoRequirementVersion` nullable y `TripPhotos.EvidenceCode` nullable. El SQL generado por EF 10.0.16 confirmó que `Up` no modifica filas, estados, fechas, URLs, códigos, índices ni tablas. `Down` elimina únicamente esas dos columnas, por lo que **no se debe usar como rollback** si ya existen viajes V2 o evidencias codificadas.

La diferencia de modelo respecto de `IX_Users_Username` y `IX_Users_Role_Password` se reconcilió retirando las dos declaraciones `HasIndex` del modelo, con autorización del usuario. No se creó una migración `AddUsersIndex` ni se ejecutó una operación manual para crear o borrar esos dos índices. La base desechable del caso A sí recibió los índices que forman parte de las migraciones oficiales anteriores al construirse desde cero; no son los índices discrepantes de usuarios. `dotnet ef migrations has-pending-model-changes` informó que no hay diferencias pendientes. Las migraciones oficiales anteriores no declaran `IX_Users_Username` ni `IX_Users_Role_Password`.

Prueba PostgreSQL real ejecutada en un clúster temporal local, loopback, con base creada para esta corrida y datos completamente sintéticos. Se avanzó mediante las migraciones oficiales hasta la migración anterior y luego se aplicó la migración fotográfica real con `IMigrator.MigrateAsync`. La comparación antes/después quedó documentada aquí y sus aserciones se ejecutaron durante la corrida:

| Dato sintético | Antes | Después |
| --- | ---: | ---: |
| Viajes por estado (uno cada uno: Aprobado, Rechazado, Pendiente, EnRuta, Revision) | 5 | 5, mismos IDs/estados/fechas |
| Usuarios Admin / Operaciones / Conductor | 3 | 3, mismos roles/nombres de usuario |
| Unidades | 2 | 2, mismos IDs |
| Fotos de SALIDA | 13 | 13, mismas URLs, tipos, IDs, fechas y GPS |
| Fotos de LLEGADA | 10 | 10, mismas URLs, tipos, IDs, fechas y GPS |
| `PhotoRequirementVersion` no asignada en viajes históricos | No existía la columna | 5/5 permanecieron `NULL` |
| `EvidenceCode` no asignado a fotos históricas | No existía la columna | 23/23 permanecieron `NULL` |
| Índices presentes tras las migraciones oficiales anteriores | Capturados antes | Mismo conjunto después de la migración fotográfica |

El caso A pasó. También se guardaron viajes nuevos V1 y V2 en esa base temporal y se comprobó que cambiar la configuración no altera versiones persistidas. La base temporal del verificador se limpió al finalizar la prueba.

El caso B solicitado —base con los dos índices físicos preexistentes de `AddUsersIndex`— no se ejecutó. La instrucción más reciente prohíbe crear o borrar índices en una base; no se creó una simulación para ese caso. El SQL de la migración y el caso A sí confirman que la migración fotográfica no emite operaciones de índices, pero falta comprobar en PostgreSQL real el caso B antes de declarar completas ambas pruebas pedidas. No se consultó producción.

EF Core 9 y posteriores pueden bloquear la aplicación de migraciones si detectan cambios pendientes del modelo; no se deshabilitó esa protección. Antes de actualizar un entorno futuro, revisar la historia aplicada y generar el SQL desde el identificador realmente aplicado hasta la migración autorizada. No ejecutar un `database update` genérico sin revisar migraciones pendientes. Fuentes: [cambio de EF Core 9](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-9.0/breaking-changes), [aplicar migraciones](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying).

## Asignación de viajes a conductores

El backend identifica al usuario por `User.Id`, pero la asignación persistida del viaje continúa en `Trip.DriverName`. La autorización concede acceso solo cuando hay exactamente un usuario Conductor con coincidencia literal del nombre. Los casos duplicados o sin correspondencia fallan cerrados; diferencias de mayúsculas, espacios adicionales y cambios de nombre no se normalizan para conceder acceso. Las comprobaciones sintéticas cubrieron un nombre único, duplicados, mayúsculas, espacios, cambio de nombre, viaje sin usuario correspondiente y estados pendiente/en ruta/históricos. No alteraron nombres ni asignaciones.

Consultas preparadas para una revisión posterior **de solo lectura**. No se ejecutaron contra producción:

```sql
-- 1. Conductores con el mismo nombre literal.
SELECT "Name", COUNT(*) AS conductor_count, ARRAY_AGG("Id" ORDER BY "Id") AS user_ids
FROM "Users"
WHERE "Role" = 'Conductor'
GROUP BY "Name"
HAVING COUNT(*) > 1
ORDER BY conductor_count DESC, "Name";

-- 2. Conteo de viajes con cero, una o varias coincidencias exactas, por estado.
WITH match_counts AS (
  SELECT t."Id", t."Nro", t."DriverName", t."Status", COUNT(u."Id") AS exact_match_count
  FROM "Trips" t
  LEFT JOIN "Users" u ON u."Role" = 'Conductor' AND u."Name" = t."DriverName"
  GROUP BY t."Id", t."Nro", t."DriverName", t."Status"
)
SELECT "Status", exact_match_count, COUNT(*) AS trip_count
FROM match_counts
GROUP BY "Status", exact_match_count
ORDER BY "Status", exact_match_count;

-- 3. Viajes sin asignación inequívoca; revisar especialmente los que están en curso.
WITH match_counts AS (
  SELECT t."Id", t."Nro", t."DriverName", t."Status", COUNT(u."Id") AS exact_match_count
  FROM "Trips" t
  LEFT JOIN "Users" u ON u."Role" = 'Conductor' AND u."Name" = t."DriverName"
  GROUP BY t."Id", t."Nro", t."DriverName", t."Status"
)
SELECT "Id", "Nro", "DriverName", "Status", exact_match_count
FROM match_counts
WHERE "Status" IN ('Pendiente', 'EnRuta', 'Revision') AND exact_match_count <> 1
ORDER BY "Status", "Nro";

-- 4. Coincidencias tras trim/case-fold, solo para que un revisor priorice diferencias.
-- Este resultado NO debe usarse para otorgar acceso ni cambiar asignaciones automáticamente.
SELECT t."Id", t."Nro", t."DriverName", t."Status",
       COUNT(u."Id") AS normalized_candidate_count
FROM "Trips" t
LEFT JOIN "Users" u
  ON u."Role" = 'Conductor'
 AND LOWER(BTRIM(u."Name")) = LOWER(BTRIM(t."DriverName"))
WHERE t."Status" IN ('Pendiente', 'EnRuta', 'Revision')
GROUP BY t."Id", t."Nro", t."DriverName", t."Status"
HAVING COUNT(u."Id") <> 1
ORDER BY t."Status", t."Nro";
```

En la consulta 2, `exact_match_count=0` identifica viajes sin conductor correspondiente y `>1` asignaciones ambiguas. La consulta 3 lista los casos pendientes, en ruta o revisión que podrían quedar inaccesibles. La consulta 4 solo ayuda a localizar candidatos con diferencias de formato; todo emparejamiento necesita revisión humana. A futuro conviene una FK `DriverId` nullable inicialmente y una conciliación supervisada antes de imponer obligatoriedad; esa migración requiere autorización aparte.

## Pruebas y límites

La suite previa se conservó y se ejecutó: 19 verificaciones estáticas, 78 comprobaciones PostgreSQL y 15 HTTP, total **112/112 aprobadas**. Se añadieron ocho comprobaciones sintéticas de ownership y diez comprobaciones PostgreSQL reales de migración/compatibilidad, total de la corrida **130 aprobadas**. La prueba se ejecutó solo contra `127.0.0.1` con una base local y proveedor de almacenamiento simulado; no usó credenciales reales ni llamadas a Cloudinary. El fallo inicial al iniciar el host HTTP se debió al proveedor Windows Event Log sin permisos; el host de pruebas ahora registra en consola, conserva errores/excepciones y la corrida completa finalizó en código 0.

`dotnet restore` pasó para backend y verificador; ambos builds pasaron con 0 errores y 0 advertencias en la última compilación incremental. `dotnet publish -c Release` pasó, con 17 advertencias `CS8618` preexistentes sobre propiedades de modelos/DTO sin valor inicial; no se suprimieron. La comprobación `dotnet ef migrations has-pending-model-changes` pasó. La auditoría NuGet de ambos proyectos no reportó vulnerabilidades. `npm ci` instaló 240 paquetes y reportó cero vulnerabilidades (emitió una advertencia de paquete ESLint obsoleto); `npm run build` pasó al recibir un `VITE_API_URL` local sintético; `npm run lint`, `npm audit` y `npm audit --omit=dev` pasaron, ambos audits con cero vulnerabilidades. `git diff --check` pasó; Git emitió advertencias de conversión LF/CRLF únicamente. La imagen Docker no se construyó porque el daemon local no estaba disponible.

No se pudo ejecutar E2E en navegador porque el host de navegación no estaba disponible. Tampoco se probaron cámara física, permisos del dispositivo ni una subida real a Cloudinary. Estas pruebas siguen pendientes; los pasos propuestos están en `docs/phase-7d-manual-phone-cloudinary.md`. La corrida cubre endpoints HTTP reales con almacenamiento simulado, no sustituye pruebas visuales del frontend ni la validación móvil.

## Riesgos restantes

| Riesgo | Nivel/urgencia | Acción |
| --- | --- | --- |
| Credenciales PostgreSQL y Cloudinary en historial Git público | **Crítico: bloquear despliegue** | Revocar/rotar de forma coordinada y revisar accesos; no reescribir historial sin un plan autorizado |
| Viajes sin conductor literal único, especialmente `EnRuta` | **Crítico: bloquear despliegue** | Ejecutar las consultas en una revisión autorizada y aprobar conciliación antes de modificar datos |
| Variables de producción aún no verificadas y Vercel/Render no configurados en esta fase | **Crítico: bloquear despliegue** | Preparar configuración secreta y confirmar origen, puerto, CORS y conectividad en mantenimiento autorizado |
| Prueba PostgreSQL del escenario B con índices preexistentes no ejecutada | **Bloqueo de verificación de esta fase** | Requiere autorizar explícitamente una base estrictamente desechable con esos índices; la instrucción vigente prohíbe crearlos o borrarlos |
| No había Docker daemon disponible para construir la imagen localmente | **Alto antes de liberar** | El `dotnet publish` pasó y el Dockerfile apunta a las imágenes 10.0; construir/verificar la imagen en CI o preproducción antes de autorizar despliegue |
| .NET 10 ya está seleccionado pero la imagen/runtimes del proveedor no se verificaron mediante un despliegue | **Alto antes de liberar** | Confirmar la imagen oficial actual y startup en un entorno de preproducción autorizado |
| Cámara, permisos, visualización móvil y Cloudinary real no probados | **Alto antes de aceptación funcional** | Completar las listas manuales con teléfono y cuenta de pruebas no productiva |
| Contraseñas/carnets almacenados en texto plano y carnet usado como secreto | **Alto, mejora de seguridad posterior** | Diseñar cambio de autenticación y migración de hashes aprobada; no transformar cuentas durante esta fase |
| URLs de imagen Cloudinary públicas | **Alto, decisión de arquitectura** | Evaluar recursos privados/firmados y política de acceso sin cambiar URLs históricas unilateralmente |
| Token accesible desde `sessionStorage` ante XSS | **Medio-alto** | Revisar CSP/superficie XSS y valorar cookie segura en una fase aparte |
| Limitador de intentos local por instancia | **Medio** | Usar almacenamiento distribuido si se escalan varias instancias |
| Orfandad de assets Cloudinary si falla la limpieza | **Medio operativo** | Alertar y planificar conciliación/limpieza aprobada; nunca borrar sin comprobar referencias |
| Eliminación de fotos en viajes aprobados | **Decisión de negocio** | El usuario mantuvo la regla actual; acordar si se requiere restricción adicional |

## Guía manual de móvil y Cloudinary

Consultar `docs/phase-7d-manual-phone-cloudinary.md`. Las pruebas de dispositivo deben usar viajes y datos sintéticos, HTTPS o localhost, un teléfono autorizado y una cuenta Cloudinary separada de producción. Nunca cargar fotos de clientes. No dar por aprobada la captura, reemplazo, persistencia ni eliminación hasta observar cada resultado.

## Despliegue futuro: no ejecutado

1. Verificar rama, diff revisado, respaldos de base y referencias de assets; preparar una ventana de mantenimiento y contactos de respuesta.
2. Registrar la migración actualmente aplicada desde `__EFMigrationsHistory`, estructura real y estado de migración; revisar el SQL exacto de la migración fotográfica. No continuar si aparece una discrepancia no explicada.
3. Ejecutar las consultas de conductores en modo solo lectura bajo autorización. Preparar un listado para resolución manual; no ajustar nombres ni viajes automáticamente.
4. Coordinar la rotación de secretos expuestos y confirmar que nuevas credenciales funcionan en preproducción antes de revocar las anteriores. Rotar también JWT y planear que todos los usuarios inicien sesión otra vez.
5. Configurar en Render las variables documentadas, `ASPNETCORE_ENVIRONMENT=Production`, CORS HTTPS exacto, puerto 10000, y `PhotoRequirements__ActiveVersion=1`. Configurar en Vercel `VITE_API_URL` con el origen correcto del backend.
6. Ejecutar restore, build, publish, auditorías y comprobaciones de esquema en la candidata exacta que se va a liberar. Generar el SQL desde la última migración realmente aplicada hasta `20261212110157_AddPhotoRequirementVersionAndEvidenceCode`, revisarlo y aplicarlo bajo procedimiento aprobado; verificar que no contiene actualizaciones de filas ni operaciones de índices.
7. Desplegar backend y frontend compatibles en una ventana coordinada. Comprobar HTTPS/CORS, login de Admin, Operaciones y Conductor, `401/403`, lista y detalle, evidencia histórica, carga/reemplazo/eliminación autorizada y logs sin secretos.
8. Confirmar que viajes existentes permanecen con versión nula/V1 efectiva y que la configuración sigue en 1. No habilitar V2 durante esta operación.
9. Comunicar a usuarios que la sesión se reinició y pedir nuevo inicio de sesión. Vigilar errores de autenticación, conectividad, almacenamiento y registros históricos durante la ventana acordada.

## Rollback seguro

- Mantener la base migrada y sus columnas nuevas; no ejecutar `Down` ni restaurar una copia antigua por rutina.
- Si la interfaz falla, volver a una versión frontend compatible con el backend autenticado actual.
- Si falla el backend, corregir hacia delante o volver a una versión que conserve autenticación JWT y compatibilidad con las columnas nullable. No reactivar endpoints anónimos.
- Dejar `PhotoRequirements__ActiveVersion=1`; si se hubiese activado en el futuro, volver a 1 solo detiene la asignación a viajes nuevos y no altera versiones V2 ya persistidas.
- No borrar columnas, filas, fotos ni assets durante un rollback funcional. Una restauración de base de datos sería un procedimiento de desastre separado, con evaluación de pérdida de operaciones posteriores y autorización explícita.

## Dictamen

La candidata **queda bloqueada para despliegue**: los secretos comprometidos aún requieren rotación coordinada; falta auditar asignaciones reales de conductores y preparar la configuración de los proveedores; el escenario PostgreSQL B fue excluido por la instrucción de no crear/borrar índices; y las pruebas de navegador, teléfono y Cloudinary siguen pendientes. Los controles automatizados completados y la prueba real PostgreSQL A no muestran regresiones históricas. V2 permanece desactivada. No se realizó commit, push, despliegue ni conexión a producción.

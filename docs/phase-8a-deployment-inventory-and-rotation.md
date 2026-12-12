# Fase 8A: inventario de despliegue, secretos y liberación

Este documento prepara la revisión autorizada futura. No se inspeccionó ni modificó Render, Vercel, Cloudinary o producción.

## Dockerfile, Render y conexión PostgreSQL

| Elemento | Configuración encontrada | Revisión |
| --- | --- | --- |
| Contexto de compilación | Raíz del repositorio/worktree, `.` | Render debe usar la raíz del repo como contexto si el servicio apunta al `Dockerfile` raíz |
| Exclusiones del contexto | `.dockerignore` excluye `.git`, `.env*`, configuraciones locales, `bin/obj`, `node_modules`, `dist`, logs, verificador y uploads | Las credenciales de ejemplo son placeholders; no pasar archivos locales de secretos al contexto |
| Imagen de build | `mcr.microsoft.com/dotnet/sdk:10.0` | SDK .NET 10 estable |
| Publicación | `dotnet publish -c Release -o out` | El directorio `out` es del stage de build; no contiene claves de runtime |
| Imagen final | `mcr.microsoft.com/dotnet/aspnet:10.0` | ASP.NET Core runtime .NET 10 |
| Directorio final | `/app` | El publish se copia a `/app` |
| Puerto | `ASPNETCORE_HTTP_PORTS=10000`, `EXPOSE 10000` | Coincide con el puerto HTTP por defecto de Web Services de Render |
| Inicio | `dotnet Control de viajes.dll` | Configurado como `ENTRYPOINT` JSON |
| Health check | No hay `HEALTHCHECK` Docker ni endpoint `/health` propio | Render usa por defecto comprobación TCP del puerto. Esto confirma que el proceso escucha, no que PostgreSQL responda. No apuntar a Swagger: se habilita solo en Development |
| Aplicación de migraciones | No hay `Database.Migrate`, `EnsureCreated` ni `database update` al iniciar la app | Aplicación manual/revisada de la migración aprobada; el runtime no cambia el esquema al arrancar |
| PostgreSQL | `ConnectionStrings__DefaultConnection` se valida al iniciar, pero la conexión se abre bajo demanda al ejecutar una consulta | Revisar cadena y acceso en el entorno de despliegue; no copiarla a archivos ni al bundle |

Render permite configurar variables y health check del Web Service. Un cambio de variables puede disparar un build/deploy según la opción seleccionada; `Save only` pospone su efecto hasta un despliegue posterior. Elegir la operación coordinada explícitamente. [Variables y secretos de Render](https://render.com/docs/configure-environment-variables), [Web Services y health checks](https://render.com/docs/health-checks).

La compatibilidad del proyecto con .NET 10 quedó comprobada por `dotnet restore`, build y publish locales. En esta máquina el cliente Docker está instalado, pero el daemon no responde y no existe el pipe `docker_engine`; por eso **no se construyó ni ejecutó una imagen**. No instalar Docker ni alterar configuración global como parte de esta fase. Los comandos para una futura estación con Docker disponible:

```powershell
# Desde la raíz del repositorio, con Docker Engine activo.
docker build --pull -f Dockerfile -t terranera/control-viajes:phase8a-local .
docker image inspect terranera/control-viajes:phase8a-local --format '{{.Config.ExposedPorts}}'
```

Para completar la prueba de ejecución, iniciar primero una base PostgreSQL sintética y temporal, accesible desde Docker en una red local aislada; luego ejecutar el contenedor con `--env-file` local fuera del repo que contenga únicamente JWT/Cloudinary de prueba y la cadena PostgreSQL local. Comprobar startup, escuchar en 10000 y hacer un login/detalle sintético. No usar la red del proveedor ni un hostname de producción. No incluir claves como argumentos `--build-arg`: la imagen se compila sin secretos y las variables se pasan solo en runtime. Verificar configuración de imagen/capas con el escáner aprobado antes de redistribuirla.

Plantilla local (placeholders; no es ejecutable hasta sustituirlos con valores exclusivos de prueba y una DB local):

```powershell
docker run --rm --name control-viajes-phase8a `
  --publish 127.0.0.1:10000:10000 `
  --env-file .\phase8a-local-secrets.env `
  terranera/control-viajes:phase8a-local
```

Dejar ese proceso en una consola separada y, desde otra, comprobar el puerto y el arranque en Development (donde Swagger está habilitado):

```powershell
docker ps --filter name=control-viajes-phase8a
docker port control-viajes-phase8a
Test-NetConnection 127.0.0.1 -Port 10000
Invoke-WebRequest 'http://127.0.0.1:10000/swagger/index.html' -UseBasicParsing
```

El primer comando debe mostrar el contenedor activo, el segundo `127.0.0.1:10000`, `TcpTestSucceeded` debe ser `True` y Swagger debe devolver HTTP 200. Finalizar el proceso con `Ctrl+C`; al usar `--rm`, Docker retira solo ese contenedor temporal.

`phase8a-local-secrets.env` debe residir fuera del repositorio; incluir `ASPNETCORE_ENVIRONMENT=Development`, `ASPNETCORE_HTTP_PORTS=10000`, `ConnectionStrings__DefaultConnection=Host=<DB_LOCAL_ALCANZABLE_DESDE_DOCKER>;Port=<PUERTO>;Database=photo_requirements_phase4_<ID>;Username=<USUARIO_SINTETICO>;Password=<CLAVE_SINTETICA>`, `Jwt__Issuer=<ISSUER_DE_PRUEBA>`, `Jwt__Audience=<AUDIENCE_DE_PRUEBA>`, `Jwt__SigningKey=<CLAVE_ALEATORIA_DE_PRUEBA_DE_32_BYTES_O_MAS>`, `Cloudinary__CloudName=<CUENTA_CLOUDINARY_DE_PRUEBA>`, `Cloudinary__ApiKey=<API_KEY_DE_PRUEBA>`, `Cloudinary__ApiSecret=<API_SECRET_DE_PRUEBA>`, `PhotoRequirements__ActiveVersion=1` y `Cors__AllowedOrigins__0=https://<ORIGEN_DE_PRUEBA>`. Una instalación de Docker Desktop puede requerir una dirección del host distinta de `127.0.0.1` dentro del contenedor; usar únicamente la dirección local del clúster sintético. El perfil de este `docker run` no se ejecutó porque no hay daemon.

## Vercel y React Router

| Ajuste | Valor que corresponde al repositorio |
| --- | --- |
| Directorio raíz del proyecto | `logistica-web` |
| Framework | Vite |
| Instalar dependencias | `npm ci` |
| Build | `npm run build` |
| Directorio de salida | `dist` |
| Node | Vercel ofrece actualmente `26.x` como default y también `24.x`; ambos satisfacen el mínimo de Vite 8 (20.19+ o 22.12+). Confirmar la versión elegida en el siguiente build. |
| Variable | `VITE_API_URL=https://<ORIGEN_DEL_BACKEND>` |
| Rutas SPA | `logistica-web/vercel.json` reescribe `/(.*)` a `/index.html` |
| Router | `BrowserRouter`; rutas `/login`, `/dashboard`, `/driver`, `/trip-details/:id`, `/register-exit/:id`, `/register-arrival/:id`, etc. |

La regla SPA hace que abrir o recargar una ruta cliente devuelva `index.html`; React Router resuelve la ruta. La autenticación JWT persiste en `sessionStorage`; el cliente API limita el envío del bearer al origen configurado y responde a `401`/`403` según las reglas existentes. `VITE_API_URL` es público y queda compilado en el bundle. No configurar allí passwords, tokens, claves Cloudinary, connection strings ni secretos JWT. Vercel aplica las variables al crear un deployment nuevo, no a versiones ya desplegadas. [Node en Vercel](https://vercel.com/docs/functions/runtimes/node-js/node-js-versions), [requisitos de Vite 8](https://vite.dev/guide/), [rewrites SPA](https://vercel.com/docs/project-configuration/vercel-json), [variables Vercel](https://vercel.com/docs/environment-variables).

## Inventario definitivo de variables

Ejemplos con placeholders intencionales. En Render se configuran en el Web Service del backend; en Vercel, `VITE_API_URL` se configura por entorno (`Production`, `Preview`, `Development`) solo cuando corresponda.

| Nombre exacto | Servicio | Obligatoria | Sensible | Ejemplo/forma | Error si falta o es inválida |
| --- | --- | --- | --- | --- | --- |
| `ConnectionStrings__DefaultConnection` | Render/backend | Sí | Sí | `Host=<PG_HOST>;Port=<PG_PORT>;Database=<DB>;Username=<ROLE>;Password=<SECRET>;SSL Mode=<MODO>` | El backend falla al iniciar si está vacía; la primera consulta falla si no conecta |
| `Cloudinary__CloudName` | Render/backend | Sí | No (identificador de entorno) | `<CLOUD_NAME_DE_ESE_ENTORNO>` | El backend falla al iniciar; sin identidad de entorno no configura el proveedor |
| `Cloudinary__ApiKey` | Render/backend | Sí | Sí; tratarla como credencial y mantenerla solo en backend | `<API_KEY>` | El backend falla al iniciar y Cloudinary no autentica operaciones |
| `Cloudinary__ApiSecret` | Render/backend | Sí | **Sí** | `<API_SECRET>` | El backend falla al iniciar; operaciones firmadas no autentican |
| `Jwt__Issuer` | Render/backend | Sí | No | `https://<ISSUER_ESTABLE>` | La configuración JWT invalida y el backend falla al iniciar |
| `Jwt__Audience` | Render/backend | Sí | No | `https://<AUDIENCIA_PREVISTA>` | Los tokens no validan para la audiencia correcta; configuración faltante bloquea startup |
| `Jwt__SigningKey` | Render/backend | Sí | **Sí** | `<SECRETO_ALEATORIO_DE_AL_MENOS_32_BYTES_UTF8>` | Startup falla si falta o mide menos de 32 bytes; un cambio invalida sesiones previas |
| `Jwt__LifetimeMinutes` | Render/backend | No (default 30) | No | `30` (rango 5–60) | Valores fuera del rango bloquean la configuración/login |
| `Cors__AllowedOrigins__0` | Render/backend | Sí en Production | No | `https://<DOMINIO_VERCEL>` sin path | Production no inicia sin origen; wildcard, ruta o HTTP no se aceptan |
| `Cors__AllowedOrigins__1` | Render/backend | No | No | `https://<SEGUNDO_ORIGEN_EXACTO>` | Se rechaza si no es origen HTTPS exacto; usar índices contiguos para listas |
| `PhotoRequirements__ActiveVersion` | Render/backend | No (default 1) | No | `1` | Valores fuera de 1/2 bloquean startup; mantener `1` hasta la fase autorizada de V2 |
| `ASPNETCORE_ENVIRONMENT` | Render/backend | Sí como configuración del servicio | No | `Production` | Sin valor explícito puede aplicarse comportamiento del entorno equivocado; CORS estricto depende de Production |
| `ASPNETCORE_HTTP_PORTS` | Imagen/backend | Definida por el Dockerfile | No | `10000` | Puerto distinto del puerto de servicio puede dejar la instancia fuera de servicio |
| `VITE_API_URL` | Vercel/frontend | Sí en cada build | No; valor público | `https://<ORIGEN_DEL_BACKEND>` | Build falla si falta; un origen incorrecto deja al frontend sin API |

ASP.NET Core convierte `__` en `:` para configuración jerárquica; por ejemplo, `Jwt__Issuer` representa `Jwt:Issuer`. [Configuración ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-10.0).

## Procedimiento coordinado de rotación

La Fase 7D encontró un secreto de PostgreSQL en `appsettings.json` y otro ejemplo con valor real en `Control de viajes.http`, además de credenciales Cloudinary en configuración versionada. Se retiraron del candidato actual, pero siguen visibles en commits públicos. No fueron usados. La rotación debe programarse como tarea prioritaria separada y **no esperar a habilitar V2**.

### PostgreSQL

1. La persona DBA y la persona responsable de Render elaboran, sin pegar secretos en tickets, el inventario de servicios/apps que usan el login expuesto: como mínimo el backend Render; revisar también procesos de mantenimiento, respaldos, otras instancias, desarrollo y herramientas HTTP.
2. Confirmar el mecanismo de autenticación y permisos actuales con una revisión autorizada. Preparar una identidad login nueva con únicamente los permisos efectivos necesarios para el runtime; separar permisos de migración si la política actual lo permite. No ampliar permisos de la app.
3. Probar esa identidad en un entorno aislado con esquema y versión de PostgreSQL compatibles. Generar su password en el gestor de secretos, no en Git ni en la línea de comandos/historial del shell.
4. Coordinar ventana breve. Guardar el nuevo `ConnectionStrings__DefaultConnection` en Render y seleccionar conscientemente el modo de aplicación: Render puede desplegar al guardar variables. Mantener el login antiguo activo solo durante la validación inmediata para evitar una interrupción mientras se comprueba el nuevo.
5. Verificar arranque, conexión autenticada a través de un flujo autorizado y lectura acotada; inspeccionar los logs de arranque/errores de PostgreSQL. No registrar cadenas ni tokens. Si no conecta, corregir el nuevo login/config mientras el anterior todavía esté disponible.
6. Una vez confirmadas nuevas conexiones del backend y transacciones exitosas, revocar la credencial antigua expuesta. Verificar con el DBA que una conexión de prueba de la identidad antigua es rechazada, y retirar referencias guardadas en todos los consumidores inventariados.
7. Si la ruta nueva falla antes de revocar la antigua, restaurar temporalmente la configuración operativa conocida mientras se repara el login nuevo. Si ya fue revocada, crear y validar otra identidad nueva; no volver a publicar el secreto antiguo. Documentar la intervención sin incluir valores.

Si el proveedor no permite dos logins activos, se requiere ventana acordada de interrupción: preparar valor nuevo de forma segura, coordinar cambio de DB y Render en secuencia inmediata, reiniciar, validar y recuperar creando otra credencial si falla. No hacer un cambio de password in-place sin ventana.

### Cloudinary y JWT

1. La persona con rol Cloudinary autorizado inventaría consumidores de la clave expuesta: backend Render, servicios auxiliares y procesos de prueba. La consola Cloudinary permite generar una nueva pareja API key/secret manteniendo la anterior activa durante el cambio.
2. Configurar el nuevo `Cloudinary__ApiKey`/`Cloudinary__ApiSecret` en el gestor de secretos del backend de prueba o producción autorizada. Confirmar firma/startup y una operación sintética de prueba en un entorno Cloudinary no productivo cuando esté disponible.
3. Aplicar variables al backend; verificar que la instancia activa con las claves nuevas completa la operación. Deshabilitar luego la clave antigua en Cloudinary y comprobar que falla una verificación controlada de dicha clave sin afectar la nueva.
4. Si falla antes de deshabilitar la antigua, volver al valor previo de forma temporal y reparar. Si ya se deshabilitó, generar otra pareja; no dejar habilitada la pareja expuesta como rollback.
5. Revisar los registros de uso/acceso disponibles en Cloudinary, actividad de despliegue Render y logs PostgreSQL disponibles para el periodo desde la exposición. Registrar hallazgos con hora/servicio, sin guardar tokens, firmas ni claves en el informe.
6. Emitir un nuevo `Jwt__SigningKey` aleatorio si el propietario decide hacerlo durante la misma ventana de cutover. Cambiarlo invalida sesiones activas; avisar a usuarios que vuelvan a iniciar sesión. Nunca reutilizar claves que hayan aparecido en Git.

Cloudinary documenta el flujo sin interrupción: crear una nueva pareja, actualizar todos los consumidores, probar y luego deshabilitar la vieja. Render aplica variables según la opción de deploy elegida; Vercel necesita deployment nuevo para nuevas variables frontend. [Rotación Cloudinary](https://cloudinary.com/documentation/developer_onboarding_faq_find_credentials), [aplicación de variables Render](https://render.com/docs/configure-environment-variables), [variables Vercel](https://vercel.com/docs/environment-variables).

## Revisión de consultas de solo lectura

El archivo `phase-8a-production-readonly-review.sql` contiene únicamente consultas `SELECT`. Ejecutar A0 primero; si A1 devuelve `NULL`, no ejecutar A2/A3 porque todavía no hay historial EF. En A3, `add_users_index_migration_rows` y `photo_migration_rows` deben leerse como conteos del historial, no como permiso para reparar migraciones. A4 devuelve solo nombres/definiciones de índices para comparar con el resultado autorizado; diferencias parciales requieren investigación. A5 muestra presencia, tipo y nulabilidad de cada columna.

B1 devuelve el total y conteos por estado; B2 aísla `Pendiente`, `EnRuta` y `Revision`; B3/B5 cuentan filas todavía nulas y se ejecutan solo si A5 confirma las columnas; B4 agrupa fotos por tipo sin mostrar URLs. C1 resume cuántos grupos de conductores tienen nombres repetidos y cuántas cuentas los integran; C2 agrupa viajes por estado y número de coincidencias literales exactas (`1` inequívoca, `0` ninguna, `>1` ambigua); C3 resume las asignaciones activas que la nueva autorización rechazaría. D1 resume con booleanos columnas nullable e índices esperados; cualquier `false` o ausencia debe revisarse contra el esquema/migraciones reales antes de planear cambios. Ninguna consulta escribe datos, asigna conductores ni decide una conciliación.

## Verificaciones locales de Fase 8A — 12 de diciembre de 2026

- **140/140 verificaciones aprobadas**: las 112 previas, 8 de ownership y 20 de migración PostgreSQL (10 del escenario A y 10 del escenario B). La salida final del verificador terminó con código 0.
- El escenario B se ejecutó en un clúster temporal de PostgreSQL 18 escuchando solo en `127.0.0.1:55490`, con la base `photo_requirements_phase4_8a_20261212` y rol sintético. El código bloquea hosts fuera de loopback y nombres que no comienzan con `photo_requirements_phase4_`.
- Al terminar se eliminó esa base y se detuvieron/eliminaron únicamente los dos directorios de clúster temporales de Fase 8A, tras verificar sus rutas, PID y puertos exactos. No queda una instancia temporal en ejecución.
- Se aplicó la cadena oficial previa a la migración fotográfica, se confirmó que no contenía `AddUsersIndex`, se crearon en esa base desechable únicamente los dos índices con las definiciones originales (`IX_Users_Role_Password` y `IX_Users_Username`) y se aplicó `20261212110157_AddPhotoRequirementVersionAndEvidenceCode`.
- Las definiciones completas de ambos índices fueron idénticas antes/después. Permanecieron iguales los viajes y fotos sintéticos: IDs, estados, fechas, URLs, tipos, GPS y cantidades; la versión histórica y `EvidenceCode` quedaron `NULL`. El historial aplicado coincide exactamente con las migraciones del candidato; no aparece `AddUsersIndex`; viajes nuevos guardan V1/V2 según configuración; EF no detectó cambios pendientes.
- `dotnet restore` pasó para backend y verificador; ambos `dotnet build` pasaron con cero advertencias/errores; `dotnet publish -c Release` pasó. `dotnet ef migrations has-pending-model-changes --no-build` informó que el modelo no tiene cambios. El primer intento de EF sin `--no-build` no pudo leer el `NuGet.Config` del perfil de Windows desde el sandbox; la restauración autorizada y la comprobación sobre el build compilado terminaron correctamente.
- `npm ci` instaló 240 paquetes con 0 vulnerabilidades; `npm run build` y `npm run lint` pasaron. `npm audit` y `npm audit --omit=dev` reportaron 0 vulnerabilidades. `dotnet list package --vulnerable --include-transitive` no halló paquetes vulnerables en backend ni verificador.
- `PhotoRequirements__ActiveVersion` se mantuvo en `1` en el candidato. El V2 empleado en las comprobaciones fue solo configuración sintética de test; no se cambió producción ni proveedor alguno.
- La consulta `docker version` volvió a confirmar cliente Docker 28.1.1 pero sin daemon/pipe `docker_engine`; **no se construyó ni ejecutó imagen**. No instalar Docker ni modificar el sistema.
- El intento de navegador confirmó que el host de automatización no está disponible (`browser access host unavailable`; inventario de navegadores vacío). No se ejecutó E2E visual, ni prueba de cámara física, ni carga Cloudinary real. Los resultados no ejecutados siguen pendientes; ver `phase-8a-phone-manual-checklist.md`.
- El bloque de escenario B que figuraba pendiente en el informe de Fase 7D queda resuelto por esta corrida; el informe de 7D sigue describiendo fielmente el estado al cerrarse esa fase. La candidata **no está lista para despliegue**: las consultas reales, rotación de credenciales, validación manual y ejecución Docker/preproducción aún requieren sus responsables y autorización.

`Vercel` actualmente documenta `26.x` como versión Node predeterminada, con `24.x` y `22.x` también disponibles. `Vite 8` requiere Node 20.19+ o 22.12+; en el proyecto se usó la rama actual de Node y se recomienda fijar una versión soportada explícitamente solo después de comprobar el build del proyecto. [Versiones Node soportadas por Vercel](https://vercel.com/docs/functions/runtimes/node-js/node-js-versions), [requisitos de Vite](https://vite.dev/guide/).

## Plan final de liberación (ningún paso ejecutado)

**A. Verificaciones de producción autorizadas.** Ejecutar primero las consultas de `phase-8a-production-readonly-review.sql` con una persona autorizada, una sesión de solo lectura y salida agregada. Confirmar qué migraciones están aplicadas, si existen los dos índices, estado de columnas y asignaciones de conductores. No cambiar filas durante esta revisión.

**B. Rotación de credenciales.** Completar y documentar la rotación anterior en una operación prioritaria coordinada. No depender de activar V2. Verificar revocación de claves antiguas y credenciales nuevas en todos sus consumidores.

**C. Respaldo y esquema.** Acordar un respaldo verificable antes de modificar el esquema. Comparar `__EFMigrationsHistory`, índices y columnas del reporte autorizado con el SQL generado. Resolver filas inconsistentes antes de continuar. Aplicar únicamente la migración fotográfica revisada. No aplicar `AddUsersIndex` desde el candidato ni autoejecutar migraciones al arrancar.

**D. Backend/frontend autenticados con V1.** Configurar Render y Vercel con la tabla anterior; construir/ejecutar Docker en CI o preproducción; desplegar backend y frontend compatibles en ventana coordinada. Mantener `PhotoRequirements__ActiveVersion=1`. Indicar que JWT cambia sesiones y requerir nuevo login.

**E. Validación de roles e históricos.** Confirmar login Admin, Operaciones y Conductor; `401/403`; consultar viajes V1/históricos, fotos, eventos y panel administrativo. Confirmar que estados, fotos y fechas existentes no cambiaron y que no se exige evidencia adicional.

**F. Activación futura de V2.** Solo después de aprobación de producto y aceptación de las pruebas físicas/de navegador, cambiar `PhotoRequirements__ActiveVersion=2` en backend en un despliegue coordinado. No cambiar frontend ni pedir a usuarios que capturen evidencia hasta confirmar ambos lados.

**G. Primer viaje nuevo bajo V2.** Crear un viaje piloto nuevo y autorizado; comprobar que persistió `PhotoRequirementVersion=2`, toma las cuatro evidencias AGESA y cinco NOVELIS, y guarda los horarios de subida. Asegurar que viajes previos continúan null/V1 y su estado no cambia.

**H. Recuperación compatible.** Para detener asignaciones futuras, volver el valor activo a 1. Mantener backend compatible con JWT, columnas nullable y lecturas/escrituras de evidencia V2 ya persistida. Corregir hacia delante o volver a versión compatible. No borrar columnas, reasignar versiones, eliminar fotos ni reabrir estados como rollback.

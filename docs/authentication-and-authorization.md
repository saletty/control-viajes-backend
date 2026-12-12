# Autenticación y autorización

## Identidad y sesión

`POST /api/Auth/login` conserva el acceso de Administración y Operaciones; `POST /api/Auth/login-driver` conserva el ingreso por carnet. Ambos emiten JWT firmados por el servidor, con `sub` igual al `User.Id` persistente, `name`, `role`, `username`, emisor, audiencia, vigencia y `jti`. La duración permitida es de 5 a 60 minutos y el valor predeterminado es 30. No hay refresh tokens.

El frontend conserva las pantallas existentes y guarda la sesión en `sessionStorage`. Las sesiones anteriores con `fake-jwt-token` se descartan; los usuarios deben volver a iniciar sesión. El cliente centralizado adjunta `Authorization: Bearer` solo a solicitudes del origen configurado de la API. Las solicitudes a Cloudinary, imágenes y otros orígenes no reciben el token. Un `401` limpia la sesión una sola vez aunque varias solicitudes fallen a la vez; un `403` conserva la sesión y muestra falta de permisos.

## Configuración

Configurar de forma segura en el entorno del backend:

| Variable | Requisito |
| --- | --- |
| `Jwt__Issuer` | Emisor estable, obligatorio |
| `Jwt__Audience` | Audiencia prevista para esta aplicación, obligatoria |
| `Jwt__SigningKey` | Clave aleatoria de al menos 32 bytes UTF-8; no guardar en Git ni en `appsettings.json` |
| `Jwt__LifetimeMinutes` | Entero entre 5 y 60; predeterminado 30 |
| `Cors__AllowedOrigins__0` | Origen exacto del frontend en HTTPS, sin ruta, query ni comodín; agregar índices adicionales si se requieren más orígenes |

La aplicación falla al iniciar si la configuración JWT está incompleta o si Producción no tiene orígenes CORS HTTPS exactos. CORS no sustituye la autenticación. No se añadió una clave de desarrollo predeterminada.

## Matriz de permisos

| Recurso/operación | Público | Conductor | Operaciones | Admin |
| --- | --- | --- | --- | --- |
| Iniciar sesión por usuario/contraseña o carnet | Sí | Sí | Sí | Sí |
| Listar viajes | No | No | Sí | Sí |
| Consultar viaje, fotos, eventos o videos | No | Solo viaje asignado | Sí | Sí |
| Crear/editar/eliminar viaje; aprobar/rechazar | No | No | Sí | No |
| Iniciar/finalizar viaje | No | Solo viaje asignado | No | No |
| Cargar/reemplazar fotos | No | Solo viaje asignado | Sí | Sí |
| Eliminar fotos | No | No | Sí | Sí |
| Crear/listar conductores | No | No | Sí | No |
| Listar/crear unidades | No | No | Sí | No |
| Cargar eventos o videos | No | Solo viaje asignado | No | No |

`GET /api/Trips/driver/{name}` mantiene el contrato anterior, pero el parámetro `name` no decide la identidad ni la asignación: el servidor devuelve los viajes del conductor autenticado. El rol o nombre enviados en el cuerpo o query nunca conceden permisos.

## Asignación de viajes

El modelo actual de `Trip` guarda `DriverName`, no una FK a `User.Id`; no se creó una migración de autenticación. El JWT identifica por `User.Id`, y el servidor permite acceso de conductor solo si existe exactamente un usuario `Conductor` con el mismo nombre que `Trip.DriverName`. Las asignaciones con nombre ausente, distinto o duplicado fallan cerradas. No se conceden viajes por coincidencias parciales. Esta compatibilidad no autoriza acceso ambiguo, pero puede impedir que un conductor legítimo vea viajes con nombres históricos inconsistentes.

Antes del despliegue se requiere una revisión de solo lectura de nombres duplicados y viajes sin correspondencia inequívoca. Si hay casos, preparar una tabla de conciliación revisada; una FK persistente sería una migración futura, separada y con respaldo, no parte de esta fase.

## Credenciales, límites y datos

Las contraseñas de Administración/Operaciones y los carnets de conductores siguen en texto plano en el modelo existente. No se cambiaron credenciales, carnets ni roles. El carnet sigue actuando como secreto de ingreso y debe tratarse como tal. El login devuelve mensajes genéricos y no devuelve la contraseña/carnet. Las respuestas de creación de conductor y de lista exponen solo los campos operativos necesarios.

El limitador aplica cinco fallos por identidad y 120 por IP en ventanas de 15 minutos. Las claves internas se guardan como hashes; no se registran contraseñas, carnets ni JWT. El estado del limitador es local a cada proceso, por lo que varias instancias pueden eludir límites coordinados. Si se usan varias instancias, reemplazarlo por un limitador distribuido antes de ampliar réplicas.

`sessionStorage` limita la persistencia de la sesión al contexto del navegador, pero un XSS aún podría leerla. Próxima etapa de credenciales: definir una política de restablecimiento; agregar hash de contraseña con algoritmo de propósito general vigente; verificar hashes y migrar al iniciar sesión; retirar la verificación en texto plano en una ventana aprobada; separar el carnet identificador de un secreto autenticador. No ejecutar una conversión masiva automática.

Las URL de imágenes existentes en Cloudinary siguen siendo URL públicas accesibles a quien las conozca. JWT protege las rutas de la API, no convierte esos recursos CDN en privados; cambiar la visibilidad de Cloudinary queda fuera de esta fase.

## Compatibilidad y despliegue futuro

Los cambios de autenticación no escriben viajes, fotos, estados, fechas ni códigos de evidencia; no recalculan requisitos ni activan V2. La autenticación usa columnas existentes y no agrega migraciones.

Plan propuesto, sin ejecutar:

1. Completar la revisión de nombres/conductores y preparar un entorno aislado con datos sintéticos.
2. Cargar emisor, audiencia, clave aleatoria y orígenes HTTPS exactos en el gestor de secretos/configuración del servicio.
3. Desplegar frontend y backend compatibles en una misma ventana breve; comunicar el nuevo inicio de sesión y pedir recarga de pestañas antiguas.
4. Verificar inicio de sesión para los tres roles, API, CORS, carga de evidencia, errores `401/403` y viajes históricos antes de cerrar mantenimiento.
5. Si algo falla, mantener los endpoints sensibles cerrados y corregir hacia delante o volver a una pareja de versiones que siga exigiendo autenticación. No reabrir el backend anterior sin autenticación.

No se modificaron Render, Vercel, Cloudinary ni producción. La candidata de Fase 7D apunta a `net10.0` y usa imágenes oficiales .NET 10 LTS; confirmar la disponibilidad de esa imagen en el entorno autorizado antes del despliegue. [Política oficial de soporte de .NET](https://learn.microsoft.com/en-us/dotnet/core/releases-and-support).

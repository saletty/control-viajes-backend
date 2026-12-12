# Fase 7A: persistencia e integridad de fotografías

## Causa y diferencias de almacenamiento

Las altas ya usaban `ITripPhotoStorage` y `CloudinaryTripPhotoStorage`, pero `PUT /api/TripPhotos/update/{id}` guardaba las imágenes reemplazadas bajo `wwwroot/uploads`. Ese directorio puede ser efímero en el host y no comparte la persistencia del servicio Cloudinary.

El borrado anterior también construía un `public_id` a partir del último segmento de cualquier URL y llamaba a Cloudinary antes de eliminar la fila PostgreSQL. Para rutas locales o URLs de otro origen esa inferencia era insegura; si después fallaba PostgreSQL, la fila podía apuntar a una imagen ya borrada.

## Flujo de reemplazo

1. Valida que se haya recibido un archivo y obtiene el viaje asociado a la foto.
2. Toma el bloqueo PostgreSQL del viaje y vuelve a consultar la foto para evitar operar sobre datos obsoletos.
3. Sube la imagen con `ITripPhotoStorage` a `trips/photos` con un identificador nuevo e independiente. No sobrescribe el objeto actual.
4. Cambia solamente `Url` y `CreatedAt`; conserva `Id`, `TripId`, `Type`, `EvidenceCode`, GPS, fecha de captura y relaciones.
5. Guarda, recarga desde PostgreSQL y confirma la transacción. La respuesta exitosa mantiene `message`, `url`, `id`, `tripId`, `type`, `evidenceCode` y `createdAt`.
6. Después del commit, verifica que ninguna otra fila use la URL o el mismo `public_id` anterior y solicita su borrado seguro. El borrado se limita a URLs HTTPS de `res.cloudinary.com`, puerto estándar, sin credenciales embebidas, con el cloud name configurado, recurso `image/upload`, versión y carpeta `trips/photos`. Se reconoce el mismo recurso aunque la URL incluya transformaciones. Rutas `/uploads/...`, URLs desconocidas y formas no canónicas se dejan intactas.

El `public_id` generado usa un GUID sin reutilización. La capa de almacenamiento devuelve temporalmente URL e identificador; no se guarda un nuevo campo ni se requiere migración. `CreatedAt` se asigna con una precisión mínima de un milisegundo posterior al valor previo cuando las dos operaciones son demasiado cercanas, y la respuesta toma el valor recargado de PostgreSQL.

## Fallos y compensación

- Si la carga falla, el reemplazo no cambia la fila ni elimina el archivo anterior. La capa intenta limpiar el identificador recién reservado para cubrir una respuesta de Cloudinary perdida después de aceptar el archivo.
- Si falla `SaveChanges` o el commit, intenta confirmar el rollback. Solo tras confirmarlo consulta si la URL nueva quedó referenciada y limpia el asset exacto si está huérfano.
- Si no puede confirmar el rollback, no intenta borrar el asset nuevo, porque no puede descartar que PostgreSQL lo haya referenciado.
- Si falla la limpieza del asset nuevo, el error queda registrado en el log del backend; la fila original permanece intacta.
- Cuando el reemplazo ya fue confirmado y falla la limpieza del asset anterior, se conserva el reemplazo y se registra el posible huérfano. PostgreSQL y Cloudinary no comparten una transacción distribuida.

## Eliminación

La eliminación conserva la validación de usuario y roles `Operaciones`/`Admin`. Primero elimina y confirma la fila en PostgreSQL; después limpia el recurso únicamente si ninguna otra fila referencia esa URL. Si Cloudinary falla o la URL no pertenece al espacio administrado, no se revierte la fila ya confirmada: el error se registra y puede quedar un objeto huérfano. Las rutas locales históricas no se borran mediante Cloudinary ni se eliminan por inferencia.

La regla existente que permite a Operaciones o Admin eliminar fotos de viajes aprobados se conserva deliberadamente. En V2 una eliminación manual puede dejar una evidencia faltante aunque el estado continúe aprobado; definir una política de bloqueo/restauración requiere una decisión de negocio separada.

## Historial y concurrencia

No se ejecutan migraciones, tareas masivas ni cambios de estado. Las fotos se cambian únicamente por la operación manual solicitada. Los viajes `null`/V1 no reciben reglas nuevas; los viajes V2 conservan `EvidenceCode` al reemplazar. Reemplazo, altas y eliminación toman el bloqueo de fila del viaje para serializar operaciones concurrentes incluso para viajes anteriores a V2.

La galería de `TripDetails.jsx` no contiene una acción de reemplazo dedicada. El flujo fotográfico existente de `PhotoRegistration.jsx` sí pasa `photoId` a `CameraUpload.jsx`, que usa el `PUT` actual y regresa al registro; al volver, el componente vuelve a consultar las fotos. Como la respuesta exitosa conserva el contrato, no fue necesario modificar `TripDetails.jsx`, `PhotoRegistration.jsx` ni `CameraUpload.jsx` en esta fase.

## Riesgos pendientes

- La limpieza posterior al commit puede fallar y dejar un objeto Cloudinary huérfano; no hay cola de reintentos ni reconciliación automática.
- El bloqueo de fila del viaje se mantiene durante la llamada al almacenamiento. Una respuesta lenta de Cloudinary puede retrasar otras fotos o transiciones del mismo viaje.
- Al reemplazar una ruta local histórica, el registro pasa a Cloudinary, pero el archivo local antiguo se conserva para no borrar archivos por inferencia.
- El endpoint de reemplazo no tiene una comprobación explícita de rol en el controlador actual. Esta fase no amplía ni cambia permisos; revisar esa autorización por separado antes de exponer el endpoint públicamente.
- No se altera la política que permite eliminar evidencia de viajes aprobados.

## Pruebas

Las pruebas de integración usan una implementación simulada de `ITripPhotoStorage` y una base PostgreSQL local desechable. No hacen solicitudes reales a Cloudinary, no usan fotografías de clientes y no se conectan a producción. Incluyen reemplazos V1/V2/históricos, fallos simulados de subida/guardado/limpieza, respuestas JSON, identidad de filas, protección de URLs compartidas, carreras de reemplazo y de reemplazo-eliminación, permisos de borrado y conservación del estado.

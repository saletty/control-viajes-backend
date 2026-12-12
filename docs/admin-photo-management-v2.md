# Panel administrativo: evidencias fotográficas

## Comportamiento de la interfaz

- Los encabezados visibles son “Ingreso a Aduana”, “Fotos de Parqueo AGESA” y “Fotos de Parqueo NOVELIS”. Los valores internos `FRONTERA`, `SALIDA` y `LLEGADA`, las rutas y los estados del viaje no cambian.
- Los viajes con `photoRequirementVersion` nulo o `1` conservan la galería completa de cada etapa. Se muestran todas las filas almacenadas, sin límite de tres, sin tarjetas V2 pendientes y sin exigir `EvidenceCode`. Cuando no hay un código persistido válido para esa etapa, la foto se identifica con un nombre genérico.
- Un viaje V2 solo usa tarjetas y contadores de cuatro evidencias AGESA o cinco NOVELIS después de validar el contrato efectivo de ese viaje (`photoRequirements` y `photoEvidence`). Las etiquetas se asocian mediante `evidenceCode`, y el contador cuenta códigos requeridos únicos presentes en las fotos de la etapa.
- Si los requisitos V2 faltan o son inconsistentes, la interfaz muestra el error y permite reintentar. Mantiene visibles las fotos almacenadas, pero no aplica reglas V1 como alternativa ni ofrece altas V2 sin validar los requisitos.
- La carga V2 existente se dirige únicamente a una evidencia pendiente. La confirmación del diálogo precede a la apertura de la cámara; la carga manda el `EvidenceCode` definido por el contrato. FRONTERA conserva su carga administrativa existente, con una instrucción neutral, sin código ni cantidad obligatoria nueva.
- La fecha/hora “Subida” se formatea desde `createdAt` en `America/La_Paz`. `captureDate`, si es válida, se presenta por separado como “Captura”. Un `createdAt` ausente o inválido aparece como “fecha no disponible”.
- Los eventos siguen consultándose y mostrándose en su sección original. No participan en los contadores de fotos.

## Acciones existentes y riesgos de almacenamiento

El panel conserva la carga de fotos y la eliminación con confirmación y permisos existentes. Una operación de eliminación solo refresca la galería cuando el backend confirma éxito; no cambia el estado del viaje desde la interfaz.

El endpoint actual permite a Administración u Operaciones eliminar fotos incluso después de aprobación. En un viaje V2 esto puede dejar incompleto el conjunto de evidencias mientras el estado aprobado permanece intacto. Antes del despliegue se recomienda decidir y aplicar una política en el backend: bloquear la eliminación de evidencia requerida en viajes aprobados, o definir un proceso explícito de corrección/restauración con auditoría. La UI no puede garantizar por sí sola esa regla.

El reemplazo existente usa `PUT /api/TripPhotos/update/{id}`, conserva el ID y `EvidenceCode`, devuelve un nuevo `createdAt` y guarda el archivo en `wwwroot/uploads`; las altas normales usan Cloudinary. En un host con disco efímero el reemplazo puede desaparecer tras reinicio/despliegue, y el borrado actual de una URL relativa `/uploads/...` puede no eliminar el archivo. Este cambio de UI no modifica ni puede corregir esa persistencia. Antes de habilitar reemplazos en el panel debe verificarse el almacenamiento del entorno o migrar el reemplazo a una política durable y consistente.

`TripDetails` no tenía una acción administrativa de reemplazo antes de esta fase; no se agregó una nueva. Se mantiene la operación de reemplazo ya usada por el flujo existente, sin alterar sus permisos ni almacenamiento.

## Actualización de almacenamiento — Fase 7A

La descripción anterior del reemplazo en `wwwroot/uploads` documenta la causa previa y queda supersedida por la corrección de Fase 7A. Los reemplazos confirmados ahora pasan por `ITripPhotoStorage`/Cloudinary. La eliminación confirma PostgreSQL antes de intentar limpiar un recurso externo y omite URLs históricas locales o no verificables. El detalle vigente está en [photo-storage-integrity-phase7a.md](photo-storage-integrity-phase7a.md).

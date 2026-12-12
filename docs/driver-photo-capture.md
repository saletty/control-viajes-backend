# Portal del chofer: captura fotográfica

## Versiones y compatibilidad

- Los viajes cuyo `photoRequirementVersion` sea `null` o `1` mantienen las tres fotografías de `SALIDA` y las tres de `LLEGADA`. Conservan la captura directa, el contador y la confirmación existentes. El portal no les asigna `evidenceCode` ni interpreta el contenido de las fotografías históricas.
- Los viajes V2 obtienen el número y la lista efectiva de evidencias de `photoRequirements` y `photoEvidence` del propio viaje. La interfaz valida versión, etapa, cantidades y códigos antes de mostrar la captura. Si el contrato está ausente, es desconocido o no coincide, muestra un error con reintento y no usa la regla V1 como alternativa.
- La etapa y el estado continúan usando `SALIDA`, `LLEGADA`, `FRONTERA` y los valores internos del backend. Los textos de parqueo son etiquetas del portal del chofer.

## Captura guiada V2

El chofer selecciona una evidencia y revisa una instrucción accesible con opciones Cancelar y Aceptar. Cancelar no navega a la cámara ni modifica datos. Aceptar navega al `CameraUpload` existente con el viaje, el tipo, `evidenceCode` y la ruta de retorno. La cámara trasera y la liberación de los tracks al salir siguen a cargo del componente actual.

La cámara manda `evidenceCode` como campo multipart solo al crear una evidencia V2. Si se repite una foto existente con el mecanismo de reemplazo ya disponible, el `PUT` conserva el ID y el `EvidenceCode` de esa fila, de acuerdo con el contrato del backend. La pantalla de registro vuelve a consultar viaje y fotos después de una subida exitosa; un error conserva la imagen capturada para permitir reintentar. Se evita enviar dos solicitudes de subida simultáneas desde la cámara.

La cantidad registrada V2 se calcula con códigos únicos requeridos para la etapa. Una foto sin código, con código de otra etapa o duplicado no completa un recuadro. La confirmación requiere que cada código requerido tenga una fotografía devuelta por el backend. Un HTTP 409 `missing_evidence` muestra los nombres faltantes, actualiza la consulta y deja al usuario en la misma pantalla.

## Hora visible

La hora debajo de cada foto se calcula únicamente con `createdAt`, el valor persistido que devuelve el backend. Se presenta en la zona `America/La_Paz`; no se sustituye una fecha vacía o inválida por la hora del dispositivo ni por `captureDate`. En una sustitución se muestra el nuevo `createdAt` persistido por la operación existente.

## Aduana y alcance

La búsqueda del portal encontró la etiqueta "Llegada a frontera" únicamente en `TripDetails`, dentro del panel administrativo excluido de esta fase. No hay una etapa de frontera visible en los componentes del chofer que pueda renombrarse sin crear una nueva interacción. `FRONTERA` y su flujo administrativo quedan intactos; no se añade una transición ni un requisito de confirmación.

## Riesgo pendiente de reemplazo

El contrato de Fase 4 documenta que `PUT /api/TripPhotos/update/{id}` escribe los reemplazos en `wwwroot/uploads`, mientras que las altas normales usan Cloudinary. En hosts con almacenamiento efímero ese archivo local puede perderse tras un reinicio o despliegue, y la eliminación existente no resuelve una URL relativa `/uploads/...`. Esta fase conserva la operación actual y no cambia almacenamiento; antes del despliegue debe verificarse la persistencia del entorno destino o resolverse ese riesgo en un cambio separado.

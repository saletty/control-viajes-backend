# Comprobación manual de cámara y Cloudinary — Fase 7D

Usar solo un entorno de pruebas no productivo, cuentas y viajes sintéticos, imágenes generadas para la prueba y una cuenta Cloudinary separada. No usar fotos de conductores, clientes, placas reales ni documentos. Requerir HTTPS o `localhost` para `getUserMedia`; usar Chrome/Edge móvil vigente.

## Teléfono: captura guiada

1. Abrir la URL HTTPS del entorno de pruebas e iniciar sesión como conductor sintético. Recargar la página, confirmar que la sesión vuelve a validarse y cerrar sesión al terminar.
2. Abrir un viaje V1 histórico y revisar que conserva tres fotos por etapa como comportamiento anterior, sus horas individuales y su estado. Confirmar que no aparece una evidencia V2 pendiente.
3. Abrir un viaje V2 sintético. En AGESA, seleccionar cada una de las cuatro evidencias y verificar que el modal describe la toma correcta. Cancelar una vez y confirmar que no aparece la cámara ni se crea una foto.
4. Aceptar el modal; conceder permiso de cámara solo a la página de pruebas. Verificar que se usa la cámara trasera, tomar una imagen sintética y comprobar nombre, código, contador y hora de subida (`CreatedAt`).
5. Repetir para las cuatro evidencias AGESA. Con tres de cuatro, intentar iniciar: debe bloquearse e indicar la evidencia que falta, sin cambiar estado ni fecha. Con cuatro códigos distintos, confirmar inicio y verificar el estado/transición original.
6. Completar las cinco evidencias NOVELIS en un viaje aislado. Probar cancelación, permisos, contador, orden/código y hora de subida. Con cuatro evidencias, intentar finalizar y confirmar que el estado y fecha no cambian; con las cinco, confirmar la transición y resultado esperados.
7. Probar una carga tras desconectar temporalmente la red solo dentro del entorno de prueba; verificar el mensaje y reintentar al reconectar. No aceptar una fila duplicada ni un código incorrecto como éxito.
8. Reemplazar una foto de prueba con el permiso existente. Verificar que se conserva identidad/tipo/código, cambia URL y `CreatedAt`, y el viaje mantiene su estado. Confirmar que la cámara se libera al cerrar modal, terminar captura, cambiar de vista y cerrar sesión.
9. En Operations/Admin, revisar nombres visuales, resaltado de Ingreso a Aduana, orden por código, hora individual, eventos y fotos históricas sin etiquetas inventadas. Probar las acciones autorizadas y confirmar que un conductor no puede modificar un viaje ajeno.
10. Cerrar sesión y repetir una solicitud con token expirado o ficticio; esperar `401`. Probar un recurso no asignado con sesión válida; esperar `403` sin borrar sesión ni modificar datos.

Registrar fecha, modelo/OS, navegador, versión de frontend/backend, viaje sintético, pasos y resultado. No copiar tokens, contraseñas ni URLs con secretos en la incidencia.

## Cuenta Cloudinary de pruebas

1. El responsable debe proporcionar/configurar una cuenta o entorno Cloudinary no productivo fuera del repositorio. Esta fase no crea ni cambia cuentas.
2. Guardar credenciales de prueba solo en el gestor de secretos del entorno aislado. Asegurar que el backend de prueba no pueda alcanzar la cuenta productiva.
3. Subir una imagen sintética sin metadatos personales y guardar internamente el ID/URL de prueba; comprobar respuesta del API y que la fila de foto referencia ese recurso.
4. Reiniciar solo el backend de pruebas y verificar que la URL persiste desde PostgreSQL y el asset todavía se puede recuperar.
5. Reemplazar por otra imagen sintética: comprobar que la fila conserva ID, viaje, etapa/código, avanza `CreatedAt` y que la limpieza del asset anterior sucede después de persistir la nueva referencia.
6. Eliminar usando el rol autorizado. Verificar que desaparece únicamente la fila/asset de prueba y que no se modifica estado ni fechas del viaje.
7. Crear dos filas de prueba que compartan una URL/asset solo si el fixture lo permite y verificar que eliminar una referencia no elimina el recurso mientras otra siga referenciándolo.
8. Retirar datos sintéticos únicamente mediante el flujo normal de prueba, comprobar referencias y registrar la limpieza. Nunca hacer limpieza por patrón amplio ni contra la cuenta productiva.

La prueba real de Cloudinary queda pendiente hasta disponer de una cuenta de pruebas autorizada y aislada. Las pruebas automatizadas de esta fase usan almacenamiento simulado y no deben describirse como prueba real de CDN.

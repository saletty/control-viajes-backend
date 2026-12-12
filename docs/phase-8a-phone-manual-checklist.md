# Fase 8A: checklist manual desde el teléfono

Usar únicamente un teléfono y laptop propios, una red Wi-Fi privada, PostgreSQL local desechable, usuarios/viajes sintéticos y una cuenta Cloudinary de pruebas autorizada. No usar datos, fotografías, cuentas ni URLs de clientes. Este checklist no se ejecutó durante la Fase 8A.

`getUserMedia()` requiere un contexto seguro y permiso explícito de cámara; para el teléfono la página debe abrirse por HTTPS con un certificado que el teléfono confíe. [MDN: getUserMedia](https://developer.mozilla.org/en-US/docs/Web/API/MediaDevices/getUserMedia). `mkcert` puede crear una CA local y certificados para IPs; solo se necesita instalar en el teléfono el certificado público `rootCA.pem`, nunca su clave privada `rootCA-key.pem`. [mkcert](https://github.com/FiloSottile/mkcert/blob/master/README.md?plain=1).

## 1. Crear el entorno local

1. Conectar la laptop y el teléfono a la misma Wi-Fi privada. No activar port forwarding del router ni usar túneles públicos. Obtener la IPv4 privada de la laptop con `ipconfig`; en los siguientes ejemplos sustituir `<IP_LAN_LAPTOP>` y `<PUERTO_PG_LOCAL>`.
2. Crear una base local nueva llamada `photo_requirements_phase4_phone` y una identidad PostgreSQL sintética con permisos solo sobre esa base. Para crear la base, conectarse al cluster local en `127.0.0.1:<PUERTO_PG_LOCAL>` y a la base de mantenimiento `postgres`; verificar primero `SELECT current_database(), inet_server_addr(), inet_server_port();` y luego ejecutar `CREATE DATABASE photo_requirements_phase4_phone;`. Antes de cualquier SQL de escritura en la base de prueba, confirmar nuevamente `current_database()`, `inet_server_addr()` y `inet_server_port()`. No reutilizar una cadena de conexión guardada para producción.
3. En PowerShell, desde la raíz del worktree, configurar el backend solo para este proceso. Los valores entre `<...>` son placeholders; Cloudinary debe ser una cuenta/entorno de pruebas ya autorizado.

   ```powershell
   $env:ASPNETCORE_ENVIRONMENT = 'Development'
   $env:ASPNETCORE_URLS = 'http://127.0.0.1:5015'
   $env:ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=<PUERTO_PG_LOCAL>;Database=photo_requirements_phase4_phone;Username=<USUARIO_SINTETICO>;Password=<CLAVE_SINTETICA>'
   $env:Cloudinary__CloudName = '<CLOUD_NAME_DE_PRUEBAS>'
   $env:Cloudinary__ApiKey = '<API_KEY_DE_PRUEBAS>'
   $env:Cloudinary__ApiSecret = '<API_SECRET_DE_PRUEBAS>'
   $env:Jwt__Issuer = 'https://phase8a.local'
   $env:Jwt__Audience = 'https://phase8a.local'
   $env:Jwt__SigningKey = '<SECRETO_ALEATORIO_LOCAL_DE_32_BYTES_O_MAS>'
   $env:Jwt__LifetimeMinutes = '30'
   $env:Cors__AllowedOrigins__0 = 'https://<IP_LAN_LAPTOP>:8443'
   $env:PhotoRequirements__ActiveVersion = '1'
   dotnet ef database update --project '.\Control de viajes.csproj' --startup-project '.\Control de viajes.csproj'
   dotnet run --project '.\Control de viajes.csproj' --no-launch-profile
   ```

   Mantener este terminal abierto. El backend escucha solo en loopback; el teléfono no se conecta directamente a PostgreSQL ni al puerto HTTP del backend.
4. En otra PowerShell, compilar el frontend para que use el mismo origen HTTPS que servirá Caddy:

   ```powershell
   Set-Location '.\logistica-web'
   npm ci
   $env:VITE_API_URL = 'https://<IP_LAN_LAPTOP>:8443'
   npm run build
   ```

5. Instalar `mkcert` y Caddy desde sus fuentes oficiales. En PowerShell, instalar la CA local y crear un certificado para la IPv4 privada:

   ```powershell
   mkcert -install
   mkcert <IP_LAN_LAPTOP>
   mkcert -CAROOT
   ```

   La última salida indica la carpeta que contiene `rootCA.pem`. Copiar al teléfono solo ese `.pem` y completar la instalación de certificado raíz/CA desde Ajustes del sistema. En iPhone/iPad, además de instalar el perfil, habilitar la confianza completa en *Ajustes > General > Información > Ajustes de confianza de certificados*. En Android, instalarlo como certificado de CA según la versión del sistema. Si el teléfono no permite confiar en la CA o el navegador muestra una advertencia, detenerse y usar un entorno HTTPS de preproducción autorizado; no ignorar la advertencia. Retirar del teléfono esa CA al terminar.
6. Crear un `Caddyfile` temporal fuera del repositorio, reemplazando la IP y las rutas por las de esta laptop. Caddy termina TLS, sirve `dist` y reenvía únicamente `/api/*` al backend local. Este patrón usa `reverse_proxy`, `try_files` y `file_server` documentados por Caddy. [reverse_proxy](https://caddyserver.com/docs/caddyfile/directives/reverse_proxy), [try_files](https://caddyserver.com/docs/caddyfile/directives/try_files), [file_server](https://caddyserver.com/docs/caddyfile/directives/file_server).

   ```caddyfile
   https://<IP_LAN_LAPTOP>:8443 {
       bind <IP_LAN_LAPTOP>
       tls C:/RUTA/AL/CERTIFICADO/<IP_LAN_LAPTOP>.pem C:/RUTA/AL/CERTIFICADO/<IP_LAN_LAPTOP>-key.pem

       handle /api/* {
           reverse_proxy 127.0.0.1:5015
       }

       handle {
           root * C:/RUTA/AL/WORKTREE/logistica-web/dist
           try_files {path} /index.html
           file_server
       }
   }
   ```

   Ejecutar Caddy con ese archivo. En Firewall de Windows, si hace falta, permitir TCP `8443` solo en perfil `Private` y `LocalSubnet`; retirar la regla exacta al terminar. No abrir otros puertos.
7. Desde el teléfono, abrir `https://<IP_LAN_LAPTOP>:8443/login`. Confirmar que carga la app y que el certificado aparece confiable. No continuar con advertencias TLS.

## 2. Crear usuarios y viajes sintéticos

1. Conectarse desde pgAdmin o `psql` únicamente a `photo_requirements_phase4_phone` en `127.0.0.1`. Verificar de nuevo base, host y puerto. Insertar dos usuarios locales para pruebas con SQL como el siguiente, sustituyendo los dos placeholders por valores temporales sintéticos; el modelo existente guarda estas contraseñas en texto plano, así que no reutilizar contraseñas reales:

   ```sql
   INSERT INTO "Users" ("Username", "Password", "Name", "Role")
   VALUES
     ('phase8a-admin', '<PASSWORD_SINTETICA_ADMIN>', 'Fase 8A Admin de prueba', 'Admin'),
     ('phase8a-ops', '<PASSWORD_SINTETICA_OPERACIONES>', 'Fase 8A Operaciones de prueba', 'Operaciones');
   ```

   Ejecutar este `INSERT` solo después de comprobar la base, host y puerto locales indicados arriba. No copiar estas cuentas a otro entorno.
2. Iniciar sesión como Operaciones. En `Nuevo Viaje`, crear un conductor sintético y dos unidades de prueba (tracto y semirremolque), con identificadores claramente ficticios. Crear el primer viaje cuando `PhotoRequirements__ActiveVersion=1` y anotar su número de prueba.
3. En el teléfono, iniciar sesión como el conductor sintético con su carnet de prueba. Solo para subir imágenes, usar la cuenta Cloudinary de pruebas autorizada y fotografías neutras creadas para el test. Si no hay una cuenta aislada, se puede revisar navegación/modal, pero se debe dejar carga real, persistencia y eliminación de Cloudinary como **pendientes**.

## 3. Verificar V1 y compatibilidad histórica

1. En el primer viaje, completar las tres evidencias de SALIDA y las tres de LLEGADA bajo V1. Abrir el detalle y registrar que las fotos, sus tipos, estado y horas son las del fixture sintético.
2. Si se necesita simular el legado sin versión, cerrar la app y, en la base local comprobada, ejecutar un `UPDATE` acotado por el número único de ese viaje sintético para poner `PhotoRequirementVersion=NULL`. No ejecutar esta instrucción contra otra base. Mantener las fotos y el estado sin cambios.
3. Detener el backend, cambiar únicamente `PhotoRequirements__ActiveVersion` a `2` en el terminal local y volver a iniciarlo. Reabrir el viaje legado: debe seguir resolviendo a los requisitos originales 3/3; no debe pedir más fotos ni cambiar su estado o datos. El ajuste es solo en la base local descartable.

## 4. Verificar V2, cámara y horarios

1. Como Operaciones, crear un segundo viaje nuevo mientras la configuración está en `2`. Confirmar que el detalle informa la versión 2.
2. Como conductor, abrir cada captura AGESA. Antes de pedir cámara, revisar el modal, el nombre/código de evidencia y su instrucción. Cancelar una instrucción y confirmar que no se abre cámara ni se registra foto. Aceptar y conceder permiso de cámara solo al sitio local; verificar vista previa, captura y liberación de cámara al salir.
3. En AGESA cargar las cuatro evidencias diferentes. Con tres, intentar iniciar: debe indicar lo que falta y no cambiar estado/fecha. Con cuatro, repetir y verificar la transición ya existente. En NOVELIS repetir con cinco evidencias; con cuatro debe bloquear el cierre sin cambiar estado/fecha y con cinco debe permitir la transición prevista.
4. En detalle/panel, comparar la hora de cada evidencia con su subida al sistema (`CreatedAt`), no con la hora EXIF/captura. Revisar etiquetas visibles, código, orden y que Ingreso a Aduana se muestre como información sin una transición nueva.
5. Probar desde Operaciones/Admin el reemplazo y eliminación manual de una foto solo en viajes sintéticos; comprobar que no se altera el estado del viaje. Como un segundo conductor sintético, intentar abrir un viaje ajeno y comprobar rechazo sin revelar sus datos.

## 5. Roles, rutas y cierre

1. Iniciar sesión como Admin y Operaciones, abrir sus paneles y recargar directamente `/dashboard` y `/trip-details/<ID_SINTETICO>`. Confirmar que React Router vuelve a mostrar la pantalla adecuada. Abrir una ruta `/new-trip` como Admin y comprobar que la autorización no concede una acción exclusiva de Operaciones.
2. Iniciar sesión como conductor, recargar `/driver`, consultar solo su viaje, y cerrar sesión. Comprobar que las rutas protegidas redirigen y que un token expirado/inválido da `401`; una operación sin rol suficiente da `403` sin borrar la sesión válida.
3. Cerrar Caddy y backend con `Ctrl+C`; retirar la regla de Firewall creada para `8443`; quitar el certificado raíz del teléfono. Conservar la base local solo mientras se revisan los resultados y luego eliminar exclusivamente esa base/cluster temporal tras verificar su nombre y `127.0.0.1`. No usar patrones de borrado amplios.
4. Registrar dispositivo/OS, navegador, commit candidato, versión activa, número de los dos viajes sintéticos y resultado de cada paso. No registrar contraseñas, carnets, tokens, cadenas de conexión ni URLs firmadas.

## Bloqueos de la prueba física

La prueba debe detenerse si PostgreSQL no es la base local nueva, no existe una cuenta Cloudinary de pruebas aislada, la CA no es confiable en el teléfono, o el sitio muestra advertencia TLS. Las pruebas de automatización local con almacenamiento simulado no sustituyen una subida física a Cloudinary ni una comprobación con cámara real.

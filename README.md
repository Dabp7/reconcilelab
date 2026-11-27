# ReconcileLab

Un laboratorio ejecutable de operaciones con resultado incierto: el proveedor acepta una solicitud y pierde la respuesta. La API conserva la intención, el worker consulta el resultado y el panel muestra por qué se acepta, rechaza o deriva a revisión manual.

Todos los importes, referencias y movimientos son ficticios. No hay pagos, documentos fiscales ni servicios de la empresa. AWS queda aplazado y no es necesario para esta demo.

## Ejecutar con Docker

Requisitos: Docker Engine con Compose. Desde un clon limpio:

```sh
docker compose up --build
```

Abrir http://localhost:5080. La API sirve el panel React compilado. El proveedor independiente está en http://localhost:5081 y el contrato en http://localhost:5080/openapi/v1.json.

Las migraciones versionadas crean el esquema de cada base al iniciar. PostgreSQL persiste en el volumen `pgdata`. Los puertos se publican exclusivamente en loopback. Para detener los servicios: `docker compose down`; conservar el volumen permite comprobar persistencia y recuperación.

## Desarrollo sin Docker

Requisitos: .NET SDK 10 LTS, Node 24 LTS (también verificado con 22.15), PostgreSQL 17 o posterior. Crear `reconcilelab` y `reconcile_provider` con un usuario local. Los valores por defecto son `localhost:55432`, usuario y contraseña ficticios `demo`. Para usar otro entorno, exportar las variables de `.env.example`: .NET lee variables del proceso, no carga automáticamente `.env`.

```powershell
dotnet restore
dotnet build
./scripts/start-local.ps1
npm --prefix apps/web ci
npm --prefix apps/web run dev
```

Abrir http://localhost:5182. `start-local.ps1` aplica migraciones e inicia API, proveedor y dos workers; los procesos y logs están en `.local` (ignorada por Git). `./scripts/stop-local.ps1` detiene los procesos iniciados por el script.

Si `dotnet` no está en PATH, pasar `-DotnetPath 'ruta/al/dotnet.exe'`. Alternativa multiplataforma: aplicar migraciones con `dotnet src/ReconcileLab.Api/bin/Debug/net10.0/ReconcileLab.Api.dll --migrate --migrate-only` y el equivalente de `ProviderSimulator`; ejecutar las tres DLL en terminales distintas con la API en `--urls http://localhost:5080`, proveedor en `--urls http://localhost:5081`, worker sin argumentos.

## Demostración

```powershell
./scripts/demo.ps1 -Scenario accept_then_timeout
./scripts/demo.ps1 -Scenario no_idempotency
./scripts/demo.ps1 -Scenario delayed_lookup
```

El primer escenario registra `created → submitting → uncertain → accepted` y `effectCount=1`. El segundo termina en `manual_review`, con una sola escritura al proveedor. `delayed_lookup` conserva la incertidumbre durante dos consultas no concluyentes y no reenvía la operación.

Los demás escenarios son `accept`, `reject`, `transient_error` y `duplicate_callback`. El botón **Probar evento duplicado** envía el mismo ID dos veces; se registra un solo evento lógico y un evento nunca fuerza una transición terminal sin consulta. El JSON exportado contiene la operación, timeline e intentos, sin cadenas de conexión.

## API

- `POST /api/operations`: `{amountMinor, currency, reference, scenario}` y `Idempotency-Key`; devuelve 202 y `operationId`. La misma clave y contenido reutilizan el ID; contenido distinto devuelve 409.
- `GET /api/operations?limit=50`: últimas operaciones de la identidad de demo, máximo 100.
- `GET /api/operations/{id}`: operación, timeline e intentos.
- `POST /api/operations/{id}/reconcile`: adelanta una consulta pendiente; una operación terminal devuelve 409.
- `POST /api/operations/{id}/events`: `{eventId}`; deduplica la notificación y solicita comprobación del resultado.
- `GET /api/operations/{id}/export`: JSON descargable.
- `GET /api/scenarios`: nombres válidos.
- `POST /simulator/scenarios`: valida el nombre; la API usa selección explícita en cada operación para aislar sesiones. El proveedor también permite configurar el próximo escenario por `X-Demo-Session` cuando `scenario` se omite de `/provider/submit`.

`X-Demo-Actor` segmenta datos ficticios y el panel genera una identidad por sesión de navegador. **No es autenticación productiva**: cualquier cliente puede elegir una identidad. Mantener esta demo local; exponerla a Internet requeriría autenticación real, límites de solicitudes y endurecimiento del simulador. El proveedor es una herramienta de inspección de demo y no requiere identidad.

Ejemplo (PowerShell):

```powershell
$headers = @{'Idempotency-Key'='demo-001'; 'X-Demo-Actor'='demo'}
$body = '{"amountMinor":12500,"currency":"GTQ","reference":"synthetic-001","scenario":"accept_then_timeout"}'
Invoke-RestMethod http://localhost:5080/api/operations -Method Post -Headers $headers -ContentType application/json -Body $body
```

## Verificación

```sh
dotnet test --filter 'Category!=Integration'
dotnet format --verify-no-changes
npm --prefix apps/web ci
npm --prefix apps/web run build
```

Con PostgreSQL real ya disponible, `./scripts/test-integration.ps1` inicia procesos independientes y **dos workers** y ejecuta todos los tests. La suite comprueba seis escenarios, diez POST concurrentes iguales, colisión de clave, aislamiento por recurso, callback duplicado y exportación. Sin `RECONCILE_INTEGRATION=1` las pruebas de integración se marcan explícitamente como omitidas; no se presentan como ejecutadas.

En Linux, el workflow `.github/workflows/verify.yml` contiene los comandos equivalentes con PostgreSQL real como servicio. Se usa la base local/CI directamente para no exigir Docker dentro de Docker ni sustituir la base por mocks. Docker Compose es el entorno reproducible de entrega; sus imágenes requieren acceso al registro la primera vez.

`./scripts/test-recovery.ps1` ejecuta una prueba de caída real: inicia un worker con `Worker__CrashAfterProvider=true`, que sale con código 70 tras el HTTP y antes de guardar el resultado. Otro worker espera el lease vencido, consulta el proveedor y termina en accepted con `effectCount=1` y `submitCount=1`. Ejecutarla sin otros procesos de la demo en los puertos 5080/5081. Esta variable es inyección de fallo explícita para pruebas; no activarla en una ejecución normal.

## Decisiones y límites

- Operación y outbox se guardan en una transacción. Una restricción única protege `(ActorId, ClientKey)`; un advisory lock transaccional resuelve solicitudes simultáneas y el payload se compara por SHA-256.
- El reclamo usa `FOR UPDATE SKIP LOCKED`, lease y token de fencing. Si un proceso muere, otro recupera el job tras vencer el lease. El efecto remoto conserva como clave el ID de operación incluso si el worker cae después del envío.
- El proveedor tiene almacenamiento independiente (`reconcile_provider`). Confirma el efecto en su base antes de cortar HTTP. Con idempotencia, repetir una clave no repite el efecto; el escenario sin idempotencia demuestra el límite opuesto.
- Un timeout conduce a `uncertain`; se consulta antes de reenviar. Solo `not_found` concluyente con contrato idempotente habilita el reenvío. Se limita a ocho intentos, con backoff, y luego se deriva a revisión manual.
- Los estados terminales no retroceden; se comprueba versión y se bloquea la fila en la transición. La recepción de eventos usa ID único.
- Importes enteros en unidades mínimas, monedas GTQ/USD/MXN, entre 1 y 100000000. La regla monetaria de ejemplo usa `decimal`, descuento antes de redondear y mitad hacia afuera de cero. No se utiliza `double` para importes.
- El listado es una vista acotada de las últimas 50 operaciones, no una herramienta de búsqueda histórica. No hay autenticación productiva, borrado de datos, broker externo ni integración de pagos.

Ver [arquitectura](docs/architecture.md), [demo](docs/demo.md), [SPEC](docs/SPEC.md) y [evidencia](docs/evidence/verification.md).

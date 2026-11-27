# Arquitectura

```mermaid
flowchart LR
  Browser[Panel React] --> API[ASP.NET Core API]
  API --> DB[(PostgreSQL reconcilelab)]
  DB --> Worker[Worker .NET / dos procesos]
  Worker --> Provider[Proveedor HTTP independiente]
  Provider --> ProviderDB[(PostgreSQL reconcile_provider)]
  Worker --> DB
```

Domain contiene validación, tabla de transiciones y redondeo. Infrastructure contiene EF Core, migración, outbox y el caso de uso de conciliación. API expone contratos y Worker ejecuta ese caso en scopes independientes. No se añadió una capa Application vacía: el caso de uso está identificado en `Reconciler` y puede extraerse cuando existan más adaptadores.

Cada job tiene un propietario temporal y token aleatorio de fencing. El HTTP no mantiene una transacción abierta. Para publicar el resultado se bloquea el job, se comprueba token/lease, se bloquea la operación y se guardan estado, intento y próximo trabajo juntos. Las marcas de tiempo son UTC y los estados terminales son absorbentes.

La escritura de proveedor nunca se reintenta por una política HTTP automática. Tras caída o respuesta ambigua el job pasa a consulta. Un lookup no concluyente no demuestra ausencia. Sin contrato idempotente, la demo deriva la respuesta incierta a revisión manual.

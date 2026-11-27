# SPEC · Demo local de conciliación

## Objetivo

Resolver una operación aceptada por un proveedor cuya respuesta se pierde sin duplicar su efecto. Entregar API, worker independiente, proveedor con base separada, panel React y comandos reproducibles.

## Alcance

Estados created, submitting, uncertain, accepted, rejected y manual_review. Operación/outbox atómicas; idempotencia HTTP; reclamo concurrente; leases y fencing; consultas concluyentes; callback deduplicado; importes enteros; timeline; exportación JSON; datos ficticios.

## Errores

Clave repetida con payload diferente: 409. Datos inválidos: 400. Recurso ajeno: 404. Estado terminal en conciliación: 409. Timeout remoto: uncertain; proveedor no idempotente: manual_review; consultas unknown: conservar incertidumbre; límite de intentos: revisión manual. Base indisponible: 503 sin cadena de conexión en respuesta.

## Criterios observables

- Diez solicitudes iguales simultáneas devuelven un ID.
- Respuesta perdida deja evidencia uncertain y termina accepted con effectCount=1.
- Dos workers no duplican efectos ni revierten estados terminales.
- Dos consultas atrasadas no disparan reenvío.
- Proveedor no idempotente con respuesta perdida termina manual_review con una sola escritura.
- Callback repetido produce un registro lógico y no altera directamente estados terminales.
- La intención guardada sobrevive a procesos; el lease vencido puede reclamarse.
- Panel muestra error de conexión y permite reintentar; no presenta movimientos simulados como dinero real.
- CI compila backend y frontend y prueba con PostgreSQL y procesos reales.

AWS y pagos reales quedan fuera de esta entrega.

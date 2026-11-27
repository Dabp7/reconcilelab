# Verificación · 2026-11-27

Entorno: Windows, .NET SDK 10.0.404, Node 22.15.0 y PostgreSQL 17.12 real. API y simulador se ejecutaron en procesos separados y bases independientes; dos workers reclamaron el outbox.

- `dotnet build`: pasó, cero advertencias y errores.
- `dotnet format --verify-no-changes --no-restore`: pasó.
- `scripts/test-integration.ps1`: **22/22 pruebas** (14 unitarias y 8 integración), cero omitidas.
- Integración: seis escenarios reales de proveedor, diez POST iguales concurrentes, colisión 409, aislamiento por identidad demo, callback deduplicado y JSON exportado.
- `npm --prefix apps/web run build`: TypeScript y Vite 7.3.8 pasaron.
- `npm audit --audit-level=high` en apps/web: **0 vulnerabilidades**.
- Navegador Chromium con Playwright: crear operación, observar uncertain y accepted, evento duplicado y descarga JSON pasaron; a 390 px no hay overflow horizontal ni errores JavaScript. Capturas adjuntas `reconcilelab-desktop.png` y `reconcilelab-mobile.png` con datos ficticios.
- Inyección de caída: el worker terminó con código 70 después del HTTP del proveedor y antes de persistir resultado; otro proceso recuperó el lease, consultó y terminó accepted con `effectCount=1` y `submitCount=1`. El script conserva y drena resultados de ejecuciones anteriores, sin borrar datos.

Una primera ejecución de integración detectó que el timeout HTTP de 2 s era demasiado corto bajo carga local. Se cambió a 10 s configurable, lease de 30 s y un plazo de integración de 120 s; el rerun completo pasó.

Docker no está instalado localmente. El workflow incluye un job independiente `compose-smoke` que construye Dockerfile y levanta Compose, verifica health, sirve la UI y ejecuta accept_then_timeout hasta accepted con un efecto. Su resultado se comprueba en GitHub; no se presenta como ejecutado localmente.

AWS aplazado. No se crearon cuentas ni recursos cloud.

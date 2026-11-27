# Comandos del proyecto

- `dotnet build`
- `dotnet test --filter 'Category!=Integration'`
- `dotnet format --verify-no-changes`
- `npm --prefix apps/web ci`
- `npm --prefix apps/web run build`
- `./scripts/test-integration.ps1` con PostgreSQL real disponible.
- `docker compose up --build` para demo local completa.

Datos e importes son ficticios. No agregar llaves ni servicios de pagos. AWS aplazado. No marcar integración como probada si fue omitida. Mantener clave estable por operación, timeout como incertidumbre y terminales absorbentes. No automatizar reintentos de escrituras HTTP sin contrato idempotente.

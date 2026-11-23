# AGENTS.md — Ibr.Management

Sistema interno multi-portal (IBR Perú): empleados, vacaciones, remuneraciones y maestros.
Blazor Server + Radzen, ASP.NET Core API, EF Core 10 + SQL Server. Capas:
`Domain` → `Application` → `Infrastructure` → `Web`/`Api`.

## Mapa de carpetas (objetivo)

```
src/Ibr.Web/Shell/      App, Routes, layouts, menú, suplantación, hub/login
src/Ibr.Web/Shared/     componentes usados por 2+ portales
src/Ibr.Web/Portals/{Portal}/Pages|Components|Services
src/Ibr.Domain/         entidades POCO
src/Ibr.Application/    contratos y DTOs
src/Ibr.Infrastructure/ EF, servicios, integraciones
src/Ibr.Api/            controladores
tests/Ibr.Tests/        xUnit + SQLite en memoria
db/migrations/          scripts SQL idempotentes, orden numérico
docs/                   arquitectura, portales, convenciones, decisiones, deuda
```

## Reglas innegociables

1. **Política explícita** en cada endpoint (`[Authorize(Policy = …)]`). Nada de endpoints sin regla.
2. **Escritura con guard**: todo servicio que escribe llama a `IImpersonationWriteGuard.EnsureCanWriteAsync`.
3. **Suplantación = solo lectura absoluta**. No hay flags de escritura.
4. **No tocar `Log_Impersonation`** salvo su ciclo de vida (start/renovar/cerrar).
5. **Un único mapeo por concepto** (p. ej. estados Buk solo en `VacationUi`).
6. **Fechas**: negocio con `DateOnly` y `clock.PeruToday()`; auditoría UTC con `clock.UtcStamp()`. Prohibido `DateTime.Now`.
7. **BD intacta**: nombres reales en español; el puente es la configuración EF. No renombrar tablas/columnas.
8. **UI**: solo Radzen; listados con `SchemaDataGrid`; formularios con `SchemaForm`. Textos en español.
9. **Todo archivo que se toque se deja en su ubicación correcta** (`Shell`, `Shared` o `Portals/{P}`).
10. Un portal **nunca** usa componentes de otro; lo común se promociona a `Shared`.

## Antes de cambiar algo

- Lee `docs/convenciones.md`, `docs/portales.md` y `docs/deuda.md`.
- Si el cambio toca esquema, pide autorización y entrega un script en `db/migrations/`.
- Si es UI, revisa `docs/convenciones.md`.
- No cambies autorización, sync ni suplantación sin pedirlo.

## Pruebas

```powershell
dotnet build
dotnet test
```

La suite usa SQLite en memoria y un reloj fijo. Sin errores ni advertencias nuevas.

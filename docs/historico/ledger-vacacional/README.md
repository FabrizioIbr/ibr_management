> **Nota de vigencia (2026-12-09):** documento historico. Se conserva fiel a su fecha de elaboracion y no es fuente oficial vigente. Indice central: docs/README.md.

# Ledger vacacional v2 · Fase 1 (exploración y ADR)

> **Alcance:** solo diagnóstico y decisión arquitectónica. **No** se implementaron
> funcionalidades, **no** se crearon migraciones ni se modificó la base de datos, **no** se
> tocó la sincronización Buk, `MotorRitmoForma` ni su comportamiento funcional, **no** se
> accedió a archivos sensibles de auditoría ni se desplegó nada.

Esta carpeta documenta la Fase 1 del proyecto de evolución del Ledger vacacional descrito en
[`../especificacion-ledger-vacacional.md`](../../arquitectura/especificacion-ledger-vacacional.md).

## Documentos

| Archivo | Contenido |
|---|---|
| [`01-matriz-componentes.md`](01-matriz-componentes.md) | Inventario de entidades, tablas, servicios y consumidores; matriz reutilizar/evolucionar/retirar y brechas vs especificación. |
| [`02-adr.md`](02-adr.md) | Decisiones arquitectónicas (ADR) sobre autoridad contable, vínculo, apertura, reversos, reservas, suspense y cutover. |
| [`03-riesgos-dependencias.md`](03-riesgos-dependencias.md) | Riesgos técnicos y de negocio, dependencias y guardas de no-regresión. |
| [`04-plan-implementacion.md`](04-plan-implementacion.md) | Plan por fases con archivos concretos, criterios de aceptación y "no tocar". |

## Estado de partida (verificado)

| Elemento | Valor |
|---|---|
| Worktree | `C:\Users\fabrizio.diaz\AppData\Local\Temp\opencode\ibr-balance` |
| Rama de trabajo | `feat/ledger-vacacional-v2` (creada desde `main`) |
| Rama previa del worktree | `fix/buk-balance-sync` (no mezclada) |
| `main` = `origin/main` | `290a39048898d6e95ccf96c9423fbfb7f59e6ff4` |
| Base de la rama nueva | `290a39048898d6e95ccf96c9423fbfb7f59e6ff4` |
| Especificación | `docs/arquitectura/especificacion-ledger-vacacional.md` |
| SHA-256 especificación | `4A48170B7CA3ACA83D7EA6A82490A0BEBF449A8C6BD55794CA426BBD06E6EFBB` (coincide) |

La especificación anonimizada se preservó intacta y se versiona junto con esta documentación.
Los archivos de auditoría (`db/db_queries/`, macro XLSM, CSV de reconstrucción) **no** se
versionaron ni se modificaron.

## Baseline técnico

Ejecutado sobre la rama `feat/ledger-vacacional-v2` antes de cualquier cambio:

```powershell
dotnet build   # Compilación correcta — 0 advertencias, 0 errores
dotnet test    # Total: 716 — Superado: 710 — Con error: 0 — Omitido: 6
```

Las 6 pruebas omitidas son integraciones SQL Server que requieren cadena de conexión real
(`CesesSqlServerIntegrationTests`, `CesesFlujoCompletoSqlServerTests`), no fallos.

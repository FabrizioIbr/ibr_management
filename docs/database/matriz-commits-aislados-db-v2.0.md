# Matriz de archivos para commits aislados - Database v2.0 (Fase 6)

Generada desde el worktree actual (`HEAD 83a5724`, rama `release/gerencial-vacaciones-20261210`, worktree sucio). **No se ejecuto `git add`, commit, push ni revert.** La lista completa archivo por archivo esta en `docs/database/matriz-commits-aislados-db-v2.0.csv`.

## Resumen por clasificacion

| Clasificacion | Cantidad | Destino de commit | Regla |
|---|---:|---|---|
| `EXCLUSIVO_DB_F2_5` | 136 | Commit DB release v2.0 | `db/**`, `docs/database/**`, docs operativas DB/README/scripts README, `.gitignore` excepcion release DB, path fixes UI de migraciones |
| `EXCLUSIVO_F2_RUNTIME` | 76 | Commit Fase 2 runtime/EF | Retiro de legado, entidades/configs/DbSet/DI/controladores/UI obsoleta |
| `CONCILIACION_VACACIONAL` | 23 | Commit del frente Conciliacion | Rediseño paralelo y componentes/DTO/servicios propios; no entra al commit DB |
| `EXCLUSIVO_F2_RUNTIME_TEST` | 20 | Commit Fase 2 runtime/tests | Pruebas retiradas/ajustadas Fase 2 |
| `AJENO_UI` | 15 | Excluir o commit de otro frente | Componentes Ekos, tema CSS, `Ibr.Web.csproj` artifacts |
| `EXCLUSIVO_DB_F2_3_TEST` | 8 | Commit DB o commit Fase 2 tests | `Ibr.Tests.csproj` y pruebas con rutas `db/migrations/historical/` / soporte Fase 2 |
| `COMPARTIDO_F2_CONCILIACION` | 8 | Separar por hunks / coordinar | Archivos con cambios de mas de un frente; no stage completo |
| `AJENO_OTRO_AGENTE_VACACIONES` | 6 | Excluir del commit DB | Cambios recientes de sincronizacion/certificacion vacaciones-Buk de otro agente |
| `AJENO` | 4 | Excluir | `.agents/`, `.codex/`, `PRODUCT.md`, `skills-lock.json` |
| `EXCLUSIVO_F2_LEGACY` | 2 | Commit Fase 2 runtime | `tools/historico/README.md` y `tools/historico/Ibr.OpeningSimulation/Legacy/` |
| **Total** | **298** |  |  |

## Archivos compartidos que requieren separacion por hunks

No deben agregarse completos a ningun commit sin revisar hunks:

- `src/Ibr.Api/Controllers/RemuneracionesController.cs`
- `src/Ibr.Application/Remuneraciones/IRemuneracionesWorkbenchService.cs`
- `src/Ibr.Application/Remuneraciones/RemuneracionesWorkbenchDtos.cs`
- `src/Ibr.Infrastructure/Remuneraciones/RemuneracionesService.cs`
- `src/Ibr.Infrastructure/Remuneraciones/RemuneracionesWorkbenchService.cs`
- `tests/Ibr.Tests/RemuneracionesWorkbenchServiceTests.cs`
- `tests/Ibr.Tests/VacationManagementServiceTests.cs`
- `src/Ibr.Application/Vacations/VacationDraftSuggestionDto.cs`

Estrategia: usar `git add -p <archivo>` y crear dos commits coordinados (Fase 2 y Conciliacion), o dejar estos hunks para el responsable de Conciliacion si no se puede separar con seguridad. Nunca usar `git add .` ni `git add -A` global.

## Archivos de otros agentes detectados durante Fase 6

- `src/Ibr.Application/Buk/VacationSyncResult.cs`
- `src/Ibr.Infrastructure/Buk/BukJobs.cs`
- `src/Ibr.Infrastructure/Buk/VacationSyncService.cs`
- `tests/Ibr.Tests/VacationSyncServiceTests.cs`
- `tests/Ibr.Tests/VacationPhase3LocalCopyCertificationTests.cs`
- `docs/modulos/vacaciones/certificacion-endpoints-y-sincronizacion.md`

Estos cambios ocurrieron despues de la certificacion Fase 4 y no pertenecen al release de base de datos. Uno de ellos deja actualmente **1 prueba fallida** (`BukVacationsJobMetricsTests.RunAsync_counts_a_collaborator_once_when_both_stages_fail`), lo que bloquea el release integrado hasta correccion del responsable.

## Estrategia de commits propuesta (sin ejecutar)

1. **`chore(db): archivar historicas 001-101 y agregar baseline v2.0 hardening`**
   - Pathspecs explicitos:
     - `git add -A -- db/migrations/historical db/baseline/v2.0 db/verification db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql db/operaciones/101_huella_datos_candidatos.sql db/release/v2.0`
     - `git add -u -- db/migrations` (solo para registrar las bajas por movimiento a `historical/`; revisar `git status` y detectar renames)
     - `git add -- db/migrations/LEEME.md db/migrations/_PLANTILLA.sql.template db/LEEME.md db/operaciones/preflight_93_indicadores_ciclo_trimestral.sql db/operaciones/preflight_96_indicadores_fotos_objetivos.sql db/operaciones/postcheck_93_indicadores_ciclo_trimestral.sql db/operaciones/postcheck_96_indicadores_fotos_objetivos.sql`
     - `git add -- docs/database docs/operaciones/despliegue.md scripts/README.md README.md .gitignore`
     - `.gitignore` incorpora `!db/release/` y `!db/release/**` porque la regla `[Rr]elease/` (salidas de build) ignoraba el manifiesto versionado.
   - Verificar que `db/migrations/historical/101_...` sea rename del historico sin alteracion de hash (`48aaeff...`).
2. **`docs(ui): actualizar referencias a migraciones historicas`** (opcional separado)
   - `src/Ibr.Web/Components/Portals/ControlVacaciones/PlanificacionColaborador.razor`
   - `src/Ibr.Web/Components/Portals/GestionMaestros/BaseMaestra.razor`
3. **`test(db): actualizar rutas de migraciones historicas y soporte Fase 2-3`**
   - Los 8 archivos `EXCLUSIVO_DB_F2_3_TEST` del CSV; revisar si alguno contiene cambios de otro frente antes de stage.
4. **`refactor(vacaciones): retiro legado y ajuste EF/DI Fase 2`**
   - Los 76 `EXCLUSIVO_F2_RUNTIME`, 20 `EXCLUSIVO_F2_RUNTIME_TEST` y 2 `EXCLUSIVO_F2_LEGACY`; excluir los 8 compartidos hasta separar hunks.
5. **`feat(conciliacion): rediseno vacacional`** (responsable de Conciliacion)
   - Los 23 `CONCILIACION_VACACIONAL` + hunks de Conciliacion de los 8 compartidos; no incluir `db/`.
6. **`fix(vacaciones): sincronizacion Buk y certificacion local`** (otro agente)
   - Los 6 `AJENO_OTRO_AGENTE_VACACIONES`; debe corregir el test fallido antes del release integrado.
7. **Excluir**: `.agents/`, `.codex/`, `PRODUCT.md`, `skills-lock.json`, Ekos/UI (`AJENO_UI`).

## Verificacion por commit / integracion

- Cada commit debe compilar su alcance; antes de congelar release crear una rama/commit de integracion con los commits 1-4 (DB + Fase 2 runtime) y validar:
  - `db/release/v2.0/verify-release-hashes.ps1` -> `RELEASE HASHES: OK`.
  - `dotnet build -c Release --no-restore` -> sin errores.
  - Suite estándar -> **hoy: 1455 superadas, 1 fallida, 57 omitidas, 1513 total**; la falla es de otro agente y debe corregirse antes del GO final.
  - Revisar `SchemaMigrations`/EF: el conjunto Fase 2 elimina mapeos de tablas retiradas; el runtime compatible debe compilar contra el esquema normalizado 101.
- No ejecutar benchmarks ni repetir la suite SQL de 56 pruebas salvo que un cambio de esquema/runtime lo justifique.

## Bloqueo de integracion actual

El worktree actual no es un release congelado: tiene 298 entradas mixtas, commits de otros frentes sin aislar y una prueba fallida en `BukVacationsJobMetricsTests` por cambios de `BukJobs.cs` de otro agente. No desplegar ni crear un commit único con todo el worktree.

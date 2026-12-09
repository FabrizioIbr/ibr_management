# Operaciones SQL (`db/operaciones/`)

Scripts que **modifican datos o esquema temporal** fuera del flujo de migraciones. **No son
migraciones.** No deben ejecutarse automáticamente ni incluirse en un runner.

> Toda ejecución requiere autorización, backup verificado y revisión del alcance. Varios scripts son
> destructivos o corrigen datos de empleados/períodos específicos.

## Operaciones activas (bajo demanda)

| Archivo | Comportamiento |
|---|---|
| `ceses_backfill_expediente_clave.sql` | Backfill opcional de expedientes de cese; requiere aprobación de negocio. |
| `crear_ledger_ingresos_activos.sql` | Crea filas estructurales faltantes del período actual (idempotente). |
| `limpieza_snapshots_indicadores_diciembre_2026.sql` | Limpieza acotada de snapshots de diciembre 2026. |

## Intervenciones históricas concluidas (`historico/`)

Correcciones, mapeos, reconstrucciones y limpiezas de campañas cerradas:

- `ajuste_6935_acumuladas.sql`
- `correccion_comp_acum_piloto.sql`
- `correccion_ledger_compensaciones_vencidas.sql`
- `eliminar_movimientos_truncas.sql` (destructivo)
- `mapeo_12_solicitudes.sql`, `mapeo_6903_matriz.sql`, `mapeo_adelantadas_3_tablas.sql`, `mapeo_muestra_4_empleados.sql`
- `piloto_compensaciones_acumuladas.sql`
- `rebuild_movimientos_6903_6881.sql`, `rebuild_movimientos_6935.sql`
- `remapeo_6881.sql`
- `repoblar_movimientos_ledger.sql`
- `ledger-vacacional/04_restaurar_ledgerfinal_historico.sql`

Se conservan íntegros por trazabilidad. No se reescribieron ni se ejecutaron en esta fase.

## Reglas

- **No** son migraciones; no van en `db/migrations/`.
- **No** ejecutar sin backup y aprobación.
- **No** editar el SQL para “limpiarlo”: el contenido es evidencia.
- Las consultas de solo lectura están en `db/queries/`.

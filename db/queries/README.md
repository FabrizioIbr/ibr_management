# Consultas SQL (`db/queries/`)

Consultas **ad-hoc de solo lectura y diagnóstico**. **No son migraciones** y no deben incluirse en
ningún runner automático.

## Contenido

| Archivo | Tipo | Notas |
|---|---|---|
| `auditoria_3_tablas.sql` | Solo lectura | Cruces de auditoría entre tablas. |
| `ledger-vacacional/01_verificacion_esquema_readonly.sql` | Solo lectura | Verificación de esquema físico; no crea objetos. |
| `ledger-vacacional/02_verificacion_temp_readonly.sql` | Solo lectura | Verificación de staging/temporales. |
| `ledger-vacacional/03_regularizacion_identidad_diagnostico.sql` | Diagnóstico | Usa tablas temporales; no escribe tablas permanentes. |
| `ledger-vacacional/05_precision_decimal_verificacion_pre_post.sql` | Diagnóstico | Medición antes/después con tablas temporales. |

## Reglas

- Un archivo aquí **no debe modificar datos ni esquema permanente**.
- Las operaciones que escriben viven en `db/operaciones/` (y sus campañas cerradas en
  `db/operaciones/historico/`).
- No ejecutar contra producción sin autorización.
- No renombrar ni reescribir migraciones desde aquí.

Ver [`../operaciones/README.md`](../operaciones/README.md).

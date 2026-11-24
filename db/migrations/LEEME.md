# db/migrations

Scripts SQL idempotentes y transaccionales. Se ejecutan a mano, en orden, **antes** del build que los necesita. La app no migra sola.

| Orden | Script | Estado |
|---|---|---|
| 01 | 01_2026-10-30_planificacion_vacaciones.sql | Historico: verificar en produccion |
| 02 | 02_2026-11-02_empleados_buk_sync.sql | Historico: verificar en produccion |
| 03 | 03_2026-11-02_integraciones.sql | Historico: verificar en produccion |
| 04 | 04_2026-11-02_integraciones_authtype.sql | Historico: verificar en produccion |
| 05 | 05_2026-11-03_vacaciones_definitions.sql | Historico: verificar en produccion |
| 06 | 06_2026-11-05_appusers_identidad_externa.sql | Historico: verificar en produccion |
| 07 | 07_2026-11-07_indicadores_snapshot.sql | Historico: verificar en produccion |
| 08 | 08_2026-11-08_backfill_planes_noviembre.sql | Historico: verificar en produccion |
| 09 | 09_2026-11-08_fifo_bolsas_tipo_solicitud.sql | Historico: verificar en produccion |
| 10 | 10_2026-11-11_entra_impersonacion.sql | Historico: verificar en produccion |
| 11 | 11_2026-11-13_convenios_documentos_buk.sql | Historico: verificar en produccion |
| 12 | 12_2026-11-13_cron_vacaciones_indicadores.sql | Historico: verificar en produccion |
| 13 | 13_2026-11-13_empleados_documento_y_convenios.sql | Historico: verificar en produccion |
| 14 | 14_2026-11-13_portals_indices.sql | Historico: verificar en produccion |
| 15 | 15_2026-11-14_vacaciones_consolidar_gemelos_buk.sql | Historico: verificar en produccion |
| 16 | 16_2026-11-17_base_maestra_validacion.sql | Historico: verificar en produccion |
| 17 | 17_2026-11-18_base_maestra_inyeccion.sql | Historico: verificar en produccion |
| 18 | 18_2026-11-18_c4_ledger_final_espejo.sql | Historico: verificar en produccion |
| 19 | 19_2026-11-18_reset_4capas_schema.sql | Historico: verificar en produccion |
| 20 | 20_2026-11-19_empleados_indices_busqueda_camaleon.sql | Historico: verificar en produccion |
| 21 | 21_2026-11-19_ledger_final_recalculo_saldo.sql | Historico: verificar en produccion |
| 22 | 22_2026-11-20_backfill_planes_bolsas_fifo.sql | Historico: verificar en produccion |
| 23 | 23_2026-11-20_planificacion_desglose_bolsas.sql | Historico: verificar en produccion |
| 24 | 24_2026-11-22_bloque1_empleados_usuarios.sql | Requerido si no se aplico |
| 25 | 25_2026-11-22_bloque2_sync.sql | Requerido si no se aplico |
| 26 | 26_2026-11-22_bloque2b_sync.sql | Requerido si no se aplico |
| 27 | 27_2026-11-22_bloque3a_portals_code.sql | Requerido antes de este build |
| 28 | 28_2026-11-22_bloque3b_log_impersonation.sql | Requerido antes de este build |
| 29 | 29_2026-11-22_bloque3c_ttl_suplantacion.sql | Requerido antes de este build |
| 30 | 30_2026-11-23_empleado_periodos.sql | Requerido antes de este build |
| 31 | 31_2026-11-23_remuneraciones_importacion_staging.sql | Requerido antes de este build |
| 32 | 32_2026-11-23_solicitudes_estado_mapeo.sql | Requerido antes de este build |
| 33 | 33_2026-11-23_importacion_validaciones_acumuladas.sql | Requerido antes de este build |
| 34 | 34_2026-11-23_ledger_version_vigente.sql | Requerido antes de este build |
| 35 | 35_2026-11-23_solicitudes_tipo.sql | Requerido antes de este build |
| 36 | 36_2026-11-23_vacaciones_movimientos.sql | Requerido antes de este build |
| 37 | 37_2026-11-23_vacaciones_acumulada_reasignacion.sql | Requerido antes de este build |
| 38 | 38_2026-11-23_saldos_enlaces_modo_borradores.sql | Requerido antes de este build |
| 39 | 39_2026-11-24_truncas_api_movimientos.sql | Backfill unico de Truncas API a movimientos |

> Estado de ejecucion: verificar contra el entorno destino. Los scripts 3A/3B/3C de esta rama son los pendientes habituales.

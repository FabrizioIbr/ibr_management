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
| 40 | 40_2026-11-24_drop_tablas_simplificacion.sql | **RETIRADO: NO EJECUTAR.** Supersedido por 36/37/38; aborta con `THROW 51140`. Ver `RETIRADOS.md` |
| 41 | 41_2026-11-24_widen_bolsa_acumuladas.sql | Ajuste de esquema: amplia Bolsa a VARCHAR(30) en movimientos/asignaciones |
| 42 | 42_2026-11-24_movimientos_modelo_v2_constraints.sql | Constraints CHECK del modelo v2 de movimientos y asignaciones |
| 43 | 43_2026-11-24_limpieza_columnas_solicitudes.sql | Limpieza: retira columna EsReconstruccion de asignaciones |
| 44 | 44_2026-11-24_drop_solicitudes_tipo.sql | Destructivo: retira columna TIPO de Solicitudes_Vacaciones |
| 45 | 45_2026-11-24_compensadas_bolsa_vencidas.sql | CHECK de compensacion incluye bolsa Vencidas |
| 46 | 46_2026-11-24_revert_compensadas_solo_legales.sql | Revierte 45: compensacion solo sobre bolsa Legales |
| 47 | 47_2026-11-25_remapeo_staging.sql | Remapeo: crea Remapeo_Lotes y tablas temporales de movimientos/asignaciones |
| 48 | 48_2026-11-25_estados_mapeo_corte_temp.sql | Ajuste temporal del CHECK de estado de mapeo |
| 49 | 49_2026-11-25_staging_convenios_ledger.sql | Staging de convenios/acuerdos/ledger en tablas temporales |
| 50 | 50_2026-11-25_backfill_maximo_goce.sql | Backfill: MaximoGoce = FinPeriodo + 1 anio |
| 51 | 51_2026-11-25_indicador_dimensiones_devengo.sql | Indicadores: dimensiones propias de Dias Devengados |
| 52 | 52_2026-11-25_vacaciones_alertas.sql | Alertas mensuales + detalle + outbox de notificaciones |
| 53 | 53_2026-11-26_empleados_departamento_y_historial.sql | Empleados.Departamento y endpoint employees-history |
| 54 | 54_2026-11-26_fix_employees_history_path.sql | Corrige el Path de employees-history |
| 55 | 55_2026-11-27_limpiar_empleados_historicos.sql | Destructivo: borra inactivos fuera de employees.json (con backup) |
| 56 | 56_2026-11-27_cesados_traslados_portal_externo.sql | Cesados, traslados Zoho y acceso al portal externo |
| 57 | 57_2026-11-27_cesado_origen_y_desactivacion.sql | CesadoProceso: Origen y seguimiento/desactivación |
| 58 | 58_2026-11-27_traslado_ultima_consulta_zoho.sql | TrasladoActivos: última consulta a Zoho |
| 59 | 59_2026-11-27_cesado_permite_duplicados.sql | CesadoProceso: permite varios ceses por empleado |
| 60 | 60_2026-11-27_cesado_liquidacion_1_0.sql | CesadoProceso: Liquidacion 1/0 y limpia comentarios del Excel |
| 61 | 61_2026-11-27_empleados_boss_map.sql | Empleados.BossIDMap (jefe interno que reemplaza a BossID de Buk) |
| 62 | 62_2026-11-27_mpav_planificacion_adaptativa.sql | MPAV: bloques, periodo, configuración y auditoría de planificación adaptativa |
| 63 | 63_2026-11-27_planificacion_borrado_logico.sql | Planificacion_Vacaciones: borrado lógico con actor y motivo |
| 64 | 64_2026-11-27_mpav_h4_rowversion_indice_tdrift.sql | MPAV H4: rowversion, snapshot T con hash e índice filtrado de bloques vivos |
| 65 | 65_2026-11-29_planificacion_connect_id.sql | Planificacion_Vacaciones.Connect_Id (VARCHAR(100), nullable, default NULL) |
| 66 | 66_2026-11-29_planificacion_conciliacion.sql | Planificacion_Vacaciones.SolicitudID + FK + índices; tabla de auditoría de conciliación |
| 67 | 67_2026-11-29_planificacion_envios.sql | Planificacion_Envios + detalle/snapshot + evidencia antes/después de conciliación |
| 68 | 68_2026-11-29_cron_vacaciones_tres_horarios.sql | Cron vacations a 03:00, 12:00 y 17:00 America/Lima |
| 69 | 69_2026-11-30_planificacion_origen.sql | Origen explícito de planes: Aprobador, BukEspejo o BukIncorporado |
| 70 | 70_2026-11-30_cesado_proceso_expediente.sql | **NO EJECUTAR TODAVÍA.** CesadoProceso: expediente y verificación (requiere aprobación de negocio) |
| 71 | 71_2026-11-30_zoho_kardex.sql | **NO EJECUTAR TODAVÍA.** Kardex de activos TECN de Zoho (réplica de solo lectura) |
| 72 | 72_2026-11-30_traslado_activos_zoho.sql | **NO EJECUTAR TODAVÍA.** TrasladoActivos: columnas del espejo Zoho |
| 73 | 73_2026-11-30_cesado_proceso_activos_historial.sql | **NO EJECUTAR TODAVÍA.** CesadoProcesoActivos + historial del expediente |
| 74 | 74_2026-11-30_portal_externo_seguridad.sql | **NO EJECUTAR TODAVÍA.** PortalExternoAcceso/ConsultaLog: estado, revocación y auditoría |

| 75 | 75_2026-11-30_empleado_periodos_company_fk.sql | FK `EmpleadoPeriodos.CompanyID` (idempotente; ya presente en el entorno revisado) |

| 76 | 76_2026-11-30_cesado_proceso_fecha_envio_macros.sql | Fecha de envío de macros a Finanzas (DATE NULL). **NO EJECUTAR todavía; requiere aprobación.** |

| 77 | 77_2026-11-30_portal_externo_correo_otp.sql | PortalExternoAcceso: correo destino y vigencia/reenvío OTP. **NO EJECUTAR todavía.** |

| 78 | 78_2026-12-01_retirar_base_maestra_portal_section.sql | Retira del menú la sección Base Maestra (`/admin/base-maestra`) vía PortalSections. No borra datos. **Aplicar a mano; no automático.** |

| 80 | 80_2026-12-02_motor_conexiones_automatizaciones.sql | Motor de conexiones: `AutoRunEnabled`/`RecoveryPolicy`/`LastFiredAt`, `IntegrationRuns.Failed` + `PartialSuccess`, índice único de corridas `Running`, heartbeat y tres procesos internos desactivados. **NO EJECUTAR todavía; requiere autorización.** |

| 81 | 81_2026-12-02_clasificacion_procesos_persistida.sql | Clasificación administrativa persistida: `Category`, `DisplayOrder`, `DisplayName`, `Description` y backfill de los diez procesos. **NO EJECUTAR todavía; requiere autorización.** |

| 82 | 82_2026-12-03_empleados_saldos_buk_sync.sql | `Empleados.SaldosBukSyncAt` (DATETIME2 UTC): marca independiente de la última sincronización exitosa de saldos Buk. **NO EJECUTAR todavía; requiere autorización.** |

> Estado de ejecucion: verificar contra el entorno destino. Los scripts 3A/3B/3C de esta rama son los pendientes habituales.
>
> **Lista roja (no ejecutar):** `40` está retirado y aborta por diseño. Ver [`RETIRADOS.md`](RETIRADOS.md) para el motivo, la evidencia y el reemplazo.
>
> Scripts destructivos (revisar antes de ejecutar sobre datos): 18, 19, 24, 44, 55 y 70–74 (estos últimos marcados «NO ejecutar todavía»). Eliminado de la lista el 40 por estar retirado. Los scripts 08, 12, 15, 21, 22, 39, 47, 49, 50, 68 y 69 son backfills/ajustes de datos, no solo esquema.

| 100 | 100_2026-12-14_corte_definitivo_vacaciones.sql | Corte definitivo 14/12/2026: respaldo independiente, 252 derechos Buk en Ledger Y movimientos de apertura, reatribucion FIFO de todo el goce historico Macro/solicitudes, suspense imputado por evidencia Buk, 17245/17344 corregidos, Temp anterior preservada + fotografia nueva. Validacion 13942: 98.9134 / 96 / 2.9134; negativos activos 173 -> 0 (4 negativos solo inactivos preexistentes); dashboard 283 -> 0; reproyeccion oficial 955 colaboradores: 0 diferencias, 0 filas solo almacenadas con datos, 0 bloqueos. Resueltos los 13 periodos Buk sin identidad (mayoria unica y vinculo historico), 4 periodos abiertos no devengados, bloqueos 17093/17480 y clasificacion AC-VN (6 casos, preservando convenios, acumuladas y compras). Cuatro activos (6887/6951/6959/14067) reconstruidos sin negativos y con Ganadas 0 en 2026-2027. No recalcula saldos con SQL: valida la reproyeccion oficial e idempotencia. Transaccional con COMMIT condicionado y ROLLBACK total. **Ejecutar a mano, con sync Buk pausado; no reejecutar sin renombrar el respaldo.** |

| 101 | 101_2026-12-14_normalizacion_definitiva_fase2.sql | Normalizacion Fase 2: por defecto DIAGNOSTICO (no modifica nada). En APLICAR exige confirmacion y respaldo externo verificado (ruta + hash SHA-256); valida conteos exactos de las 31 tablas candidatas, ausencia de dependencias, linea base de tablas protegidas, transaccion unica, elimina 22 Backup_Corte20261214_* + 9 tablas de apertura/reconstruccion/historico + columna Vacaciones_LedgerFinal.LoteOrigen, y postvalida 70 tablas operativas con datos intactos. **Validar localmente antes; ejecutar a mano con sync Buk pausado y respaldo restaurado en base aislada.** |



# Fase 7.1.3 — Disponibilidad y fraccionamiento V1

## Implementación

La consulta operativa se compone con `OfficialV2PlanningLedgerReader` y `VacationFractionationService.BuildAsync`; la simulación utiliza `VacationFractionationEngine`. Se reutilizan atribuciones de consumos, compromisos, reservas, exclusiones de planes sustituidos, reglas FIFO y políticas ya existentes. La consulta no escribe.

`VacationTeamService.SimularDisponibilidadAsync` expone la simulación acotada al equipo y respeta la consulta irrestricta ya autorizada. El DTO incluye periodos, bloques, alternativas, fechas imputadas e impacto proyectado. Crear/editar individual ejecuta la validación en backend sin depender de MPAV. El guard existente impide crear o editar individualmente un miembro de un plan conjunto.

Para un derecho 7-8-15 íntegro y solicitud de 15 días, la respuesta presenta las dos alternativas solicitadas: bloques fijos 7+8 o flexible 15. El modelo actual del plan conserva fechas y total, pero no la atribución por periodo/bloque. Por ello, el guard solo acepta las alternativas que el envío y la conciliación pueden reproducir con el modelo vigente; distribuciones que requieran conservar una imputación específica se rechazan con un mensaje explícito. No se introduce persistencia nueva ni se modifica envío/conciliación.

Configuración inicial en `appsettings.json`: `MpavRecommendationsEnabled=false`, `MpavEnforceMinimum=false`, `JointPlanningEnabled=false`. No se cambian controles MPAV.

## Evidencia reutilizada y matriz

| Caso | Resultado | Evidencia |
|---|---|---|
| A: 30 disponibles, solicitar 15; alternativas fijas 7+8 y flexible 15, impacto y consulta sin escritura | APROBADO | `Disponibilidad_de_15_dias_expone_dos_alternativas_y_impacto_sin_escritura` |
| B: 2 disponibles, solicitar 3; rechazo con mensaje de 2 días | APROBADO | `Disponibilidad_insuficiente_retorna_dos_dias_y_rechaza_tres` |
| C: FIFO vencido/ganado con atribución histórica por periodo y alternativa solicitada de 25 días | NO VERIFICADO integralmente | Hay cobertura de asignaciones distribuidas entre periodos en `Solicitud_fifo_de_siete_dias_6_y_1_entre_periodos_no_usa_bloque_fijo_automaticamente`; la combinación exacta 20+30 del caso C no tiene prueba integral. Además, no es persistible la atribución resultante con el modelo actual de plan. |
| D: reservas y planes, evitar doble descuento | APROBADO en componentes | `Reserva_futura_se_atribuye_al_bloque_fijo`, `Planificacion_de_7_dias_se_carga_y_se_excluye_al_editar`, `Planificacion_conciliada_con_solicitud_Buk_no_se_descuenta_dos_veces` |
| E: 4, 10 y 20 días, alternativas 7-8-15 y continuidad | APROBADO en motor | `Simula_solicitud_de_4_dias_como_flexible`, `Simula_solicitud_de_10_dias_con_7_mas_3_u_8_mas_2`, `Simula_solicitud_de_20_dias_como_7_mas_8_mas_5`; pruebas de bloque continuo en `VacationFractionationEngineTests` |
| Precisión decimal y no crear disponibilidad ficticia | APROBADO en motor | `Jairo_13552_conserva_decimales_7_8_y_14_92`, `Capacidad_7_3424_solo_habilita_siete_dias_y_el_incremento_de_06576_habilita_ocho` |
| `LegacyFlexible` y `CustomEntitlement` | APROBADO en motor; consulta operativa solo `CustomEntitlement` cubierta | Caracterización `Martha_6854_es_transicion_flexible_sin_certificar_incumplimiento`, `CustomEntitlement` y `Disponibilidad_insuficiente_retorna_dos_dias_y_rechaza_tres` |
| Simulación sin escrituras | APROBADO | `Disponibilidad_de_15_dias_expone_dos_alternativas_y_impacto_sin_escritura` |
| Edición excluye el compromiso sustituido | APROBADO en diagnóstico | `Planificacion_de_7_dias_se_carga_y_se_excluye_al_editar`; integración del DTO de disponibilidad con edición aún NO VERIFICADO |
| Guardado individual de insuficiencia, independientemente de controles MPAV | NO VERIFICADO | La validación está conectada al backend cuando DI proporciona el fraccionador; falta una prueba del camino de escritura para estas combinaciones. |
| Sobreasignación concurrente entre dos guardados | NO VERIFICADO | `VacationPlanningGate` coordina planificación con sincronización mediante app lock compartido; ese modo permite dos escritores simultáneos. No se afirma exclusión mutua entre guardados. No se cambió el gate existente por su relación con 6.S.8.x. |
| Conjuntos | FUERA DE V1 | `JointPlanningEnabled=false`; V2 sigue pendiente de certificación. |

## Límites y decisiones pendientes

- Falta almacenamiento de atribución por periodo/bloque en el plan. No aceptar persistir selecciones que envío y conciliación no puedan reproducir.
- Debe decidirse cómo serializar guardados concurrentes sin alterar la coordinación de sincronización de 6.S.8.x; la exclusión mutua concurrente no queda certificada por esta fase.
- Truncas, aniversario futuro y adelantos autorizados requieren decisión funcional antes de admitir proyección de devengos futuros. `SinSaldo` no se considera adelanto autorizado.
- El DTO calcula disponibilidad por periodos existentes. La elegibilidad temporal, fechas ejecutables y opciones de selección visual requieren integración de UI posterior; la interfaz no presenta todavía un selector de alternativas.
- La cobertura del caso C como resultado que atraviesa periodos no debe interpretarse como asignación contable persistida.

## Veredicto

La base de consulta/simulación backend y el rechazo conservador de distribuciones no reproducibles están implementados. La certificación integral de V1 queda **PARCIAL** mientras los guardados concurrentes y el camino backend de escritura no tengan pruebas; el caso C no es persistible con el modelo actual. La planificación conjunta permanece deshabilitada y sin certificar.

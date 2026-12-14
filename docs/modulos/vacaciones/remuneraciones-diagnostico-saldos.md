# Diagnóstico de saldos en Remuneraciones

## Criterio de clasificación

El dashboard ya no convierte la diferencia entre `SaldoActualBuk` (`vacations_available`) y el pendiente contable del Ledger en una incidencia. Esa diferencia se conserva en el expediente como `BukBalanceDifference`, junto con `BukObservedAt` y `LedgerCalculatedAt`, para investigación técnica. El campo no alimenta `Total`, colaboradores pendientes ni impactos de planificación.

Los derechos legales consolidados se contrastan por periodo con `Vacaciones_ApiBuk` (`earned_vacations`), excluyendo filas compensadas y clasificando definiciones con `BukDefinitionBag`. Las truncas usan únicamente evidencia proporcional y `VacationBukTruncasPosting.Compute`, que es la regla vigente de reconocimiento. No se añadió una tolerancia de 1.5 días.

El saldo contable del expediente suma `PendingBalance` de las bolsas vigentes, excluida Suspense. Las reservas, el saldo en suspense y la disponibilidad posterior a reservas aparecen por separado. El bloqueo operativo se obtiene de `OfficialV2PlanningLedgerReader`; los hallazgos diagnósticos no se etiquetan por sí solos como bloqueos.

El universo de la cola usa el criterio compartido con la sincronización Buk: compañía configurada del portal, estado `activo` y fecha de ingreso no futura. La consulta individual conserva acceso al expediente de personas inactivas y marca sus hallazgos como observaciones históricas.

Las representaciones con la misma referencia contable estable, `PostingKey` o clave de origen se agrupan para la cola y mantienen `RelatedMovementIds` para seguir el rastro de cada movimiento.

## Cambio de clasificación

| Evidencia | Antes | Ahora |
|---|---|---|
| Diferencia entre saldo Ledger y `vacations_available`, sin error corroborado | Hallazgo de corte dentro de la cola | Referencia técnica del expediente; no cuenta como incidencia |
| Devengo legal por periodo distinto entre Ledger y `earned_vacations` | Comparación con saldo agregado de Buk | Incidencia de derecho adquirido con periodo y diferencia explícitos |
| Truncas diferentes de la evidencia proporcional `earned_vacations` | Incluidas en comparaciones agregadas | Incidencia específica contra el reconocimiento oficial de truncas |
| Solicitud aprobada y reservas | Mezcladas con el saldo comparado | Saldo contable y reservas/disponibilidad separados |
| Inconsistencia de disponibilidad detectada por planificación | Afectación derivada del tipo de hallazgo | Bloqueante solo si lo confirma `OfficialV2PlanningLedgerReader` |
| Colaborador inactivo con datos Buk antiguos | Podía entrar al universo por tener saldo o incidencia | Fuera de la cola; expediente histórico disponible |

## Regresión sintética

Las pruebas cubren estas clasificaciones, sin IDs ni excepciones de personas reales:

- Truncas Ledger 9.33 frente a `earned_vacations` 9.33 y `vacations_available` 10.83: sin incidencia; al cambiar el feed a 10.83 aparece una diferencia de truncas de 1.50 días sustentada por esa evidencia.
- Ledger contable 22.42 con 17 días aprobados: el expediente conserva 22.42 contables, 17 reservados y 5.42 posteriores a reservas; no usa 6.92 de `vacations_available` para declarar error.
- Histórico 238.75 ganados, 132 gozados y 15 compensados: Ledger y `earned_vacations` concuerdan en el derecho; el expediente muestra 91.75 contables y 28.50 de diferencia técnica con `vacations_available`, sin incidencia de saldo.
- Persona inactiva con compensación sin `PostingKey`: excluida del dashboard; el movimiento se conserva consultable en expediente y se presenta como antecedente histórico.
- Hallazgo de planificación: el dashboard lo marca bloqueante únicamente cuando el lector oficial devuelve al empleado en `BlockedEmployees`.

## Límites de validación

La validación local no reproduce los conteos de producción (307 colaboradores y 1,844 hallazgos), porque no se consultó ni modificó producción. Para conocer el antes/después cuantitativo real se debe ejecutar el dashboard desplegado contra el mismo corte de datos y comparar, por estado y tipo, `Total`, `EmployeesPending`, `CriticalFindings` y `PlanningImpacts`. La diferencia técnica de Buk no debe sumarse a esos conteos.

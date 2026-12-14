# Gestión vacacional en Remuneraciones — fases 1 y 2

## Alcance implementado

La ruta `/remuneraciones/vacaciones` ahora entrega un flujo operativo con tablero de conciliación, búsqueda de colaboradores, expediente individual, histórico Ledger por período, solicitudes con asignaciones, acuerdos de compra/convenios, movimientos, diagnóstico, simulación y regularización de compensaciones en suspense.

La clasificación y las sugerencias se calculan sobre evidencia del expediente. No se agregan reglas por colaborador:

- Un período de solicitud se considera cubierto cuando sus asignaciones válidas (período, período de devengo, vínculo y días) cubren el movimiento. Un goce con asignaciones válidas no se marca por carecer de período directo.
- La ausencia considera `NULL`, cadena vacía y espacios.
- La recomendación de atribución contrasta `EarningPeriodId`, movimientos relacionados por referencia y evidencia neta C4 coincidente por período, vínculo e importe. Se muestra como sugerencia que debe confirmar una persona; la referencia y el motivo son obligatorios.
- Los ajustes históricos C4 de Opening/Historico sin período se muestran para conciliación con `Period`, `EarningPeriodId`, vínculo, referencias y evidencia; una coincidencia C4 solo recomienda el período y nunca crea otro descuento.
- Los acuerdos históricos `YaContabilizado` y convenios `SinImpacto` se muestran como evidencia documental sin exigir un `MovimientoID`.
- Las diferencias con Buk incluyen fecha de observación y se clasifican como informativas, no como inconsistencia contable automática.
- Asientos con varias representaciones se revisan por referencias y huellas de origen. La evidencia C4 neta solo sugiere período y no se vuelve a contabilizar.

## Flujo de compensación en suspense

1. El diagnóstico identifica compensaciones negativas vigentes sin período contable.
2. La aplicación resuelve vínculos con `VacationLaborLinkResolver`, incluyendo la fecha de ingreso del empleado además de `EmpleadoPeriodos`. No elige un vínculo cuando la fecha o el historial son ambiguos.
3. La simulación exige un período legal vigente compatible con el vínculo. Calcula saldo global, saldo del período, suspense y reservas antes/después; el saldo global se conserva.
4. La confirmación vuelve a simular dentro de una transacción serializable y adquiere un `sp_getapplock` por colaborador y movimiento en SQL Server.
5. Se agregan un reverso append-only del asiento suspense y una compensación negativa atribuida al período. Sus `PostingKey` estables y los índices únicos existentes impiden repetir el descuento.
6. Se registra motivo, referencia de evidencia, actor, período, días y movimiento en `Remuneraciones_Historico_Auditoria`.
7. Se ejecuta `VacationOfficialLedgerProjection` únicamente para ese colaborador. Tras el commit se comprueba el reverso, la atribución y la desaparición de la causa del diagnóstico.

La evidencia se conserva mediante su referencia y huella/origen en el registro existente. La pantalla no carga archivos ni crea una nueva bóveda documental.

## Contraste de esquema y migraciones

Los resultados de producción del diagnóstico 16 confirman que existen las columnas e índices necesarios para movimientos, vínculos, períodos de devengo, reversos, PostingKey, acuerdos, convenios, asignaciones, cierres y auditoría histórica. La aplicación utiliza `Remuneraciones_Historico_Auditoria` para documentar la resolución; no consulta `Vacaciones_Movimientos_Auditoria`.

No se prepara migración para las fases 1 y 2: no se encontró una operación indispensable que requiera esquema adicional. Las tablas históricas ya representan compras contabilizadas y convenios sin impacto aunque no tengan `MovimientoID`; enlazarlas o convertirlas en descuentos sería incorrecto. `Vacaciones_Periodos` no forma parte del flujo; los períodos salen del Ledger vigente y la resolución oficial de vínculos.

Por tanto, no ejecutar DDL para esta entrega. Los scripts históricos 83, 85 y 88–90 siguen siendo antecedentes de la estructura ya desplegada, no migraciones pendientes de este cambio.

## Matriz de operaciones y evolución del motor común

El módulo no expone escrituras genéricas a `LedgerFinal`. Cada operación pasa por servicios de movimientos, conciliación histórica o acuerdos que agregan evidencia append-only e idempotencia.

| Operación | Servicio existente / reutilizado | Estado desde el expediente | Control y riesgo principal |
|---|---|---|---|
| Compra histórica ya contabilizada / vínculo de acuerdo | `VacationManagementService` + `Acuerdos_Compra` | Implementado para compensación en suspense marcada como compra | Reutiliza coincidencia única por empleado/período/días o crea con `YaContabilizado`; no llama al posting de compra nueva. |
| Compra nueva | `RemuneracionesService.SaveAcuerdoAsync` | Disponible en el panel existente | Valida tope acumulativo y sincroniza Ledger V2; se excluye de la atribución histórica. |
| Acumulación documentada / histórica | `VacationHistoricalConciliationService` y `RemuneracionesService` | Inventario/documentación y flujo de convenio existentes; no se incluye en la confirmación de suspense | `SinImpacto` es evidencia; una acumulación que cambia derecho requiere operación contable específica. |
| Compensación histórica nueva | `VacationLedgerRegularizationService.RegistrarCompensacionAsync` / `VacationMovementService` | Servicio disponible, no expuesto como acción contextual del expediente | Bolsa, vínculo, período, evidencia e idempotencia por operación. |
| Ajuste de derechos adquiridos | `VacationLedgerRegularizationService.RegistrarAjusteDerechoAsync` | Servicio disponible; falta selector y aprobación en el expediente | Cambia saldo global; requiere evidencia reforzada y autorización sensible. |
| Goce omitido, reatribución y reverso | `VacationLedgerRegularizationService` + `VacationMovementService` | Primitivas existentes; falta exponerlas como operaciones contextuales | Revisar solicitudes/asignaciones, FIFO, reservas y fraccionamiento; nunca editar el asiento original. |
| Devengos, clasificación de bolsa, vencimientos y corrección de vínculo/período | `VacationMovementService`, proyector oficial y resolvedores | Primitivas parciales; faltan comando y simulación contextual por operación | No habilitar cambios de derecho/identidad sin evidencia y compatibilidad de cierre. |
| Compensación en suspense | `VacationManagementService` | Implementado | Conserva saldo global, redistribuye por período, usa transacción serializable, application lock, PostingKey, auditoría y lector oficial. |
| Reversión de regularización | `VacationLedgerRegularizationService.RevertirMovimientoAsync` | Servicio existente; falta acción enlazada desde Remuneraciones | Reverso auditado, sin borrar ni editar movimientos previos. |

Orden incremental recomendado para el motor común: (1) capa de simulación/confirmación con compatibilidad dinámica por período; (2) exponer ajustes de derecho y compensaciones, distinguiendo conservación vs cambio de saldo; (3) exponer goce omitido/reatribución con asignaciones y FIFO; (4) devengo, vencimiento, reclasificación y corrección de identidad. Para derechos y vínculos se requiere aprobación de segundo actor antes de exponer la escritura.

### Brechas y límites conocidos

- La política nueva exige acceso a Remuneraciones y rol efectivo `RRHH` o `System_Admin`. No hay permiso granular por operación ni aprobación de dos actores para cambios de derechos/identidad.
- El lector oficial rechaza evidencia activa sin identidad/período inequívocos. La simulación lista representaciones C4 coincidentes y exige selección explícita; la confirmación agrega reverso exacto. El lector ignora pares append-only exactamente neutralizados cuando el movimiento original carece de `Period`; los pares con período siguen la proyección usual. Si queda cualquier bloqueo, la regularización se revierte dentro de la transacción.
- Las recomendaciones distinguen alternativas válidas (períodos elegibles), evidencia alta/media y revisión humana. Contrasta `EarningPeriodId`, referencias y C4 neto. Si Buk solo aporta saldo agregado/corte, eso no permite recomendar un período; falta adaptador para registros transaccionales Buk cuando estén disponibles.
- La confirmación invalida selectivamente las claves de saldos de planificación etiquetadas con el colaborador y actualiza snapshots operativos abiertos desde la fecha del movimiento. No modifica snapshots cerrados. Si falla la lectura oficial, una actualización abierta o el diagnóstico posterior, la auditoría queda como `AtribSuspensePendiente`; el dashboard permite reintentar y la operación no se informa como completada.
- Las compensaciones están restringidas a bolsa `Legales`. Un período vencido puede atribuirse si conserva una fila legal contable compatible; si solo existe `Legales_Vencidas`, no se fuerza una representación contra la restricción actual.

No se requiere migración para las brechas completadas aquí. No se crean tablas ni se relajan restricciones.

## Exclusiones preservadas

- Sin reconstrucción masiva del Ledger V2.
- Sin cambios en Alertas ni fotografías cerradas de Indicadores; solo se refrescan snapshots operativos abiertos del colaborador afectado.
- Sin reglas particulares por empleado ni nuevas tablas.
- Sin cambios en FIFO, fraccionamiento 7/8/15, autorización o suplantación.
- Las compras y convenios conservan el panel y servicios existentes, incluida su simulación y revalidación contable.

## Validación

Extensión de esta entrega: compra histórica nueva y existente, autorización sensible, simulación desactualizada, saldo global conservado, alternativa Buk, múltiples períodos elegibles, reverso C4 y atribución histórica con fecha de vencimiento pasada. Las pruebas sintéticas verifican el lector oficial, fallo transaccional y reintento. Pasaron 309 regresiones focalizadas, incluida la prueba SQL Server local de confirmación concurrente e idempotencia. La prueba creó y eliminó su base temporal; se comprobó que no quedaran bases `ibr_vacation_management_*`. La compilación pasó. La CS9124 de `VacationAlertOrchestratorServiceTests.cs` es preexistente.

Pruebas focalizadas: `VacationManagementServiceTests` cubre acuerdos históricos creados/reutilizados, negación de autorización, evidencia Buk/C4, selección ambigua, período vencido, simulation fingerprint desactualizado, saldo global, atomicidad/reintento, reproyección y lector oficial.

`VacationManagementSqlServerTests` crea una base temporal aislada en la instancia local, confirma la atribución, comprueba reverso, auditoría, reproyección y ejecución idempotente, y elimina la base temporal. No usa la base productiva. Para ejecutarla, configure `IBR_SQLSERVER_TEST_CONNECTION` con una instancia SQL Server de desarrollo que permita crear y eliminar bases temporales.

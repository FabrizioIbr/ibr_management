# Auditoría de Planificación Rápida y períodos vacacionales

Fecha: 10 de diciembre de 2026

## Hallazgos

### Contexto de período

`PlanificacionColaborador` mantenía dos contextos: `SelectedPeriod`, que seguía el selector visible, y `PlanningPeriod`, que siempre elegía por separado el primer período vigente con faltante. La matriz mensual podía mostrar Truncos mientras las fechas, límites y saldo del formulario seguían usando otro período. Esto es un defecto de contexto de la UI, no una razón para cambiar el saldo.

La planificación de detalle conserva su selector manual. El formulario ahora deriva `PlanningPeriod` de `SelectedPeriod`; Planificación Rápida resuelve el contexto según el mes seleccionado y oculta el selector manual.

### Caso informado de saldo 4.17

La vista general deriva componentes del saldo de Ledger V2, incluyendo `DiasTruncas`. `PlanningCenterPresenter.BuildPeriodos` además proyectaba `row.DiasTruncas` como `AdelantoDays`, aunque ese valor por sí solo no acredita autorización de adelanto.

La cadena de elegibilidad del motor es distinta: `VacationFractionationService` construye diagnósticos por período y `VacationFractionationEngine` habilita planificación únicamente para disponibilidad consolidada, no en devengo. `VacationPlanningAvailabilityService` suma los días enteros ejecutables de esos períodos. Por ello, si los 4.17 corresponden a truncas de un período todavía en formación, la disponibilidad de planificación actual puede ser 0 aunque el saldo general los muestre. Si corresponden a un derecho consolidado elegible con saldo 4.17, el motor permite hasta 4 días calendario y conserva 0.17 como residuo.

El código confirma también el defecto de contexto de período descrito arriba. Sin consultar la fila de Ledger V2, las asignaciones efectivas, política de fraccionamiento y períodos del colaborador informado, no se puede afirmar cuál de esas dos condiciones explica sus 4.17 días concretos. No se consultaron bases reales ni sistemas Buk.

### Distribución FIFO y persistencia

`VacationPlanningAvailabilityService` ya simula sobre todos los períodos elegibles, ordenados por vencimiento y período. No requiere una segunda lógica de asignación en la UI. `PlanificarAsync` vuelve a simular y valida las asignaciones elegidas, bloquea concurrencia por período y persiste planes y atribuciones dentro de una transacción. `SplitAllocationIntoPlans` comprueba cobertura continua, sin huecos ni superposiciones, y conserva los bloques fijos 7/8.

La UI ahora selecciona automáticamente la primera distribución devuelta por el servicio, presenta su desglose por bolsa/período y deja la selección de fechas y duración como entrada del usuario. La disponibilidad insuficiente continúa bloqueando el guardado.

### Adelantos

La elegibilidad estándar de fraccionamiento no transforma automáticamente truncas en disponibilidad. `PermiteAdelanto` y `MaxAdelanto` existen en configuración MPAV, pero el servicio estándar `SimularDisponibilidadAsync` no recibe ni aplica esa política para crear asignaciones de adelanto. No se habilitó un adelanto implícito ni se elevó el saldo visible para sortear esa regla. Integrar adelantos requiere una resolución explícita y compartida de esa política antes de escribir atribuciones en períodos en formación.

## Cambios

- Modal rápido de 580 px, responsive, sin encabezado ni cierre duplicados; el drawer contiene el único título y control de cierre.
- Selector manual de período oculto solo en Planificación Rápida. Planificación Detalle conserva el selector y ahora usa el período seleccionado también para el formulario.
- Distribución automática mediante la simulación FIFO existente, sin botones para elegir alternativas manualmente.
- Plan individual puede abarcar fechas de más de un período; el motor compartido sigue decidiendo la distribución, elegibilidad y validación final.
- Mensaje explícito cuando no hay disponibilidad y los diagnósticos indican derechos aún en formación.
- Pruebas de regresión para 4.17 días consolidados y truncas en formación.

## Validación y riesgos pendientes

- Compilación de `Ibr.Web`: correcta, 0 advertencias y 0 errores.
- Pruebas focalizadas `VacationFractionationServiceTests` y `PlanningSelectionStateTests`: 49 correctas.
- Las pruebas existentes de asignación multiperíodo, validación de insuficiencia, bloques 7/8/15 y rollback transaccional pasaron dentro de esa ejecución.
- La causa exacta del caso individual requiere evidencia anonimizada de sus filas Ledger V2, asignaciones, truncas, política y diagnósticos de fraccionamiento.
- La creación de adelantos permitidos todavía no está conectada al servicio estándar de disponibilidad; se mantiene el bloqueo seguro hasta resolver su política de forma común.
- No hubo prueba visual con sesión autenticada ni consultas a producción/Buk.

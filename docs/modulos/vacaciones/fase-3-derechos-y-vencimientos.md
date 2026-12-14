# Portal de Remuneraciones — Fase 3

## Derechos adquiridos y devengos

- El expediente compara los derechos `Ganadas` del Ledger con el devengo legal disponible en `Vacaciones_ApiBuk` por período y recomienda revisión cuando existe diferencia.
- La regularización permite incrementos y reducciones solo cuando la evidencia verificable los sustenta. La simulación valida el impacto por período, saldo global, reservas, asignaciones FIFO e identidad laboral.
- La confirmación exige evidencia, justificación y autorización sensible; revalida el fingerprint dentro de una transacción serializable con application lock. Los movimientos son append-only y auditados; no se modifica `LedgerFinal` directamente.
- La reproyección oficial se verifica antes del commit. Después se invalida la caché selectiva, se consulta el lector oficial y se actualizan únicamente snapshots operativos abiertos. La auditoría permite recuperar una consistencia derivada pendiente.

## Regla contable de consumos

Compras, compensaciones y acumulaciones consumen exclusivamente la bolsa `Legales`. La restricción existente `CK_Mov_Compensacion_Legales` se conserva. La propuesta de migración 99 fue retirada antes de ejecutarse; no se requiere migración de esquema.

Las compras nuevas validan saldo de `Legales`. Los convenios/acumulaciones existentes consumen origen desde `Legales`; `Legales_Vencidas` se mantiene como destino de vencimientos y no es una bolsa consumible por estas operaciones. No se modifica artificialmente la bolsa ni la fecha original.

## Regularización histórica de compensaciones

La regularización de suspense revierte el asiento sin atribución y registra la atribución en `Legales`, preservando la fecha original del movimiento. Contrasta esa fecha con `MaxUseDate` del período y reconstruye la disponibilidad a esa fecha desde el saldo oficial y los movimientos posteriores del período; cuando se selecciona una representación C4 duplicada, considera su reversión. Si falta la fecha máxima verificable o la disponibilidad histórica suficiente, bloquea la operación y exige revisión documental.

Una compensación original posterior al vencimiento nunca se atribuye por el flujo ordinario. Una operación anterior al vencimiento puede simularse para el período legal aunque hoy esté vencido, siempre que la evidencia histórica sustente elegibilidad y disponibilidad. La reproyección transaccional y el lector oficial deben validar la secuencia con los movimientos de vencimiento; si no reconcilian, el aplicador revierte la transacción.

## Fixtures y pruebas

Los fixtures SQL Server aplican las definiciones canónicas de `CK_Mov_Dias_NoCero`, `CK_Asig_Dias_Positivo` y `CK_Ledger_Tipo` tomadas de las migraciones 36 y 18. No copian restricciones de la base indicada por la conexión, que puede ser `master`.

Pruebas relevantes: compras sobre vencidas rechazadas; compensaciones sobre vencidas rechazadas y sobre `Legales` aceptadas; acumulación sin consumo de vencidas; atribución histórica según fecha original y evidencia de disponibilidad; regularización de derechos con evidencia Buk; fixtures SQL Server de Ledger, FIFO e idempotencia.

## Exclusiones

Sin escrituras en producción, reconstrucción masiva de Ledger, cambios a Alertas o Indicadores cerrados, reglas por colaborador, nuevas tablas, cambios a FIFO, fraccionamiento 7/8/15 o suplantación.

## Certificación de producción — 2026-12-12

Resultado del diagnóstico de solo lectura ejecutado por el usuario en SQL Server de Azure:

- `CK_Mov_Compensacion_Legales` existe y conserva su definición original; está habilitada (`Deshabilitada = 0`) y confiable (`NoConfiable = 0`).
- La consulta de compensaciones vigentes incompatibles con la bolsa `Legales` devolvió **0 registros**.
- No se requiere cambio de esquema ni regularización de datos por esta restricción. La migración 99 propuesta fue retirada y no se ejecutó.

La certificación final de despliegue queda pendiente de restablecer la compilación general —hay cambios activos de Indicadores que no se modificarán desde esta tarea— y completar la regresión SQL Server. Hasta cerrar ambos puntos, el veredicto final de despliegue está pendiente.

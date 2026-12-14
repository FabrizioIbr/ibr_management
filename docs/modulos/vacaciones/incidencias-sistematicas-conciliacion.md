# Correcciones focalizadas de conciliación vacacional

Fecha: 2026-12-12

## INC-01 — Derechos históricos de apertura

La conciliación comparaba el devengo Buk únicamente con `Legales` en `LedgerFinal`. La lectura oficial conserva derechos de apertura en `Legales_Vencidas`, por lo que un derecho ya reconocido podía aparecer como ausente. La simulación de regularización también sumaba solo la bolsa `Legales`, permitiendo proponer un segundo ajuste.

El diagnóstico y el simulador ahora usan una interpretación común. `Legales` sigue siendo la fuente ordinaria; `Legales_Vencidas` se reconoce como derecho histórico cuando existe `Ajuste` vigente `Opening:Derechos` o una regularización explícita de derecho en esa bolsa. La clasificación vencida por sí sola no crea un derecho nuevo. Si hay una representación ordinaria y otra de apertura para el mismo período, no se suman dos veces; los ajustes explícitos posteriores se conservan como deltas. La validación respeta identidad, estado y reversos. Si el derecho reconocido coincide con el objetivo, el resultado es `Correcto` y no se propone asiento. No se editan asientos ni `LedgerFinal` para corregir la presentación del hallazgo.

La cifra de 1.245 períodos, 384 colaboradores y 37.243 días corresponde a las consultas productivas de solo lectura proporcionadas por Remuneraciones; no se repitieron consultas contra producción.

## INC-02 — Espejo de earned_vacations desactualizado

`VacationSyncService.PersistFeedAndEvidenceAsync` entrega al estado de consolidación el delegado que persiste C3. `VacationConsolidationStateService.RecordQueryAsync` retornaba inmediatamente si no existía seguimiento del empleado, antes de ejecutar dicho delegado. El camino V2 sí podía publicar movimientos actualizados mientras `Vacaciones_ApiBuk` conservaba la observación anterior.

Cuando no hay seguimiento y la llamada corresponde a una sincronización normal (sin filtro explícito de IDs de seguimiento), ahora se persiste C3 y la observación de la consulta dentro de una transacción reintentable e idempotente. Una respuesta vacía completa se registra con vínculo y período laboral vigentes; un error o resultado incompleto nunca se convierte en cero válido. Las consultas de orquestación limitadas a IDs explícitos siguen sin crear evidencia fuera de su alcance.

No se modificó el cálculo de truncas ni se añadió tolerancia. La corrección homologa la persistencia de ambas fuentes al corte efectivo de la sincronización.

## INC-03 — Ingreso activo sin histórico vacacional

El lector oficial bloqueaba a todo colaborador sin movimientos ni filas C4. Ahora distingue el caso sin necesidad actual solo cuando existe una respuesta `Empty` completa, sin evidencia normalizada, del vínculo y período laboral actuales, observada en el mismo día de negocio Perú, y no hay reservas ni holds. En ese caso lo incluye en `NoCurrentNeedEmployees`, sin fabricar filas, reservas ni movimientos.

Sin observación, con error, respuesta incompleta, corte anterior, vínculo/período distinto, reserva o hold, el lector conserva el bloqueo. No se crean alertas ni excepciones desde esta clasificación.

## Validación

Se añadieron pruebas de regresión para una apertura de 30 días en `Legales_Vencidas` (sin ajuste duplicado), persistencia del feed C3 y evidencia vacía sin seguimiento, ingreso sin histórico con respuesta vacía válida, y controles de error/sin sincronización.

Prueba focalizada: `VacationLedgerRegularizationSimulationTests`, `VacationConsolidationStateServiceTests`, `OfficialV2PlanningLedgerReaderTests` y `VacationManagementServiceTests` (41 pruebas aprobadas con SQLite).

No se añadieron migraciones, no se ejecutaron escrituras productivas y no se cambió FIFO, compras, acumulaciones, fraccionamiento ni el motor de devengo.

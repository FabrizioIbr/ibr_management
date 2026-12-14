# INC-04 — Trazabilidad de reemplazos 6.S.10.5

## Diagnóstico

`VacationMovementService.ReasignarGoceAsync` crea el reemplazo del goce con:

- `MovimientoAnteriorID`
- vínculo, período, solicitud y días
- `Estado=Vigente`

pero no asigna `PostingKey`, `SourceSystem` ni `SourceRecordKey`. El original queda `Anulado`.
El índice `UX_Mov_PostingKey` es único solo para movimientos vigentes con `PostingKey` no nula;
por eso los reemplazos quedaron fuera de la idempotencia por hecho.

La reparación 6.S.10.5 produjo ocho reemplazos. Cinco fueron neutralizados por reversos y
sustituidos por movimientos Buk completos; tres siguen efectivos.

## Decisión de alcance

- Completar `SourceSystem` y `SourceRecordKey` en los ocho reemplazos: son metadatos de
  trazabilidad del procedimiento y no alteran el hecho contable.
- Asignar `PostingKey` solo a los tres reemplazos efectivos. Los cinco históricos neutralizados
  quedan sin `PostingKey` para no convertirlos en anclas de idempotencia de un goce que ya no es
  la representación efectiva.
- No copiar claves de los movimientos Buk: la clave de reparación incluye el `MovimientoID` y no
  colisiona con `BukRequest:...`.

## Efecto en sincronizaciones futuras

`BukVacationLedgerPostingService` selecciona el goce vigente no revertido por solicitud. Si
`PreviousMovementId` no es nulo y los días efectivos coinciden, conserva la asignación manual y no
crea otro descuento ni revierte el movimiento. La `PostingKey` de reparación es distinta de
`BukRequest:...`; una sincronización posterior solo reemplazaría si los días efectivos cambian.

## Validación

1. `01-prevalidacion.sql` identifica por patrón los reemplazos, los cruza con solicitud,
   asignaciones y reversos, muestra las otras corridas del mismo procedimiento y la línea base de
   saldo efectivo.
2. `02-reparacion.sql` exige exactamente 8 candidatos y 3 efectivos, completa metadatos, asigna
   `PostingKey` solo a los efectivos y revierte si el saldo efectivo por solicitud cambia.
3. `03-postvalidacion.sql` verifica los ocho metadatos, los tres `PostingKey`, ausencia de
   colisiones, integridad de asignaciones y el saldo efectivo posterior.

Los IDs 19894, 19895 y 19898 son control de alcance del incidente, no reglas funcionales.

## Prevención de recurrencia

`VacationMovementService.ReasignarGoceAsync` ahora genera siempre una `PostingKey` determinista
`ReasignacionGoce:{vacationId}:{previousId}:{hash}` a partir de la solicitud, el total y las asignaciones
normalizadas. También completa `SourceSystem='IBR'`, `SourceRecordKey` y `SourceHash`. Si el
llamador proporciona una clave explícita, se valida la semántica antes de usarla.

Un reintento de la misma reasignación devuelve el reemplazo vigente por `PostingKey` sin crear
otro movimiento. La sincronización posterior conserva la reasignación manual cuando
`MovimientoAnteriorID` y los días efectivos coinciden; si aparecen nuevos días gozados, usa el
flujo normal de reverso/reemplazo y no duplica el consumo.

Pruebas representativas añadidas en `BukVacationLedgerPostingServiceTests`:

- solicitud finalizada y reasignación con metadatos;
- reintento idempotente;
- goce progresivo con días nuevos;
- sincronización sin cambios y con cambios;
- ausencia de descuentos duplicados y conservación de la cadena por `MovimientoAnteriorID`.

## Validación de scripts

Se validaron sobre una base SQL Server local aislada con ocho reemplazos sintéticos (tres
efectivos y cinco neutralizados):

- primera ejecución: `8` reemplazos, `3` efectivos con `PostingKey`;
- segunda ejecución: idempotente;
- postvalidación: `8/8` con `SourceSystem` y `SourceRecordKey`, `3` con `PostingKey`, `5`
  históricos sin `PostingKey`, asignaciones `OK`;
- inconsistencia inducida en asignaciones: abortó con `51108` y quedó `0` movimientos con
  metadatos, demostrando rollback.

No se ejecutaron escrituras en producción; la base sintética local fue eliminada.

## Revisión final previa a producción

Los tres scripts incorporan estos controles:

- Candidatos limitados a `ReferenciaTipo='Solicitud'` y `Motivo LIKE '%identidad%'`
  (reparación 6.S.10.5).
- Control de alcance de ocho reemplazos: `01` publica `IDsCandidatos` y valida
  `Candidatos=8`, `FaltanCandidatos=0`, `SobranCandidatos=0`, `FaltanIDsConocidos=0` y
  `EfectivosEsperados=3`. Los tres IDs efectivos conocidos siguen siendo control de alcance;
  los otros cinco IDs deben contrastarse con `IDsCandidatos` antes de ejecutar `02`.
- Los cinco neutralizados deben tener un único reverso vigente, del mismo empleado y con
  días exactamente opuestos. `02` aborta si falta o sobra un reverso.
- `02` toma la misma cerradura de aplicación que la sincronización del endpoint 3
  (`iBr.Management.VacationPlanning.Endpoint3`) y usa transacción serializable. La
  sincronización concurrente espera o hace esperar la reparación.
- Si existen `SourceSystem`, `SourceRecordKey` o `PostingKey` incompatibles, `02` aborta y
  no sobrescribe. Un neutralizado con `PostingKey` también aborta.
- `SobranCandidatos` ahora mide candidatos por encima de los ocho esperados. Los cinco
  candidatos históricos no listados se reportan aparte como `CandidatosNoListados`.

`ReasignarGoceAsync` incluye el `MovimientoID` anterior en la clave
(`ReasignacionGoce:{vacationId}:{previousId}:{operationHash}`). El `SourceHash` identifica la
reasignación solicitada; un reintento de la reasignación vigente devuelve el mismo movimiento,
mientras que una secuencia A → B → A genera una nueva clave para la segunda A. La prueba
`Reasignacion_A_B_A_distingue_reintento_de_nueva_operacion` cubre ese escenario.

Validación local final:

- `01`: `Candidatos=8`, `FaltanCandidatos=0`, `SobranCandidatos=0`, `FaltanIDsConocidos=0`,
  `CandidatosNoListados=5`, `EfectivosEsperados=3`, `NeutralizadosConReversoExacto=5`.
- `02`: `REPARACION_APLICADA 8 3 5`; segunda ejecución idempotente.
- `03`: `Reemplazos=8`, `ConSourceSystem=8`, `ConSourceRecordKey=8`,
  `EfectivosConPostingKey=3`, `NeutralizadosSinPostingKey=5`,
  `NeutralizadosConReversoExacto=5`, `MetadataIncompatible=0`.
- Metadatos incompatibles: `02` abortó y no modificó el movimiento.
- Pruebas .NET focalizadas: 37 correctas, incluida A → B → A.

La base sintética local fue eliminada después de la validación. No se ejecutaron escrituras
en producción.

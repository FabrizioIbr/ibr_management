# INC-01: resolución contractual de derechos Buk

Fecha: 2026-12-12

## Causa reproducida

El dashboard construía el período Buk con `año(PeriodStartDate)-(año+1)`. Ledger y movimientos usan la anualidad calculada desde el vínculo laboral. Cuando `PeriodStartDate` era 31 de diciembre y el aniversario contractual era 1 de enero, se consultaban etiquetas diferentes y la búsqueda de derechos devolvía cero, aunque C4 y `Opening:Derechos` reconocieran 30.

La simulación y la confirmación repetían el problema al consultar C3 únicamente por año calendario. Además, esas rutas no usaban exactamente la misma selección de definiciones y fechas que el diagnóstico.

## Corrección

`VacationBukPeriodResolver` reutiliza la resolución contractual de `VacationPeriodResolver` y la ventana de aniversario/cierre ya utilizada por `VacationPeriodCloseV2`: inicio Buk a no más de un día del inicio contractual y, si Buk informa fecha final, cierre a no más de un día del cierre contractual. No compara días de saldo con tolerancia.

El dashboard, el simulador y la confirmación aplican esa resolución con vínculo y período de devengo. Definiciones Buk distintas se agregan cuando son evidencia anual legal del mismo vínculo y período. Se excluyen proporcionales, compensadas y definiciones `EsNoVencible` según la regla oficial de derecho anual.

`VacationRightRecognition` conserva el reconocimiento de `Opening:Derechos` en una bolsa vencida solo con evidencia vigente y dimensiones laborales coincidentes. No suma una segunda representación si ya existe derecho legal ordinario. La simulación y la revalidación de confirmación usan el mismo período resuelto y la misma huella de las filas Buk.

## Escenario y validación

La prueba sintética usa contratación el 01/01/2020, período contractual 2024-2025, filas Buk del 31/12/2023 al 30/12/2024 bajo dos definiciones legales, y apertura de 30 días completamente gozada en `Legales_Vencidas`. Comprueba que el dashboard no genera diferencia y que la simulación devuelve derecho actual 30, delta 0 y no permite aplicar otro asiento.

Otra prueba confirma una regularización legítima de 1 día con las mismas fechas desplazadas y definiciones múltiples, incluyendo la revalidación de evidencia en la confirmación.

## Segunda reproducción: etiqueta calendario en Ledger/movimientos

La corrección de la etiqueta Buk no era suficiente cuando la fila histórica de Ledger conservaba una etiqueta calendario, por ejemplo `2023-2024` con `PeriodStartDate = 2023-12-31`, mientras el período contractual resuelto era `2024-2025`.

Flujo reproducido con el fixture integral (sin IDs ni fechas productivas):

1. `GetDashboardAsync` carga `LedgerFinal` `Legales_Vencidas`, `EarnedDays=30`, `TakenDays=30`, `PendingBalance=0`.
2. Movimientos vigentes `Opening:Derechos` (+30) y `Opening:GoceMacro` (-30), vínculo contractual válido.
3. Buk entrega 30 días en dos definiciones, con fechas desplazadas un día.
4. `ResolveBukLegalRights` resuelve correctamente el período contractual `2024-2025`.
5. `VacationRightRecognition` comparaba el período contractual contra la etiqueta histórica `2023-2024` del Ledger y de los movimientos; no encontraba evidencia y devolvía 0.
6. El dashboard reportaba “Ledger reconoce 0 días y Buk documenta 30 días”.

La corrección hace que `VacationRightRecognition` acepte la ventana contractual como fuente de verdad además de la etiqueta. El dashboard y el simulador pasan el `VacationLaborPeriod` resuelto; la simulación transporta `PeriodStart`/`PeriodEnd` al reconocedor. Así el derecho bruto reconocido es 30, no se confunde con el saldo pendiente ni con el neto de movimientos, y no se genera el hallazgo.

Validación ejecutada: prueba integral `Dashboard_no_reporta_apertura_vencida_totalmente_gozada_con_goce_macro` (dashboard + simulación con etiqueta calendario y `Opening:GoceMacro`), más 42 pruebas focalizadas de Remuneraciones y regularización. Compilación de Infrastructure correcta. No se modificaron Ledger, movimientos históricos existentes, sincronización Buk ni Indicadores; no se añadieron migraciones.

## Tercera reproducción: períodos históricos sin Ledger

El dashboard también comparaba todos los períodos anuales de `earned_vacations` contra el Ledger, aunque el Ledger solo conservara la fila vigente del período actual. La ausencia de una fila histórica se convertía en “Ledger reconoce 0” y generaba una incidencia por cada año anterior: el caso de 12 períodos consecutivos.

Se distingue ahora **ausencia de evidencia** de **derecho reconocido como cero**:

- `VacationRightRecognition.HasPeriodEvidence` exige fila de Ledger vigente o movimiento con identidad contractual para el período.
- Si no existe evidencia, el dashboard no fabrica una diferencia de derecho; el período histórico de Buk no se compara como si el Ledger hubiera reconocido cero.
- Si existe una fila de Ledger con valor cero, la diferencia sí se conserva.
- La prueba `Dashboard_no_trata_periodos_historicos_sin_ledger_como_derechos_cero` cubre 12 períodos Buk, un único Ledger vigente y movimientos de apertura del período actual.

Validación final focalizada: **43 pruebas** de Remuneraciones y regularización aprobadas con SQLite. Compilación de Infrastructure correcta. No se modificaron Ledger, movimientos históricos, Buk ni Indicadores.

## Instrumentación temporal INC-01

Se agregó diagnóstico estructurado, deshabilitado por defecto, para el `EmployeeID` configurado. No altera cálculos ni datos.

```json
"Remuneraciones": {
  "Diagnostics": {
    "Enabled": true,
    "EmployeeId": 6801
  }
}
```

También puede habilitarse por variables de entorno:

```powershell
$env:Remuneraciones__Diagnostics__Enabled = "true"
$env:Remuneraciones__Diagnostics__EmployeeId = "6801"
```

La consulta del dashboard con diagnóstico activo omite la caché de snapshot para garantizar que el flujo real emita logs. Buscar en el log las marcas:

- `INC01_CONTEXT`: versión de código, proveedor, base y fuente, sin credenciales.
- `INC01_EMPLOYEE`: vínculos y conteos cargados.
- `INC01_BUK_ROW`: cada fila Buk, definición, fechas, días y resolución contractual.
- `INC01_LEDGER_ROW`: filas Ledger antes de filtros.
- `INC01_MOVEMENT_ROW`: movimientos de apertura cargados.
- `INC01_BUK_GROUP`: grupo contractual resuelto o motivo de no resolución.
- `INC01_EVIDENCE`: resultado de `HasPeriodEvidence`.
- `INC01_LEDGER_MATCH` / `INC01_MOVEMENT_MATCH`: inclusión y motivo exacto.
- `INC01_RECOGNITION`: derecho bruto, días Buk y diferencia.
- `INC01_FINDING`: hallazgo generado.
- `INC01_RESULT`: todos los hallazgos del empleado, incluyendo rutas distintas de `VacationRightRecognition`.

Uso exclusivo para investigación. `EmployeeId=6801` no es una regla funcional ni está codificado en el flujo contable.

## Causa real confirmada por logs: bolsa del movimiento de apertura

La ejecución instrumentada mostró:

```text
HasPeriodEvidence=True
Ledger Bag=Legales_Vencidas Earned=30
Opening:Derechos Bag=Legales Days=30
RecognitionEligible=False
RecognitionReason=bolsa distinta de LegalesVencidas
GrossRecognized=0
BukDays=30
Difference=30
```

El Ledger representa el derecho histórico en `Legales_Vencidas`, pero el movimiento de apertura
`Opening:Derechos` conserva `Bag=Legales`. `HasExpiredOpeningRights` exigía exclusivamente
`LegalesVencidas` y descartaba el movimiento; por eso el derecho bruto se convertía en cero.

La compatibilidad se limita a los componentes históricos `Opening:Derechos` y
`Regularizacion:Derecho`: un movimiento de apertura en `Legales` puede reconocer el derecho que
el Ledger representa actualmente en `Legales_Vencidas`. No se habilitan compras, compensaciones,
acumulaciones ni consumo operativo sobre `Legales_Vencidas`. La reversión exacta y la identidad
laboral/período siguen siendo obligatorias.

Además, si no existe una fila `Legales_Vencidas` con días, el reconocimiento vuelve al derecho
`Legales` para no alterar el camino de un período no vencido. La prueba integral
`Dashboard_no_reporta_apertura_vencida_totalmente_gozada_con_goce_macro` usa ahora exactamente
`Ledger=Legales_Vencidas`, `Opening:Derechos.Bag=Legales`, etiqueta histórica desplazada y dos
definiciones Buk; dashboard y simulación devuelven 30, diferencia 0 y no permiten duplicar.

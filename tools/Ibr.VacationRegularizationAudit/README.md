# Ibr.VacationRegularizationAudit

Auditoría masiva de solo lectura para regularización histórica de derechos vacacionales.

## Ejecución

```powershell
dotnet run --project tools/Ibr.VacationRegularizationAudit/Ibr.VacationRegularizationAudit.csproj -- `
  --connection "<cadena SQL Server>" `
  --output "artifacts/regularizacion-auditoria"
```

Si la cadena usa `Authentication=Active Directory Default` y el proveedor de token del entorno no está disponible, se puede pasar un token de solo lectura:

```powershell
$env:IBR_SQL_ACCESS_TOKEN = az account get-access-token `
  --resource https://database.windows.net --query accessToken -o tsv
```

Opcionalmente:

```powershell
--employee 15309,15450
```

## Salidas

- `auditoria_regularizacion_detalle.csv`: una fila por colaborador, vínculo y período contractual.
- `auditoria_regularizacion_resumen.csv`: agregado por categoría.
- `auditoria_regularizacion_buk_filas.csv`: una fila por evidencia Buk (resuelta o sin período), con `EarnedAt`, ventana, modo (`Normal`, `SplitLegitimo`, `Duplicado`, `SinPeriodo`).
- `RESUMEN_EJECUTIVO.md`: conteos, candidatos seguros, excepciones y criterios.

## Reglas

La herramienta no escribe datos. Usa `VacationAnnualWindowMatcher`,
`VacationBukPeriodResolver`, `VacationRightRecognition`,
`VacationEffectiveAssignments`, `VacationLedgerRegularizationService` y
`VacationLedgerRegularizationApplyService` en modo `DryRun`.

La clasificación usa el **derecho bruto reconocido** (`VacationRightRecognition`,
incluye apertura vencida sin duplicar), no la bolsa de apertura aislada.

Categorías:

- `RightExcessLegal` / `RightDeficitLegal`: diferencia contra Buk en bolsa legal. Es la única vía automatizable.
- `RightExcessExpired` / `RightDeficitExpired`: diferencia en bolsa vencida; requiere tratamiento manual dentro de la bolsa vencida, sin mover días a Legales.
- `OpenPeriodNotAccrued`: período aún abierto o `EarnedAt` posterior al corte; no se reconoce anticipadamente.
- `HistoricalEvidenceMissing`: período cerrado sin fila Buk anual o sin evidencia de Ledger; no se interpreta como derecho cero.
- `BukUnresolved`: fila Buk legal sin vínculo/período resuelto (distinto de `IdentityAmbiguous`, que cuenta vínculos/períodos).
- `BukSplitLegitimate` / `BukDuplicate`: varias filas Buk en la misma ventana; se distingue el split (tramos que suman el derecho anual) del duplicado (derecho anual repetido).
- `IdentityAmbiguous`: período contractual o vínculo no resuelto.
- `CompensationSuspense`: compensación sin derecho atribuible.
- `Coincident` / `AlreadyRegularized`.

Solo marca como candidatos seguros las diferencias que cumplen simultáneamente:

- período cerrado y `EarnedAt` no posterior al corte;
- una única fila Buk anual (o evidencia no partida/duplicada);
- evidencia de Ledger/movimientos y vínculo/período resueltos;
- diferencia entre derecho bruto reconocido y Buk;
- bolsa legal (no vencida);
- exceso absorbible por el saldo disponible (para reducciones);
- simulación `Regularizable` o `Correcto`, sin saldo negativo nuevo;
- la simulación reproduce la misma diferencia que el Ledger (no una base distinta).

Las filas con Buk duplicado/split, identidad ambigua, evidencia insuficiente,
período abierto, bolsa vencida o base contable distinta quedan excluidas y con motivo.

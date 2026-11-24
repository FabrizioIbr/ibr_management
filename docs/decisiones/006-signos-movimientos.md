# Decisión: signos y pares del libro de movimientos de vacaciones

El saldo de vacaciones **no se guarda**. Se calcula sumando `Dias` de las filas **vigentes** de
`Vacaciones_Movimientos` por `EmployeeID`, `Periodo` y `Bolsa`. Una fila es un asiento; su signo
indica si entra o sale de la bolsa.

## Convención de signos

| TipoMovimiento | Signo | Bolsa | Nota |
|---|---|---|---|
| `Devengo` | **+** | cualquiera | Días ganados del periodo. |
| `Traspaso` (entrada) | **+** | destino | Segunda fila del par. |
| `Traspaso` (salida) | **-** | origen | Primera fila del par, misma referencia. |
| `Goce` | **-** | `Legales` / `Legales_Vencidas` / `Acumuladas` / `Adelantada` | Un solo Goce por solicitud. |
| `Compensacion` | **-** | **solo `Legales`** | Sobre otra bolsa se rechaza. |
| `Vencimiento` (salida) | **-** | `Legales` | Primera fila del par. |
| `Vencimiento` (entrada) | **+** | `Legales_Vencidas` | Segunda fila del par, misma referencia. |
| `Truncas` / `Ajuste` / `Cierre` | según el caso | según el caso | Ajustes manuales o de cierre. |

## Reglas

1. **Adelantada no es un tipo de movimiento.** Es una clasificación de la bolsa/periodo. Consumir
   por adelantado es un `Goce` normal, no una segunda resta.
2. **Un Goce por solicitud.** `ReferenciaTipo = "Solicitud"` y `ReferenciaID = VacationID`. El
   reparto entre bolsas/periodos vive en `Solicitud_Asignaciones`, enlazado por `MovimientoID`.
   El asiento es la fuente de días; la asignación es el detalle.
3. **Traspaso = par.** Dos filas con la misma `ReferenciaTipo`/`ReferenciaID`: una resta en
   origen y otra suma en destino. El neto del par es cero.
4. **Vencimiento = par.** `Legales` resta (`TipoMovimiento = "Vencimiento"`, `Dias < 0`) y
   `Legales_Vencidas` suma (`TipoMovimiento = "Vencimiento"`, `Dias > 0`), ambas con la misma
   referencia. El total del empleado no cambia: solo se mueve de bolsa.
5. **Anulación, nunca borrado.** Anular cambia `Estado` a `Anulado` y exige
   `AnuladoPor`, `AnuladoEl` y `MotivoAnulacion`. Las filas anuladas no suman al saldo pero se
   conservan como auditoría.

## Invariantes de prueba

- Suma de movimientos vigentes de un empleado = total de su saldo.
- Tras un `Traspaso`, el total del empleado no cambia.
- Tras un `Vencimiento`, el total del empleado no cambia (cambia el reparto por bolsa).
- `Compensacion` con `Bolsa <> Legales` se rechaza.
- Un segundo `Goce` para la misma solicitud se rechaza.

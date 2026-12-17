# Precisión decimal vacacional — Fase 6.S.1.B.2

## Decisión

La escala contable objetivo es `DECIMAL(12,4)`. La migración 90 altera únicamente las 56 columnas autorizadas. No cambia importes monetarios, restricciones funcionales de solicitudes ni datos existentes mediante `UPDATE`.

La ampliación `DECIMAL(10,2)`/`DECIMAL(5,2)` → `DECIMAL(12,4)` representa exactamente los valores actuales: la escala crece y no se reduce. La migración valida rango y tipo antes de alterar, conserva nulabilidad y defaults, y captura/recrea los `CHECK` con nombre, definición, `NOT FOR REPLICATION`, estado enabled y estado trusted. La idempotencia deja intactas las columnas que ya están en `(12,4)`.

## Columnas incluidas

El inventario suma 56 columnas: API (1); movimientos oficial/temp (2); tres tablas Ledger × diez (30); cierres (5); asignaciones oficial/temp (2); planes y envíos (2); compras y acumulaciones (2); empleados (4); alertas y detalles (8).

La fuente autoritativa del inventario es `db/migrations/90_2026-12-07_precision_decimal_vacacional.sql`. EF queda alineado en las configuraciones de API Buk, movimientos, LedgerFinal, cierres, asignaciones, planificación/envíos, compras/acumulaciones, empleados y alertas.

## Precisión y conversión

| Cadena | Antes | Después | Tratamiento |
|---|---:|---:|---|
| DTO `earned_vacations` | `decimal` CLR | `decimal` CLR | No convierte a `double`/`int`. |
| `Vacaciones_ApiBuk.EarnedDays` | `(10,2)` | `(12,4)` | Comparación incremental cuantizada a cuatro decimales. |
| Movimientos y Ledger oficial/temp/histórico | `(10,2)` | `(12,4)` | Aritmética de movimientos, asignaciones y saldos conserva cuatro decimales. |
| Cierres | `(10,2)` | `(12,4)` | Fórmula no cambia; redondeo técnico de sus resultados sube a cuatro decimales. |
| `Solicitud_Asignaciones` oficial/temp | `(10,2)` | `(12,4)` | Suma de asignaciones contra movimiento validada a media unidad de escala (`0.00005`). La duración solicitada conserva el contrato actual de dos decimales. |
| Plan y detalle de envío | `(10,2)` | `(12,4)` | El motor conserva unidades permitidas; las columnas pueden retener un saldo/diferencia fraccionaria. |
| Compras y acumulaciones, días | `(5,2)` | `(12,4)` | Solo días. `MontoPagado` sigue `(10,2)`. |
| Saldos y política anual de empleado | `(5,2)`/`(10,2)` | `(12,4)` | Datos decimales; las reglas de derecho nominal no cambian. |
| Alertas y detalle | `(10,2)` | `(12,4)` | Métricas almacenadas conservan cuatro decimales. |
| Atribución de fraccionamiento | `(10,4)` | `(10,4)` | Excluida y ya compatible. |
| Presentación | Dos decimales | Dos decimales | Se conserva el formato UI existente. |
| Dinero | `(10,2)` | `(10,2)` | No se modifica. |

Los parámetros ADO.NET usados por los escritores de staging asignan `DbParameter.Value` sin escala fija; el proveedor deriva precisión/escala del valor decimal. EF configura la escala para las entidades mapeadas. No se encontró `SqlDbType.Decimal` con `Scale` explícito en las rutas vacacionales revisadas.

## Presentación y conciliación visual

- Los formateadores visuales de días vacacionales se centralizan en `VacationUi.Days`: mantiene el redondeo matemático a máximo dos decimales (`0.##`) y no trunca valores.
- `VacationUi.ExactDays` y `VacationUi.ExactDaysTitle` conservan hasta cuatro decimales (`0.####`) para diagnóstico administrativo; las vistas de expediente muestran el valor habitual y permiten consultar el valor exacto mediante un tooltip discreto.
- El saldo oficial iBr es el resultante del Ledger V2 (saldo pendiente contable). El saldo técnico Buk es la suma de las bolsas recibidas de `vacations_available` (`SaldoActualBuk`, `SaldoLegalesBuk`, `SaldoLegalesVencidasBuk`) y su fecha es `SaldosBukSyncAt`. No es el saldo mostrado por el portal Buk ni un saldo contable reconocido.
- La diferencia recurrente de aproximadamente `1.17` días entre el saldo técnico Buk y el saldo oficial corresponde a un corte técnico de `vacations_available` (544 colaboradores con `1.17` y 247 con `1.16` en el corte analizado); se documenta como referencia técnica y no como incidencia.
- Diferencias de presentación observadas: `25.6667` se muestra en iBr como `25.67` (Buk `25.66`); `11.9967` se redondea a `12` (o `12.00` con formato fijo; Buk `11.99`); `9.5900` se muestra como `9.59` (Buk `9.58`). Las dos primeras coinciden con truncamiento a dos decimales; la tercera no se explica por los períodos almacenados en iBr y no se corrige con tolerancias ni truncamientos globales.

## Redondeos y tolerancias

Se elevó a cuatro decimales el redondeo de distribución FIFO, prorrateo de apertura, derechos de cierre, truncas Buk, reconstrucción C4, movimientos/cierres y reparaciones/recuperaciones que generan valores contables. La proyección ya no descarta expiraciones acumuladas menores o iguales a `0.01`; solo excluye cero. `VacationBukTruncasPosting` ignora únicamente diferencias menores que `0.00005`, y el key usa formato opcional `0.####`: importes históricos representables a dos decimales conservan el mismo texto del key `0.##`; valores con precisión adicional tienen un sufijo distinto y estable.

| Umbral conservado o adaptado | Uso | Decisión |
|---|---|---|
| `0.00005` | Diferencias contables a escala 4, cierre de asignaciones, incorporación C4, truncas y capacidad/asignación 7-8-15 | Umbral menor que una unidad contable (`0.0001`), para no ocultar una diferencia representable. |
| `0.01` en `VacationLedgerProjector`/`VacationLedgerAccounts` | Invariantes y sentido del Ledger/proyección | Se conserva expresamente; esta fase no cambia `EnsureProjectionHasSense` ni debilita el control. Pendiente de decisión contable propia. |
| `0.01` en `VacationPeriodCloseV2` y `VacationEarningClose` | Bloqueo/revisión de consolidación por aniversario | Se conserva; no se modifica esa regla en esta fase. |
| `0.01` en `VacationMovementService` de disponibilidad/saldo | Margen histórico de aceptación para disponibilidad | Se conserva; no se cambian reglas de solicitudes/planificación. Las sumas de asignación contra movimiento y neto de apertura sí se validan a cuatro decimales. |
| `0.01` en `VacationEffectiveAssignments` | Antes descartaba asignaciones/reversos pequeños como cero | Reducido a `0.00005` para no perder un asiento parcial representable a cuatro decimales. |
| `0.01` en `VacationLedgerConsolidatorService` | Cuadre entre fuentes de distinta precisión | Reducido a `0.00005`; una diferencia como `29.5833` frente a `29.58` debe conservarse como diferencia. |
| `0.01` en `VacationClosingRepairService` | Umbral de reparación manual segura | Se conserva como requisito de reparación material, no como redondeo de almacenamiento. |
| `0.01` en matching de solicitudes/planes en fraccionamiento | Correlación con solicitudes cuyo contrato sigue a dos decimales | Se conserva; validación de bloques fijos se hace ahora exacta: solo 7 y 8. |
| `0.01` en indicadores y textos | Presentación/porcentajes | Se conserva como redondeo visual. |

## Dependencias e inventario adicional

La conexión `IBR_SQLSERVER_TEST_CONNECTION` no está configurada en el entorno de trabajo. Por eso no se inspeccionaron en vivo defaults, estadísticas, triggers, vistas, procedimientos, TVPs ni parámetros de la base no productiva. La migración aborta si encuentra índice, FK, estadística manual o módulo schema-bound sobre una columna objetivo. La consulta `db/queries/ledger-vacacional/05_precision_decimal_verificacion_pre_post.sql` devuelve dependencias antes/después para revisión manual. El test SQL Server está preparado y se omite mientras falte esa conexión.

Columnas decimales vacacionales o de evidencia cercanas que quedan fuera del inventario y no se alteraron:

- `Vacaciones_Periodos.EarnedDays` (`decimal(10,2)`).
- `Vacaciones_ReporteExcel`: `Ganadas`, `Tomadas`, `Compensadas`, `Adelantadas`, `Vencidas`, `Truncas`, `SaldoPendiente` (`decimal(10,2)`).
- `Vacaciones_Conciliacion`: `DiasC1`, `DiasC3`, `DiasC2`, `Delta` (`decimal(10,2)`).
- `Vacaciones_AsignacionBorrador.Dias` (`decimal(10,2)`).
- `Acuerdos_Compra_Temp.DiasComprados` y `Convenios_Acumulacion_Temp.DiasAcumulados` (staging, `decimal(10,2)`).
- `Remuneraciones_Historico_Auditoria.Dias` (`decimal(10,2)`).
- Campos de snapshots de indicadores, como `DiasRegistrados`, `SaldoDisponible`, `DiasDevengoTotal` y dimensiones de riesgo (`decimal(10,2)`).

Estos campos necesitan una decisión de alcance posterior; no se infirieron como parte de las 56 columnas autorizadas.

## Hashes e identidades

La migración no actualiza filas, JSON, `PostingKey` ni `SourceHash`. La query de verificación compara conteo/suma/mínimo/máximo después de convertir ambos estados a `decimal(38,4)`, de modo que compara valores numéricos y no su formato JSON. `VacationOpeningLoteIdentity` serializa decimales con formato numérico sin ceros finales; la firma de envíos usa `0.####`, compatible con claves previas para valores de hasta dos decimales. `BukVacationLedgerPostingService` conserva su clave/formato de solicitud porque los días de solicitud mantienen el contrato de dos decimales.

`CesesClaves.Sha256` conserva su formato invariante general, que depende de la escala CLR del decimal. Si una fuente de hash vuelve a calcularse desde columnas que SQL devuelve ahora con escala 4, el texto hash puede cambiar aunque el valor sea igual; no se recalculan hashes históricos en esta migración. Antes de reprocesar aperturas existentes se debe validar esa ruta con una base de prueba y el comparador canónico de contenido.

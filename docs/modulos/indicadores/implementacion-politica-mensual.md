# Implementación: política mensual Carry/Freeze e Indicadores

**Estado:** implementación preparada para validación funcional. No desplegada.
**Fecha:** 1 de diciembre de 2026.
**Alcance:** Indicadores de vacaciones y alineación de la política con Estado actual, Dashboard, Planificación, Matriz, Simulación y validación de disponibilidad.

---

## 1. Fórmulas definitivas

### 1.1 Días elegibles por fila del ledger

Para cada fila vigente de `Vacaciones_LedgerFinal`:

```
operativo = max(0, SaldoPendiente − Truncos)
```

Los **truncos nunca entran** a los indicadores.

**Bolsa `Legales`:**
```
acumulado = clamp(Acumuladas, 0, operativo)
legalCorriente = operativo − acumulado
```
- Si `MaximoGoce` ya pasó:
  - Carry: se agrega como vencido gestionable (riesgo siempre).
  - Freeze: se excluye de la necesidad y del saldo elegible.
- Si `MaximoGoce` no pasó: se agrega como legal corriente (riesgo solo si vence dentro de la ventana de alerta).

**Bolsa `Legales_Vencidas`:**
```
rescatado = clamp(Acumuladas, 0, operativo)
vencidoLegal = operativo − rescatado
```
- `rescatado` (acumulado por convenio) siempre es gestionable y entra al riesgo.
- `vencidoLegal`:
  - Carry: se agrega como vencido gestionable.
  - Freeze: se excluye y se acumula en `DiasExcluidosPolitica`.

**Bolsa `Legales_Acumuladas`:**
- Todo el saldo operativo es gestionable y entra al riesgo.

### 1.2 Perspectiva Riesgo vacacional

```
riesgoActual = suma(tramos gestionables que siempre son riesgo)
             + suma(tramos que vencen dentro de la ventana de alerta)
```

- Carry: incluye vencidos legales gestionables + días por vencer.
- Freeze: incluye días por vencer + acumulados por convenio; excluye vencidos legales congelados.

### 1.3 Perspectiva Días ganados

```
saldoElegible = suma(todos los tramos elegibles)
necesidadDiasGanados(apertura) = saldoElegible + gozadoTotal − nuevosGanadosTotal   (mes actual o pasado)
necesidadDiasGanados(futuro)    = saldoElegible
```

- Carry: vencidos gestionables + días ganados vigentes.
- Freeze: días ganados vigentes + acumulados gestionables.
- No se usa el antiguo tope de 30 días.

### 1.4 Apertura y actividad aplicada

```
necesidadRiesgo(apertura) = max(0, riesgoActual + gozadoRiesgo − nuevosGanadosRiesgo)
saldoRiesgo              = riesgoActual
saldoDiasGanados         = saldoElegible
```

Reglas:

- El **gozado aplicado** se calcula solo con solicitudes `approved` que ya comenzaron y se recortan a hoy y al mes.
- No se suman planes ni solicitudes futuras a la apertura.
- Los **nuevos días ganados** del mes (periodo iniciado dentro del mes) se descuentan de la apertura para no inflar la necesidad.
- La actividad aplicada se reparte contra el saldo elegible; el exceso no se contabiliza.

### 1.5 Etapas aplicadas

| Etapa | Regla |
|---|---|
| **Planificado** | Planes locales (no espejo) repartidos contra el saldo elegible del mes. |
| **Confirmado en BUK** | Solo solicitudes `approved`, conciliadas de forma exacta, repartidas contra el saldo elegible. |
| **Gozado** | Solicitudes `approved` ya iniciadas, recortadas a hoy y al mes, repartidas contra el saldo elegible. |
| **Registrado sin plan** | Solicitudes `approved` sin plan local, repartidas contra el saldo elegible. |

`submitted` y `pre_approved` **no** cuentan como confirmadas.

### 1.6 Truncos y vencidos congelados

- Los truncos no participan en ninguna etapa, saldo, gráfico ni porcentaje.
- Los vencidos congelados por Freeze se excluyen de la necesidad y del saldo elegible, pero **permanecen en el ledger** y no se registran como gozados.
- El snapshot guarda `DiasTruncosExcluidos` y `DiasExcluidosPolitica` solo para auditoría técnica; la UI no los muestra.

---

## 2. Política mensual

### 2.1 Fuente única

Tabla `Indicadores_PoliticaVencidos`:

| Columna | Uso |
|---|---|
| `VigenteDesde` | Primer día del mes desde el que aplica. |
| `Politica` | `C` (Carry) o `F` (Freeze). |
| `CreadoEl`, `CreadoPor`, `Nota` | Auditoría. |

- Gana la última fila con `VigenteDesde <= primer día del mes evaluado`.
- Si no hay fila, el valor por defecto es Carry.
- Semilla: `2026-12-01 = C`.
- Los cambios se insertan para un mes futuro; no se editan meses pasados.

### 2.2 Uso transversal

La misma política se usa en:

- Indicadores y snapshots.
- Estado actual y Dashboard (a través de `VacationTeamService`).
- Planificación, Matriz, Simulación y validación de disponibilidad (a través de `VacationPlanningDataSource`).

El flag `Vacations:EnableRegularizacion` queda solo como respaldo si no hay servicio de política disponible; en producción manda la tabla.

### 2.3 Persistencia histórica

Cada snapshot guarda `PoliticaVencidos` con la política aplicada. Un mes cerrado no se reescribe; un cambio de política no altera meses anteriores.

---

## 3. Transiciones

| Transición | Efecto |
|---|---|
| Diciembre Carry → Enero Freeze | Enero excluye los vencidos legales congelados. Diciembre conserva su snapshot, su política y sus cifras. No se registra goce ni se mueve el ledger. |
| Enero Freeze → Febrero Carry | Febrero vuelve a incluir los vencidos legales pendientes. Enero no se modifica. |

---

## 4. Reinicio del histórico

- El histórico válido empieza en **diciembre de 2026** (`PrimerMes = 2026-12`).
- Noviembre de 2026 no se consulta, captura ni recalcula. Sus snapshots se conservan como legado.
- No se reconstruye noviembre.
- Los planes, solicitudes, gozados, ledger y movimientos anteriores a diciembre se conservan.

---

## 5. Procedimiento de inicialización de diciembre 2026

> No ejecutar en Azure SQL ni en producción sin la autorización y el respaldo correspondientes.

1. **Respaldo** completo de la base de datos destino.
2. **Aplicar la migración** `db/migrations/79_2026-12-01_indicadores_politica_mensual.sql` de forma manual, con un usuario con permisos DDL.
3. **Verificar estructura y semilla:**
   ```sql
   SELECT VigenteDesde, Politica FROM Indicadores_PoliticaVencidos ORDER BY VigenteDesde;
   SELECT COUNT(*) FROM sys.columns
   WHERE object_id = OBJECT_ID('Indicadores_Snapshot_Mensual')
     AND name IN ('PoliticaVencidos','DiasExcluidosPolitica','DiasTruncosExcluidos');
   ```
   Debe existir `2026-12-01 / C` y las tres columnas.
4. **Desplegar el código** validado (fuera del alcance de esta entrega).
5. **Capturar diciembre** con el job existente `indicators-snapshot`:
   - Verificar que exista un endpoint habilitado con `Code = indicators-snapshot` sobre una conexión `Internal` (sin autenticación externa) y que el planificador esté activo. Si no existe, crearlo desde Gestión Maestros → Integraciones → Endpoints.
   - Ejecutarlo manualmente una vez desde Gestión Maestros → Endpoints.
   - El job llama a `CapturePendingAsync`, que captura el mes actual y los tres siguientes.
   - Si el despliegue ocurre después de diciembre de 2026, no se debe inventar la apertura: usar una invocación controlada de `CaptureAsync(2026, 12, Recalculo)` en un entorno de validación o mediante una herramienta temporal autorizada. No reconstruir noviembre.
6. **Verificar snapshots de diciembre:**
   ```sql
   SELECT COUNT(*), MIN(PoliticaVencidos), MAX(PoliticaVencidos)
   FROM Indicadores_Snapshot_Mensual
   WHERE Anio = 2026 AND Mes = 12;
   ```
   Debe haber filas y la política debe ser `C`.
7. **Validar** las perspectivas Riesgo vacacional y Días ganados con los casos de negocio antes de habilitar la sección Indicadores.
8. **No habilitar** la sección Indicadores hasta que la validación funcional esté aprobada.

---

## 6. Casos de validación cubiertos

| Caso | Resultado esperado |
|---|---|
| 3 vencidos + 30 por vencer, Carry, goce 8 | Riesgo 33; saldo 25 (sin truncos). |
| 15 disponibles ganados sin vencimiento | Riesgo 0; días ganados 15. |
| Solo truncos | Ambas necesidades en 0. |
| Vacaciones adelantadas sobre truncos | No incrementan el goce aplicado a indicadores. |
| Diciembre Carry → Enero Freeze | Diciembre intacto; enero excluye vencidos congelados. |
| Acumulados por convenio | Se mantienen gestionables en ambas políticas. |
| Solicitud que cruza dos meses | Se imputa solo la porción del mes evaluado. |
| Solicitud submitted/pre_approved | No cuenta como confirmada. |

---

## 7. Archivos modificados

### Base de datos y despliegue

- `db/migrations/79_2026-12-01_indicadores_politica_mensual.sql` (nuevo)
- `scripts/deploy.ps1` (preflight: tabla y columnas)

### Dominio y aplicación

- `src/Ibr.Domain/Entities/IndicatorPolicyMonth.cs` (nuevo)
- `src/Ibr.Domain/Entities/IndicatorSnapshot.cs`
- `src/Ibr.Application/Vacations/Planning/IExpiredDaysPolicyService.cs` (nuevo)
- `src/Ibr.Application/Vacations/Indicators/IndicatorModels.cs`
- `src/Ibr.Application/Vacations/Indicators/IndicatorFunnelCalculator.cs`
- `src/Ibr.Application/Vacations/Indicators/IndicatorQueries.cs`

### Infraestructura

- `src/Ibr.Infrastructure/Persistence/Configurations/IndicatorPolicyMonthConfiguration.cs` (nuevo)
- `src/Ibr.Infrastructure/Persistence/Configurations/IndicatorSnapshotConfiguration.cs`
- `src/Ibr.Infrastructure/Persistence/IbrDbContext.cs`
- `src/Ibr.Infrastructure/Vacations/ExpiredDaysPolicyService.cs` (nuevo)
- `src/Ibr.Infrastructure/Vacations/Indicators/IndicatorSnapshotService.cs`
- `src/Ibr.Infrastructure/Vacations/VacationPlanningDataSource.cs`
- `src/Ibr.Infrastructure/Vacations/VacationTeamService.cs`
- `src/Ibr.Infrastructure/DependencyInjection.cs`

### UI

- `src/Ibr.Web/Components/Portals/ControlVacaciones/Indicators.razor`
- `src/Ibr.Web/Components/Portals/ControlVacaciones/PanelBolsas.razor`
- `src/Ibr.Web/Components/Portals/ControlVacaciones/PanelBolsas.razor.css`

### Pruebas

- `tests/Ibr.Tests/IndicatorFunnelTests.cs`
- `tests/Ibr.Tests/IndicatorSnapshotRefreshTests.cs`

---

## 8. Resultado de validación de diciembre 2026

- Diciembre quedó inicializado con política **Carry**.
- 860 colaboradores activos fueron capturados; 894 snapshots totales.
- Se identificaron **34 snapshots obsoletos** de diciembre, todos con cese anterior al 01/12/2026. No había colaboradores activos durante diciembre que cesaran después entre los obsoletos.
- Limpieza preparada en `db/operaciones/limpieza_snapshots_indicadores_diciembre_2026.sql`: transaccional, idempotente y limitada a diciembre 2026. **No ejecutada**.
- Totales de diciembre antes de la limpieza: 894 snapshots; necesidad de riesgo 1 641,82; necesidad de días ganados 7 046,49; saldo de días ganados 7 294,74.
- Totales esperados después de la limpieza: 860 snapshots; necesidad de riesgo 1 641,82; necesidad de días ganados 7 026,57; saldo de días ganados 7 023,57.
- La diferencia corresponde únicamente a los 34 snapshots inactivos antes de diciembre; el script no toca otras tablas ni otros meses.
- Pruebas controladas en SQLite: apertura estable tras goce, planificar/confirmar sin reducir saldo elegible, goce FIFO sobre vencidos, truncos fuera de indicadores, nuevos días ganados en saldo pero no en apertura y solicitudes futuras no gozadas.
- Validación visual: solo dos pestañas (Riesgo vacacional / Días ganados), histórico desde diciembre 2026, sin badges de política, sin truncos y sin referencias a Devengo. La pestaña «Proyección / Métricas» se retiró de la vista.

---

*Fin del documento. No se ejecutaron migraciones en Azure SQL, no se modificaron datos de producción y no se habilitó la sección Indicadores.*

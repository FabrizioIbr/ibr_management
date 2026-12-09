# Propuesta: política mensual Carry/Freeze en Indicadores de vacaciones

**Estado:** aprobada. Implementación registrada en `implementacion-politica-mensual.md`.
**Fecha:** 1 de diciembre de 2026.
**Alcance:** rediseño de Indicadores de vacaciones y alineación mínima con planificación.
**Decisión de negocio:** la política Carry/Freeze cambia únicamente el primer día del mes siguiente; cada mes tiene una sola política efectiva.

---

## 1. Resumen de la decisión

Se adopta una política **mensual** de días vencidos:

- **C (Carry):** los vencidos legales pendientes forman parte de la necesidad operativa.
- **F (Freeze):** los vencidos legales congelados se excluyen de la nueva necesidad; no se registran como gozados ni modifican meses anteriores.
- Cada mes tiene **una única política**, vigente desde el día 1.
- No hay transiciones ni segmentación dentro del mismo mes.
- La política se conserva en el histórico mensual.
- Los **días truncos no se incluyen** en la necesidad.
- El histórico de indicadores comienza en **diciembre de 2026**, bajo política **Carry**.

La propuesta **reutiliza** el motor FIFO, el embudo (`IndicatorFunnelCalculator`), los snapshots mensuales y el cron diario existentes. No crea un motor paralelo ni un sistema de segmentación intramensual.

---

## 2. Diagnóstico del código actual

| Elemento | Estado actual | Implicancia |
|---|---|---|
| Política efectiva | `VacationTeamService.EffectiveExpiredDaysPolicy` deriva de `Vacations:EnableRegularizacion` (`src/Ibr.Infrastructure/Vacations/VacationTeamService.cs:44-47`). | Es global y binaria; no es mensual ni histórica. |
| Planificación | `VacationPlanningDataSource` fija `ExpiredDaysPolicy.Carry` (`src/Ibr.Infrastructure/Vacations/VacationPlanningDataSource.cs:29-35`). | Planificación y política configurada pueden divergir. |
| Snapshot | `IndicatorSnapshot` no guarda política (`src/Ibr.Domain/Entities/IndicatorSnapshot.cs`). | El histórico no permite explicar con qué política se calculó. |
| Insumos del embudo | `BuildInput` toma todos los `PendingBalance > 0` del ledger (`src/Ibr.Infrastructure/Vacations/Indicators/IndicatorSnapshotService.cs:717-720`). | Incluye vencidos y truncos sin distinguir política. |
| Truncos | `VacationLedgerFinal.PendingBalance` de la bolsa `Legales` incluye `TruncatedDays` (`src/Ibr.Domain/Entities/VacationLedgerFinal.cs:95-115`). | Hoy los truncos entran al riesgo y al saldo del indicador. |
| Apertura del mes | `ApplyOpeningNeed` reconstruye la necesidad de apertura sumando actividad registrada (`IndicatorSnapshotService.cs:263-275`). | La lógica sirve, pero debe construir los tramos con la política del mes. |
| Semántica Freeze/Carry | Ya existe en `AvailabilityCalculator` (`src/Ibr.Application/Vacations/Planning/PlanningCore.cs:122-146`): Freeze excluye solo vencidos legales; las acumuladas por convenio siguen siendo usables. | **Se reutiliza esta regla**, no se redefine. |
| Inicio del histórico | `PrimerMes = 2026-11` (`IndicatorSnapshotService.cs:33`). | Debe pasar a diciembre de 2026. |

---

## 3. Principios de la solución

1. **Una política por mes.** La política se resuelve por `Año/Mes`; no se evalúa por día.
2. **Vigencia desde el día 1.** Un cambio se registra para un mes futuro; nunca a mitad del mes.
3. **Histórico inmutable.** Un mes cerrado conserva su política y sus cifras. Un cambio posterior no reescribe ese mes.
4. **Sin movimiento de datos.** Congelar vencidos no los marca como gozados, no los elimina y no altera el mes anterior.
5. **Reutilización.** Mismo ledger, mismo FIFO, mismo embudo, mismo snapshot; solo cambia la preparación de los tramos y se añade metadata.
6. **Truncos fuera de la necesidad.** Se excluyen del cálculo operativo y se registran aparte para trazabilidad.
7. **Coherencia con planificación.** La misma política mensual debe alimentar indicadores y planificación; de lo contrario, la matriz podría seguir usando Carry mientras el indicador muestra Freeze.

---

## 4. Cambios mínimos propuestos

### 4.1 Fuente única de política: tabla de vigencia mensual

Se propone una tabla pequeña de **línea de tiempo**, no una fila por mes:

```
Indicadores_PoliticaVencidos
├─ PoliticaID      INT IDENTITY PK
├─ VigenteDesde    DATE NOT NULL  (día 1 del mes)
├─ Politica        CHAR(1) NOT NULL  ('C' | 'F')
├─ CreadoEl        DATETIME2 NOT NULL
├─ CreadoPor       NVARCHAR(150) NULL
└─ Nota            NVARCHAR(300) NULL
```

Reglas:

- `VigenteDesde` es el primer día de un mes; se valida con `CHECK (DAY(VigenteDesde) = 1)`.
- Índice único sobre `VigenteDesde`.
- `CHECK (Politica IN ('C','F'))`.
- Semilla: `2026-12-01` → `C`.
- Para cambiar a Freeze en enero de 2027, se inserta `2027-01-01` → `F`; no se edita la fila de diciembre.
- El resolver toma la última fila con `VigenteDesde <= primer día del mes evaluado`. Si no hubiera fila, el valor por defecto es `C`.

**Por qué no reutilizar `VacationSettingsService`:** ese servicio guarda un archivo local por instancia (`App_Data/vacaciones-config.json`), no tiene histórico y no es consistente en múltiples instancias. Se mantiene solo para días de alerta/crítico.

**Alternativa considerada:** una fila por mes (`Año`, `Mes`, `Política`). Es válida, pero obliga a crear filas para todos los meses y no aporta ventaja frente a la línea de tiempo. Se descarta por menor simplicidad.

### 4.2 Persistencia en el histórico mensual

Añadir a `Indicadores_Snapshot_Mensual`:

| Columna | Tipo | Uso |
|---|---|---|
| `PoliticaVencidos` | `CHAR(1)` NULL | Política efectiva con la que se calculó el mes (`C`/`F`). |
| `DiasExcluidosPolitica` | `DECIMAL(10,2)` NOT NULL DEFAULT 0 | Vencidos legales excluidos por Freeze. |
| `DiasTruncosExcluidos` | `DECIMAL(10,2)` NOT NULL DEFAULT 0 | Truncos excluidos de la necesidad. |

- La política se copia al snapshot en cada captura/recálculo.
- Los meses cerrados no se reescriben; conservan la política con la que se calcularon.
- `DiasExcluidosPolitica` y `DiasTruncosExcluidos` permiten explicar la diferencia entre el saldo del ledger y la necesidad mostrada.
- Backfill inicial seguro: para filas existentes desde diciembre de 2026, `PoliticaVencidos = 'C'` (política vigente actual). Las filas de noviembre de 2026 quedan como legado y no se muestran.

### 4.3 Resolver de política mensual

Agregar un contrato pequeño, por ejemplo:

```csharp
public interface IVacationExpiredPolicyService
{
    ExpiredDaysPolicy GetForMonth(YearMonth month, CancellationToken ct = default);
}
```

- Implementación en `Ibr.Infrastructure` leyendo `Indicadores_PoliticaVencidos`.
- Cache en memoria por mes (por ejemplo, 5 minutos), invalidada al guardar una nueva vigencia.
- Usada por:
  - `IndicatorSnapshotService` (mes evaluado).
  - `VacationTeamService` (mes actual, para `EffectiveExpiredDaysPolicy`).
  - `VacationPlanningDataSource` (mes de `asOf`, en lugar de `GlobalPolicy` fijo).
- No se requiere un motor nuevo; es una lectura de configuración histórica.

### 4.4 Construcción de tramos del embudo

En `BuildInput` (`IndicatorSnapshotService.cs`), reemplazar la proyección directa de `PendingBalance` por una preparación consciente de política y truncos:

1. **Días operativos de la fila:** `max(0, PendingBalance - TruncatedDays)`.
2. **Bolsa `Legales`:**
   - Tramo legal corriente: días operativos.
3. **Bolsa `Legales_Vencidas`:**
   - Vencido legal: `max(0, díasOperativos - AccumulatedDays)`.
   - Acumulado por convenio: `min(díasOperativos, AccumulatedDays)`.
4. **Bolsa `Legales_Acumuladas`:**
   - Se incluye como acumulado.
5. **Aplicación de política:**
   - **Carry:** incluye vencido legal + acumulados.
   - **Freeze:** excluye el vencido legal; mantiene los acumulados (misma regla de `AvailabilityCalculator`).
6. **Truncos:** nunca se convierten en `FifoSlice`; se acumulan en `DiasTruncosExcluidos`.
7. **Vencidos excluidos:** se acumulan en `DiasExcluidosPolitica` cuando la política es Freeze.

Cada `FifoSlice` conserva su `MaxUseDate` para que el embudo siga calculando el riesgo por ventana de vencimiento. **No se modifica `IndicatorFunnelCalculator`**: sigue recibiendo `FifoSlice` y aplicando la misma lógica de riesgo/disponible.

> **Regla de negocio reutilizada:** `AvailabilityCalculator` ya define que Freeze excluye solo `LegalExpired`; las acumuladas vencidas siempre se consumen porque su bolsa lo permite. La propuesta no cambia esa definición.

### 4.5 Necesidad de apertura

- `ApplyOpeningNeed` se mantiene: para un mes ya iniciado o cerrado, reconstruye la necesidad de apertura con el saldo actual más la actividad registrada en el mes.
- La diferencia es que los tramos de entrada ya se construyen con la **política del mes evaluado**.
- En el primer cálculo del nuevo mes, el saldo real del ledger y la política vigente determinan la apertura. No se necesita un proceso nuevo ni una captura especial: el cron diario ya captura el mes actual y cierra el anterior (`CapturePendingAsync`).
- Un mes futuro se recalcula cuando pasa a ser actual; en ese momento se aplica su política.

### 4.6 Transiciones

**Carry → Freeze (ejemplo: diciembre C, enero F):**

- Se inserta `2027-01-01 = F` antes de enero.
- La captura de enero construye tramos sin el vencido legal.
- `DiasExcluidosPolitica` registra esos días.
- El ledger no cambia; los vencidos siguen existiendo.
- El snapshot de diciembre no se toca.
- No se registran como gozados.

**Freeze → Carry (ejemplo: enero F, febrero C):**

- Se inserta `2027-02-01 = C`.
- La captura de febrero vuelve a incluir el vencido legal pendiente.
- El ledger no cambia; no se “recupera” nada desde el mes anterior, simplemente vuelve a formar parte de la necesidad operativa.
- El snapshot de enero no se toca.

### 4.7 Inicio del histórico en diciembre de 2026

- Cambiar `PrimerMes` a `new YearMonth(2026, 12)`.
- `CaptureAsync` debe omitir meses anteriores a `PrimerMes` (defensa adicional; hoy no lo valida).
- `GetAsync` y el selector ya recortan a `PrimerMes`.
- Las filas de noviembre de 2026, si existen, **no se eliminan**; quedan como legado y no se muestran. No se recalculan.
- Semilla de política: diciembre de 2026 = `C`.

### 4.8 Alineación con Planificación

Para evitar que Indicadores y Planificación usen políticas distintas:

- `VacationTeamService.EffectiveExpiredDaysPolicy` debe devolver la política del **mes actual** resuelta por `IVacationExpiredPolicyService`, no el flag global.
- `VacationPlanningDataSource.GlobalPolicy` debe reemplazarse por la política del mes de `asOf` (o del mes que se está planificando).
- El flag `Vacations:EnableRegularizacion` puede mantenerse como *fallback* de arranque, pero la fuente normal pasa a ser la tabla mensual.

Este ajuste es pequeño y evita una inconsistencia funcional. Si se prefiere una primera fase solo de indicadores, debe quedar explícito que la matriz/planificación seguirán con Carry hasta la fase 2.

### 4.9 UI (opcional, recomendado)

- Mostrar un badge `C`/`F` en el encabezado del mes de Indicadores y en el detalle histórico.
- Tooltip: “Carry/Freeze vigente desde 01/MM/AAAA”.
- Mostrar, si se desea, “Vencidos excluidos por Freeze” y “Truncos excluidos” en el detalle del colaborador.
- No se requieren nuevos componentes: se puede usar el badge/estado existente.

---

## 5. Flujo mensual propuesto

```mermaid
flowchart TD
    A["Cambio de política solicitado"] --> B{"¿Es para un mes futuro?"}
    B -- "No" --> B1["Se rechaza: solo aplica desde el día 1 del mes siguiente"]
    B -- "Sí" --> C["Se inserta vigencia en Indicadores_PoliticaVencidos<br/>VigenteDesde = día 1"]
    C --> D["Cron diario / captura del nuevo mes"]
    D --> E["Resolver política del mes evaluado"]
    E --> F["Preparar tramos del ledger<br/>excluir truncos"]
    F --> G{"Política del mes"}
    G -- "Carry" --> H["Incluir vencidos legales + acumulados"]
    G -- "Freeze" --> I["Excluir vencidos legales<br/>mantener acumulados"]
    H --> J["IndicatorFunnelCalculator<br/>mismo motor"]
    I --> J
    J --> K["Snapshot mensual<br/>guardar necesidad, política y excluidos"]
    K --> L["Mes cerrado: no se vuelve a escribir"]
    L --> M["Cambio posterior no altera meses anteriores"]
```

---

## 6. Lo que no cambia

- El motor FIFO y el embudo (`IndicatorFunnelCalculator`).
- La estructura de snapshot: una fila por colaborador y mes.
- El cron diario y el cierre mensual existentes.
- Las fórmulas de planificación, conciliación y clasificación de prioridades.
- La sincronización con BUK.
- El esquema de ledger (`Vacaciones_LedgerFinal`).
- No se crean segmentos intramensuales ni una segunda fuente de saldos.

---

## 7. Migración SQL propuesta (no ejecutada)

Un único script idempotente en `db/migrations/` (próximo número disponible), con este orden:

1. Crear `Indicadores_PoliticaVencidos` si no existe.
2. Insertar la semilla `2026-12-01 = 'C'` si no existe.
3. Agregar a `Indicadores_Snapshot_Mensual`:
   - `PoliticaVencidos CHAR(1) NULL`
   - `DiasExcluidosPolitica DECIMAL(10,2) NOT NULL DEFAULT 0`
   - `DiasTruncosExcluidos DECIMAL(10,2) NOT NULL DEFAULT 0`
4. Backfill de `PoliticaVencidos = 'C'` para filas desde diciembre de 2026.
5. No eliminar snapshots de noviembre de 2026.

La aplicación no aplica migraciones automáticamente; el script se ejecuta a mano antes del despliegue.

---

## 8. Pruebas propuestas

| Caso | Resultado esperado |
|---|---|
| Diciembre 2026 con Carry | Vencidos legales incluidos; truncos excluidos; política `C` en snapshot. |
| Enero 2027 con Freeze | Vencidos legales excluidos; acumulados incluidos; `DiasExcluidosPolitica > 0`; diciembre intacto. |
| Febrero 2027 con Carry | Los vencidos legales pendientes vuelven a la necesidad; enero intacto. |
| Mes sin fila de política | Hereda la última vigencia; por defecto Carry. |
| Truncos en bolsa Legales | No aparecen en necesidad, disponible ni riesgo; se registran como excluidos. |
| Recálculo de un mes histórico | Usa la política histórica de ese mes, no la actual. |
| Captura anterior a diciembre 2026 | Se omite; no crea snapshots nuevos. |
| Script SQL ejecutado dos veces | No duplica tabla, columnas ni semilla. |

---

## 9. Orden de implementación sugerido

1. Aprobar las definiciones abiertas de la sección 10.
2. Entregar y aplicar el script SQL.
3. Agregar entidad/configuración EF y el resolver de política.
4. Ajustar `BuildInput` y la persistencia del snapshot.
5. Cambiar `PrimerMes` a diciembre 2026 y proteger `CaptureAsync`.
6. Alinear `VacationTeamService` y `VacationPlanningDataSource`.
7. Pruebas unitarias e integración.
8. Validación visual del badge de política (si se aprueba).
9. Recapturar diciembre 2026 para dejar el histórico consistente.

---

## 10. Decisiones abiertas para confirmar

1. **Truncos:** ¿se excluyen solo de la necesidad/riesgo o también de `DiasSaldoDevengo` y de la “torta completa”? La propuesta los excluye de la necesidad y los registra aparte; si deben salir de todos los totales, se ajusta también el devengo.
2. **Alcance de la política:** ¿global para IBR o por empresa? Hoy los indicadores son de la empresa 2; se propone global y dejar `CompanyID` para una evolución futura.
3. **Planificación en la misma entrega:** ¿se alinea la matriz/planificación con la política mensual en esta fase? Recomendado sí, para evitar inconsistencias.
4. **Noviembre 2026:** ¿se conserva oculto como legado o se archiva? La propuesta lo conserva sin mostrarlo.
5. **UI:** ¿se muestra el badge de política y los días excluidos en el detalle? Recomendado sí, es información de gobierno.

---

## 11. Estimación de esfuerzo

| Frente | Esfuerzo aproximado |
|---|---|
| Migración SQL idempotente | 0.5 día |
| Entidad/configuración + resolver de política | 0.5 día |
| Ajuste de `BuildInput`, snapshot y `PrimerMes` | 1 día |
| Alineación con planificación | 0.5 día |
| Pruebas y validación | 1 día |
| UI opcional (badge/detalle) | 0.5 día |

**Total estimado:** 3 a 4 días de desarrollo y validación, sin contar la aprobación funcional.

---

*Fin de la propuesta. No se modificó código, esquema ni datos.*

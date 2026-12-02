# 03 · Clasificación por dominio y diagramas ER

Los 13 dominios agrupan las **76 tablas** por **responsabilidad de negocio**, no por proyecto ni por capa.
Cada dominio declara su `schema owner` funcional y los objetos que le pertenecen.

## Mapa de dominios

| # | Dominio | Tablas | Núcleo | Estado |
|---|---|---|---:|---|
| D1 | Identidad, seguridad y organización | T01–T16 | `Empleados`, `Usuarios` | Maduro con legado |
| D2 | Integraciones y bitácoras | T17–T20 | `IntegrationEndpoints` | Maduro |
| D3 | Organización laboral | T21–T22 | `EmpleadoPeriodos` | Maduro |
| D4 | Solicitudes y planificación | T23–T27 | `Solicitudes_Vacaciones`, `Planificacion_Vacaciones` | Maduro, en evolución |
| D5 | Libro de vacaciones (v2) | T28–T32 | `Vacaciones_Movimientos` | Maduro, convive con D6 |
| D6 | Cadena Excel C1–C4 + remuneraciones | T33–T38 | `Vacaciones_LedgerFinal` | **Legacy en uso intensivo** |
| D7 | Legacy retirado | T39–T42 | — | **Inexistente** |
| D8 | Alertas e indicadores | T43–T46 | `Indicadores_Snapshot_Mensual` | Maduro |
| D9 | MPAV | T47–T50 | `MPAV_Periodos` | Maduro |
| D10 | Staging y remapeo | T51–T60 | `Remapeo_Lotes` | **En curso / protegido** |
| D11 | Portal externo, ceses y Zoho | T61–T72 | `CesadoProceso` | **Preparado / otro consumidor** |
| D12 | Respaldos | T73–T74 | — | Congelado |
| D13 | Centro de Notificaciones Empresariales | T75–T76 | `Portal_Notificaciones` | **Preparado (vacío)** |

---

## D1 · Identidad, seguridad y organización

```mermaid
erDiagram
    Companies ||--o{ Empleados : "CompanyID"
    Areas     ||--o{ Empleados : "AreaID"
    Cargos    ||--o{ Empleados : "CargoID"
    Areas     ||--o{ Areas    : "ParentAreaID"
    Empleados ||--o{ Empleados: "BossID / BossIDMap"
    Cargos    }o--o{ Areas    : "Cargos_Areas"

    Empleados ||--o{ Usuarios : "EmployeeID"
    Usuarios  }o--o{ Roles    : "Usuarios_Roles"
    Usuarios  }o--o{ Portals  : "UserPortals"
    Portals   ||--o{ PortalSections : "PortalId (CASCADE)"
    Roles     ||--o{ Portals  : "RoleID (nvarchar 450)"

    Positions ||--o{ Users    : "PositionID"
    Users     }o--o{ Roles    : "UserRoles (legacy)"

    Empleados {
        int EmployeeID PK
        int CompanyID FK
        int AreaID FK
        int CargoID FK
        int BossID FK
        int BossIDMap FK
        varchar TipoDocumento
        varchar NumeroDocumento
        date FechaCese
    }
    Usuarios {
        int UserID PK
        int EmployeeID FK
        nvarchar EmailCorporativo UK
        varchar ExternalProvider
        varchar ExternalSubject
        bit CanImpersonate
    }
```

**Lectura:** `Empleados` es el hub. Hay **dos modelos de identidad en paralelo**: `Usuarios` (AppUser,
moderno, Entra ID) y `Users` (legacy, con `Positions` y `UserRoles`). `Portals.RoleID` es
`nvarchar(450)` guardando un `int` — rareza heredada que obliga a `HasConversion<string>()`.

**Dependencias externas:** `Permissions` no se relaciona con `Roles` (no hay `RolePermissions`).
`Positions` es la única tabla del dominio cuya existencia está en duda.

---

## D2 · Integraciones y bitácoras

```mermaid
erDiagram
    IntegrationConnections ||--o{ IntegrationEndpoints : "ConnectionID"
    IntegrationEndpoints  ||--o{ IntegrationRuns : "EndpointID"
    Users ||--o{ IntegrationRuns : "TriggeredByUserID (legacy)"

    IntegrationConnections {
        int ConnectionID PK
        nvarchar ConnectionName UK
        nvarchar Provider
        nvarchar AuthType
        nvarchar SecretKey "nombre del secreto"
    }
    IntegrationEndpoints {
        int EndpointID PK
        int ConnectionID FK
        nvarchar Code "enlaza con el job"
        nvarchar CronExpression
        nvarchar TimeZoneId
        nvarchar SettingsJson
    }
    IntegrationRuns {
        int RunID PK
        int EndpointID FK
        varchar Status
        datetime2 StartedAt
        nvarchar ErrorMessage
    }
    SyncBukLog {
        int SyncBukLogID PK
        int ConnectionID "sin FK"
        varchar Status
        nvarchar Detail
    }
```

`SyncBukLog` es una bitácora **paralela** a `IntegrationRuns`: registra el detalle del sync de Buk
(contadores por entidad) mientras `IntegrationRuns` registra la corrida genérica. No hay FK entre ellas
(`SyncBukLog.ConnectionID` sin FK, `IntegrationRunID` solo existe en la tabla de Zoho). Duplicidad
parcial → [C5](07-consolidacion.md#c5).

---

## D3 · Organización laboral

```mermaid
erDiagram
    Empleados ||--o{ EmpleadoPeriodos : "EmployeeID (SIN FK)"
    Empleados ||--o{ Vacaciones_Definitions : "referencia lógica"
    EmpleadoPeriodos {
        int PeriodoID PK
        int EmployeeID "sin FK"
        date HireDateAnterior
        date FechaCese
        int CompanyID
        int CesadoProcesoID
        nvarchar VinculoLaboralId
    }
    Vacaciones_Definitions {
        int DefinitionID PK
        varchar Code
        nvarchar Name
        varchar VacationTypeCode
    }
```

`EmpleadoPeriodos` reconstruye los vínculos laborales (alta/cese) para el motor FIFO. Es la **única
tabla de propiedad de empleado sin FK** a `Empleados` ([R8](06-riesgos.md#r8)).

---

## D4 · Solicitudes y planificación

```mermaid
erDiagram
    Empleados ||--o{ Solicitudes_Vacaciones : "EmployeeID"
    Empleados ||--o{ Planificacion_Vacaciones : "EmployeeID"
    Solicitudes_Vacaciones ||--o{ Planificacion_Vacaciones : "SolicitudID (NO ACTION)"
    Planificacion_Vacaciones ||--o{ Planificacion_Envios_Detalle : "PlanID"
    Planificacion_Envios ||--o{ Planificacion_Envios_Detalle : "EnvioID (CASCADE)"
    Empleados ||--o{ Planificacion_Envios : "EmployeeID / EnviadoPor"
    Empleados ||--o{ Planificacion_Conciliacion_Log : "EmployeeID / Usuario"

    Solicitudes_Vacaciones {
        int VacationID PK "id de Buk, sin identidad"
        int EmployeeID FK
        date StartDate
        date EndDate
        decimal WorkingDays
        varchar Status
        varchar EstadoMapeo
        bit RequiereAuditoria
    }
    Planificacion_Vacaciones {
        int Id PK
        int EmployeeID FK
        date FechaInicioPropuesta
        date FechaFinPropuesta
        varchar Estado
        nvarchar DesgloseBolsas
        varchar Connect_Id
        datetime2 DeletedAt "borrado lógico"
    }
```

`Planificacion_Vacaciones` es la única tabla con **query filter** (`DeletedAt IS NULL`). El vínculo
plan↔solicitud (`SolicitudID`) se añadió en el script 66, junto con `Connect_Id` para los planes
conjuntos de dos rangos.

---

## D5 · Libro de vacaciones (modelo v2)

```mermaid
erDiagram
    Empleados ||--o{ Vacaciones_Movimientos : "EmployeeID"
    Solicitudes_Vacaciones ||--o{ Solicitud_Asignaciones : "VacationID"
    Vacaciones_Movimientos ||--o{ Solicitud_Asignaciones : "MovimientoID"
    Vacaciones_Movimientos ||--o{ Vacaciones_Movimientos : "MovimientoAnteriorID"
    Solicitudes_Vacaciones ||--o{ Vacaciones_AsignacionBorrador : "VacationID"
    Vacaciones_Movimientos ||--o{ Vacaciones_Movimientos_Auditoria : "MovimientoID"
    Vacaciones_Movimientos ||--o{ Vacaciones_Cierres : "MovimientoID"
    EmpleadoPeriodos ||--o{ Vacaciones_Cierres : "EmpleadoPeriodoID"

    Vacaciones_Movimientos {
        int MovimientoID PK
        int EmployeeID FK
        varchar TipoMovimiento "Devengo|Goce|Compensacion|Traspaso|Cierre|..."
        varchar Bolsa
        nvarchar Periodo
        date Fecha
        decimal Dias "con signo"
        varchar ReferenciaTipo "referencia lógica"
        int ReferenciaID
        varchar Estado "Vigente|Anulado"
        bit EsAcumulada
    }
    Solicitud_Asignaciones {
        int AsignacionID PK
        int VacationID FK
        int MovimientoID FK
        varchar Bolsa
        nvarchar Periodo
        decimal Dias
    }
```

**Semántica del libro** (documentada en `db/migrations/36_...sql:8-25`):
una solicitud genera **un** movimiento `Goce`; el reparto por bolsa es el detalle en
`Solicitud_Asignaciones`. Un `Traspaso` genera **siempre dos filas** con la misma referencia (neto 0).
La anulación es lógica (`Estado='Anulado'`), **nunca `DELETE`**. La idempotencia la garantiza
`UX_Mov_Idempotencia` filtrado a filas vigentes.

> `Vacaciones_Movimientos` **no** tiene FK a `Solicitudes_Vacaciones`: la relación es lógica
> (`ReferenciaTipo`/`ReferenciaID`). Es una decisión deliberada para admitir traspasos y cierres.

---

## D6 · Cadena Excel C1–C4 y remuneraciones

```mermaid
erDiagram
    Empleados ||--o{ Vacaciones_ReporteExcel : "EmployeeID (nullable)"
    Empleados ||--o{ Vacaciones_ApiBuk : "EmployeeID"
    Empleados ||--o{ Vacaciones_LedgerFinal : "EmployeeID"
    Empleados ||--o{ Vacaciones_Conciliacion : "EmployeeID"
    Empleados ||--o{ Convenios_Acumulacion : "EmployeeID"
    Empleados ||--o{ Acuerdos_Compra : "EmployeeID"
    Vacaciones_Movimientos ||--o{ Convenios_Acumulacion : "MovimientoID"
    Vacaciones_Movimientos ||--o{ Acuerdos_Compra : "MovimientoID"

    Vacaciones_ReporteExcel {
        int ReporteID PK
        int LoteID "sin FK"
        int EmployeeID FK
        varchar DniCanonica
        nvarchar Periodo
        nvarchar Tipo
        decimal Ganadas
        decimal Tomadas
        decimal SaldoPendiente
    }
    Vacaciones_ApiBuk {
        int ApiPeriodoID PK
        int EmployeeID FK
        date PeriodStartDate
        decimal EarnedDays
        date ExpirationDate
    }
    Vacaciones_LedgerFinal {
        int LedgerID PK
        int EmployeeID FK
        varchar Periodo
        varchar Tipo "Legales|Legales_Vencidas|Legales_Acumuladas"
        decimal Ganadas
        decimal Tomadas
        decimal SaldoPendiente
        bit EsVigente
    }
```

**Flujo de capas** (script 19:3-11):

```
C1 Vacaciones_ReporteExcel  (Excel crudo)
      │  consolidación
C2 Convenios_Acumulacion / Acuerdos_Compra  (ajustes locales)
      │
C3 Vacaciones_ApiBuk        (devengos de Buk)
      │
C4 Vacaciones_LedgerFinal   (saldo consolidado, EsVigente=1)
      │
Auditoría Vacaciones_Conciliacion  (DiasC1 vs DiasC3 vs DiasC2 → Delta)
```

**Dos modelos conviviendo:** D5 (libro de movimientos) y D6 (cadena Excel) calculan el mismo dominio.
`Vacaciones_LedgerFinal` es la tabla **más leída** del portal (39 referencias en 14 archivos),
mientras `Vacaciones_Movimientos` gobierna las acciones. Ver [C1](07-consolidacion.md#c1).

---

## D7 · Legacy retirado (no existe)

```mermaid
erDiagram
    Vacaciones_Periodos ||..|| Vacaciones_MasterSnapshot : "histórico, borrado"
    Vacaciones_MasterState }o..o| Vacaciones_MasterSnapshot : "LoteID"
    Auditoria_Discrepancias }o..o| Empleados : "EmployeeID"

    Vacaciones_Periodos {
        int PeriodID PK "BORRADA"
    }
    Vacaciones_MasterSnapshot {
        int LoteID PK "BORRADA"
    }
    Vacaciones_MasterState {
        int EmployeeID PK "BORRADA"
    }
    Auditoria_Discrepancias {
        int Id PK "BORRADA"
    }
```

Relaciones punteadas = existieron y fueron eliminadas por el script 19. Las cuatro siguen mapeadas en
`IbrDbContext` ([R1](06-riesgos.md#r1)).

---

## D8 · Alertas e indicadores

```mermaid
erDiagram
    Vacaciones_Alertas ||--o{ Vacaciones_Alertas_Detalle : "AlertID (CASCADE)"
    Vacaciones_Alertas ||--o{ Vacaciones_Notificaciones : "AlertID (CASCADE)"
    Empleados ||--o{ Vacaciones_Alertas : "Aprobador / Gerente"
    Vacaciones_Alertas_Detalle }o--|| Empleados : "EmployeeID"

    Vacaciones_Alertas {
        int AlertID PK
        date Periodo
        varchar Tipo "Riesgo|Devengo"
        int AprobadorEmployeeID FK
        varchar Etapa
        varchar Estado
        decimal DiasRiesgoTotal
        date FechaVencePlan
    }
    Vacaciones_Notificaciones {
        int NotificacionID PK
        int AlertID FK
        varchar Destinatario
        varchar Estado
        varchar ClaveIdempotencia UK
        datetime2 ProgramadaEl
    }
    Indicadores_Snapshot_Mensual {
        int SnapshotID PK
        smallint Anio
        tinyint Mes
        int EmployeeID FK
        tinyint Mes
        decimal DiasNecesarios
        bit Cerrado
    }
```

`Vacaciones_Notificaciones` implementa un **outbox** con clave de idempotencia. Lo escribe
`VacationAlertGenerationService.cs:287` y lo lee el propio generador, la consulta de alertas y el sync de
Buk (`:998`).

`Indicadores_Snapshot_Mensual` guarda `AreaID`/`CargoID`/`BossEmployeeID` **sin FK**: es una foto
histórica y no debe seguir los cambios organizacionales.

---

## D9 · MPAV (planificación adaptativa)

```mermaid
erDiagram
    Empleados ||--o{ MPAV_Periodos : "EmployeeID"
    MPAV_Periodos ||--o{ MPAV_Bloques : "PeriodId (CASCADE)"
    MPAV_Periodos ||--o{ MPAV_Auditoria : "PeriodId (SIN FK)"

    MPAV_Periodos {
        int Id PK
        int EmployeeID FK
        varchar PeriodLabel UK
        int TotalCents
        int UsedCents
        varchar Mode
        int Version
        rowversion RowVersion
        varchar SnapshotC4Hash
    }
    MPAV_Bloques {
        int Id PK
        int PeriodId FK
        int Order
        int DaysCents
        varchar State "PLANNED|..."
        date StartDate
        date EndDate
    }
    MPAV_Config {
        int Id PK "fila única = 1"
        int BloqueA
        int BloqueB
        int UmbralLibre
        int UmbralFlex
    }
```

MPAV trabaja en **centavos de día** (`*Cents`) para evitar errores de redondeo decimal, y es el único
dominio con **`rowversion`** (concurrencia optimista) y con un índice único **filtrado por estado**
(`UX_MPAV_Bloques_Vivos_Orden`). `MPAV_Auditoria.PeriodId` no tiene FK: la auditoría sobrevive al
borrado del periodo.

---

## D10 · Staging y remapeo — **protegido**

```mermaid
erDiagram
    Empleados ||--o{ Remapeo_Lotes : "EmployeeID"
    Remapeo_Lotes ||--o{ Vacaciones_Movimientos_Temp : "LoteID"
    Remapeo_Lotes ||--o{ Solicitud_Asignaciones_Temp : "LoteID"
    Remapeo_Lotes ||--o{ Convenios_Acumulacion_Temp : "LoteID"
    Remapeo_Lotes ||--o{ Acuerdos_Compra_Temp : "LoteID"
    Remapeo_Lotes ||--o{ Vacaciones_LedgerFinal_Temp : "LoteID"
    Vacaciones_Movimientos_Temp ||--o{ Solicitud_Asignaciones_Temp : "TempMovimientoID"
    Vacaciones_Movimientos_Temp ||--o{ Convenios_Acumulacion_Temp : "TempMovimientoID"
    Vacaciones_Movimientos_Temp ||--o{ Acuerdos_Compra_Temp : "TempMovimientoID"

    Remapeo_Lotes {
        int LoteID PK
        int EmployeeID FK
        varchar Estado "Abierto|Validado|Promovido|Descartado"
        varchar Politica "True|False"
        varchar Huella
        rowversion RowVersion
    }
    Vacaciones_Movimientos_Temp {
        int TempMovimientoID PK
        int LoteID FK
        int EmployeeID FK
        varchar TipoMovimiento
        decimal Dias
        varchar EstadoTemp "Borrador|Revisado|Aprobado"
        int MovimientoOficialID
    }
```

**Máquina de estados del remapeo:** `Abierto → Validado → Promovido` (o `Descartado`). Solo al promover
se escribe el movimiento oficial (`MovimientoOficialID`). Esto permite **reversión**: mientras el lote
no esté `Promovido`, la tabla oficial no se tocó.

Las tablas `Vacaciones_Stg*` (T57–T59) son de un asistente de importación distinto, sin uso actual.

> **No se propone ninguna baja en este dominio.** El proceso de reconstrucción sigue activo y requiere
> validación de consistencia y estrategia de reversión antes de tocar nada.

---

## D11 · Portal externo, ceses y Zoho — otro consumidor

```mermaid
erDiagram
    Empleados ||--o{ CesadoProceso : "EmployeeID"
    CesadoProceso ||--o{ CesadoProcesoActivos : "CesadoProcesoID"
    CesadoProceso ||--o{ CesadoProcesoHistorial : "CesadoProcesoID"
    CesadoProceso ||--o{ PortalExternoAcceso : "CesadoProcesoID"
    CesadoProceso ||--o{ TrasladoActivos : "CesadoID"
    PortalExternoAcceso ||--o{ PortalExternoConsultaLog : "AccesoID"
    ZohoKardex ||--o{ ZohoKardexDetalle : "ZohoKardexID"
    ZohoKardex ||--o{ ZohoKardexHistorial : "ZohoKardexID"
    ZohoKardexDetalle ||--o{ ZohoKardexHistorial : "ZohoKardexDetalleID"
    ZohoKardex ||--o{ CesadoProcesoActivos : "ZohoKardexID"
    TrasladoActivos ||--o{ CesadoProcesoActivos : "TrasladoID"

    CesadoProceso {
        int CesadoProcesoID PK
        int EmployeeID FK
        nvarchar Periodo
        decimal Liquidacion
        varchar EstadoGeneral
        char ExpedienteClave UK
        rowversion RowVersion
    }
    PortalExternoAcceso {
        bigint AccesoID PK
        varchar Portal
        int EmployeeID FK
        varbinary TokenHash UK
        varbinary CodigoHash
        varbinary CodigoSalt
        datetime2 ExpiraEl
        varchar Estado
    }
```

**Seguridad del portal externo:** no usa el DNI ni el `EmployeeID` en la URL; el acceso se resuelve por
`TokenHash` (único) + `CodigoHash` con sal (`CodigoSalt`), con expiración, intentos, revocación y
consumo de un solo uso (`Estado ∈ Pendiente, Verificado, Expirado, Revocado, Consumido`).

**Este dominio no tiene una sola referencia en `src/`**: no hay entidad EF, ni SQL crudo, ni página.
Lo consume el portal externo / ceses-liquidaciones. **No es obsoleto desde la perspectiva del sistema
completo** — solo desde la perspectiva de `Ibr.Management`.

---

## D12 · Respaldos

```mermaid
erDiagram
    Vacaciones_Periodos ||..|| Vacaciones_Periodos_Bak_20261114 : "SELECT * INTO (bloqueado)"
    Empleados ||..|| Empleados_Historico_Backup_20261127 : "SELECT * INTO"
```

Ambas son copias de una sola vez, sin índices ni FK. `Vacaciones_Periodos_Bak_20261114` es además el
**escudo** del script 19: si no existe, el script aborta.

---

## D13 · Centro de Notificaciones Empresariales — **preparado, vacío**

```mermaid
erDiagram
    Portal_Notificaciones ||--o{ Notificaciones_Log : "PortalNotificacionId (FK verificada)"
    Portals ..o{ Portal_Notificaciones : "PortalId (SIN FK — decision pendiente)"

    Portal_Notificaciones {
        int Id PK "columna exacta por verificar"
        int PortalId "sin FK a Portals"
    }
    Notificaciones_Log {
        int PortalNotificacionId FK
    }
```

**Estado verificado (cierre 2026-11-30):** ambas existen, **0 filas**, FK
`Notificaciones_Log.PortalNotificacionId → Portal_Notificaciones.Id` presente, **sin** FK
`Portal_Notificaciones.PortalId → Portals`, y sin dependencias SQL declaradas adicionales.

**Lectura arquitectónica:** es la forma clásica de un **outbox por portal** (cabecera + log de intentos),
normalizada y vacía. Convive con dos mecanismos de notificación ya en uso:

| Mecanismo | Tabla | Estado |
|---|---|---|
| Outbox de alertas de vacaciones | `Vacaciones_Notificaciones` | En uso (escritura) sin drenaje (sin envío) |
| Envío de planificación | `Planificacion_Envios` + `_Detalle` | En uso completo (registra y envía) |
| **Centro de Notificaciones Empresariales** | `Portal_Notificaciones` + `Notificaciones_Log` | **Preparado, 0 filas, sin código** |

La relación con `Portals` está **deliberadamente ausente o pendiente**: sin esa FK no puede afirmarse que
`PortalId` referencie `Portals.PortalId`. Es la primera decisión a tomar si se reutiliza el par.

> **Regla de diseño registrada:** no debe crearse un cuarto mecanismo de notificaciones sin evaluar antes
> este par junto con `GraphMailService`, `IntegrationSchedulerService` y los dos outbox existentes.
> Ver [13 §6](13-decisiones-arquitectonicas.md#6-centro-de-notificaciones-empresariales-verificado).

---

## Matriz de acoplamiento por dominio

| Dominio | Tablas | FK salientes a otro dominio | Riesgo de acoplamiento |
|---|---:|---|---|
| D1 Identidad | 16 | `Empleados`→D1, `Usuarios`→D1 | Alto: hub de todo el modelo |
| D2 Integraciones | 4 | `IntegrationRuns`→`Users` (D1 legacy) | Bajo |
| D3 Organización | 2 | ninguna FK real | Medio (FK faltante) |
| D4 Solicitudes | 5 | →D1 (`Empleados`) | Medio |
| D5 Libro v2 | 5 | →D1, →D4 | Medio |
| D6 Excel C1–C4 | 6 | →D1, →D5 (`MovimientoID`) | **Alto**: dos modelos de saldo |
| D8 Alertas | 4 | →D1 | Bajo |
| D9 MPAV | 4 | →D1 | Bajo |
| D10 Staging | 10 | →D1, D4, D5 | **Deliberado y protegido** |
| D11 Portal externo | 12 | →D1, entre sí | **Aislado de la app** |
| D12 Respaldos | 2 | ninguna | Ninguno |
| D13 Centro de notificaciones | 2 | `PortalId` **sin FK** hacia D1 (`Portals`) | Aislado; 0 filas |

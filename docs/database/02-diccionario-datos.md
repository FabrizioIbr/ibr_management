# 02 · Diccionario de datos

Diccionario de las **74 tablas + 1 vista**. Fuente de verdad por columna:

- **Tablas mapeadas por EF** → `src/Ibr.Infrastructure/Persistence/Configurations/*.cs` (nombre SQL real,
  tipo, default, FK, índice). El tipo se escribe como lo declara EF (`HasColumnType`) o su convención.
- **Tablas solo-DDL** → el script de `db/migrations/` que las crea (columnas y tipos literales).

> **Este documento sustituye a [`docs/historico/diccionario-datos.md`](../historico/diccionario-datos.md)**, que quedó
> desactualizado. Las correcciones concretas están en §13.

Convenciones: `NN` = `NOT NULL`; `?` = admite `NULL`; `→` = clave foránea; `UQ` = índice único;
`FLT` = índice filtrado; `DF` = default.

---

## 1. Identidad, seguridad y organización

### T01 `Areas` · `Area` · `AreaConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `AreaID` | int | NN | **PK** `PK_Areas`, sin identidad (`ValueGeneratedNever`) |
| `Name` | nvarchar(200) | NN | |
| `Status` | varchar(50) | ? | |
| `ParentAreaID` | int | ? | → `Areas.AreaID` (auto-referencia, `ClientSetNull`, FK sin nombre explícito) |
| `DepartmentID` / `DepartmentName` | int? / nvarchar(200) | ? | `DepartmentID` **sin FK** |
| `DivisionID` / `DivisionName` | int? / nvarchar(200) | ? | `DivisionID` **sin FK** |
| `CostCenter` | varchar(50) | ? | |
| `CreatedAt` / `UpdatedAt` | datetime2 | ? | `DF (getdate())` |

Índices: PK + convención sobre `ParentAreaID`.

### T02 `Cargos` · `Cargo` · `CargoConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `CargoID` | int | NN | **PK** `PK_Cargos`, sin identidad |
| `Code` | varchar(100) | ? | |
| `Name` | nvarchar(200) | NN | |
| `Description` / `Requirements` | nvarchar(max) | ? | |
| `RoleFamilyID` | int | ? | sin FK |
| `RoleFamilyName` | nvarchar(100) | ? | |
| `CreatedAt` / `UpdatedAt` | datetime2 | ? | `DF (getdate())` |

### T03 `Cargos_Areas` · puente `CargoArea` · `CargoConfiguration.cs:25-35`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `CargoID` | int | NN | → `Cargos`, `FK__Cargos_Ar__Cargo__7C4F7684`, **Cascade** |
| `AreaID` | int | NN | → `Areas`, `FK__Cargos_Ar__AreaI__7D439ABD`, **Cascade** |

**PK** (`CargoID`,`AreaID`) `PK_Cargos_Areas`.

### T04 `Companies` · `Company` · `CompanyConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `CompanyID` | int | NN | **PK** `PK_Companies`, sin identidad; `2` = IBR Perú |
| `Name` | nvarchar(200) | NN | |
| `RUC` | varchar(20) | ? | |
| `BusinessActivity` | nvarchar(max) | ? | |
| `Email` | nvarchar(150) | ? | |
| `Address` | nvarchar(max) | ? | |
| `City` | nvarchar(100) | ? | |
| `IsActive` | bit | NN | **sin `DF` en EF** (el valor lo pone el código) |
| `CreatedAt` / `UpdatedAt` | datetime2 | ? | `DF (getdate())` |

### T05 `Empleados` · `Employee` · `EmployeeConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `EmployeeID` | int | NN | **PK** `PK_Empleados`, sin identidad |
| `PersonID` | int | ? | identidad de persona entre vínculos; **sin FK** |
| `CompanyID` | int | NN | → `Companies`, `FK_Empleados_Companies`, `ClientSetNull` |
| `CodeSheet` | varchar(50) | ? | |
| `TipoDocumento` | varchar(10) | ? | +13 |
| `NumeroDocumento` | varchar(20) | ? | +13; `IX_Empleados_NumeroDocumento` |
| `FirstName` / `Surname` / `SecondSurname` | nvarchar(100) | ? | |
| `FullName` | nvarchar(200) | NN | |
| `Email` | nvarchar(150) | NN | |
| `HireDate` | date | ? | |
| `Status` | varchar(50) | ? | `activo` / `inactivo` |
| `MissingSyncs` | int | NN | `DF (0)` · +25 |
| `AreaID` | int | ? | → `Areas`, `FK_Empleados_Areas` |
| `CargoID` | int | ? | → `Cargos`, `FK_Empleados_Cargos` |
| `BossID` | int | ? | jefe que reporta Buk → `Empleados`, `FK_Empleados_Boss` |
| `BossIDMap` | int | ? | jefe interno (tiene prioridad) → `Empleados`, `FK_Empleados_BossMap` · +61 |
| `Departamento` | nvarchar(500) | ? | +53 |
| `LastSyncAt` | datetime2 | ? | `DF (getdate())` |
| `FechaCese` | date | ? | |
| `MotivoCese` | varchar(100) | ? | +57 (**ver R10**: una consulta lo usa como si fuera columna vieja) |
| `TipoContrato` | varchar(100) | ? | |
| `RegimenLaboral` | varchar(50) | ? | |
| `JornadaHorasSemana` / `DiasLaboralesSemana` | int | ? | |
| `DiasLaboralesDetalle` | varchar(10) | ? | |
| `DiasVacacionesAnuales` | decimal(5,2) | ? | |
| `VacacionesProgresivasDesde` | date | ? | |
| `SaldoActualBuk` / `SaldoLegalesBuk` / `SaldoLegalesVencidasBuk` | decimal(10,2) | ? | +01/+09, foto del sync |

Índices: `IX_Empleados_CompanyID_FullName` (`CompanyID`,`FullName`) **INCLUDE (`Email`)**;
`IX_Empleados_PersonID` (`PersonID`) **INCLUDE (`CompanyID`,`Status`)**; `IX_Empleados_BossIDMap`;
`IX_Empleados_NumeroDocumento`.
**Columnas retiradas** (ya **no** existen): `BukEmployeeID` y `SourceHash` (borradas por 24; 02 las creó),
`LastChangedAt` (borrada por 26).

### T06 `Usuarios` · `AppUser` · `AppUserConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `UserID` | int | NN | **PK** `PK_Usuarios`, identidad |
| `EmployeeID` | int | ? | → `Empleados`, `FK__Usuarios__Employ__07C12930` |
| `EmailCorporativo` | nvarchar(150) | ? | `UX_Usuarios_EmailCorporativo` UQ FLT (+24) |
| `ExternalProvider` | varchar(50) | ? | hoy `EntraId` · +06 |
| `ExternalSubject` | varchar(200) | ? | `{tid}:{oid}` · +06 |
| `AuthenticationSource` | varchar(20) | NN | `DF 'Local'`, `CK_Usuarios_AuthenticationSource` (`Local`,`EntraId`,`Both`) · +06 |
| `CanImpersonate` | bit | NN | `DF (0)` · +10 |
| `IsActive` | bit | ? | `DF (1)` |
| `CreatedAt` / `UpdatedAt` | datetime2 | ? | `DF (getdate())` |

`UX_Usuarios_IdentidadExterna` UQ FLT (`ExternalProvider`,`ExternalSubject`).
**Columnas retiradas**: `Email`, `AppRole`, `PasswordHash` (borradas por 24; el backfill pasó `Email` a `EmailCorporativo`).

### T07 `Usuarios_Roles` · puente `Usuarios_Roles` · `AppUserConfiguration.cs:44-56`

`UserID` → `Usuarios` (**Cascade**), `RoleID` → `Roles` (**Cascade**), `AssignedAt` datetime2 `DF (getdate())`.
**PK** (`UserID`,`RoleID`). No la crea ningún script: es tabla preexistente.

### T08 `Roles` · `Role` · tabla por convención

`RoleID` int **PK** `PK__Roles__8AFACE3A25716BF8` · `RoleName` nvarchar(50) `UQ__Roles__8A2B6160206D7082` ·
`Description` nvarchar(255). Sin FK. Dos puentes la referencian (`Usuarios_Roles`, `UserRoles`).

### T09 `Permissions` · `Permission` · tabla por convención

`PermissionID` int **PK** `PK__Permissi__EFA6FB0F5AB02100` · `PermissionName` nvarchar(100)
`UQ__Permissi__0FFDA357917856FA` · `Description` nvarchar(255). **Sin FK y sin tabla puente
`RolePermissions`**: el permiso no se relaciona con ningún rol → no participa de la autorización
(ver [C3](07-consolidacion.md#c3)).

### T10 `Portals` · `Portal` · tabla por convención

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `PortalId` | int | NN | **PK** `PK__Portals__B87D58133FF6E99F` |
| `Code` | varchar(50) | ? | +27; `UX_Portals_Code` UQ FLT (`Code IS NOT NULL`) |
| `Name` | nvarchar(100) | NN | |
| `Description` | nvarchar(255) | ? | |
| `ColorHex` | varchar(7) | NN | |
| `Icon` | nvarchar(max) | ? | |
| `Status` | nvarchar(50) | NN | |
| `IsActive` | bit | NN | |
| `CreatedAt` | datetime2 | NN | `DF (getdate())` |
| `UpdatedAt` / `DeletedAt` | datetime2 | ? | `DeletedAt` **sin** query filter en EF |
| `RoleID` | **nvarchar(450)** | ? | guarda un `int` de `Roles`; EF usa `HasConversion<string>()`; FK sin nombre, `ClientSetNull` |

### T11 `PortalSections` · `PortalSection` · `PortalSectionConfiguration.cs:12`

`SectionId` **PK** `PK__PortalSe__80EF08722B9D3BD3` · `PortalId` → `Portals` **Cascade** (`FK_PortalSections_Portals`) ·
`Title` nvarchar(100) · `Description` nvarchar(255) · `Icon` nvarchar(max) · `Route` nvarchar(255) (debe coincidir con el `@page`) ·
`Status` nvarchar(50) · `SectionGroup` nvarchar(100) · `DisplayOrder` int · `IsActive` bit.

### T12 `UserPortals` · puente `UserPortal` · `PortalConfiguration.cs:29-48`

`UserID` → `Usuarios` `FK_UserPortals_Users` (**NoAction**) · `PortalID` → `Portals` `FK_UserPortals_Portals` (**NoAction**) ·
`AssignedAt` `DF (getdate())`. **PK** (`UserID`,`PortalID`) `PK_UserPortals` + índice redundante
`IX_UserPortals_UserID_PortalID` (mismo prefijo que la PK).

### T13 `Log_Impersonation` · `ImpersonationLog` · `ImpersonationLogConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `ImpersonationID` | int identity | NN | **PK** `PK_Log_Impersonation` |
| `AdminUserID` / `ImpersonatedEmployeeID` | int | NN | **sin FK a propósito** (el rastro sobrevive al borrado) |
| `ResolvedAppUserID` / `ResolvedEmployeeID` | int | ? | +28 |
| `ResolutionMode` | varchar(20) | ? | +28, `CK_..._ResolutionMode` (`Exact`,`SamePerson`) |
| `Ip` | varchar(45) | ? | +28 |
| `Renewals` | int | NN | `DF (0)` · +29 |
| `CloseReason` | varchar(20) | ? | +29, `CK_..._CloseReason` (`manual`,`expirada`,`huerfana`) |
| `StartedAt` / `EndedAt` | datetime2(0) | NN / ? | `DF (sysutcdatetime())`; `EndedAt NULL` = activa |

Índice `IX_Log_Impersonation_Admin` (`AdminUserID`,`StartedAt`).

### T14 `Users` · `User` · tabla por convención (legacy)

`UserID` **PK** `PK__Users__1788CCAC034B423B` · `FirstName`/`LastName` nvarchar(100) · `Email` nvarchar(150)
`UQ__Users__A9D1053436B2B6C2` · `PositionID` → `Positions` `FK_Users_Positions` · `IsActive` bit? `DF (1)` ·
`CreatedAt` · `DeletedAt` · `PasswordHash` nvarchar(255) (**legado inerte**: el login es Entra ID).
`DeletedAt` **sin query filter** → los usuarios borrados siguen visibles para EF.

### T15 `UserRoles` · puente `UserRole` · `UserConfiguration.cs:26-38`

`UserID` → `Users` **Cascade** (`FK_UserRoles_Users`) · `RoleID` → `Roles` **Cascade** (`FK_UserRoles_Roles`).
**PK** (`UserID`,`RoleID`) `PK__UserRole__AF27604FA565E84A`.

### T16 `Positions` · `Position` · tabla por convención

`PositionID` **PK** `PK__Position__60BB9A5974C9B127` · `PositionName` nvarchar(100) · `Department` nvarchar(100) ·
`ReportsToPositionID` → `Positions` (auto-FK `FK_Positions_ReportsTo`).
**Su existencia está en duda**: `MaestrosCatalogRegistry.cs:145` afirma que la instalación actual no la tiene,
pero `Users.PositionID` tiene FK hacia ella y `GET /api/users` hace `JOIN` con ella (`UserService.cs:22`)
→ si no existe, ese endpoint falla. **Sin verificar** ([R6](06-riesgos.md#r6)).

---

## 2. Integraciones y bitácoras

### T17 `IntegrationConnections` · `IntegrationConnection` · `IntegrationConnectionConfiguration.cs:11`

`ConnectionID` **PK** · `ConnectionName` nvarchar(100) **UQ** `UQ_IntegrationConnections_Name` ·
`Provider` nvarchar(50) (texto libre) · `BaseUrl` nvarchar(300) · `AuthHeaderName` nvarchar(50) ·
`AuthType` nvarchar(30) `DF 'ApiKeyHeader'` + `CK_..._AuthType` · `SecretKey` nvarchar(200) (**nombre** del secreto,
nunca el valor) · `IsEnabled` bit `DF 1` · `CreatedAt`/`UpdatedAt` datetime2 `DF sysutcdatetime()`.

### T18 `IntegrationEndpoints` · `IntegrationEndpoint` · `IntegrationEndpointConfiguration.cs:11`

`EndpointID` **PK** · `ConnectionID` → `IntegrationConnections` (`FK_IntegrationEndpoints_Connections`) ·
`Code` nvarchar(50) (**enlaza con el job en código**) · `Path` nvarchar(200) · `CronExpression` nvarchar(50) (`NULL` = solo manual) ·
`TimeZoneId` nvarchar(50) `DF 'America/Lima'` · `IsEnabled`/`AllowManualRun` bit `DF 1` · `PageSize` int `DF 100` ·
`SettingsJson` nvarchar(max) · `CreatedAt`/`UpdatedAt`.
**UQ** (`ConnectionID`,`Code`) `UQ_IntegrationEndpoints_ConnCode`.

### T19 `IntegrationRuns` · `IntegrationRun` · `IntegrationRunConfiguration.cs:12`

`RunID` **PK** · `EndpointID` → `IntegrationEndpoints` · `TriggerType` varchar(10) `CK` (`Cron`,`Manual`) ·
`TriggeredByUserID` → **`Users`** (`FK_IntegrationRuns_Users`; apunta al modelo legacy, no a `Usuarios`) ·
`Status` varchar(15) `CK` (`Running`,`Success`,`Failed`) · `StartedAt` `DF sysutcdatetime()` · `FinishedAt` ·
`Fetched`/`Inserted`/`Updated`/`Unchanged`/`Missing` int `DF 0` · `ErrorMessage` nvarchar(1000).
Índice `IX_IntegrationRuns_Endpoint_StartedAt` (`EndpointID`, `StartedAt` **DESC**).

### T20 `SyncBukLog` · `SyncBukLog` · `SyncBukLogConfiguration.cs:11`

`SyncBukLogID` **PK** · `ConnectionID` (sin FK) · `StartedAt`/`FinishedAt` datetime2(0) ·
`Status` varchar(20) `CK` (`En curso`,`Completado`,`Abortado`,`Error`) · contadores int `DF 0`:
`EmployeesRead`, `EmployeesCreated`, `EmployeesUpdated`, `UsersCreated`, `MissingPending`, `Deactivated`,
`PersonReconciled`, `BossUnresolved` (+26), `Alerts` · `Detail` nvarchar(max).
`IX_SyncBukLog_StartedAt` (`StartedAt` DESC).

---

## 3. Organización laboral

### T21 `EmpleadoPeriodos` · `EmployeePeriod` · `EmployeePeriodConfiguration.cs:11`

`PeriodoID` int identity **PK** `PK_EmpleadoPeriodos` · `EmployeeID` · `HireDateAnterior` date · `FechaCese` date.
Ampliaciones: `CompanyID` int? · `CesadoProcesoID` int? · `VinculoLaboralId` nvarchar(80) · `MotivoCese` nvarchar(100) ·
`CreadoEl` datetime2 `DF SYSUTCDATETIME()` (todas +70).
**`EmployeeID` no tiene FK** — única tabla de propiedad de empleado sin integridad referencial
([R8](06-riesgos.md#r8)). Índices de migración: `IX_EmpleadoPeriodos_Empleado_Fechas`, `UX_EmpleadoPeriodos_CesadoProceso` FLT.

### T22 `Vacaciones_Definitions` · `VacationDefinition` · `VacationDefinitionConfiguration.cs:11`

`DefinitionID` int **PK** (sin identidad: id de Buk) · `Code` varchar(100) · `Name` nvarchar(200) ·
`VacationTypeCode` varchar(100) · `VacationTypeName` nvarchar(200) · `LastSyncAt` datetime2.
Sin FK. `EsNoVencible` y `EsVencidasPorBuk` son **propiedades calculadas en C#**, no columnas.

---

## 4. Solicitudes, planificación y comunicación

### T23 `Solicitudes_Vacaciones` · `VacationRequest` · `VacationRequestConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `VacationID` | int | NN | **PK** `PK_Solicitudes_Vacaciones`, **sin identidad** (id de Buk) |
| `EmployeeID` | int | NN | → `Empleados`, `FK__Solicitudes_Vacaciones__EmployeeID` |
| `StartDate` / `EndDate` | date | NN | |
| `CalendarDays` / `WorkingDays` | decimal(10,2) | NN | |
| `Status` | varchar(50) | NN | valores Buk (`approved`, `pre_approved`, `submitted`, …) |
| `VacationTypeID` | int | ? | **sin FK** a `Vacaciones_Definitions` |
| `EstadoMapeo` | varchar(20) | NN | `DF 'Pendiente'`; `CK` de 5 valores (48): `Pendiente`,`Corte`,`Mapeada_Temp`,`Mapeada`,`Ignorada` |
| `RequestedAt` / `ApprovedAt` / `CreatedAt` | datetime2 | ? | `CreatedAt` `DF (getdate())` |
| `RequiereAuditoria` | bit | ? | `DF 0` (+01) |
| `FechaDeteccionAnulacion` | datetime2 | ? | +01 |

Índice `IX_Solicitudes_Vacaciones_Employee_Status` (`EmployeeID`,`Status`) con 11 columnas `INCLUDE`
(recreado en 32 sin `VacationTypeCode`); `IX_Solicitudes_EstadoMapeo_EmployeeID`.
**Retiradas**: `VacationTypeCode` (32) y `TIPO` (44).

### T24 `Planificacion_Vacaciones` · `VacationPlan` · `VacationPlanConfiguration.cs:11`

`Id` **PK** identidad · `EmployeeID` → `Empleados` · `FechaInicioPropuesta`/`FechaFinPropuesta` date ·
`DiasPropuestos` decimal(10,2) · `Estado` varchar(50) `DF 'Planificado'` · `Origen` varchar(30) `DF 'Aprobador'` (+69) ·
`Observaciones` nvarchar(max) · `DesgloseBolsas` nvarchar(max) (+23) · `CreatedAt`/`UpdatedAt` `DF getdate()` ·
`CreatedByEmail` varchar(150) · `CreatedByEmployeeID` → `Empleados` (`FK_Planificacion_Creador`) ·
`DeletedAt`/`DeletedByEmployeeID`/`DeleteReason` (+63, borrado lógico) · `Connect_Id` varchar(100) (+65) ·
`SolicitudID` → `Solicitudes_Vacaciones` (`FK_Planificacion_Solicitud`, NoAction) (+66).
**Único query filter del modelo**: `DeletedAt == null` (`:49`).
Índices: `IX_Planificacion_Vacaciones_Vigentes` FLT (`DeletedAt IS NULL`), `IX_Planificacion_SolicitudID`, `IX_Planificacion_ConnectId`.

### T25 `Planificacion_Envios` · `PlanificacionEnvio` · `PlanificacionEnvioConfiguration.cs:11`

`Id` **PK** · `EmployeeID` y `EnviadoPorEmployeeID` → `Empleados` (NoAction) · `Tipo` varchar(20) `DF 'Inicial'` ·
`Destinatario` varchar(150) · `CC` varchar(1000) · `FechaEnvio` datetime2(3) · `Asunto` nvarchar(250) ·
`CuerpoHtml` nvarchar(max) · `SnapshotJson` nvarchar(max) · `Resultado` varchar(20) `DF 'Enviando'` ·
`Error` nvarchar(1000) · `Intentos` int · `ClaveIdempotencia` varchar(200) **UQ** · `CreatedAt`.
Índices `UX_Planificacion_Envios_Idempotencia`, `IX_..._Empleado_Fecha`, `IX_..._Estado`.

### T26 `Planificacion_Envios_Detalle` · `PlanificacionEnvioDetalle` · `PlanificacionEnvioConfiguration.cs:54`

`Id` **PK** · `EnvioID` → `Planificacion_Envios` **Cascade** · `PlanID` → `Planificacion_Vacaciones` (NoAction) ·
`Connect_Id` varchar(100) · `FechaInicio`/`FechaFin` date · `Dias` decimal(10,2) · `Periodo` varchar(50) ·
`TipoVacaciones` varchar(30) · `PlanUpdatedAt` datetime2 (**sin configurar en EF: existe en la BD, no en el modelo**)
· `SnapshotJson` nvarchar(max).

### T27 `Planificacion_Conciliacion_Log` · `PlanificacionConciliacionLog` · `PlanificacionConciliacionLogConfiguration.cs:11`

`Id` **PK** · `EmployeeID` y `UsuarioEmployeeID` → `Empleados` (NoAction) · `Accion` varchar(30) ·
`PlanIds`/`SolicitudIds` varchar(500) · `Connect_Id` varchar(100) · `Justificacion` varchar(1000) ·
`AntesJson`/`DespuesJson` nvarchar(max) (+67) · `Fecha` datetime2(3) `DF SYSUTCDATETIME()`.
Índice `IX_Planificacion_Conciliacion_Log_Empleado_Fecha`.

---

## 5. Libro de vacaciones (modelo v2)

### T28 `Vacaciones_Movimientos` · `VacationMovement` · `VacationMovementConfiguration.cs:11`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `MovimientoID` | int identity | NN | **PK** `PK_Vacaciones_Movimientos` |
| `EmployeeID` | int | NN | → `Empleados` (`FK_Mov_Empleados`) |
| `TipoMovimiento` | varchar(20) | NN | `CK_Mov_Tipo`: `Devengo`,`Goce`,`Compensacion`,`Vencimiento`,`Truncas`,`Ajuste`,`Cierre`,`Traspaso` + 4 ampliados en 42 |
| `Bolsa` | varchar(30) | ? | 41 la ensanchó desde varchar(20); `CK_Mov_Bolsa` (8 valores) |
| `Periodo` | nvarchar(20) | ? | |
| `Fecha` | date | NN | |
| `Dias` | decimal(10,2) | NN | `CK_Mov_Dias_NoCero`; signo por tipo |
| `ReferenciaTipo` / `ReferenciaID` | varchar(20) / int | ? | referencia **lógica** (no FK) a `Solicitud`, `Traspaso`, `Cierre`… |
| `Motivo` | nvarchar(500) | ? | |
| `Estado` | varchar(15) | NN | `DF 'Vigente'`; `CK_Mov_Estado` (`Vigente`,`Anulado`) |
| `CreadoPor` | nvarchar(150) | ? | |
| `CreadoEl` | datetime2 | NN | `DF sysutcdatetime()` |
| `AnuladoPor` / `AnuladoEl` / `MotivoAnulacion` | nvarchar(150) / datetime2 / nvarchar(500) | ? | `CK_Mov_Anulacion` exige coherencia |
| `EsAcumulada` | bit | NN | `DF 0` (+37) |
| `MovimientoAnteriorID` | int | ? | → `Vacaciones_Movimientos` (`FK_Mov_MovimientoAnterior`) (+37) |

Índices: `IX_Mov_Empleado_Fecha`, `IX_Mov_Empleado_Bolsa_Periodo`, `IX_Mov_MovimientoAnterior`,
`UX_Mov_Idempotencia` **UQ FLT** (`ReferenciaTipo`,`ReferenciaID`,`TipoMovimiento`,`Bolsa`,`Periodo`)
`WHERE ReferenciaID IS NOT NULL AND Estado = 'Vigente'`.
CHECKs adicionales: `CK_Mov_Compensacion_Legales` (final: solo `Bolsa='Legales'`, tras 45→46),
`CK_Mov_Goce_Solicitud` (Goce exige solicitud y `Dias<0`), `CK_Mov_Devengo_Positivo`, `CK_Mov_Traspaso_Referencia`.
Regla de diseño: la anulación es **lógica**, nunca `DELETE` (36:21).

### T29 `Solicitud_Asignaciones` · `VacationRequestAssignment` · `VacationRequestAssignmentConfiguration.cs:11`

`AsignacionID` **PK** · `VacationID` → `Solicitudes_Vacaciones` (`FK_Asig_Solicitud`) ·
`MovimientoID` → `Vacaciones_Movimientos` (`FK_Asig_Movimiento`) · `Bolsa` varchar(30) · `Periodo` nvarchar(20) ·
`Dias` decimal(10,2) · `CreadoEl` `DF sysutcdatetime()`.
Índices `IX_Asig_Vacation`, `IX_Asig_Movimiento`, `UX_Asig_Detalle` **UQ** (`VacationID`,`MovimientoID`,`Bolsa`,`Periodo`).
CHECKs `CK_Asig_Dias_Positivo`, `CK_Asig_Bolsa` (7 valores tras 42). `EsReconstruccion` fue retirada por 43.

### T30 `Vacaciones_AsignacionBorrador` · `VacationAssignmentDraft` · `VacationAssignmentDraftConfiguration.cs:11`

`BorradorID` **PK** · `EmployeeID` → `Empleados` · `VacationID` → `Solicitudes_Vacaciones` ·
`Periodo` nvarchar(20) · `Bolsa` varchar(20) · `EsAcumulada` bit `DF 0` · `Dias` decimal(10,2) ·
`Autor` nvarchar(150) · `CreadoEl`/`ActualizadoEl` `DF sysutcdatetime()`.
`UX_AsigBorrador_Detalle` **UQ** (`EmployeeID`,`VacationID`,`Periodo`,`Bolsa`,`EsAcumulada`).

### T31 `Vacaciones_Movimientos_Auditoria` · `VacationMovementAudit` · `VacationMovementAuditConfiguration.cs:11`

`AuditoriaID` **PK** · `MovimientoID` → `Vacaciones_Movimientos` (`FK_MovAudit_Movimiento`) ·
`Accion` varchar(30) `CK` (`MarcarAcumulada`,`DesmarcarAcumulada`) · `ValorAnterior`/`ValorNuevo` bit ·
`Motivo` nvarchar(500) · `Actor` nvarchar(150) · `Fecha` `DF sysutcdatetime()`.
Índice `IX_MovAudit_Movimiento`. **Sin escritor en producción** (solo tests) → tabla histórica.

### T32 `Vacaciones_Cierres` · `VacationClosure` · `VacationClosureConfiguration.cs:11`

`CierreID` **PK** · `EmployeeID` → `Empleados` · `EmpleadoPeriodoID` → `EmpleadoPeriodos` (`FK_Cierre_EmpleadoPeriodo`) ·
`Periodo` varchar(20) · `FechaCorte` date · `DiasDevengados`/`DiasGozados`/`DiasCompensados`/`SaldoCierre` decimal(10,2) ·
`MovimientoID` → `Vacaciones_Movimientos` · `CerradoPor` nvarchar(150) · `CerradoEl` `DF sysutcdatetime()`.
`UX_Cierre_Empleado_Fecha` **UQ** (`EmployeeID`,`FechaCorte`), `IX_Cierre_EmpleadoPeriodo`.
**Sin consultas en producción**: el rollover escribe movimientos `ReferenceType='Cierre'`
(`VacationPeriodRollover.cs:104`), no filas aquí.

---

## 6. Cadena Excel C1–C4 y remuneraciones

### T33 `Vacaciones_ReporteExcel` (C1) · `VacationReporteExcel` · `VacationReporteExcelConfiguration.cs:11`

`ReporteID` **PK** · `LoteID` int (sin FK) · `FechaCorte` date · `NombreArchivo` nvarchar(520) ·
`ImportadoEl` `DF sysutcdatetime()` · `FilaExcel` int · `EmployeeID` ? → `Empleados` (`FK_ReporteExcel_Empleados`) ·
`DniCanonica` varchar(40) · `TipoDocumento`/`Documento`/`CodigoFicha`/`Estado` nvarchar(40) ·
`Nombre` nvarchar(200) · `Cargo` nvarchar(200) · `Area` nvarchar(300) · `CentroCosto` nvarchar(500) ·
`FechaIngreso`/`FechaTermino` date · `Periodo` nvarchar(20) · `InicioPeriodo`/`FinPeriodo`/`MaximoGoce` date ·
`Tipo` nvarchar(40) · `Ganadas`,`Tomadas`,`Compensadas`,`Adelantadas`,`Vencidas`,`Truncas`,`SaldoPendiente`
decimal(10,2) `DF 0`.
Índices **deliberadamente no únicos** (`C1` es espejo crudo): `IX_ReporteExcel_Lote_Dni_Periodo_Tipo`,
`IX_ReporteExcel_EmployeeID`, `IX_ReporteExcel_Dni`.
Volumen declarado: **4,271 filas** (`db/migrations/40_...sql:5`).

### T34 `Vacaciones_ApiBuk` (C3) · `VacationApiBuk` · `VacationApiBukConfiguration.cs:11`

`ApiPeriodoID` **PK** (propiedad `Id`) · `EmployeeID` → `Empleados` (`FK_ApiBuk_Empleados`) ·
`VacationDefinitionID` int? (sin FK) · `PeriodStartDate`/`PeriodEndDate`/`EarnedAt`/`ExpirationDate` date ·
`EarnedDays` decimal(10,2) · `IsProportional`/`Compensated` bit `DF 0` · `SincronizadoEl` `DF sysutcdatetime()`.
`IX_ApiBuk_EmployeeID` (`EmployeeID`,`PeriodStartDate`).

### T35 `Vacaciones_LedgerFinal` (C4) · `VacationLedgerFinal` · `VacationLedgerFinalConfiguration.cs:11`

`LedgerID` **PK** · `EmployeeID` → `Empleados` (`FK_Ledger_Empleados`) · `Periodo` varchar(20) ·
`InicioPeriodo`/`FinPeriodo`/`MaximoGoce` date · `Tipo` varchar(30) (`Legales`,`Legales_Vencidas`,`Legales_Acumuladas`) ·
`Ganadas`,`Tomadas`,`Compensadas`,`Adelantadas`,`Vencidas`,`Truncas`,`Acumuladas`,`SaldoPendiente` decimal(10,2) `DF 0` ·
`LoteOrigen` int? (sin FK) · `CalculadoEl` `DF sysutcdatetime()` · `EsVigente` bit `DF 1` (+34).
`UX_Ledger_Empleado_Periodo_Tipo` **UQ FLT** (`EmployeeID`,`Periodo`,`Tipo`) `WHERE EsVigente = 1`; `IX_Ledger_EsVigente`;
`IX_Ledger_EmployeeID` (`EmployeeID`,`Periodo`).
> **Variante viva = la de la migración 18**, no la de 19. La 19 define otra forma (`Categoria`/`Saldo`) que
> **nunca se aplicó** porque su `CREATE` está guardado por `IF OBJECT_ID(...) IS NULL` y la tabla ya existía.
> Confirmado por `VacationLedgerFinalConfiguration` (mapea `Periodo`/`Tipo`, no `Categoria`).

### T36 `Vacaciones_Conciliacion` · `VacationConciliacion` · `VacationConciliacionConfiguration.cs:11`

`ConciliacionID` **PK** · `EmployeeID` → `Empleados` · `LoteID` ? (sin FK) · `Periodo` nvarchar(20) ·
`TipoBolsa` nvarchar(40) · `Concepto` varchar(40) · `DiasC1`/`DiasC3`/`DiasC2`/`Delta` decimal(10,2) ? ·
`Estado` varchar(20) `DF 'pendiente'` · `Detalle` nvarchar(1000) · `Fecha` `DF sysutcdatetime()` ·
`EvidenciaJSON` nvarchar(max) (+33).
`IX_Conciliacion_Empleado` (`EmployeeID`,`Periodo`).

### T37 `Convenios_Acumulacion` (C2) · `ConvenioAcumulacion`

`Id` **PK** · `EmployeeID` → `Empleados` (`FK_Convenios_Empleado`) · `PeriodoAcumulado` varchar(20) ·
`DiasAcumulados` **decimal(5,2)** · `FechaDocumento` date · `NumeroDocumentoLegal` varchar(50) ·
`Estado` varchar(20) `DF 'Activo'` · `CreatedAt` `DF sysutcdatetime()` · `DocumentoSubidoBuk`/`DocumentoFirmado` bit `DF 0` (+11) ·
`MovimientoID` → `Vacaciones_Movimientos` (`FK_Convenios_Movimiento`) (+38).
`IX_Convenios_EmployeeID`.

### T38 `Acuerdos_Compra` (C2) · `AcuerdoCompra`

`Id` **PK** · `EmployeeID` → `Empleados` (`FK_Compras_Empleado`) · `PeriodoComprado` varchar(20) ·
`DiasComprados` **decimal(5,2)** · `MontoPagado` **decimal(10,2)** ? · `FechaDocumento` date ·
`NumeroDocumentoLegal` varchar(50) · `Estado` varchar(20) `DF 'Aprobado'` · `CreatedAt` `DF sysutcdatetime()` ·
`DocumentoSubidoBuk`/`DocumentoFirmado` bit `DF 0` · `MovimientoID` → `Vacaciones_Movimientos` (`FK_Compras_Movimiento`).
`IX_Compras_EmployeeID` (nombre heredado de «Compras»).

---

## 7. Legacy retirado por el script 19 — **no existen en la BD**

| Tabla | Columnas (según su DDL histórico) | Estado |
|---|---|---|
| T39 `Vacaciones_Periodos` | `PeriodID` PK · `EmployeeID` → `Empleados` · `PeriodStartDate`/`PeriodEndDate` date · `EarnedDays` decimal(10,2) · `IsProportional` bit · `EarnedAt` date · `Compensated` bit · `ExpirationDate` date · `VacationDefinitionID` · `TipoBolsa` varchar(20) `DF 'normal'` · `Origen` varchar(20) `DF 'api'` · `CreatedAt` | **Borrada** por 19:43-44; sin `CREATE` posterior. `VacationAdminService.cs:128` lo confirma |
| T40 `Vacaciones_MasterSnapshot` | `LoteID` PK identidad · `FechaCorte` datetime2 · `NombreArchivo` nvarchar(260) · `ImportadoEl` `DF sysutcdatetime()` | **Borrada** por 19:37-38 |
| T41 `Vacaciones_MasterState` | `EmployeeID` PK · `LoteID` → `Vacaciones_MasterSnapshot` · `AplicadoEl` | **Borrada** por 19:34-35 |
| T42 `Auditoria_Discrepancias` | `Id` PK · `EmployeeID` → `Empleados` · `TipoError` varchar(50) · `Detalle` nvarchar(1000) · `Fecha` | **Borrada** por 19:40-41; la reemplaza `Vacaciones_Conciliacion` |

---

## 8. Alertas e indicadores

### T43 `Vacaciones_Alertas` · `VacationAlert` · `VacationAlertConfiguration.cs:11`

`AlertID` **PK** · `Periodo` **date** · `Tipo` varchar(20) `CK` (`Riesgo`,`Devengo`) ·
`AprobadorEmployeeID` → `Empleados` (`FK_Vacaciones_Alertas_Aprobador`) · `AprobadorEmail` varchar(150) ·
`AprobadorOriginalEmployeeID` → `Empleados` · `AprobadorDesdeEl` datetime2 · `ReasignadaEl` ? ·
`GerenteEmployeeID` → `Empleados` · `Etapa` varchar(20) `CK` (`Planificacion`,`Ejecucion`,`Cerrada`) ·
`Estado` varchar(20) · `DiasRiesgoTotal`/`DiasPlanificados`/`DiasEjecutados`/`DiasDevengoTotal` decimal(10,2)
(con `CK` de no-negatividad) · `FechaInicio`/`FechaVencePlan`/`FechaVenceEjecucion` date · `CerradaEl` ·
`CreatedAt`/`UpdatedAt` `DF sysutcdatetime()`.
`UX_Vacaciones_Alertas_Periodo_Tipo_Aprobador` **UQ** (`Periodo`,`Tipo`,`AprobadorEmployeeID`);
`IX_Vacaciones_Alertas_Estado_Vencimiento`.

### T44 `Vacaciones_Alertas_Detalle` · `VacationAlertDetail` · `VacationAlertDetailConfiguration.cs:11`

`DetalleID` **PK** · `AlertID` → `Vacaciones_Alertas` **Cascade** · `EmployeeID` → `Empleados` ·
`BossEmployeeIDActual` → `Empleados` · `Clasificacion` varchar(20) · `DiasRiesgo`/`DiasDevengo`/`DiasPlanificados`/`DiasEjecutados` decimal(10,2) ·
`Estado` varchar(20) · `CreatedAt`/`UpdatedAt`.
`UX_..._Alerta_Empleado` **UQ** (`AlertID`,`EmployeeID`); `IX_..._Empleado`.

### T45 `Vacaciones_Notificaciones` · `VacationAlertNotification` · `VacationAlertNotificationConfiguration.cs:11`

`NotificacionID` **PK** · `AlertID` → `Vacaciones_Alertas` **Cascade** · `TipoEvento` varchar(30) ·
`Destinatario` varchar(150) · `CC` varchar(500) · `Asunto` nvarchar(250) · `CuerpoHtml` nvarchar(max) ·
`Estado` varchar(20) · `ProgramadaEl` datetime2 · `EnviadaEl` ? · `Intentos` int (`CK >= 0`) ·
`ProximoIntentoEl` ? · `Error` nvarchar(1000) · `ClaveIdempotencia` varchar(200) **UQ** · `CreatedAt`.
Patrón **outbox**: se escribe en `VacationAlertGenerationService.cs:287` y se lee en
`VacationAlertQueryService.cs:50,107` y `BukSyncService.cs:998`.

### T46 `Indicadores_Snapshot_Mensual` · `IndicatorSnapshot` · `IndicatorSnapshotConfiguration.cs:11`

`SnapshotID` **PK** · `Anio` **smallint** (`CK` 2000-2100) · `Mes` **tinyint** (`CK` 1-12) · `EmployeeID` → `Empleados` ·
`AreaID`/`CargoID`/`BossEmployeeID` (**foto histórica, sin FK a propósito**) · 16 columnas `Dias*` decimal(10,2) ·
`PlanesTotal`/`PlanesExactos`/`PlanesParciales`/`PlanesPendientes`/`SolicitudesRegistradas` int ·
`EsGoceNormal`/`Cerrado` bit · `FechaCierre` ? · `OrigenCalculo` varchar(20) `DF 'cron'` · `ActualizadoEn`.
`UX_Indicadores_Periodo_Empleado` **UQ** (`Anio`,`Mes`,`EmployeeID`); `IX_Indicadores_Empleado`.

---

## 9. MPAV

### T47 `MPAV_Periodos` · `MpavPeriod` · `MpavConfigurations.cs:11`

`Id` **PK** · `EmployeeID` → `Empleados` · `PeriodLabel` varchar(50) ·
`TotalCents`/`UsedCents`/`ReservedCents`/`AccruedTodayCents`/`AdvanceCents` int (días × 100) ·
`DecimalConsumed` bit · `PeriodStartDate`/`MaxGoceDate` date · `Mode` varchar(30) `DF 'FRACCIONAMIENTO'` ·
`Version` int · **`RowVersion` rowversion** (único token de concurrencia del modelo) ·
`SnapshotC4Hash` varchar(64) · `SnapshotC4CalculatedAt` datetime2(3) · `CreatedAt`/`UpdatedAt` `DF getdate()`.
`UX_MPAV_Periodos_Empleado_Periodo` **UQ** (`EmployeeID`,`PeriodLabel`).

### T48 `MPAV_Bloques` · `MpavBlock` · `MpavConfigurations.cs:40`

`Id` **PK** · `PeriodId` → `MPAV_Periodos` **Cascade** · `[Order]` int · `DaysCents` int ·
`State` varchar(30) `DF 'PLANNED'` · `IncludesDecimal`/`Mandatory` bit · `StartDate`/`EndDate` date ·
`CancelledAt` ? · `CancelReason` nvarchar(300) · `CreatedAt`/`UpdatedAt`.
`UX_MPAV_Bloques_Vivos_Orden` **UQ FLT** (`PeriodId`,`[Order]`) `WHERE State <> 'CANCELLED' AND State <> 'REJECTED'`
(reemplaza en 64 a la versión sin filtro).

### T49 `MPAV_Config` · `MpavConfig` · `MpavConfigurations.cs:67`

Fila única `Id = 1` (**sin identidad**): `BloqueA 7`, `BloqueB 8`, `UmbralLibre 15`, `UmbralFlex 10`,
`MesesUrgAlta 3`, `MesesUrgMedia 6`, `MaxAdelanto 0`, `PermiteAdelanto 1`, `PermiteCancelarObligatorio 0`,
`PermiteCancelarAprobado 1`, `UpdatedAt`. Sembrada por 62:30.

### T50 `MPAV_Auditoria` · `MpavAudit` · `MpavConfigurations.cs:88`

`Id` **bigint identity PK** · `PeriodId` (**sin FK**) · `Action` varchar(40) · `Reason` nvarchar(500) ·
`Actor` varchar(150) · `BeforeJSON`/`AfterJSON` nvarchar(max) · `CreatedAt` `DF (getutcdate())`
(único default `getutcdate()` del esquema). `IX_MPAV_Auditoria_Periodo_Fecha`.

---

## 10. Staging y remapeo — **PROTEGIDAS**

### T51 `Remapeo_Lotes` (47:6-21)

`LoteID` int identity **PK** · `EmployeeID` → `Empleados` (`FK_Remapeo_Lotes_Empleado`) ·
`Estado` varchar(20) `DF 'Abierto'` + `CK` (`Abierto`,`Validado`,`Promovido`,`Descartado`) ·
`Politica` varchar(10) `DF 'False'` + `CK` (`True`,`False`) · `Alcance` nvarchar(100) · `Huella` varchar(64) ·
`IniciadoPor` nvarchar(150) · `IniciadoEl` `DF SYSUTCDATETIME()` · `CerradoEl` ? · `RowVersion` rowversion.
`UX_Remapeo_Lotes_Empleado_Abierto` **UQ FLT** (`EmployeeID`) `WHERE Estado = 'Abierto'`.

### T52 `Vacaciones_Movimientos_Temp` (47:30-49)

`TempMovimientoID` **PK** · `LoteID` → `Remapeo_Lotes` · `EmployeeID` → `Empleados` · `TipoMovimiento` varchar(20) ·
`Bolsa` varchar(30) · `Periodo` nvarchar(20) · `Fecha` date · `Dias` decimal(10,2) + `CK <> 0` ·
`ReferenciaTipo`/`ReferenciaID` · `EstadoTemp` varchar(20) `DF 'Borrador'` + `CK` (3 estados) ·
`MovimientoOficialID` int? · `CreatedAt`.
`IX_Mov_Temp_Lote_Empleado`, `IX_Mov_Temp_Empleado_Periodo`.

### T53 `Solicitud_Asignaciones_Temp` (47:60-77)

`TempAsignacionID` **PK** · `LoteID` → `Remapeo_Lotes` · `VacationID` → `Solicitudes_Vacaciones` ·
`TempMovimientoID` → `Vacaciones_Movimientos_Temp` · `Bolsa` varchar(30) · `Periodo` nvarchar(20) ·
`Dias` decimal(10,2) + `CK > 0` · `Politica` varchar(10) · `EstadoTemp` + `CK` · `CreatedAt`.
`UX_Asig_Temp_Detalle` **UQ** (`LoteID`,`VacationID`,`TempMovimientoID`,`Bolsa`,`Periodo`).

### T54 `Convenios_Acumulacion_Temp` (49:6-27)

`TempConvenioID` **PK** · `LoteID` → `Remapeo_Lotes` · `EmployeeID` → `Empleados` · `PeriodoAcumulado` nvarchar(20) ·
`DiasAcumulados` decimal(10,2) · `FechaDocumento` date · `NumeroDocumentoLegal` · `Estado` `DF 'Activo'` ·
`DocumentoSubidoBuk`/`DocumentoFirmado` bit · `TempMovimientoID` → `Vacaciones_Movimientos_Temp` ·
`MovimientoOficialID` · `EstadoTemp` + `CK` · `CreatedAt`.
`UX_Conv_Temp_Lote_Empleado_Periodo` **UQ** (`LoteID`,`EmployeeID`,`PeriodoAcumulado`).

### T55 `Acuerdos_Compra_Temp` (49:35-57)

`TempAcuerdoID` **PK** · `LoteID` → `Remapeo_Lotes` · `EmployeeID` → `Empleados` · `PeriodoComprado` nvarchar(20) ·
`DiasComprados` decimal(10,2) + `CK > 0` · `MontoPagado` decimal(18,2) · `FechaDocumento` date ·
`NumeroDocumentoLegal` · `Estado` `DF 'Aprobado'` · `DocumentoSubidoBuk`/`DocumentoFirmado` · `TempMovimientoID` ·
`MovimientoOficialID` · `EstadoTemp` + `CK` · `CreatedAt`. `IX_Acu_Temp_Lote_Empleado`.

### T56 `Vacaciones_LedgerFinal_Temp` (49:65-88)

`TempLedgerID` **PK** · `LoteID` → `Remapeo_Lotes` · `EmployeeID` → `Empleados` · `Periodo` nvarchar(20) ·
`InicioPeriodo`/`FinPeriodo`/`MaximoGoce` date · `Tipo` varchar(30) · `Ganadas`…`SaldoPendiente` (8 decimales) ·
`EstadoTemp` + `CK` · `CalculadoEl`.
`UX_Ledger_Temp_Lote_Empleado_Periodo_Tipo` **UQ**.

### T57 `Vacaciones_StgLote` (31:19-32)

`LoteID` **PK** · `FechaCorte` date · `NombreArchivo` nvarchar(520) · `HashArchivo` varchar(64) ·
`ImportadoPor` nvarchar(200) · `Estado` varchar(20) `DF 'Borrador'` + `CK` (`Borrador`,`Publicado`) · `ImportadoEl`.

### T58 `Vacaciones_StgReporteExcel` (31:40-74 + 33)

Espejo de C1 + `StgID` **PK**, `LoteID` → `Vacaciones_StgLote`, `FilaExcel`, datos del Excel, los 7 contadores
decimales, y las columnas de validación: `EstadoValidacion` varchar(30) `DF 'Ok'` (`CK`: `Ok`,`Error_Compra`,`Error_Solicitud`),
`DetalleValidacion` nvarchar(1000), `ConvertidaAcumulada` bit, `Acumuladas` decimal(10,2).
Índices `IX_StgReporteExcel_Lote_Dni_Periodo_Tipo`, `IX_StgReporteExcel_EmployeeID`.

### T59 `Vacaciones_StgMapeoSolicitudes` (31:92-107)

`MapeoID` **PK** · `LoteID` → `Vacaciones_StgLote` · `SolicitudID` int · `EmployeeID` ? · `Periodo` nvarchar(20) ·
`FilaExcel` ? · `CreadoEl`. `UX_StgMapeo_Lote_Solicitud` **UQ** (`LoteID`,`SolicitudID`).

---

## 11. Portal externo, ceses y Zoho

> Definiciones completas en `db/migrations/56`, `70`, `71`, `72`, `73` y `74`. Aquí, las columnas que
> importan para el análisis; el detalle literal está en esos scripts.

| Tabla | Columnas principales | PK / claves |
|---|---|---|
| T61 `CesadoProceso` | `CesadoProcesoID` · `EmployeeID` → `Empleados` · `Periodo` · `Liquidacion` bit, `NetoLbs` decimal(18,2) · `ComentariosRemuneraciones` nvarchar(1000) · `FechaEnvioListaFinanzas`/`FechaLiberacionAdmin`/`FechaPago`/`FechaEnvioMacrosFinanzas` date · `AdministracionPunto` nvarchar(100) · `MacrosEnviadasFinanzas`/`EnviadoPorPlataforma`/`TieneActivoEmpresa`/`TieneDescuentoEquipo` bit · `Origen` nvarchar(10) `DF 'Auto'` · `SeguimientoActivo` bit `DF 1` · `DesactivadoPor`/`DesactivadoEl`/`MotivoDesactivacion` · `FechaIngreso`/`FechaCese` · `CompanyID` → `Companies` · `VinculoLaboralId` · `MotivoCese` · `ExpedienteClave` char(64) · `DatosOrigenJson`/`HashOrigen` · `EstadoGeneral` `DF 'Abierto'` (6 valores) · `EstadoVerificacionBUK` (4) · `EstadoVerificacionActivos` (7) · `TieneActivoVerificado` · `FechaVerificacionBUK`/`FechaVerificacionActivos` · `VerificadoBUKPor`/`VerificadoActivosPor` · `ObservacionVerificacion` · `CreadoEl`/`CreadoPor` · `RowVersion` | `PK_CesadoProceso`; `UX_CesadoProceso_Expediente` UQ FLT; índices `IX_CesadoProceso_Emp`, `_Empleado_Fechas`, `_Estado`, `_Vinculo`, `_Company` |
| T62 `TrasladoActivos` | `TrasladoID` · `ZohoRecordId` · `Ticket`/`NroSolicitud`/`Correlativo` · `TipoSolicitud` · `DetalleSolicitud` nvarchar(max) · ~25 fechas · datos del solicitante · dirección/contacto · `EstadoGeneral`/`EstadoFecha` · `CesadoID` → `CesadoProceso` · `UltimaConsultaZohoEl`/`UltimaConsultaOk` · 16 columnas + 13 fechas + 3 bit y `ZohoKardexID`/`ZohoKardexRecordId` (+72) | `PK_TrasladoActivos`; `UX_TrasladoActivos_Zoho` UQ (`ZohoRecordId`); `IX_TrasladoActivos_Doc`, `_Cesado`, `_Solicitud`, `_Estado`, `_Kardex` |
| T63 `TrasladoActivosHistorial` | `HistorialID` bigint · `TrasladoID` → `TrasladoActivos` · `Estado` · `FechaEstado` · `OrigenFecha` · `MensajePublico` · `EsPublico` · `MensajeEditado` · `DetectadoEl` | `UX_TrasladoHist` UQ (`TrasladoID`,`Estado`,`FechaEstado`) |
| T64 `ZohoSyncEstado` | `Modulo` (**PK**) · `UltimoModifiedTime` · `UltimaCorridaOkEl` · `SyncCompletoEl` · `CursorCampo`/`CursorValor`/`UltimoError` (+71) | PK sobre `Modulo` |
| T65 `ZohoSyncLog` | `SyncID` bigint · `IntegrationRunID` · `Modulo` · `Modo` · `IniciadoEl`/`FinalizadoEl` · `Desde/HastaModifiedTime` · `Leidos`/`Insertados`/`Actualizados`/`Omitidos` · `Exito` · `Error` · `Detalle` · `Documento`/`CursorCampo` (+71) | `IX_ZohoSyncLog_Modulo`, `_Modulo_Documento` |
| T66 `PortalExternoAcceso` | `AccesoID` bigint · `Portal` · `EmployeeID` → `Empleados` · `TokenHash`/**`CodigoHash`/`CodigoSalt`** varbinary · `CorreoEnmascarado` · `ExpiraEl` · `Intentos` · `VerificadoEl` · `CreadoEl` · `IpSolicitud` · `CesadoProcesoID` · `Estado` `DF 'Pendiente'` (5 valores) · `RevocadoEl`/`RevocadoPor`/`MotivoRevocacion` · `UltimoAccesoEl` · `ConsumidoEl` (+74) | `UX_PortalAcceso_Token` UQ (`TokenHash`); índices `_Empleado`, `_Cesado`, `_Expira` |
| T67 `PortalExternoConsultaLog` | `ConsultaID` bigint · `FechaHora` · `Portal` · `Ip` · `DocumentoHash` varbinary(32) · `Resultado` · `UserAgent` · `AccesoID`/`CesadoProcesoID`/`Ruta` (+74) | `IX_PortalLog_Ip`, `_Acceso`, `_Cesado` |
| T68 `ZohoKardex` | `ZohoKardexID` · `ZohoRecordId` · `DocumentType`/`DocumentNumber` · `EmployeeID` → `Empleados` · ~20 campos de Zoho (`EstatusTrabajador`, `ValidacionFinanzas`, `Sede`, `Linea`, `Departamento`…) · fechas · `ValorActivoSoles` decimal(18,2) · `HashOrigen` · `CreadoEl`/`ActualizadoEl` | `UX_ZohoKardex_Record` UQ; `_Documento`, `_Empleado`, `_Fechas` |
| T69 `ZohoKardexDetalle` | `ZohoKardexDetalleID` bigint · `ZohoKardexID` → `ZohoKardex` · `ZohoDetalleRecordId` · `TipoActivo` · `IdentificadorActivo` · `NumeroSerie` · `EstatusActivo` (7 valores) · `FechaAsignacion`/`FechaDesasignacion` · `AsignacionEn` · `Observaciones` · `HashOrigen` | `UX_ZohoKardexDetalle_Record` UQ; `_Identificador`, `_Estado`, `_Fechas` |
| T70 `ZohoKardexHistorial` | `ZohoKardexHistorialID` bigint · `ZohoKardexID` · `ZohoKardexDetalleID` · `EventoClave` char(64) · `TipoEvento` · `Campo` · `ValorAnterior`/`ValorNuevo` · `FechaEvento` · `OrigenFecha` · `MensajePublico` · `EsPublico` · `MensajeEditado` · `DetectadoEl` | `UX_ZohoKardexHistorial_Evento` UQ; `_Kardex_Fecha`, `_Detalle`, `_Publico` |
| T71 `CesadoProcesoActivos` | `CesadoProcesoActivoID` bigint · `CesadoProcesoID` · `ZohoKardexID`/`ZohoKardexDetalleID`/`TrasladoID` · `EvidenciaClave` char(64) · `TipoActivo` · `IdentificadorActivo` · `NumeroSerie` · `EstadoActivo` (7) · fechas · `OrigenEvidencia` (4) · `EstadoVerificacion` (7) · `RequiereDevolucion` · `ObservacionInterna` · `MensajePublico`/`EsPublico` · auditoría | `UX_..._Evidencia` UQ; `UX_..._Detalle` UQ FLT; `_Cesado_Estado`, `_Identificador`, `_Traslado` |
| T72 `CesadoProcesoHistorial` | `CesadoProcesoHistorialID` bigint · `CesadoProcesoID` · `EventoClave` · `TipoEvento` · `Campo` · `ValorAnterior`/`ValorNuevo` · `EstadoAnterior`/`EstadoNuevo` · `Motivo` · `Origen` (5) · `Usuario` · `FechaEvento` · `MensajePublico` · `EsPublico` | `UX_..._Evento` UQ; `_Cesado_Fecha`, `_Publico` |

---

## 12. Respaldos y vista

| Objeto | Definición | Notas |
|---|---|---|
| T73 `Vacaciones_Periodos_Bak_20261114` | `SELECT * INTO` de `Vacaciones_Periodos` (15:52-53) | **Escudo**: el script 19 lanza `THROW 50001` si no existe. En una BD nueva no existe → 19 siempre aborta (`Part 4`) |
| T74 `Empleados_Historico_Backup_20261127` | `SELECT e.* INTO` de `Empleados` (55:357-367) | Respaldo previo al borrado masivo del script 55 (lista blanca de 337 DNI) |
| V01 `vw_Solicitudes_Vacaciones_Limpio` | **Sin DDL en el repositorio** | Columnas consumidas: `EmployeeID`, `WorkingDays`, `TipoSolicitud`, `Status`, `RequiereAuditoria` (`VacationLedgerConsolidatorService.cs:672-676`). Único consumidor: la consolidación C4. Mientras exista la vista, `TipoSolicitud` debe valer `'Actual'` |

---

## 13. Centro de Notificaciones Empresariales (verificado en SQL Server)

Par preexistente, **sin `CREATE` en `db/migrations` y sin entidad EF**. Se confirmó su existencia física
al cierre de la auditoría.

### T75 `Portal_Notificaciones`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `Id` | *por verificar* | — | **PK** referenciada por `Notificaciones_Log.PortalNotificacionId` |
| `PortalId` | *por verificar* | — | **Sin FK** hacia `Portals` (hecho verificado). Falta decidir a qué catálogo referencia |
| *(resto de columnas)* | — | — | **No documentadas**: la tabla no está versionada y no se dispone del DDL. Obtenerlas con `verificacion/08_centro_notificaciones.sql` |

**Filas verificadas: 0.**

### T76 `Notificaciones_Log`

| Columna | Tipo | Nulidad | Notas |
|---|---|---|---|
| `PortalNotificacionId` | *por verificar* | — | **FK** → `Portal_Notificaciones.Id` (verificado) |
| *(resto de columnas)* | — | — | **No documentadas**; presumiblemente estado de envío, fecha e intentos (hipótesis, no verificada) |

**Filas verificadas: 0.**

**Relación confirmada:**

```
Portal_Notificaciones (Id) 1 ──── N Notificaciones_Log (PortalNotificacionId)
Portal_Notificaciones (PortalId) ····> Portals (PortalId)   ← NO existe FK
```

**Convención de nombres:** `Id` en la cabecera y `PortalNotificacionId` en el detalle no siguen el patrón
del resto del esquema (columnas en español con sufijo `*ID` en mayúsculas). Es una señal de que el par se
creó con otro estándar o por otro equipo. No se renombra: la BD es intacta.

## 14. Correcciones a `docs/historico/diccionario-datos.md`| Punto | Lo que decía | Lo que hay (evidencia) |
|---|---|---|
| Columnas de `Empleados` | incluía `BukEmployeeID`, `SourceHash`, `LastChangedAt` | **no existen**: 24:60-61 y 26 las borraron; `EmployeeConfiguration.cs` no las mapea |
| Columnas de `Empleados` | no incluía `TipoDocumento`, `NumeroDocumento`, `Departamento`, `MissingSyncs`, `BossIDMap` | existen (+13, +25, +53, +61) |
| `Usuarios` | incluía `Email` (UNIQUE), `AppRole`, `PasswordHash` | **no existen**: 24 las borró; el email vive en `EmailCorporativo` |
| `Portals` | no incluía `Code` | `Code` varchar(50) + `UX_Portals_Code` (+27) |
| `Vacaciones_LedgerFinal` | «una fila por empleado × categoría» | la forma viva usa `Periodo` + `Tipo`, no `Categoria` (variante de la migración 18) |
| Cobertura | 21 entidades | 74 tablas + 1 vista |
| `Permissions` | «se usa como maestro» | correcto, pero conviene precisar que **no** participa de RBAC |
| `Vacaciones_Periodos`, `_MasterSnapshot`, `_MasterState`, `Auditoria_Discrepancias` | descritas como vigentes | **retiradas por el script 19** |

---

## 15. Ceses y liquidaciones (Fase 3)

> Los mapeos viven en `Persistence/Configurations/CesadoProcesoConfigurations.cs`, `ZohoKardexConfigurations.cs`, `TrasladoActivosConfigurations.cs`, `ZohoSyncConfigurations.cs` y `PortalExternoConfigurations.cs`.

### T77 `ZohoKardex` → `ZohoKardex`
PK `ZohoKardexID` (int identity). Único `UX_ZohoKardex_Record` (`ZohoRecordId`). Índices por documento, empleado y fechas. Columnas: `ZohoRecordId` nvarchar(40) NN, `DocumentType` nvarchar(10) ?, `DocumentNumber` nvarchar(20) NN, `EmployeeID` int ? → `Empleados`, `NombreCompleto`, `EstatusTrabajador`, `EstatusAtencion`, `EstatusGeneralTrabajador`, `ValidacionFinanzas`, `AsignadoEn`, `AsignadoEnSede`, `AsignadoEnDomicilio`, `Sede`, `Linea`, `Departamento`, `DetalleSolicitud`, `EstadoTI`, `FechaIngreso`, `FechaCese`, `FechaLiberacionLiquidacion`, `FechaRecepcionDocumento`, `FechaRegistro`, `FechaNuevaSolicitud`, `Correlativo`, `SolicitudReferencia`, `ValorActivoSoles` decimal(18,2), `ZohoLastActivityTime`, `UltimaConsultaZohoEl`, `UltimaConsultaOk`, `HashOrigen` char(64), `CreadoEl`, `ActualizadoEl`. CHECK de estatus general y validación Finanzas.

### T78 `ZohoKardexDetalle` → `ZohoKardexDetalle`
PK `ZohoKardexDetalleID` (bigint identity). Único `UX_ZohoKardexDetalle_Record` (`ZohoKardexID, ZohoDetalleRecordId`). Columnas: `ZohoKardexID` → `ZohoKardex`, `ZohoDetalleRecordId` nvarchar(40) NN, `TipoActivo`, `IdentificadorActivo`, `NumeroSerie`, `EstatusActivo` (CHECK), `FechaAsignacion`, `FechaDesasignacion`, `AsignacionEn`, `Observaciones`, `CreatedTime`, `ModifiedTime`, `HashOrigen`, `CreadoEl`, `ActualizadoEl`.

### T79 `ZohoKardexHistorial` → `ZohoKardexHistorial`
PK `ZohoKardexHistorialID`. Único `UX_ZohoKardexHistorial_Evento` (`EventoClave`). Columnas: `ZohoKardexID`, `ZohoKardexDetalleID` ?, `EventoClave` char(64), `TipoEvento`, `Campo`, `ValorAnterior`, `ValorNuevo`, `FechaEvento`, `OrigenFecha`, `MensajePublico`, `EsPublico`, `MensajeEditado`, `DetectadoEl`.

### T80 `CesadoProcesoActivos` → `CesadoProcesoActivo`
PK `CesadoProcesoActivoID`. Únicos `UX_CesadoProcesoActivos_Evidencia` (`EvidenciaClave`) y filtrado `UX_CesadoProcesoActivos_Detalle` (`CesadoProcesoID, ZohoKardexDetalleID`). Columnas: `CesadoProcesoID`, `ZohoKardexID` ?, `ZohoKardexDetalleID` ?, `TrasladoID` ?, `EvidenciaClave`, `TipoActivo`, `IdentificadorActivo`, `NumeroSerie`, `EstadoActivo` (CHECK), `FechaAsignacion`, `FechaDesasignacion`, `OrigenEvidencia` (CHECK), `EstadoVerificacion` (CHECK), `RequiereDevolucion`, `ObservacionInterna`, `MensajePublico`, `EsPublico`, `CreadoEl`, `CreadoPor`, `ActualizadoEl`, `ActualizadoPor`.

### T81 `CesadoProcesoHistorial` → `CesadoProcesoHistorial`
PK `CesadoProcesoHistorialID`. Único `UX_CesadoProcesoHistorial_Evento` (`EventoClave`). Columnas: `CesadoProcesoID`, `EventoClave`, `TipoEvento`, `Campo`, `ValorAnterior`, `ValorNuevo`, `EstadoAnterior`, `EstadoNuevo`, `Motivo`, `Origen` (CHECK), `Usuario`, `FechaEvento`, `MensajePublico`, `EsPublico`.

### T82 `CesadoProceso` (ampliada)
Columnas nuevas: `FechaIngreso`, `FechaCese`, `CompanyID` → `Companies`, `VinculoLaboralId`, `MotivoCese`, `ExpedienteClave` (único filtrado), `DatosOrigenJson`, `HashOrigen`, `EstadoGeneral` (CHECK), `EstadoVerificacionBUK` (CHECK), `EstadoVerificacionActivos` (CHECK), `TieneActivoVerificado`, `FechaVerificacionBUK`, `FechaVerificacionActivos`, `VerificadoBUKPor`, `VerificadoActivosPor`, `ObservacionVerificacion`, `CreadoEl`, `CreadoPor`, `RowVersion`. Se conservan las columnas administrativas existentes.

### T83 `EmpleadoPeriodos` (ampliada)
Columnas nuevas: `CompanyID` → `Companies`, `CesadoProcesoID` → `CesadoProceso` (único filtrado), `VinculoLaboralId`, `MotivoCese`, `CreadoEl`.

### T84 `TrasladoActivos` (ampliada)
Columnas nuevas: `SubtipoSolicitud`, `TipoSolicitudSede`, `EstadoRevision`, `EstadoTI`, `ConfirmacionTI`, `CasoResuelto`, `MotivoCambio`, `MotivoDesestimiento`, `SedeAsignacion`, `ParaSerAsignadoEn`, `CondicionActivo`, `EquipoAEntregarORecoger`, `OrigenTraslado`, `DestinoTraslado`, `BienATrasladar`, `Cantidad`, `ZohoKardexRecordId`, `ZohoKardexID` → `ZohoKardex`, `ZohoNumeroSolicitudRecordId`, `ZohoControlActivoRecordId`, `FechaHoraAtencion`, `FechaHoraDesestimiento`, `FechaRechazo`, `FechaCargosATI`, `FechaCargosAFinanzas`, `FechaLiberacionFinanzas`, `FechaCese`, `FechaIngreso`, `FechaReporteRemuneraciones`, `FechaEnvioMacroRemuneraciones`, `FechaPagoLiquidacion`, `FechaVerificacionInventario`, `FechaInicialVerificacionKardex`, `VerificacionInicialKardex`, `VerificacionInventario`, `CoordinacionColaborador`, `ZohoLastActivityTime`, `HashOrigen`.

### T85 `TrasladoActivosHistorial` (sin cambios)
PK `HistorialID`; único `UX_TrasladoHist` (`TrasladoID, Estado, FechaEstado`).

### T86 `ZohoSyncEstado` (ampliada)
Columnas nuevas: `CursorCampo`, `CursorValor`, `UltimoError`.

### T87 `ZohoSyncLog` (ampliada)
Columnas nuevas: `Documento`, `CursorCampo`.

### T88 `PortalExternoAcceso` (ampliada)
Columnas nuevas: `CesadoProcesoID` → `CesadoProceso`, `Estado` (CHECK), `RevocadoEl`, `RevocadoPor`, `MotivoRevocacion`, `UltimoAccesoEl`, `ConsumidoEl`.

### T89 `PortalExternoConsultaLog` (ampliada)
Columnas nuevas: `AccesoID` → `PortalExternoAcceso`, `CesadoProcesoID` → `CesadoProceso`, `Ruta`.


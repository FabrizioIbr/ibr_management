> **Nota de vigencia (2026-12-09):** documento historico. Se conserva fiel a su fecha de elaboracion y no es fuente oficial vigente. Indice central: docs/README.md.

# Diccionario de datos

Correspondencia entre las **entidades POCO** de `src/Ibr.Domain` y las **tablas reales** de SQL Server, tal como las resuelve `src/Ibr.Infrastructure/Persistence/Configurations/`.

> **Ceses y liquidaciones (Fase 3):** el diccionario vigente de `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial`, `CesadoProcesoActivos`, `CesadoProcesoHistorial` y de las columnas ampliadas de `CesadoProceso`, `EmpleadoPeriodos`, `TrasladoActivos`, `ZohoSyncEstado`, `ZohoSyncLog`, `PortalExternoAcceso` y `PortalExternoConsultaLog` está en [`docs/database/02-diccionario-datos.md`](../database/02-diccionario-datos.md#15-ceses-y-liquidaciones-fase-3).

La base es preexistente: los nombres en español y el sufijo `ID` **no se renombran**. Toda diferencia se resuelve en el `IEntityTypeConfiguration` con `ToTable(...)` y `HasColumnName(...)`; las entidades no llevan atributos.

## 1. Mapa general

| # | Entidad C# | Tabla | Configuración | PK |
|---|---|---|---|---|
| 1 | `Area` | `Areas` | `AreaConfiguration` | `AreaID` |
| 2 | `AppUser` | `Usuarios` | `AppUserConfiguration` | `UserID` |
| 3 | `Cargo` | `Cargos` | `CargoConfiguration` | `CargoID` |
| 4 | `Company` | `Companies` | `CompanyConfiguration` | `CompanyID` |
| 5 | `Employee` | `Empleados` | `EmployeeConfiguration` | `EmployeeID` |
| 6 | `VacationDefinition` | `Vacaciones_Definitions` | `VacationDefinitionConfiguration` | `DefinitionID` |
| 7 | `VacationPeriod` | `Vacaciones_Periodos` | `VacationPeriodConfiguration` | `PeriodID` |
| 8 | `VacationPlan` | `Planificacion_Vacaciones` | `VacationPlanConfiguration` | `Id` |
| 9 | `VacationRequest` | `Solicitudes_Vacaciones` | `VacationRequestConfiguration` | `VacationID` |
| 10 | `IntegrationConnection` | `IntegrationConnections` | `IntegrationConnectionConfiguration` | `ConnectionID` |
| 11 | `IntegrationEndpoint` | `IntegrationEndpoints` | `IntegrationEndpointConfiguration` | `EndpointID` |
| 12 | `IntegrationRun` | `IntegrationRuns` | `IntegrationRunConfiguration` | `RunID` |
| 13 | `Permission` | `Permissions` | `PermissionConfiguration` | `PermissionID` |
| 14 | `Portal` | `Portals` | `PortalConfiguration` | `PortalId` |
| 15 | `PortalSection` | `PortalSections` | `PortalSectionConfiguration` | `SectionId` |
| 16 | `Position` | `Positions` | `PositionConfiguration` | `PositionID` |
| 17 | `Role` | `Roles` | `RoleConfiguration` | `RoleID` |
| 18 | `User` | `Users` | `UserConfiguration` | `UserID` |
| 19 | `VacationMasterSnapshot` | `Vacaciones_MasterSnapshot` | `VacationMasterSnapshotConfiguration` | `LoteID` |
| 20 | `VacationMasterState` | `Vacaciones_MasterState` | `VacationMasterStateConfiguration` | `EmployeeID` |
| 21 | `AuditDiscrepancy` | `Auditoria_Discrepancias` | `AuditDiscrepancyConfiguration` | `Id` |

**Tablas**: las 21 anteriores más las puentes N:N (`Usuarios_Roles`, `UserRoles`, `Cargos_Areas`, `UserPortals`) y las de soporte que se describen en cada sección (`Indicadores_Snapshot_Mensual`, `Convenios_Acumulacion`, `Acuerdos_Compra`, `Log_Impersonation`).

Las entidades 13 a 18 no tienen `ToTable` explícito: EF Core usa el nombre del `DbSet` de `IbrDbContext`.

## 2. Convenciones

| Concepto | Regla |
|---|---|
| `string` con `HasMaxLength(n)` | `nvarchar(n)` |
| `string` con `IsUnicode(false)` | `varchar(n)` |
| `string` sin longitud | `nvarchar(max)` |
| `DateTime` / `DateTime?` | `datetime2` |
| `DateOnly` con `HasColumnType("date")` | `date` (fechas de calendario, sin zona) |
| `decimal(10,2)`, `decimal(5,2)` | `decimal` exacto, no `float` |
| `bool` | `bit` |
| Auditoría | `CreatedAt`/`UpdatedAt` con `DEFAULT (getdate())`; las tablas de integración usan `(sysutcdatetime())` en **UTC** |

## 3. Seguridad y organización

### `Areas` — `Area`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `AreaId` | `AreaID` | `int` | `int` | no · PK, sin identidad |
| `Name` | `Name` | `string` | `nvarchar(200)` | no |
| `Status` | `Status` | `string?` | `varchar(50)` | sí |
| `ParentAreaId` | `ParentAreaID` | `int?` | `int` | sí · FK a `Areas` |
| `DepartmentId` | `DepartmentID` | `int?` | `int` | sí |
| `DepartmentName` | `DepartmentName` | `string?` | `nvarchar(200)` | sí |
| `DivisionId` | `DivisionID` | `int?` | `int` | sí |
| `DivisionName` | `DivisionName` | `string?` | `nvarchar(200)` | sí |
| `CostCenter` | `CostCenter` | `string?` | `varchar(50)` | sí |
| `CreatedAt` / `UpdatedAt` | igual | `DateTime?` | `datetime2` | sí · `DEFAULT getdate()` |

### `Usuarios` — `AppUser`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `UserId` | `UserID` | `int` | `int` | no · PK |
| `EmployeeId` | `EmployeeID` | `int?` | `int` | sí · FK a `Empleados` |
| `Email` | `Email` | `string` | `nvarchar(150)` | no · **UNIQUE** |
| `EmailCorporativo` | `EmailCorporativo` | `string?` | `nvarchar(150)` | sí |
| `PasswordHash` | `PasswordHash` | — | `nvarchar(255)` | sí · **legado**: la app ya no lo mapea ni lo usa |
| `ExternalProvider` | `ExternalProvider` | `string?` | `varchar(50)` | sí · hoy `EntraId` |
| `ExternalSubject` | `ExternalSubject` | `string?` | `varchar(200)` | sí · `{tid}:{oid}` |
| `AuthenticationSource` | `AuthenticationSource` | `string` | `varchar(20)` | no · `CHECK`, `DEFAULT 'Local'` |
| `CanImpersonate` | `CanImpersonate` | `bool` | `bit` | no · `DEFAULT 0`; habilita el modo Camaleón |
| `AppRole` | `AppRole` | `string?` | `varchar(50)` | sí · `DEFAULT 'Empleado'` |
| `IsActive` | `IsActive` | `bool?` | `bit` | sí · `DEFAULT 1` |
| `CreatedAt` / `UpdatedAt` | igual | `DateTime?` | `datetime2` | sí |

Índice `UX_Usuarios_IdentidadExterna`: único sobre (`ExternalProvider`, `ExternalSubject`) **filtrado** a filas no nulas.

### `Log_Impersonation` — `ImpersonationLog`

Auditoría del modo Camaleón. **Sin claves foráneas** a propósito, para que el rastro sobreviva al
borrado de la cuenta o del empleado.

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `ImpersonationId` | `ImpersonationID` | `int` | `int` | no · PK identity |
| `AdminUserId` | `AdminUserID` | `int` | `int` | no |
| `ImpersonatedEmployeeId` | `ImpersonatedEmployeeID` | `int` | `int` | no |
| `StartedAt` | `StartedAt` | `DateTime` | `datetime2` | no · UTC |
| `EndedAt` | `EndedAt` | `DateTime?` | `datetime2` | sí · UTC; NULL = activa |

### `Cargos` — `Cargo`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `CargoId` | `CargoID` | `int` | `int` | no · PK |
| `Code` | `Code` | `string?` | `varchar(100)` | sí |
| `Name` | `Name` | `string` | `nvarchar(200)` | no |
| `Description` | `Description` | `string?` | `nvarchar(max)` | sí |
| `Requirements` | `Requirements` | `string?` | `nvarchar(max)` | sí |
| `RoleFamilyId` | `RoleFamilyID` | `int?` | `int` | sí |
| `RoleFamilyName` | `RoleFamilyName` | `string?` | `nvarchar(100)` | sí |
| `CreatedAt` / `UpdatedAt` | igual | `DateTime?` | `datetime2` | sí |

### `Companies` — `Company`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `CompanyId` | `CompanyID` | `int` | `int` | no · PK |
| `Name` | `Name` | `string` | `nvarchar(200)` | no |
| `Ruc` | `RUC` | `string?` | `varchar(20)` | sí |
| `BusinessActivity` | `BusinessActivity` | `string?` | `nvarchar(max)` | sí |
| `Email` | `Email` | `string?` | `nvarchar(150)` | sí |
| `Address` | `Address` | `string?` | `nvarchar(max)` | sí |
| `City` | `City` | `string?` | `nvarchar(100)` | sí |
| `IsActive` | `IsActive` | `bool` | `bit` | no |
| `CreatedAt` / `UpdatedAt` | igual | `DateTime?` | `datetime2` | sí |

### `Empleados` — `Employee`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `EmployeeId` | `EmployeeID` | `int` | `int` | no · PK |
| `PersonId` | `PersonID` | `int?` | `int` | sí |
| `CompanyId` | `CompanyID` | `int` | `int` | no · FK a `Companies` |
| `CodeSheet` | `CodeSheet` | `string?` | `varchar(50)` | sí |
| `FirstName` | `FirstName` | `string?` | `nvarchar(100)` | sí |
| `Surname` | `Surname` | `string?` | `nvarchar(100)` | sí |
| `SecondSurname` | `SecondSurname` | `string?` | `nvarchar(100)` | sí |
| `FullName` | `FullName` | `string` | `nvarchar(200)` | no |
| `Email` | `Email` | `string` | `nvarchar(150)` | no |
| `HireDate` | `HireDate` | `DateOnly?` | `date` | sí |
| `Status` | `Status` | `string?` | `varchar(50)` | sí |
| `AreaId` | `AreaID` | `int?` | `int` | sí · FK a `Areas` |
| `CargoId` | `CargoID` | `int?` | `int` | sí · FK a `Cargos` |
| `BossId` | `BossID` | `int?` | `int` | sí · FK a `Empleados` (jefe que reporta Buk; solo lo escribe el sync) |
| `BossIdMap` | `BossIDMap` | `int?` | `int` | sí · FK a `Empleados` (jefe interno; reemplaza a `BossID` cuando tiene valor) |
| `LastSyncAt` | `LastSyncAt` | `DateTime?` | `datetime2` | sí · `DEFAULT getdate()` |
| `FechaCese` | `FechaCese` | `DateOnly?` | `date` | sí |
| `MotivoCese` | `MotivoCese` | `string?` | `varchar(100)` | sí |
| `TipoContrato` | `TipoContrato` | `string?` | `varchar(100)` | sí |
| `RegimenLaboral` | `RegimenLaboral` | `string?` | `varchar(50)` | sí |
| `JornadaHorasSemana` | `JornadaHorasSemana` | `int?` | `int` | sí |
| `DiasLaboralesSemana` | `DiasLaboralesSemana` | `int?` | `int` | sí |
| `DiasLaboralesDetalle` | `DiasLaboralesDetalle` | `string?` | `varchar(10)` | sí |
| `DiasVacacionesAnuales` | `DiasVacacionesAnuales` | `decimal?` | `decimal(5,2)` | sí |
| `VacacionesProgresivasDesde` | `VacacionesProgresivasDesde` | `DateOnly?` | `date` | sí |
| `SaldoActualBuk` | `SaldoActualBuk` | `decimal?` | `decimal(10,2)` | sí · total de `vacations_available` |
| `SaldoLegalesBuk` | `SaldoLegalesBuk` | `decimal?` | `decimal(10,2)` | sí · stock exacto de `legales` |
| `SaldoLegalesVencidasBuk` | `SaldoLegalesVencidasBuk` | `decimal?` | `decimal(10,2)` | sí · stock exacto de `legales_vencidas` (Caja B) |
| `BukEmployeeId` | `BukEmployeeID` | `int?` | `int` | sí · índice único filtrado |
| `SourceHash` | `SourceHash` | `string?` | `char(64)` | sí · SHA-256 del registro de Buk |
| `LastChangedAt` | `LastChangedAt` | `DateTime?` | `datetime2` | sí |

Las columnas en español (`FechaCese`, `TipoContrato`, `RegimenLaboral`, `JornadaHorasSemana`, `DiasLaborales*`, `DiasVacacionesAnuales`, `VacacionesProgresivasDesde`, `SaldoActualBuk`) se mantienen también en la entidad para no crear un mapeo artificial: aquí el nombre C# **es** el nombre SQL.

## 4. Vacaciones

### `Vacaciones_MasterSnapshot` — `VacationMasterSnapshot`

Cabecera de cada importación del Excel maestro (`docs/arquitectura/data_master.xlsx`). El motor de
inyección la usa para agrupar los estados aplicados por lote.

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `BatchId` | `LoteID` | `int` | `int` | no · PK identidad |
| `CutoffDate` | `FechaCorte` | `DateTime` | `datetime2` | no |
| `FileName` | `NombreArchivo` | `string` | `nvarchar(260)` | no |
| `ImportedAt` | `ImportadoEl` | `DateTime` | `datetime2` | no · `DEFAULT SYSUTCDATETIME()` · UTC |

### `Vacaciones_MasterState` — `VacationMasterState`

Estado aplicado a un empleado por el último lote de la Base Maestra. Una fila por empleado.

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `EmployeeId` | `EmployeeID` | `int` | `int` | no · PK · FK a `Empleados` |
| `BatchId` | `LoteID` | `int` | `int` | no · FK a `Vacaciones_MasterSnapshot` |
| `AppliedAt` | `AplicadoEl` | `DateTime` | `datetime2` | no · `DEFAULT SYSUTCDATETIME()` · UTC |

### `Auditoria_Discrepancias` — `AuditDiscrepancy`

Incongruencias detectadas al cruzar el Excel maestro con `Convenios_Acumulacion` y `Acuerdos_Compra`
(Buk reporta vencidas/compensadas que la data maestra recalcula). La inyección real las escribe; el
dry run las devuelve en memoria.

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `Id` | `Id` | `int` | `int` | no · PK identidad |
| `EmployeeId` | `EmployeeID` | `int` | `int` | no · FK a `Empleados` |
| `ErrorType` | `TipoError` | `string` | `varchar(50)` | no · ver `AuditDiscrepancyType` |
| `Detail` | `Detalle` | `string` | `nvarchar(1000)` | no |
| `Date` | `Fecha` | `DateTime` | `datetime2` | no · `DEFAULT SYSUTCDATETIME()` · UTC |

### `Vacaciones_Definitions` — `VacationDefinition`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `DefinitionId` | `DefinitionID` | `int` | `int` | no · PK |
| `Code` | `Code` | `string` | `varchar(100)` | no |
| `Name` | `Name` | `string` | `nvarchar(200)` | no |
| `VacationTypeCode` | `VacationTypeCode` | `string?` | `varchar(100)` | sí |
| `VacationTypeName` | `VacationTypeName` | `string?` | `nvarchar(200)` | sí |
| `LastSyncAt` | `LastSyncAt` | `DateTime?` | `datetime2` | sí |

`EsNoVencible` y `EsVencidasPorBuk` son propiedades calculadas: **no son columnas**.

### `Vacaciones_Periodos` — `VacationPeriod`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `PeriodId` | `PeriodID` | `int` | `int` | no · PK identidad |
| `EmployeeId` | `EmployeeID` | `int` | `int` | no · FK a `Empleados` |
| `PeriodStartDate` | `PeriodStartDate` | `DateOnly` | `date` | no |
| `PeriodEndDate` | `PeriodEndDate` | `DateOnly` | `date` | no |
| `EarnedDays` | `EarnedDays` | `decimal` | `decimal(10,2)` | no · admite negativos (ajustes) |
| `IsProportional` | `IsProportional` | `bool?` | `bit` | sí · `DEFAULT 0` |
| `EarnedAt` | `EarnedAt` | `DateOnly?` | `date` | sí · base de `max(earned_at + 12 meses, 2026-04-30)` |
| `Compensated` | `Compensated` | `bool` | `bit` | no · `DEFAULT 0`; días ya compensados por Buk |
| `ExpirationDate` | `ExpirationDate` | `DateOnly?` | `date` | sí · `NULL` = no vence |
| `VacationDefinitionId` | `VacationDefinitionID` | `int?` | `int` | sí |
| `BagType` | `TipoBolsa` | `string` | `varchar(20)` | no · `normal`; `prioritaria`, `compra` o `trunca` |
| `Origin` | `Origen` | `string` | `varchar(20)` | no · `DEFAULT 'api'`; `api` = Buk, `master` = inyección del Excel, `excel` = importación directa |
| `CreatedAt` | `CreatedAt` | `DateTime?` | `datetime2` | sí |

Índice único (`EmployeeID`, `PeriodStartDate`): un período por empleado y fecha de inicio.

### `Planificacion_Vacaciones` — `VacationPlan`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `Id` | `Id` | `int` | `int` | no · PK identidad |
| `EmployeeId` | `EmployeeID` | `int` | `int` | no · FK a `Empleados` |
| `FechaInicioPropuesta` | `FechaInicioPropuesta` | `DateOnly` | `date` | no |
| `FechaFinPropuesta` | `FechaFinPropuesta` | `DateOnly` | `date` | no |
| `DiasPropuestos` | `DiasPropuestos` | `decimal` | `decimal(10,2)` | no |
| `Estado` | `Estado` | `string` | `varchar(50)` | no · `DEFAULT 'Planificado'` |
| `Observaciones` | `Observaciones` | `string?` | `nvarchar(max)` | sí |
| `CreatedAt` / `UpdatedAt` | igual | `DateTime?` | `datetime2` | sí |
| `CreatedByEmail` | `CreatedByEmail` | `string?` | `varchar(150)` | sí |
| `CreatedByEmployeeId` | `CreatedByEmployeeID` | `int?` | `int` | sí · FK a `Empleados` |

Estados usados por `VacationPlanStatus`: `Planificado`, `Aprobado`, `Rechazado`, `Anulado`.

### `Solicitudes_Vacaciones` — `VacationRequest`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `VacationId` | `VacationID` | `int` | `int` | no · PK, sin identidad |
| `EmployeeId` | `EmployeeID` | `int` | `int` | no · FK a `Empleados` |
| `StartDate` | `StartDate` | `DateOnly` | `date` | no |
| `EndDate` | `EndDate` | `DateOnly` | `date` | no |
| `CalendarDays` | `CalendarDays` | `decimal` | `decimal(10,2)` | no |
| `WorkingDays` | `WorkingDays` | `decimal` | `decimal(10,2)` | no |
| `Status` | `Status` | `string` | `varchar(50)` | no |
| `VacationTypeId` | `VacationTypeID` | `int?` | `int` | sí |
| `VacationTypeCode` | `VacationTypeCode` | `string?` | `varchar(100)` | sí · `type` de Buk: `legales`, `legales_vencidas`… |
| `RequestedAt` | `RequestedAt` | `DateTime?` | `datetime2` | sí |
| `ApprovedAt` | `ApprovedAt` | `DateTime?` | `datetime2` | sí |
| `CreatedAt` | `CreatedAt` | `DateTime?` | `datetime2` | sí |
| `RequiereAuditoria` | `RequiereAuditoria` | `bool?` | `bit` | sí · `DEFAULT 0` |
| `FechaDeteccionAnulacion` | `FechaDeteccionAnulacion` | `DateTime?` | `datetime2` | sí |

## 5. Integraciones (todo en inglés, fechas UTC)

### `IntegrationConnections` — `IntegrationConnection`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `ConnectionId` | `ConnectionID` | `int` | `int` | no · PK |
| `ConnectionName` | `ConnectionName` | `string` | `nvarchar(100)` | no · **UNIQUE** |
| `Provider` | `Provider` | `string` | `nvarchar(50)` | no · texto libre (`Buk`, `GoogleDrive`, `Gmail`) |
| `BaseUrl` | `BaseUrl` | `string` | `nvarchar(300)` | no |
| `AuthHeaderName` | `AuthHeaderName` | `string?` | `nvarchar(50)` | sí |
| `AuthType` | `AuthType` | `string` | `nvarchar(30)` | no · `CHECK` + `DEFAULT 'ApiKeyHeader'` |
| `SecretKey` | `SecretKey` | `string` | `nvarchar(200)` | no · **nombre** de la clave, nunca el valor |
| `IsEnabled` | `IsEnabled` | `bool` | `bit` | no · `DEFAULT 1` |
| `CreatedAt` | `CreatedAt` | `DateTime` | `datetime2` | no · `DEFAULT sysutcdatetime()` |
| `UpdatedAt` | `UpdatedAt` | `DateTime?` | `datetime2` | sí |

`CK_IntegrationConnections_AuthType`: `ApiKeyHeader`, `OAuth2RefreshToken`, `None`.

### `IntegrationEndpoints` — `IntegrationEndpoint`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `EndpointId` | `EndpointID` | `int` | `int` | no · PK |
| `ConnectionId` | `ConnectionID` | `int` | `int` | no · FK a `IntegrationConnections` |
| `Code` | `Code` | `string` | `nvarchar(50)` | no · único junto a `ConnectionID` |
| `Path` | `Path` | `string` | `nvarchar(200)` | no |
| `CronExpression` | `CronExpression` | `string?` | `nvarchar(50)` | sí · `NULL` = solo manual |
| `TimeZoneId` | `TimeZoneId` | `string` | `nvarchar(50)` | no · `DEFAULT 'America/Lima'` |
| `IsEnabled` | `IsEnabled` | `bool` | `bit` | no · `DEFAULT 1` |
| `AllowManualRun` | `AllowManualRun` | `bool` | `bit` | no · `DEFAULT 1` |
| `PageSize` | `PageSize` | `int` | `int` | no · `DEFAULT 100` |
| `SettingsJson` | `SettingsJson` | `string?` | `nvarchar(max)` | sí |
| `CreatedAt` | `CreatedAt` | `DateTime` | `datetime2` | no · `sysutcdatetime()` |
| `UpdatedAt` | `UpdatedAt` | `DateTime?` | `datetime2` | sí |

### `IntegrationRuns` — `IntegrationRun`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `RunId` | `RunID` | `int` | `int` | no · PK |
| `EndpointId` | `EndpointID` | `int` | `int` | no · FK a `IntegrationEndpoints` |
| `TriggerType` | `TriggerType` | `string` | `varchar(10)` | no · `CHECK`: `Cron` \| `Manual` |
| `TriggeredByUserId` | `TriggeredByUserID` | `int?` | `int` | sí · FK a `Users` |
| `Status` | `Status` | `string` | `varchar(15)` | no · `CHECK`: `Running` \| `Success` \| `Failed` |
| `StartedAt` | `StartedAt` | `DateTime` | `datetime2` | no · `sysutcdatetime()` |
| `FinishedAt` | `FinishedAt` | `DateTime?` | `datetime2` | sí |
| `Fetched` | `Fetched` | `int` | `int` | no · `DEFAULT 0` |
| `Inserted` | `Inserted` | `int` | `int` | no · `DEFAULT 0` |
| `Updated` | `Updated` | `int` | `int` | no · `DEFAULT 0` |
| `Unchanged` | `Unchanged` | `int` | `int` | no · `DEFAULT 0` |
| `Missing` | `Missing` | `int` | `int` | no · `DEFAULT 0` |
| `ErrorMessage` | `ErrorMessage` | `string?` | `nvarchar(1000)` | sí |

Índice `IX_IntegrationRuns_Endpoint_StartedAt` (`EndpointID` ASC, `StartedAt` DESC) para las últimas corridas.

## 6. Portales

### `Portals` — `Portal`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `PortalId` | `PortalId` | `int` | `int` | no · PK |
| `Name` | `Name` | `string` | `nvarchar(100)` | no |
| `Description` | `Description` | `string?` | `nvarchar(255)` | sí |
| `ColorHex` | `ColorHex` | `string` | `varchar(7)` | no |
| `Icon` | `Icon` | `string?` | `nvarchar(max)` | sí |
| `Status` | `Status` | `string` | `nvarchar(50)` | no |
| `IsActive` | `IsActive` | `bool` | `bit` | no |
| `CreatedAt` | `CreatedAt` | `DateTime` | `datetime2` | no · `getdate()` |
| `UpdatedAt` / `DeletedAt` | igual | `DateTime?` | `datetime2` | sí |
| `RoleId` | `RoleID` | `int?` | `nvarchar(450)` | sí · ver nota |

> **Rareza heredada:** `RoleID` es `nvarchar(450)` en la tabla pero guarda un entero de `Roles`. El mapeo usa `HasConversion<string>()` para poder relacionarlo. No lo cambies sin migrar los datos.

### `PortalSections` — `PortalSection`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `SectionId` | `SectionId` | `int` | `int` | no · PK |
| `PortalId` | `PortalId` | `int` | `int` | no · FK, `ON DELETE CASCADE` |
| `Title` | `Title` | `string` | `nvarchar(100)` | no |
| `Description` | `Description` | `string?` | `nvarchar(255)` | sí |
| `Icon` | `Icon` | `string?` | `nvarchar(max)` | sí |
| `Route` | `Route` | `string` | `nvarchar(255)` | no · debe coincidir con el `@page` |
| `Status` | `Status` | `string` | `nvarchar(50)` | no |
| `SectionGroup` | `SectionGroup` | `string?` | `nvarchar(100)` | sí |
| `DisplayOrder` | `DisplayOrder` | `int` | `int` | no |
| `IsActive` | `IsActive` | `bool` | `bit` | no |

## 7. Seguridad heredada (tablas en inglés)

### `Positions` — `Position`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `PositionId` | `PositionID` | `int` | `int` | no · PK |
| `PositionName` | `PositionName` | `string` | `nvarchar(100)` | no |
| `Department` | `Department` | `string?` | `nvarchar(100)` | sí |
| `ReportsToPositionId` | `ReportsToPositionID` | `int?` | `int` | sí · FK a `Positions` |

### `Roles` — `Role`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `RoleId` | `RoleID` | `int` | `int` | no · PK |
| `RoleName` | `RoleName` | `string` | `nvarchar(50)` | no · **UNIQUE** |
| `Description` | `Description` | `string?` | `nvarchar(255)` | sí |

### `Permissions` — `Permission`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `PermissionId` | `PermissionID` | `int` | `int` | no · PK |
| `PermissionName` | `PermissionName` | `string` | `nvarchar(100)` | no · **UNIQUE** |
| `Description` | `Description` | `string?` | `nvarchar(255)` | sí |

### `Users` — `User`

| Propiedad C# | Columna SQL | Tipo CLR | Tipo SQL | Nulo |
|---|---|---|---|---|
| `UserId` | `UserID` | `int` | `int` | no · PK |
| `FirstName` | `FirstName` | `string` | `nvarchar(100)` | no |
| `LastName` | `LastName` | `string` | `nvarchar(100)` | no |
| `Email` | `Email` | `string` | `nvarchar(150)` | no · **UNIQUE** |
| `PositionId` | `PositionID` | `int` | `int` | no · FK a `Positions` |
| `IsActive` | `IsActive` | `bool?` | `bit` | sí · `DEFAULT 1` |
| `CreatedAt` | `CreatedAt` | `DateTime?` | `datetime2` | sí |
| `DeletedAt` | `DeletedAt` | `DateTime?` | `datetime2` | sí · borrado lógico |
| `PasswordHash` | `PasswordHash` | `string?` | `nvarchar(255)` | sí · legado sin uso |

> `Users` y `Usuarios` son **tablas distintas**: `Users` es el modelo heredado (con `Positions` y `UserRoles`); `Usuarios` es la cuenta real de la aplicación (`AppUser`), que usa `Usuarios_Roles`. No las mezcles.

## 8. Tablas puente (sin entidad CLR)

| Tabla | Entidades | Columnas | PK |
|---|---|---|---|
| `Usuarios_Roles` | `AppUser` ↔ `Role` | `UserID`, `RoleID`, `AssignedAt` (`DEFAULT getdate()`) | (`UserID`, `RoleID`) |
| `UserRoles` | `User` ↔ `Role` | `UserID`, `RoleID` | (`UserID`, `RoleID`) |
| `Cargos_Areas` | `Cargo` ↔ `Area` | `CargoID`, `AreaID` | (`CargoID`, `AreaID`) |
| `UserPortals` | `Portal` ↔ `AppUser` | `UserID`, `PortalID`, `AssignedAt` (`DEFAULT getdate()`) | (`UserID`, `PortalID`) |

Se configuran con `UsingEntity<Dictionary<string, object>>`: no existen como clase y no deben crearse. Su FK son `ON DELETE CASCADE` (salvo `UserPortals`, `NoAction`).

## 9. Discrepancias detectadas

| Punto | Documentación previa | Código real |
|---|---|---|
| Puente `AppUser` ↔ `Role` | `AGENTS.md` dice `UserRoles` | `AppUserConfiguration` crea **`Usuarios_Roles`**; `UserRoles` es la de `User` ↔ `Role` |
| Tabla de definiciones | No figuraba en `AGENTS.md` | Existe `Vacaciones_Definitions` (`VacationDefinition`) |
| `Portal.RoleID` | — | `nvarchar(450)` almacenando un `int` |
| `Permissions`, `Positions`, `Roles`, `Users`, `Portals` | — | Sin `ToTable`: toman el nombre del `DbSet` |

Conviene alinear `AGENTS.md` con estas cuatro entradas para que el próximo cambio no asuma un nombre equivocado.

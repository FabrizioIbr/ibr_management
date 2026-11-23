# Instrucciones para asistentes de IA — Ibr.Management

Lee `README.md` (arquitectura y secretos) y, para cualquier cambio de UI, **`docs/ui-standards.md` completo**.

## Stack

.NET 10 · Blazor Server (`src/Ibr.Web`) · Radzen.Blazor · EF Core 10 + SQL Server · xUnit + SQLite en memoria.
Capas: `Domain` (entidades) → `Application` (contratos/DTOs) → `Infrastructure` (EF, servicios) → `Web`/`Api`.

## Base de datos (nombres en español)

La BD es preexistente y **sus nombres no se renombran**: varias tablas y columnas están en español o con sufijo `ID`.
La entidad C# usa nombres en inglés y el puente es su `IEntityTypeConfiguration`, con `ToTable("…")` y `HasColumnName("…")`.
Ejemplo real (`EmployeeConfiguration`): la entidad `Employee` → tabla `Empleados`, y `EmployeeId` → columna `EmployeeID`.

| Tabla real | Entidad | Notas |
|---|---|---|
| `Empleados` | `Employee` | `EmployeeID` (id de Buk), `PersonID`, `CompanyID`, `AreaID`, `CargoID`, `BossID`, `MissingSyncs`; columnas en español (`FechaCese`, `TipoContrato`…) |
| `Usuarios` | `AppUser` | `UserID`, `EmployeeID` |
| `Areas` | `Area` | `AreaID`, `ParentAreaID`, `DepartmentID`, `DivisionID` |
| `Cargos` | `Cargo` | `CargoID`, `RoleFamilyID` |
| `Cargos_Areas` | — | N:N `Cargos`↔`Areas` (`UsingEntity`, sin entidad CLR) |
| `Companies` | `Company` | `CompanyID`, `RUC` |
| `Vacaciones_Periodos` | `VacationPeriod` | `PeriodID`, `EmployeeID`; `Origen` (`api`/`master`/`excel`) y `TipoBolsa` (`prioritaria`/`normal`/`compra`/`trunca`) |
| `Vacaciones_MasterSnapshot`, `Vacaciones_MasterState` | `VacationMasterSnapshot`, `VacationMasterState` | Cabecera del lote del Excel maestro y estado aplicado por empleado; fechas de auditoría en UTC |
| `Auditoria_Discrepancias` | `AuditDiscrepancy` | Incongruencias Buk vs. data maestra; `Fecha` en UTC |
| `Solicitudes_Vacaciones` | `VacationRequest` | `VacationID`, `EmployeeID`, `VacationTypeID` |
| `Planificacion_Vacaciones` | `VacationPlan` | `EmployeeID`, `CreatedByEmployeeID`; columnas en español (`FechaInicioPropuesta`, `DiasPropuestos`, `Estado`…) |
| `Portals`, `PortalSections`, `UserPortals` | `Portal`, `PortalSection`, — | `UserPortals` es N:N sin entidad CLR |
| `IntegrationConnections`, `IntegrationEndpoints`, `IntegrationRuns` | `IntegrationConnection`, `IntegrationEndpoint`, `IntegrationRun` | Configuración y bitácora de integraciones. En inglés y con fechas en **UTC** (`SYSUTCDATETIME()`). `SecretKey` guarda el **nombre** de la clave del token, nunca el token. `TriggerType` y `Status` tienen `CHECK`: usa las constantes `IntegrationTrigger` / `IntegrationRunStatus` del dominio |
| `SyncBukLog` | `SyncBukLog` | Bitácora del sync de empleados: una fila por corrida, fechas UTC y `Status` con `CHECK` (`SyncBukStatus`). `Detail` guarda una línea por anomalía |
| `Users`, `Roles`, `UserRoles`, `Permissions`, `Positions` | `User`, `Role`, —, `Permission`, `Position` | ya están en inglés; `UserRoles` es N:N sin entidad CLR |

Reglas:
- **Entidades en inglés, BD intacta.** Toda diferencia de nombre se resuelve en la configuración EF, nunca renombrando en SQL ni con atributos en la entidad (`src/Ibr.Domain` son POCOs limpios).
- Toda entidad nueva necesita su `IEntityTypeConfiguration` en `src/Ibr.Infrastructure/Persistence/Configurations/` y su `DbSet` en `IbrDbContext`.
- El SQL crudo (el CTE jerárquico de `VacationTeamService`) usa los nombres reales: `FROM Empleados`, `EmployeeID`, `BossID`.
- No modificar el esquema (crear/renombrar/eliminar tablas o columnas) sin pedirlo explícitamente. Cuando se pida, el cambio va en un script **idempotente** con fecha en `sql/` (ej. `sql/2026-11-02_empleados_buk_sync.sql`) además de la entidad y su configuración; la BD no se migra sola.

## Fechas

- **Fechas de negocio** (inicio/fin de vacaciones, ingreso, cese) son fechas de calendario de Perú: `DateOnly`, sin zona horaria.
- **"Hoy" sale siempre de un `TimeProvider` inyectado**, nunca de la hora del servidor: `clock.PeruToday()` (`src/Ibr.Application/Time/PeruTime.cs`, zona `America/Lima` con respaldo `SA Pacific Standard Time`). En Azure el servidor corre en UTC, así que `DateTime.Now` adelantaba el día desde las 7 p.m. de Lima y el FIFO daba distinto.
- **Marcas de auditoría** (`CreatedAt`, `UpdatedAt`, `DeletedAt`, `LastChangedAt`, corridas de sincronización) en UTC: `clock.UtcStamp()`.
- **Prohibido `DateTime.Now` y `DateTime.Today`** en `src/`. El reloj se registra en `AddInfrastructure` (`TimeProvider.System`) y en Razor se inyecta con `@inject TimeProvider Clock`.
- Las pruebas fijan la fecha con `FixedClock` (`tests/Ibr.Tests/FixedClock.cs`), no con la fecha real.

## Integraciones externas (Buk, Drive, Gmail…)

**Ningún proveedor es especial.** El código no trae URLs ni tokens: la fila de `IntegrationConnections` es la fuente de verdad.

- **La conexión manda**: `BaseUrl`, `AuthType`, `AuthHeaderName` y `SecretKey` salen de esa fila. Un cliente de proveedor recibe el **`ConnectionID`** del endpoint que se está ejecutando, nunca un token ni un proveedor. Dos conexiones del mismo proveedor con tokens distintos no se mezclan.
- **Los secretos nunca están en la BD.** `SecretKey` guarda el **nombre** de la clave de configuración; el valor vive en User Secrets (o Key Vault en producción) y lo resuelve `IConnectionSecretResolver`. Si falta, el error nombra la **clave**, nunca el valor. Formato de la clave:

  ```
  Integrations:{Proveedor}:{Nombre}:Token        (en Azure: Integrations--Proveedor--Nombre--Token)
  dotnet user-secrets set "Integrations:Buk:Main:Token" "<valor>" --project src/Ibr.Web/Ibr.Web.csproj
  ```

  Solo `src/Ibr.Web` tiene `UserSecretsId`: los demás proyectos son bibliotecas y un secreto ahí no se carga.
- **Un `HttpClient` por conexión** vía `IIntegrationClientFactory`; la credencial la aplica el `IIntegrationAuthenticator` del `AuthType` (`ApiKeyHeader`, `OAuth2RefreshToken` para Google, `None`). OAuth resuelve sus secretos hermanos reemplazando el último segmento de la clave (`…:ClientId`, `…:ClientSecret`, `…:RefreshToken`).
- **Proveedor nuevo** = implementar `IIntegrationJob` (`Provider` + `Code`) y registrarlo en `AddInfrastructure`. El planificador y el runner no se tocan: resuelven el job por esos dos valores.
- **Programación**: `IntegrationSchedulerService` lee `CronExpression` + `TimeZoneId` de `IntegrationEndpoints`. Sin cron, el endpoint solo corre a mano (`AllowManualRun`). Toda ejecución queda en `IntegrationRuns`.
- **Nunca** registrar, devolver ni mostrar el valor de un secreto: tampoco un fragmento ni su longitud.

## Reglas de UI (resumen; el detalle está en docs/ui-standards.md)

- Solo **Radzen**; no agregar otras librerías de componentes ni clases de Bootstrap.
- Listados: **`<SchemaDataGrid>`**. Crear/editar: **`SchemaForm.OpenAsync(...)`** (popup). Vista de referencia: `src/Ibr.Web/Components/Portals/GestionMaestros/MasterData.razor`.
- **Portales y secciones viven en la BD** (tablas `Portals`, `PortalSections`, `UserPortals`; se administran en Gestión Maestros → Portales / Secciones). No los declares en código.
- `/dashboard` = selector de portales (`HubLayout`, sin sidebar). Cada página de un portal usa `@layout PortalLayout`, que arma su **propio sidebar** y aplica el acceso (rol del portal o asignación en `UserPortals`).
- **"Crear un nuevo portal X"** = registrar el portal y sus secciones (con su `Route`) en la BD + crear el diseño de cada página en `Components/Portals/X/` con `@page` igual a esa `Route`. Receta completa: sección "Receta P" de `docs/ui-standards.md`.
- Toda página empieza con `<PageHeader>`.
- Tabla maestra nueva = entidad + configuración EF + una entrada en `src/Ibr.Infrastructure/Maestros/MaestrosCatalogRegistry.cs`. No crear páginas por tabla.
- Estilos compartidos solo en `src/Ibr.Web/wwwroot/css/ibr-theme.css` (prefijo `ibr-`, variables `--ibr-*`). Los `.razor.css` son aislados por componente.
- Textos en español.

## Antes de entregar

```powershell
dotnet build
dotnet test
```

Sin errores ni advertencias nuevas. No modificar el esquema de la base de datos sin pedirlo explícitamente.

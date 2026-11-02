# Ibr.Management

Portal interno de iBr (seguridad, organización, maestros y control de vacaciones) sobre .NET 10, Blazor Server, ASP.NET Core, Entity Framework Core 10 y SQL Server.

## Arquitectura

- `Ibr.Domain`: entidades de negocio puras (seguridad: `User`, `Role`, `Permission`, `Position`, `AppUser`; organización: `Company`, `Employee`, `Area`, `Cargo`; vacaciones: `VacationPeriod`, `VacationRequest`, `VacationPlan`; portales: `Portal`, `PortalSection`). No depende de EF Core.
- `Ibr.Application`: contratos de casos de uso y DTOs. Las respuestas de la API no exponen entidades del dominio.
- `Ibr.Infrastructure`: persistencia SQL Server, `IbrDbContext`, configuraciones EF y servicios que implementan los contratos de Application.
- `Ibr.Api`: controladores HTTP. Es una biblioteca: la composición de dependencias y la configuración viven en `Ibr.Infrastructure/DependencyInjection.cs` y en `Ibr.Web/Program.cs`.
- `tests/Ibr.Tests`: pruebas xUnit. La prueba del servicio de usuarios usa SQLite en memoria y no toca la base local.

Las tablas puente `UserRoles`, `UserPortals` y `Cargos_Areas` son relaciones many-to-many puras y se configuran con `UsingEntity` sin crear entidades CLR para ellas.

Los nombres reales de tablas y columnas (varios en español) y su entidad C# están en [AGENTS.md](AGENTS.md#base-de-datos-nombres-en-español). Los cambios de esquema aplicados viven en `sql/` como scripts idempotentes con fecha.

Las integraciones externas se configuran en la BD (`IntegrationConnections`, `IntegrationEndpoints`) y se administran en Gestión Maestros → Integraciones (`/admin/conexiones`, `/admin/endpoints`); `IntegrationRuns` guarda el historial de ejecuciones.

## Interfaz web

`src/Ibr.Web` (Blazor Server + Radzen) sigue el estándar de [docs/ui-standards.md](docs/ui-standards.md): grid `SchemaDataGrid`, formulario popup `SchemaForm`, `PortalLayout`. Los portales (tarjeta del Dashboard + sidebar propio) y sus secciones se definen en las tablas `Portals`, `PortalSections` y `UserPortals`, administradas desde Gestión Maestros; las tablas maestras se publican registrándolas en `src/Ibr.Infrastructure/Maestros/MaestrosCatalogRegistry.cs`. Las instrucciones para asistentes de IA están en [AGENTS.md](AGENTS.md).

## Ejecutar localmente

Requisitos: .NET SDK 10.

```powershell
dotnet restore
dotnet build
dotnet test
dotnet run --project src/Ibr.Web/Ibr.Web.csproj
```

La interfaz web (`Ibr.Web`) hospeda también los controladores de `Ibr.Api`; `Ibr.Api` ya no es un proyecto ejecutable por sí solo.

La base de datos existente no se modifica automáticamente. Las migraciones o cambios de esquema deben solicitarse explícitamente.

## Configurar secretos

La cadena de conexión no debe guardarse en `appsettings*.json` ni en el código. El proyecto web es el que se ejecuta y tiene el `UserSecretsId`; configura el secreto así:

```powershell
dotnet user-secrets --project src/Ibr.Web/Ibr.Web.csproj set "ConnectionStrings:Default" "Server=localhost;Database=ibr_management;Trusted_Connection=True;TrustServerCertificate=True"
```

Los secretos son por equipo/por usuario: al clonar en otra máquina hay que volver a ejecutar el comando con el `Server`/instancia correcta (`localhost`, `localhost\SQLEXPRESS`, `.\SQLEXPRESS`, `Server=MI-SERVIDOR;...`, etc.). Para ver o cambiar el valor actual:

```powershell
dotnet user-secrets list --project src/Ibr.Web/Ibr.Web.csproj
```

Para SQL Server con usuario y contraseña, usa el formato correspondiente de SQL Server y evita incluir credenciales en comandos compartidos o commits.

### Integraciones externas (Buk, Drive, Gmail…)

Ningún proveedor está cableado en el código. Cada integración es una fila de `IntegrationConnections` que define su `BaseUrl`, su `AuthType` y **el nombre de la clave** de su secreto (`SecretKey`); el valor vive siempre en la configuración. Se administran en `/admin/conexiones` y `/admin/endpoints`.

Formato de la clave, y cómo guardarla en desarrollo:

```powershell
dotnet user-secrets set "Integrations:Buk:Main:Token" "{token}" --project src/Ibr.Web/Ibr.Web.csproj
```

`Integrations:{Proveedor}:{Nombre}:Token`, donde `{Nombre}` distingue dos conexiones del mismo proveedor (`Main`, `Qa`). En Azure Key Vault la misma clave se llama `Integrations--Proveedor--Nombre--Token`. Solo `src/Ibr.Web` tiene `UserSecretsId`: los otros proyectos son bibliotecas y un secreto ahí nunca se carga.

Las conexiones OAuth 2.0 (Google Drive, Gmail) usan `AuthType = OAuth2RefreshToken` y resuelven sus secretos hermanos reemplazando el último segmento de la clave: `Integrations:Gmail:Soporte:ClientId`, `:ClientSecret` y `:RefreshToken`. El `TokenEndpoint` es opcional (por defecto el de Google) y, al no ser secreto, puede ir en `appsettings.json`.

Si la clave no tiene valor, la conexión **se guarda igual** y `/admin/conexiones` muestra la insignia «Secreto no configurado» con el nombre de la clave que falta. En Development, `POST /api/integrations/connections/{id}/test` diagnostica una conexión y responde `{ secretFound, httpStatus, ok, message }`, sin el token ni parte de él.

No hay pantalla para pegar un token: siempre sale de la configuración.

En desarrollo también sirve un `.env` en la raíz del repositorio (ya está ignorado por git):

```dotenv
AUTH_TOKEN={token}
```

`AUTH_TOKEN` se publica como `Buk:Token`, así que una conexión con `SecretKey = Buk:Token` funciona sin reconfigurar nada. Es solo compatibilidad: lo nuevo es `Integrations:{Proveedor}:{Nombre}:Token`, y el mapeo se quita cuando esa ruta esté confirmada en todos los entornos. `BUK_BASE_URL` ya no se lee: la URL base es columna de la conexión. Nunca subas el `.env` ni escribas un token en logs, mensajes de error o repositorios.

El token se genera en Buk → Configuración → Accesos API.

### Azure Key Vault (producción)

En Azure App Service, crea los secretos en Key Vault y habilita Managed Identity en la app con el rol **Key Vault Secrets User** sobre el vault. Usa estos nombres (el separador `--` se traduce a `:`):

- `ConnectionStrings--Default`
- `Integrations--Buk--Main--Token` (una por conexión, con el nombre que use su `SecretKey`)

Luego define en App Service la configuración **no secreta** `KeyVault__Uri` con la URL del vault (`https://mi-vault.vault.azure.net/`). Al iniciar, la app autentica con `DefaultAzureCredential` (Managed Identity) y carga los secretos; no se requiere ninguna credencial en `appsettings*.json` ni en el código.

La ejecución manual de cualquier integración se dispara con `POST /api/integrations/endpoints/{id}/run` (requiere autenticación y que el endpoint tenga `AllowManualRun`); la programada la lanza `IntegrationSchedulerService` según el `CronExpression` y el `TimeZoneId` de la fila. Ambas quedan registradas en `IntegrationRuns`.

El job `employees` de Buk consulta `employees/active` y solo guarda empleados cuyo `current_job.company_id` sea `2` (IBR Perú); hace upsert de áreas, cargos, relaciones y empleados, y crea usuarios nuevos por correo. No toca `Companies` ni elimina registros locales. El job `vacations` sincroniza periodos y solicitudes.

El scaffold database-first usa `Name=ConnectionStrings:Default`, el proveedor `Microsoft.EntityFrameworkCore.SqlServer`, `IbrDbContext` y `--no-onconfiguring`.

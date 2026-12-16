# Ibr.Management

Portal interno de iBr para **seguridad, organización, maestros y control de vacaciones**.
`.NET 10` · `Blazor Server` · `ASP.NET Core` · `EF Core 10` · `SQL Server` · `Radzen`

Tres cosas que conviene saber antes de abrir el código:

- **Se ejecuta una sola aplicación.** `src/Ibr.Web` hospeda la UI, la API y los trabajos en segundo plano. `Ibr.Api` es una biblioteca de controladores, no un servicio aparte.
- **La base de datos ya existe y no se migra sola.** El esquema se versiona en `db/migrations/` y se aplica a mano; la app nunca crea ni renombra tablas.
- **No hay secretos en el repositorio.** La cadena de conexión y los tokens salen de User Secrets (o de Azure Key Vault en producción).

## Contenido

- [Empezar](#empezar) · [Arquitectura](#arquitectura) · [Datos](#datos) · [Seguridad](#seguridad)
- [Integraciones](#integraciones) · [Estructura del repositorio](#estructura-del-repositorio)
- [Documentación](#documentación) · [Problemas frecuentes](#problemas-frecuentes)

---

## Empezar

### Requisitos

| Requisito | Detalle |
|---|---|
| .NET SDK 10 | El repositorio usa `.slnx` y `net10.0` en los seis proyectos |
| SQL Server | Local, Express o corporativo, con la base `ibr_management` **ya creada** |
| Opcional | Azure Key Vault + Managed Identity (solo para producción) |

### 1. Configurar la cadena de conexión

No va en `appsettings*.json` ni en el código. Solo `src/Ibr.Web` tiene `UserSecretsId` (los demás proyectos son bibliotecas y ahí un secreto nunca se carga):

```powershell
dotnet user-secrets --project src/Ibr.Web/Ibr.Web.csproj set "ConnectionStrings:Default" `
  "Server=localhost;Database=ibr_management;Trusted_Connection=True;TrustServerCertificate=True"
```

Los secretos son por equipo y por usuario: al clonar en otra máquina hay que repetir el comando con la instancia correcta (`localhost`, `localhost\SQLEXPRESS`, `.\SQLEXPRESS`, `Server=MI-SERVIDOR;...`). Para revisar o cambiar el valor actual:

```powershell
dotnet user-secrets list --project src/Ibr.Web/Ibr.Web.csproj
```

La cadena **no se edita en `appsettings.json`** (expondría el servidor y las credenciales en el repositorio). Los parámetros de resiliencia sí viven ahí y la aplicación los aplica al abrir la conexión:

| Clave | Valor | Qué hace |
|---|---|---|
| `Database:MaxPoolSize` | `200` | Tope del pool; evita que las consultas simples esperen una conexión libre. |
| `Database:MultipleActiveResultSets` | `true` | Varios lectores por conexión (MARS). |
| `Database:CommandTimeoutSeconds` | `60` | Tiempo máximo por comando; es una red de seguridad, no cura un bloqueo. |

Con usuario y contraseña, usa el formato de SQL Server correspondiente y evita credenciales en comandos compartidos o en commits.

### 2. Compilar, probar y ejecutar

```powershell
dotnet restore
dotnet build
dotnet test
dotnet run --project src/Ibr.Web/Ibr.Web.csproj
```

| Perfil | URL |
|---|---|
| `http` (por defecto) | <http://localhost:5231> |
| `https` | <https://localhost:7179> |

`GET /health` ejecuta un `SELECT 1` y devuelve `200 {"status":"ok"}` o `503` si la base no responde. Como todo controlador, exige sesión salvo que lleve `[AllowAnonymous]`.

> Cambios de esquema: la app **no** aplica migraciones al arrancar. Si necesitas uno, se pide explícitamente y se entrega como script idempotente con fecha en `db/migrations/`.

---

## Arquitectura

Las dependencias apuntan hacia adentro: `Domain` no conoce a nadie y `Web` conoce a todos.

| Proyecto | Tipo | Responsabilidad | Depende de |
|---|---|---|---|
| `src/Ibr.Domain` | Biblioteca | Entidades de negocio puras. No referencia EF Core. | — |
| `src/Ibr.Application` | Biblioteca | Contratos de casos de uso, DTOs y reglas transversales (políticas de auth, `PeruTime`). | Domain |
| `src/Ibr.Infrastructure` | Biblioteca | Persistencia SQL Server, `IbrDbContext`, configuraciones EF, servicios que implementan los contratos, integraciones y jobs de Buk. | Application, Domain |
| `src/Ibr.Api` | Biblioteca | Controladores HTTP. La composición de dependencias vive en `Ibr.Infrastructure/DependencyInjection.cs` y en `Ibr.Web/Program.cs`. | Application, Infrastructure |
| `src/Ibr.Web` | App ASP.NET Core | Host único: Blazor Server + Radzen, cookie auth, rate limiting y los servicios hospedados (`IntegrationSchedulerService`, `StaleIntegrationRunsCleanup`). | Application, Infrastructure, Api |
| `tests/Ibr.Tests` | xUnit | Pruebas con SQLite en memoria y `FixedClock`; no tocan la base local. | Application, Infrastructure |

Las respuestas de la API **nunca** exponen entidades del dominio: siempre DTOs de `Application`.

**Diagramas actualizados** (contexto, contenedores, componentes e inventario):

- [`docs/arquitectura/README.md`](docs/arquitectura/README.md) — Mermaid listo para copiar.
- [`docs/arquitectura/arquitectura-tecnologica.html`](docs/arquitectura/arquitectura-tecnologica.html) — visor interactivo con zoom y exportación SVG.

---

## Datos

- La base `ibr_management` es **preexistente** y sus nombres no se renombran: varias tablas y columnas están en español o con sufijo `ID`.
- La entidad C# usa nombres en inglés y el puente es su `IEntityTypeConfiguration`, con `ToTable("…")` y `HasColumnName("…")`. Ejemplo: `Employee` → tabla `Empleados`, `EmployeeId` → columna `EmployeeID`.
- El mapeo completo tabla ↔ entidad está en [AGENTS.md](AGENTS.md#base-de-datos-nombres-en-español).
- Las tablas puente `UserRoles`, `UserPortals` y `Cargos_Areas` son many-to-many puras: se configuran con `UsingEntity` y no tienen entidad CLR.
- Las migraciones historicas aplicadas viven en `db/migrations/historical/` (001-101, inmutables). Las futuras incrementales 102+ viven en `db/migrations/` y se registran en `dbo.SchemaMigrations`; ver `docs/database/LEEME.md`. La app no las ejecuta.

> **Orden de despliegue de un cambio de esquema:** ejecutar el script de `db/migrations/` **antes** de arrancar
> el build que cambia el modelo. Ejemplo: `db/migrations/historical/24_2026-11-22_bloque1_empleados_usuarios.sql` retira
> `Empleados.BukEmployeeID`, `Empleados.SourceHash` y, en `Usuarios`, `Email`, `AppRole` y
> `PasswordHash`; el modelo nuevo ya no envía esas columnas y `Usuarios.Email` era `NOT NULL`, así
> que el alta de usuarios fallaría si el script se aplica después.
>
> **3A/3B:** ejecutar `db/migrations/historical/27_2026-11-22_bloque3a_portals_code.sql` (crea `Portals.Code`; rellena los
> tres portales conocidos y asigna `portal-{id}` al resto para que **ninguno** quede sin código) y
> `db/migrations/historical/28_2026-11-22_bloque3b_log_impersonation.sql` (columnas de resolución/IP en
> `Log_Impersonation`) **antes** del build correspondiente. Sin `Portals.Code`, la app falla al
> consultar portales; sin las columnas de auditoría, el inicio de suplantación falla al insertar.

Toda entidad nueva necesita su `IEntityTypeConfiguration` en `src/Ibr.Infrastructure/Persistence/Configurations/` **y** su `DbSet` en `IbrDbContext`. El scaffold database-first usa `Name=ConnectionStrings:Default`, el proveedor `Microsoft.EntityFrameworkCore.SqlServer`, `IbrDbContext` y `--no-onconfiguring`.

---

## Seguridad

### Autenticación con Microsoft Entra ID (sin contraseña local)

**La única forma de entrar es Microsoft Entra ID** (OIDC, code flow + PKCE). El formulario ya no
pide contraseña y `Usuarios.PasswordHash` se retiró del esquema (bloque 1: ya no existe login local).
La tabla `Usuarios` conserva `ExternalProvider`, `ExternalSubject` (`{tid}:{oid}`) y
`AuthenticationSource` (`Local` | `EntraId` | `Both`), con índice único filtrado, y el correo
corporativo es único ([`db/migrations/historical/24_2026-11-22_bloque1_empleados_usuarios.sql`](db/migrations/historical/24_2026-11-22_bloque1_empleados_usuarios.sql)).

Flujo:

1. `/login` solo muestra **Iniciar sesión con Microsoft** → `/api/auth/microsoft`.
2. Entra ID devuelve el `id_token` a `/signin-microsoft`.
3. `AuthService.ResolveEntraUserAsync` busca la cuenta por `EmailCorporativo`; si existe y
   está activa, la vincula la primera vez y emite la cookie de la app.
4. Si el correo no está registrado, la cuenta está inactiva o el vínculo apunta a otra identidad,
   el ingreso se rechaza.

| Clave | Dónde | Qué controla |
|---|---|---|
| `Auth:CookieName` | `appsettings.json` | Nombre de la cookie (`__Host-ibr.auth`; en Development `ibr.auth.dev`) |
| `Auth:IdleMinutes` | `appsettings.json` | Cierre por inactividad (cookie deslizante) |
| `Auth:AbsoluteHours` | `appsettings.json` | Vida máxima de la sesión; la valida `ConfiguredCookieEvents` |
| `Auth:RevalidationMinutes` | `appsettings.json` | Cada cuánto se revalida que la cuenta siga activa |
| `Auth:EntraId:TenantId` | configuración | Directory (tenant) ID principal; su `tid` siempre se acepta |
| `Auth:EntraId:AdditionalTenants` | configuración | Directorios adicionales del mismo App registration multinquilino (array) |
| `Auth:EntraId:ClientId` | configuración | Application (client) ID |
| `Auth:EntraId:ClientSecret` | **User Secrets / Key Vault** | Secreto del cliente; nunca en el repo |
| `Auth:EntraId:PublicOrigin` | configuración | Opcional. Origen público (`https://host`) de respaldo para el Redirect URI cuando el proxy no reenvía `X-Forwarded-Host`. No se aplica cuando la petición entra por `localhost` (túnel apagado) ni cuando el host reenviado ya es el del túnel |

El `Redirect URI` registrado en Entra debe coincidir con `Auth:EntraId:CallbackPath`
(`/signin-microsoft`). No se necesita ningún permiso de Microsoft Graph: solo `openid profile email`.

#### Varios inquilinos (App registration multinquilino)

Un solo App registration marcado como **multinquilino** puede atender varios directorios. Se
declaran en `Auth:EntraId:TenantId` (principal) y `Auth:EntraId:AdditionalTenants` (los demás):

```powershell
dotnet user-secrets set "Auth:EntraId:AdditionalTenants:0" "b4116da4-0e7d-4a27-ad29-2bcdbf364c34" --project src/Ibr.Web/Ibr.Web.csproj
```

- Con más de un inquilino, `EntraOptions.Authority` pasa a
  `https://login.microsoftonline.com/organizations/v2.0`; la sesión sigue siendo una sola cookie y
  el botón de `/login` no cambia.
- `EntraIssuerValidator` exige que el emisor sea exactamente el de un inquilino permitido, y
  `EntraOidcEvents` vuelve a comprobar el claim `tid` antes de resolver la cuenta. Cualquier otro
  directorio termina en `wrong_tenant`.
- El App registration debe estar **aprovisionado (consentimiento de administrador) en cada
  directorio**. Si el segundo inquilino bloquea el consentimiento de usuario, un administrador debe
  abrir `https://login.microsoftonline.com/{tenant-id}/adminconsent?client_id={client-id}`.
- La cuenta se vincula una sola vez: `ExternalSubject` es `{tid}:{oid}` y no se reescribe. Un correo
  que ya entró por el inquilino A no puede entrar por el B con otro `oid`.


**Dev Tunnels / proxy:** la app llama `UseForwardedHeaders()` al inicio del pipeline y confía en
`X-Forwarded-For/Proto/Host`. Con el túnel apuntando a `http://localhost:5231`, el `redirect_uri`
se genera con el host público (`https://<túnel>/signin-microsoft`) y no con `localhost`.
`PublicOriginMiddleware` mantiene el mismo criterio: una visita por `localhost` se queda en
`localhost`, una visita por el túnel se queda en el túnel, y cualquier `Location` absoluto que
apunte a loopback se reescribe al host real de la petición. Si el proxy no reenvía el host, fija
el origen explícito (solo como respaldo):

```powershell
dotnet user-secrets set "Auth:EntraId:PublicOrigin" "https://xfrlz6gv-5231.brs.devtunnels.ms" --project src/Ibr.Web/Ibr.Web.csproj
```

Ese mismo valor sirve para producción (`https://portal.ibr.com.pe`). Debe estar registrado como
Redirect URI en el App registration.

### Modo Camaleón (suplantación para super admins)

`Usuarios.CanImpersonate` habilita ver el sistema como otro empleado **sin cerrar la sesión de
Microsoft**. Al aplicar:

- se agrega el claim `impersonated_employee_id` a la cookie (el `employee_id` real no se toca);
- `ClaimsPrincipal.GetCurrentEmployeeId()` devuelve el suplantado y es lo que usan los controladores
  de Matriz, Indicadores y Vacaciones;
- aparece una **barra naranja** con el nombre del empleado y "Volver a mi cuenta";
- cada inicio y fin queda en `Log_Impersonation` (UTC).

El esquema se aplica a mano con [`db/migrations/historical/10_2026-11-11_entra_impersonacion.sql`](db/migrations/historical/10_2026-11-11_entra_impersonacion.sql)
(columna `CanImpersonate` + tabla de auditoría). Para habilitar a una persona:

```sql
UPDATE Usuarios SET CanImpersonate = 1 WHERE EmailCorporativo = 'correo@ibr.com.pe';
```

### Quién puede entrar

- Los controladores exigen sesión por defecto (filtro global `AuthorizeFilter`); uno nuevo solo es anónimo si lleva `[AllowAnonymous]`.
- En Blazor el filtro no aplica: **toda página nueva necesita `@attribute [Authorize]`** salvo `/login` y `/not-found`.
- Solo entran cuentas ya registradas en `Usuarios` y activas: no hay auto-registro.

---

## Interfaz web

`src/Ibr.Web` sigue el estándar de [docs/estandares/ui-standards.md](docs/estandares/ui-standards.md): listados con `SchemaDataGrid`, alta/edición en el popup `SchemaForm.OpenAsync(...)` y páginas dentro de `PortalLayout`.

- Los portales (tarjeta del Dashboard + sidebar propio) y sus secciones **viven en la BD** (`Portals`, `PortalSections`, `UserPortals`) y se administran en Gestión Maestros.
- El menú de portales se cachea **5 minutos por usuario** (`IMemoryCache`); guardar o eliminar en Gestión Maestros invalida la caché. Si no hay caché, `GetPortalsAsync` es 100% `AsNoTracking` y proyecta solo los campos del menú.
- Las pantallas esperan **10 segundos por intento, con 2 intentos**, y recién entonces muestran un aviso con Reintentar; el `CommandTimeout` de 60 s queda para los jobs.
- Al arrancar, `StaleIntegrationRunsCleanup` calienta el modelo/conexión y `DatabaseWarmupService` precompila las consultas de portales (usuario inexistente, tope de 20 s); el pool mantiene `MinPoolSize=5` conexiones.
- `db/migrations/historical/14_2026-11-13_portals_indices.sql` agrega el índice de `UserPortals (UserID, PortalID)` solo si la tabla aún no tiene esa cobertura.
- Las tablas maestras se publican registrándolas en `src/Ibr.Infrastructure/Maestros/MaestrosCatalogRegistry.cs`; no se crean páginas por tabla.
- Solo Radzen como librería de componentes. Los estilos compartidos van en `wwwroot/css/ibr-theme.css` (prefijo `ibr-`).

---

## Integraciones

Ningún proveedor está cableado en el código. Cada integración es una fila de `IntegrationConnections` que define su `BaseUrl`, su `AuthType` y **el nombre de la clave** de su secreto (`SecretKey`); el valor vive siempre en la configuración. Se administran en **Gestión Maestros → Integraciones** (`/admin/conexiones` y `/admin/endpoints`), y `IntegrationRuns` guarda el historial.

### Cómo se ejecuta

| Disparador | Cómo |
|---|---|
| Programada | `IntegrationSchedulerService` revisa cada minuto el `CronExpression` y el `TimeZoneId` de cada endpoint habilitado |
| Manual | `POST /api/integrations/endpoints/{id}/run` (requiere sesión y que el endpoint tenga `AllowManualRun`) |
| Diagnóstico | `POST /api/integrations/connections/{id}/test` → `{ secretFound, httpStatus, ok, message }`, nunca el token. **Solo en Development**; en otro entorno responde `404` |

Sin cron, el endpoint solo corre a mano. Toda ejecución queda registrada en `IntegrationRuns`.

### Dónde va el secreto

```
Integrations:{Proveedor}:{Nombre}:Token
```

`{Nombre}` distingue dos conexiones del mismo proveedor (`Main`, `Qa`). En Azure Key Vault el separador `--` se traduce a `:`.

```powershell
dotnet user-secrets set "Integrations:Buk:Main:Token" "{token}" --project src/Ibr.Web/Ibr.Web.csproj
```

- Las conexiones OAuth 2.0 (`AuthType = OAuth2RefreshToken`, Google Drive y Gmail) resuelven sus secretos hermanos reemplazando el último segmento: `…:ClientId`, `…:ClientSecret`, `…:RefreshToken`. El `TokenEndpoint` es opcional (por defecto el de Google) y, al no ser secreto, puede ir en `appsettings.json`.
- Si la clave no tiene valor, la conexión **se guarda igual** y `/admin/conexiones` muestra la insignia «Secreto no configurado» con el nombre de la clave que falta.
- No hay pantalla para pegar un token: siempre sale de la configuración.

### `.env` (ya no se usa)

El archivo `.env` **ya no se lee**: la única fuente de un token es la configuración (User Secrets en desarrollo, Key Vault en producción). `BUK_BASE_URL` tampoco se lee: la URL base es una columna de la conexión.

> Un token nunca va —ni completo ni parcial— en logs, mensajes de error o repositorios. Se genera en Buk → Configuración → Accesos API.

### Azure Key Vault (producción)

Crea los secretos en el vault y habilita Managed Identity en la app con el rol **Key Vault Secrets User**:

- `ConnectionStrings--Default`
- `Auth--EntraId--ClientSecret` (secreto del App registration de Microsoft Entra ID)
- `Integrations--Buk--Main--Token` (una por conexión, con el nombre que use su `SecretKey`)

Después define en App Service la configuración **no secreta** `KeyVault__Uri` (`https://mi-vault.vault.azure.net/`). Al iniciar, la app autentica con `DefaultAzureCredential` y carga los secretos; no hace falta ninguna credencial en `appsettings*.json` ni en el código.

### Jobs de Buk

| Job | Qué hace |
|---|---|
| `employees` | Consulta `employees/active` y solo guarda empleados cuyo `current_job.company_id` sea `2` (IBR Perú). Upsert de áreas, cargos, relaciones y empleados; crea usuarios nuevos por correo. Un vínculo ausente acumula `MissingSyncs` y se inactiva a la tercera corrida (circuit breaker si faltan más del 5 %). Un `EmployeeID` nuevo de una persona ya presente inactiva el vínculo anterior (reconciliación por `PersonID`/documento, sin mover historial). Cada corrida queda en `SyncBukLog`. No toca `Companies` ni elimina registros locales. |
| `vacations` | Sincroniza periodos y solicitudes. |
| `companies` | Upsert de la tabla local `Companies`. |
| `vacation-definitions` | Catálogo de definiciones de vacaciones. |
| `vacation-employee` | Vacaciones de un colaborador; su Id de Buk va en `SettingsJson` (`{"employeeId": 1234}`). |

**Proveedor nuevo** = implementar `IIntegrationJob` (`Provider` + `Code`) y registrarlo en `AddInfrastructure`. El planificador y el runner no se tocan: resuelven el job por esos dos valores.

---

## Estructura del repositorio

```
ibr_management/
├─ src/
│  ├─ Ibr.Domain/          entidades POCO del negocio
│  ├─ Ibr.Application/     contratos, DTOs, políticas, PeruTime
│  ├─ Ibr.Infrastructure/  EF Core, servicios, integraciones, DI
│  ├─ Ibr.Api/             8 controladores (biblioteca)
│  └─ Ibr.Web/             host Blazor Server + Radzen
├─ tests/Ibr.Tests/        xUnit + SQLite en memoria + FixedClock
├─ docs/
|  |- estandares/            convenciones, UI y estructura del repo
|  |- modulos/               reglas funcionales por modulo
|  |- integraciones/         motor de conexiones
|  |- database/              auditoria y diccionario de datos
|  |- operaciones/           despliegue, portales y deuda
|  |- auditoria/             auditorias estructurales y de datos
|  |- historico/             documentos superados o cerrados
|  `- arquitectura/          diagramas C4, flujo tecnico y visor HTML
├─ db/migrations/                    scripts de esquema idempotentes con fecha
├─ tools/                  scripts de mantenimiento del repositorio
├─ AGENTS.md · CLAUDE.md   instrucciones para asistentes de IA
└─ Ibr.Management.slnx
```

---

## Documentación

| Documento | Para qué |
|---|---|
| [AGENTS.md](AGENTS.md) | Reglas de trabajo: nombres de BD, fechas, integraciones, UI. **Lectura obligatoria** antes de cambiar código. |
| [docs/README.md](docs/README.md) | Indice central de documentacion y fuentes oficiales por tema. |
| [docs/estandares/ui-standards.md](docs/estandares/ui-standards.md) | Componentes Radzen, `SchemaDataGrid`, `SchemaForm`, receta para portales nuevos. |
| [docs/estandares/estructura.md](docs/estandares/estructura.md) | Organización de carpetas y cómo se crea un portal nuevo. **Léelo antes de añadir una página.** |
| [docs/operaciones/despliegue.md](docs/operaciones/despliegue.md) | Manual de despliegue: Key Vault, variables de entorno, SSL, publicación y rollback. |
| [docs/database/02-diccionario-datos.md](docs/database/02-diccionario-datos.md) | Diccionario de datos oficial (el hist�rico vive en `docs/historico/`). Entidad C# ↔ tabla y columna reales de SQL Server. |
| [docs/arquitectura/README.md](docs/arquitectura/README.md) | Diagramas C4 (contexto, contenedores, componentes) en Mermaid. |
| [docs/arquitectura/arquitectura-tecnologica.html](docs/arquitectura/arquitectura-tecnologica.html) | Los mismos diagramas, interactivos. |
| [CLAUDE.md](CLAUDE.md) | Punto de entrada para asistentes: reexporta `AGENTS.md` y el estándar de UI. |

---

## Problemas frecuentes

| Síntoma | Causa probable | Qué hacer |
|---|---|---|
| `/health` devuelve `503` | La cadena de conexión no resuelve o SQL Server no responde | `dotnet user-secrets list --project src/Ibr.Web/Ibr.Web.csproj` y verifica la instancia |
| `/admin/conexiones` muestra «Secreto no configurado» | `SecretKey` apunta a una clave sin valor | Crea el secreto con el nombre exacto que indica la insignia |
| «Ya tiene una ejecución en curso» al lanzar un endpoint | Otra corrida quedó en `Running` (por ejemplo, tras un reinicio) | Espera a que termine. Si quedó huérfana, `StaleIntegrationRunsCleanup` la cierra **al arrancar** la app, marcándola como `Failed` |
| Timeouts de 30-35 s en consultas simples | Un cron (sincronización de Buk/vacaciones) mantenía una transacción larga y bloqueaba `Usuarios` o `Empleados` | La sincronización guarda por lotes de 100 y ya no abre una transacción global; revisa `IntegrationRuns` |
| El túnel redirige a una URL de `localhost` | El proxy no reenvía `X-Forwarded-Host` o `PublicOrigin` quedó con un valor viejo | `PublicOriginMiddleware` reescribe los `Location` absolutos a loopback; si persiste, revisa las cabeceras del túnel |
| Un endpoint no corre solo | La fila no tiene `CronExpression` | Añádelo en `/admin/endpoints` o ejecútalo a mano con `AllowManualRun` |
| «Falta la configuración de Microsoft Entra ID» al arrancar | No resuelven `Auth:EntraId:TenantId` / `ClientId` | Revisa User Secrets (`dotnet user-secrets list`) o las variables de App Service |
| «Tu cuenta de Microsoft no está registrada» | El correo del token no existe en `Usuarios` o está inactivo | Alta/activación en Gestión Maestros → Usuarios de la aplicación |
| `AADSTS50011` al volver de Microsoft | El Redirect URI no coincide con `Auth:EntraId:CallbackPath` | Registra `https://<host>/signin-microsoft` en el App registration |
| No aparece «Modo Camaleón» | `Usuarios.CanImpersonate` está en 0 | Ejecuta el `UPDATE` del script de impersonación |
| Un cambio de esquema no aparece | La app no aplica migraciones | Ejecuta el script de `db/migrations/` manualmente |

---

## Antes de entregar cambios

```powershell
dotnet build
dotnet test
```

Sin errores ni advertencias nuevas. No modifiques el esquema de la base de datos sin que se pida explícitamente.

## Fuentes de verdad
- Convenciones de codigo y UI: docs/estandares/convenciones.md
- Crear un portal paso a paso: docs/operaciones/portales.md
- Decisiones de arquitectura: docs/decisiones/
- Deuda conocida: docs/operaciones/deuda.md
- Diccionario de datos: docs/database/02-diccionario-datos.md
- Auditoria de estructura: docs/historico/auditoria-estructura.md


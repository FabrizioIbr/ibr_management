# 05 — Evidencias para auditoría

**Fecha de recolección:** 2026-12-15.  
**Método:** revisión estática del repositorio, consultas `SELECT` de solo lectura a Azure SQL (`sqldb-ibrmanagement`), consultas de solo lectura a Azure CLI/Azure REST y revisión de pruebas automatizadas existentes.  
**Reglas de manejo:** no se imprimieron valores de secretos, no se incluyeron datos personales (nombres, documentos, correos, IPs de personas) en este documento, no se ejecutaron escrituras/DDL/DML, no se enviaron correos, no se realizó pentesting activo ni pruebas destructivas.

> **Nota para el auditor:** la evidencia de configuración de Azure fue obtenida con el contexto de Azure CLI disponible en la fecha de corte. Las evidencias administradas por el equipo corporativo de Entra ID/Azure (MFA, Conditional Access, permisos de app registration, alertas, diagnóstico a nivel tenant) deben solicitarse formalmente y anexarse; se listan en la sección 7.

---

## 1. Evidencia de código por dominio

| Dominio | Evidencia verificada | Ubicación |
|---|---|---|
| Autenticación OIDC Entra | Challenge Microsoft, callback, `ResponseType=code`, `UsePkce=true`, `SaveTokens=false`, `GetClaimsFromUserInfoEndpoint=false`, scopes `openid profile email`, `IssuerValidator` | `src/Ibr.Web/Program.cs:178-209`; `src/Ibr.Application/Auth/EntraOptions.cs`; `src/Ibr.Web/Auth/EntraIssuerValidator.cs` |
| Resolución de usuario Entra | Validación de `tid`/`oid`/email, tenant permitido, búsqueda en `Usuarios` activo por email, vínculo inmutable `ExternalSubject`, cierre de suplantaciones abiertas | `src/Ibr.Web/Auth/EntraOidcEvents.cs:36-89`; `src/Ibr.Infrastructure/Auth/AuthService.cs:22-112` |
| Claims de sesión | `NameIdentifier=UserID`, email, nombre, `employee_id`, roles, `can_impersonate`, `external_subject` | `src/Ibr.Api/Auth/AuthPrincipalFactory.cs:15-38`; `src/Ibr.Application/Auth/AuthClaims.cs` |
| Cookies | `__Host-` en producción, `HttpOnly`, `SameSite=Lax`, `Path=/`, `Secure` en producción, idle 30 min, absolute 8 h, revalidación 5 min | `src/Ibr.Web/Program.cs:130-151`; `src/Ibr.Application/Auth/SecurityOptions.cs`; `src/Ibr.Web/appsettings.json` |
| Validación por petición | Caducidad absoluta, revalidación de cuenta activa, validación de sesión de suplantación, rechazo/sign-out | `src/Ibr.Web/Auth/ConfiguredCookieEvents.cs:22-89` |
| Usuario efectivo vs actor | Resolución de empleado efectivo (suplantado si aplica) y roles efectivos; actor separado para suplantación | `src/Ibr.Application/Auth/EffectiveUserContext.cs`; `src/Ibr.Infrastructure/Auth/CurrentUserAccessor.cs`; `src/Ibr.Web/Auth/EffectiveAuthorizationHandlers.cs` |
| Suplantación solo lectura | Filtro de API bloquea mutaciones salvo auth/impersonation; guard de servicio valida log y no solo claims; excepción Development desactivada por defecto | `src/Ibr.Web/Auth/ImpersonationReadOnlyFilter.cs`; `src/Ibr.Web/Auth/ImpersonationWriteGuard.cs`; `src/Ibr.Web/appsettings.Development.json`; `src/Ibr.Web/Components/Portal`/`Program.cs` |
| Ciclo de vida suplantación | Inicio con validaciones de permiso/empresa/objetivo, cierre atómico, renovaciones con tope, log con IP y motivo | `src/Ibr.Infrastructure/Auth/ImpersonationService.cs`; `src/Ibr.Api/Controllers/ImpersonationController.cs`; `src/Ibr.Domain/Entities/ImpersonationLog.cs` |
| Autorización por portal | `PortalAccessRequirement` con usuario efectivo; acceso por `UserPortals` o rol de `Portals.RoleID`; cache 5 min | `src/Ibr.Web/Auth/PortalAccessHandler.cs`; `src/Ibr.Infrastructure/Portals/PortalAccessService.cs`; `src/Ibr.Infrastructure/Portals/PortalService.cs:46-136` |
| Políticas globales | `FallbackPolicy` exige autenticación; políticas por portal/rol/escritura; filtro global `AuthorizeFilter` en controladores; prueba de arquitectura de políticas por acción | `src/Ibr.Web/Program.cs:96-103,229-275`; `tests/Ibr.Tests/Web/EndpointAuthorizationArchitectureTests.cs`; controladores `src/Ibr.Api/Controllers/*.cs` |
| Alcance jerárquico Vacaciones | `unrestricted:false` para usuario ordinario, scope por árbol, validación IBR para empleado objetivo, Admin/RRHH global | `src/Ibr.Api/Controllers/VacationTeamController.cs`; `VacationsController.cs`; `PlanificacionController.cs`; `src/Ibr.Infrastructure/Vacations/VacationTeamService.cs` |
| Consultas EF parametrizadas | Sin `FromSqlRaw`/SQL dinámico; único `ExecuteSqlRaw("SELECT 1")` constante | `src/Ibr.Api/Controllers/HealthController.cs`; búsqueda estática en `src` |
| Generación HTML/correo | Escape con `WebUtility.HtmlEncode` en asuntos/cuerpos revisados | `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertEmailBuilder.cs`; `.../Communication/PlanificacionEnvioDocumentBuilder.cs`; `src/Ibr.Application/External/Ceses/CesesInvitacionEmail.cs`; `src/Ibr.Api/Controllers/MailController.cs` |
| Redacción de headers sensibles | Registro de headers sensibles y configuración de redacción en `HttpClientFactory` de integraciones y Graph | `src/Ibr.Infrastructure/Integrations/SensitiveHeadersProvider.cs`; `src/Ibr.Infrastructure/DependencyInjection.cs:179-182`; `src/Ibr.Infrastructure/Mail/MailServiceCollectionExtensions.cs:30-33`; `tests/Ibr.Tests/SensitiveHeadersProviderTests.cs` |
| Redacción de correos en logs | `AuthService.Mask` enmascara correo en warning de login rechazado; Graph registra cantidad de destinatarios, no direcciones | `src/Ibr.Infrastructure/Auth/AuthService.cs:114-126`; `src/Ibr.Infrastructure/Mail/GraphMailService.cs:88-94` |
| Secretos fuera del repo | `appsettings` sin secretos; `.gitignore` ignora `.env`/pfx/publishsettings; escáner de `scripts/publish.ps1` busca secretos | `src/Ibr.Web/appsettings*.json`; `.gitignore`; `scripts/publish.ps1:360-395` |
| Portal externo | Token hash SHA-256, OTP PBKDF2 con salt y tiempos constantes, límite de intentos, cookie path `/externo`, rate limiter, logs de consulta con resultado | `src/Ibr.Infrastructure/External/Ceses/ExternalCesesAccessService.cs`; `src/Ibr.Web/External/Ceses/ExternalCesesEndpoints.cs`; `src/Ibr.Web/External/ExternalPortalAuth.cs`; `src/Ibr.Web/Program.cs:153-170,212-220` |
| Jobs y bitácoras | Scheduler como hosted service; ejecuciones en `IntegrationRuns`/`IntegrationFlowRuns`; limpieza de ejecuciones colgadas; endpoints con cron/AllowManualRun en BD | `src/Ibr.Web/Program.cs:80-89`; `src/Ibr.Infrastructure/Integrations/IntegrationRunner.cs`; `IntegrationFlowRunner.cs`; `src/Ibr.Web/Services/IntegrationSchedulerService.cs`; `db`/consulta productiva |
| Impedimentos confirmados | Trust total de `X-Forwarded-*`; `BaseUrl`/`SecretKey`/`TokenEndpoint` libres; `MaestrosService` sin rol; `Ceses`/`VacationMovements` sin filtro empresa; sin registro de logins/denegaciones/admin | Ver `04-hallazgos-y-vulnerabilidades.md` (H-01 a H-06) con archivos/líneas |

---

## 2. Evidencia de Azure (solo lectura)

### 2.1 App Service `app-ibrmanagement-prod`

| Propiedad | Valor observado |
|---|---|
| Estado / sistema | Running; Linux `DOTNETCORE\|10.0` |
| HTTPS | `httpsOnly=true` |
| TLS mínimo | `1.2` |
| Certificado cliente | `clientCertEnabled=false` |
| FTPS | `ftpsState=FtpsOnly` |
| Basic Auth publicación | SCM `allow=false`; FTP `allow=false` |
| Restricciones IP | `ipSecurityRestrictions` Allow all; `scmIpSecurityRestrictions` Allow all |
| Red pública | `publicNetworkAccess=Enabled` |
| Depuración remota | `remoteDebuggingEnabled=false` |
| WebSockets / HTTP2 | `webSocketsEnabled=false`; `http20Enabled=false` |
| Always On | `alwaysOn=true` |
| Health check path | no configurado (`null`) |
| Dominios | `ibr.pe`, `www.ibr.pe` y hostname `*.azurewebsites.net` |
| SSL | `ibr.pe` y `www.ibr.pe` con `SniEnabled` |
| Certificados | Válidos hasta 2027-06-10 (dos certificados: apex y www) |
| Identidad | SystemAssigned; `KeyVaultReferenceIdentity=SystemAssigned` |
| Rol Azure | `Key Vault Secrets User` sobre `kv-ibrmanagement-prod` (único rol observado para la identidad) |
| App settings | 23 settings; sin `ConnectionStrings__Default` ni `ClientSecret` en app settings; `ASPNETCORE_ENVIRONMENT=Production`; `KeyVault__Uri=https://kv-ibrmanagement-prod.vault.azure.net/`; `Auth__EntraId__PublicOrigin=https://ibr.pe`; agente App Insights `~3`; modo `Recommended` |

### 2.2 Azure SQL `sql-ibrmanagement-prod` / `sqldb-ibrmanagement`

| Propiedad | Valor observado |
|---|---|
| Autenticación | `azureAdOnlyAuthentication=true` (sin auth SQL) |
| TLS mínimo servidor | `1.2` |
| Administrador Azure AD | usuario humano (principal tipo User) — nombre omitido por privacidad |
| Red pública servidor | `publicNetworkAccess=Enabled`; `restrictOutboundNetworkAccess=Disabled` |
| Firewall | 17 reglas `/32`: 13 IPs de salida de App Service, 1 IP de oficina y 3 IPs históricas de cliente; no se observó regla `AllowAzureServices 0.0.0.0` |
| SKU/estado DB | `GP_S_Gen5_1` (GeneralPurpose, Gen5, 1 vCore); Online |
| TDE | `transparentDataEncryption/Current`: `state=Enabled`; consulta DMK: `encryption_state=3` (encrypted), AES, 256 bits; `sys.databases.is_encrypted=True` |
| Principal de aplicación | `app-ibrmanagement-prod` (EXTERNAL_USER) con `db_datareader` y `db_datawriter`; sin `db_owner` |
| Otros principals | `dbo` SQL_USER; `guest`, `INFORMATION_SCHEMA`, `sys` sin permisos de aplicación |
| Objetos de usuario | 101 tablas, 1 vista, 0 procedimientos, 0 triggers |
| Query Store | `is_query_store_on=True` |
| Backup PITR | `retentionDays=7`; `diffBackupIntervalInHours=12`; `earliestRestoreDate=2026-12-08` |
| LTR | weekly/monthly/yearly `PT0S` (sin retención de largo plazo) |
| Redundancia backup | `Local` (no geo) |
| Zona redundante | `zoneRedundant=false` |
| Auditoría SQL | `auditingSettings/default`: `state=Disabled`, `retentionDays=0`, `isAzureMonitorTargetEnabled=false` |
| Diagnostic settings SQL | `[]` |

### 2.3 Key Vault `kv-ibrmanagement-prod`

| Propiedad | Valor observado |
|---|---|
| SKU / ubicación | Standard / Chile Central |
| RBAC | `enableRbacAuthorization=true` |
| Soft delete / purge | `enableSoftDelete=true`; retención 90 días; `enablePurgeProtection=true` |
| Red | `publicNetworkAccess=Enabled`; `networkAcls.defaultAction=Allow`; `bypass=None`; sin reglas IP/VNet; sin private endpoint |
| RBAC del recurso | App Service: `Key Vault Secrets User`; una identidad humana con `Key Vault Data Access Administrator` y `Key Vault Secrets Officer` (nombre omitido) |
| Secretos (solo metadatos) | 8 secretos habilitados, sin fecha de expiración visible: `Auth--EntraId--ClientSecret`, `ConnectionStrings--Default`, `Integrations--Buk--Main--Token`, `Zoho--ClientSecret`, `Zoho--RefreshToken`, `Zoho--Inventory--ClientId`, `Zoho--Inventory--ClientSecret`, `Zoho--Inventory--RefreshToken`; creados entre 2026-11-27 y 2026-12-02 |
| Valores | **No consultados ni impresos** |

### 2.4 Application Insights / Log Analytics

| Propiedad | Valor observado |
|---|---|
| Recurso | `app-ibrmanagement-prod` (tipo `microsoft.insights/components`), Chile Central |
| Agente | App setting `ApplicationInsightsAgent_EXTENSION_VERSION=~3`, `XDT_MicrosoftApplicationInsights_Mode=Recommended` |
| Tipo / ingesta | `applicationType=web`; `ingestionMode=LogAnalytics` |
| Retención | 90 días |
| Workspace | Workspace de Log Analytics predeterminado de la suscripción en Chile Central |
| Sampling | no configurado (`null`) |
| SDK/eventos custom | No hay paquete `Microsoft.ApplicationInsights` ni código `TrackEvent`/`TrackPageView` en `src` |
| Diagnostic settings del recurso | `[]` |

### 2.5 Defender for Cloud y recursos de la suscripción/rg

| Elemento | Evidencia |
|---|---|
| Defender pricings | `AppServices`, `SqlServers`, `KeyVaults`, `StorageAccounts`, `VirtualMachines`, `SqlServerVirtualMachines`, `KubernetesService`, `ContainerRegistry`, `OpenSourceRelationalDatabases`, `CosmosDbs`, `Containers`, `Dns`, `Arm`, `Api`, `AI` en `Free`; `Discovery` y `FoundationalCspm` en `Standard` |
| Recursos en `rg-ibrmanagement-prod` | App Service, plan App Service, Azure SQL server + DB master/principal, Key Vault, Application Insights, action group Smart Detection, 2 certificados `ibr.pe`/`www.ibr.pe` |

---

## 3. Evidencia de base productiva y jobs (SELECT)

| Consulta / verificación | Resultado no sensible |
|---|---|
| `sys.database_principals` | App Service `app-ibrmanagement-prod` como `EXTERNAL_USER`; sin usuarios SQL de aplicación |
| `sys.database_role_members` | `db_datareader` y `db_datawriter` → `app-ibrmanagement-prod`; `db_owner` → `dbo` |
| `sys.dm_database_encryption_keys` / `sys.databases` | `encryption_state=3`, AES-256; base `is_encrypted=True` |
| `sys.tables` / `sys.views` / `sys.procedures` / `sys.triggers` | 101 tablas, 1 vista, 0 procedimientos, 0 triggers |
| `IntegrationConnections` | 2 conexiones activas: proveedor Buk (`ApiKeyHeader`, clave de secreto en Key Vault) y `Internal` (`None`); sin valores de secretos en BD |
| `IntegrationEndpoints` | 13 endpoints; cron/AllowManualRun/IsEnabled registrados; desglose en `02-arquitectura...` |
| `IntegrationRuns` agrupado | Cron Success 40; Flow Success 12 / PartialSuccess 8 / Failed 1; Manual Success 8 / PartialSuccess 1 / Failed 3 (evidencia de bitácora operativa) |
| Auditorías funcionales presentes | `Log_Impersonation` (222, 1 admin, 0 abiertas), `Planificacion_Conciliacion_Log` (27), `Remuneraciones_Historico_Auditoria` (455), `CesadoProcesoHistorial` (21), `PortalExternoConsultaLog` (15), `MPAV_Auditoria` (0), `Movimientos/Planes` con actor texto libre |
| Datos de usuarios (sin PII) | 865 cuentas activas, todas ligadas a empleado y con correo; 6 con identidad Entra vinculada; 419 empleados sin cuenta; 1 `CanImpersonate`; 4 asignaciones de rol; 24 asignaciones `UserPortals` |
| Logs/telemetría de autenticación | No se encontró tabla de logins, sesiones, intentos fallidos ni accesos denegados |

**Nota:** estas cifras son evidencia de inventario/estado; no reemplazan la revisión de datos personales por el responsable de protección de datos ni constituyen extracción de datos sensibles.

---

## 4. Evidencia de escaneo de secretos y dependencias

### 4.1 Secretos

| Verificación | Resultado |
|---|---|
| `src/Ibr.Web/appsettings.json` / `appsettings.Development.json` | Sin `ClientSecret`, contraseñas, tokens ni `ConnectionStrings:Default`; solo IDs públicos/configuración no secreta y `Database:UseAzureCliAccessToken=true` en Development |
| Archivos versionados tipo secreto | No hay `.pfx`, `.pem`, `.key`, `.p12`, `.snk`, `.cer`, `.crt`, `secrets.json`, `.env` en `git ls-files` |
| `.env` en historial | No se encontró `.env` en historial (`git log --all -- .env` vacío) |
| Escaneo de historial de patrones de alto riesgo | Solo referencias en documentación (ejemplos/instrucciones), scripts de escaneo y pruebas con placeholders/connection strings locales de test; no se identificaron secretos productivos literales |
| `.env.example` | Placeholders vacíos; no contiene secretos |
| Key Vault | Secretos productivos almacenados; valores no consultados; sin expiración visible |
| Logs de código | `GraphMailService` no registra secreto/token; comentarios y `SensitiveHeadersProvider` evitan log de `Authorization`/`auth_token`; excepciones de integración no incluyen valores de secretos; sí existen logs con PII documental (ver H-09) |

### 4.2 Dependencias y componentes

| Verificación | Resultado |
|---|---|
| `dotnet list src/Ibr.Web/Ibr.Web.csproj package --vulnerable --include-transitive` | Sin paquetes vulnerables reportados en los orígenes configurados a la fecha |
| Paquetes principales | .NET 10, EF Core SqlServer/Design 10.0.14, OpenIdConnect 10.0.14, Azure.Identity 1.21.0, Azure.Extensions.Configuration.Secrets 1.5.2, Radzen.Blazor 12.1.7, ClosedXML 0.105.1, SkiaSharp 4.151.2, Cronos 0.13.0, System.Security.Cryptography.Pkcs 10.0.13 |
| Front-end | Bootstrap 5.3.3 local en `wwwroot/lib`; JS propio en `wwwroot/js`; sin `package.json`/SCA JS; sin `eval`/`innerHTML` identificados; Google Fonts externo en `App.razor` y plantilla de correo |
| Pruebas/automatización existentes revisadas | `EndpointAuthorizationArchitectureTests`, `ImpersonationWriteGuardTests`, `SensitiveHeadersProviderTests`, `ConfiguredCookieEventsTests`, `ExternalPortalIsolationTests`, `ApiAuthorizationMatrixTests`, `DbContextConcurrencyTests` (revisadas estáticamente, no ejecutadas en esta fase) |

---

## 5. Evidencia de controles de seguridad de aplicación

| Verificación | Resultado |
|---|---|
| SQL dinámico | No se encontró `FromSqlRaw`, `FromSqlInterpolated`, `SqlQueryRaw`, `ExecuteSqlRaw` con datos de usuario, `SqlCommand` dinámico ni concatenación de SQL |
| XSS | No se encontró `Html.Raw`, `MarkupString`, `innerHTML`, `dangerouslySetInnerHTML`, `document.write` ni `eval`; Razor codifica y builders de correo/HTML revisados escapan |
| Carga de archivos | No se encontró `IFormFile` ni endpoint de carga; `ReadFormAsync` solo en endpoints públicos externos de OTP |
| CORS | No hay `AddCors`/`UseCors`; App Service `siteConfig.cors=null` |
| SSRF | Clientes externos usan URLs configuradas; hallazgo H-02 por configuración libre de conexiones/TokenEndpoint y tester |
| WebSockets/Blazor | `BlazorEndpointExtensions` marca `_blazor` como anónimo de transporte; autorización por página/componente; `ConfiguredCookieEvents` en peticiones HTTP; hallazgo H-08 de revocación de circuito |
| PDF | Generación con `SkiaSharp`; PDFs embebidos en base64 en HTML/DB y vista previa data URL; sin ejecución de HTML en PDF |
| Rate limiting | Solo `ExternalCeses` (30/min global); resto de endpoints sin limitación; hallazgo H-14 |
| Excepciones | `UseExceptionHandler("/Error")` en Producción; `Error.razor` genérico con Request ID; varios controladores devuelven `exception.Message` (H-16) |

---

## 6. Evidencia de configuración de Entra ID y Microsoft Graph (lo verificable desde el repo)

| Elemento | Evidencia |
|---|---|
| Autoridad/tenant | `EntraOptions` arma autoridad `{Instance}/{tenant}/v2.0` o `organizations` si hay más de un tenant permitido; `AdditionalTenants` configurado en App Service |
| Scopes login | `openid profile email`; sin llamadas Graph con token de usuario; `SaveTokens=false` |
| Validaciones | Emisor exacto contra cada tenant permitido (`EntraIssuerValidator`); doble verificación de `tid` en `OnTokenValidated`; email/oid/tid obligatorios |
| Mapeo de identidad | Búsqueda única por `EmailCorporativo` activo; rechazo si correo duplicado o vínculo `ExternalSubject` previo a otro sujeto; usuario debe existir en `Usuarios` |
| Multitenencia | `Auth__EntraId__AdditionalTenants__0` presente en App Service; confirmar que sea un tenant corporativo autorizado |
| Graph Mail | `MailOptionsFactory` toma `TENANT_ID`/`CLIENT_ID`/`CLIENT_SECRET` o `Mail:*`/`Auth:EntraId:*`; `GraphMailService` usa `client_credentials` y `https://graph.microsoft.com/.default`; no registra token/secreto; `SaveToSentItems=true`; remitente configurado en `appsettings` (buzón corporativo de gestión) |
| No verificable en repositorio | MFA/Conditional Access, permisos efectivos del App registration, consentimiento, redirect URIs registrados exactos, RBAC for Applications efectivo, expiración de secretos, sign-in logs, políticas de riesgo, restricciones de tenant/CA |

---

## 7. Evidencias pendientes de solicitar al equipo corporativo

| # | Evidencia solicitada | Responsable externo | Para qué |
|---:|---|---|---|
| 1 | Política y reporte de MFA/Conditional Access aplicada a la app y usuarios de iBr EKOS | Microsoft Entra / Seguridad corporativa | IAM-06, H-21 |
| 2 | Registro del App registration: redirect URIs, scopes, permisos API, consentimiento, propietarios, credenciales y fechas de expiración | Microsoft Entra | IAM-07, H-12, H-21 |
| 3 | Evidencia de RBAC for Applications / permiso `Mail.Send` restringido al buzón remitente | Microsoft Entra / Exchange | DAT-07, IAM-07 |
| 4 | Retención y exportación de sign-in logs de Entra ID | Microsoft Entra / SOC | H-05, AUD-01, AUD-02 |
| 5 | Reglas de alerta, action groups y diagnóstico a nivel suscripción/tenant | Azure/SOC | H-06, AUD-09 |
| 6 | Configuración de Defender for Cloud y excepciones aprobadas | Azure/Seguridad corporativa | H-06 |
| 7 | Política de backup/restauración y evidencia de prueba de restauración de Azure SQL | Azure/DBA | H-07 |
| 8 | Revisión de contrato/DPA y transferencias con Buk, Zoho y Microsoft Graph | Protección de datos/Legal | DAT-07 |
| 9 | Aprobación de retención y minimización de datos personales/logs | Responsable de Protección de Datos | DAT-01, DAT-05, H-15 |
| 10 | Confirmación de que `AdditionalTenants` y dominios de correo autorizados corresponden a entidades corporativas legítimas | Entra/Arquitectura | IAM-03, IAM-07 |

---

## 8. Trazabilidad de comandos ejecutados (sin valores sensibles)

- **Azure CLI / REST (solo lectura):** `az webapp show`, `az webapp config appsettings list` (solo nombres y flags no secretos), `az webapp config hostname list`, `az webapp config ssl list`, `az webapp identity show`, `az sql server show`, `az sql db show`, `az sql db str-policy show`, `az sql db ltr-policy show`, `az sql server firewall-rule list`, `az keyvault show`, `az keyvault secret list` (solo metadatos), `az role assignment list`, `az resource list`, `az resource show`, `az monitor diagnostic-settings list`, `az security pricing list`/REST de pricings, REST de TDE y SQL auditing, REST de basic publishing credentials SCM/FTP.
- **Azure SQL (SELECT):** consultas a `sys.database_principals`, `sys.database_role_members`, `sys.dm_database_encryption_keys`, `sys.databases`, `sys.tables`, `sys.views`, `sys.procedures`, `sys.triggers`, `sys.database_permissions`, `dbo.IntegrationConnections`, `dbo.IntegrationEndpoints`, `dbo.IntegrationRuns`.
- **Repositorio:** búsqueda estática de patrones de autorización, SQL, XSS, archivos, secretos, logs, dependencias y configuración; `git ls-files`, `git log --all` para archivos sensibles e historial; `dotnet list ... --vulnerable --include-transitive`.
- **No ejecutado:** pruebas activas contra producción, escrituras/DDL/DML, envío de correos, cambios de configuración Azure, lectura de valores de secretos, extracción de datos personales, pentesting, carga de archivos o ejecución de la aplicación contra producción.

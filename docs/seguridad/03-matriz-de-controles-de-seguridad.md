# 03 — Matriz de controles de seguridad

**Referencia:** OWASP ASVS 5.0 (enfoque por dominios) y recomendaciones oficiales de Microsoft Azure.  
**Fecha:** 2026-12-15.  
**Alcance:** código en `src/`, configuración de Azure en solo lectura, metadatos/consultas `SELECT` a `sqldb-ibrmanagement` y documentación del repositorio.

## Cómo leer esta matriz

| Estado | Significado en esta fase |
|---|---|
| **IMPLEMENTADO Y VERIFICADO** | Existe control y fue comprobado con evidencia directa de código, configuración read-only, consulta SQL de solo lectura o prueba automatizada existente. No implica pentesting. |
| **IMPLEMENTADO SIN VERIFICAR** | Existe implementación o configuración, pero la evidencia depende de un equipo externo (p. ej. Entra corporativo, Azure suscripción) o de una prueba no ejecutada en esta fase. |
| **PARCIAL** | El control existe en una parte del sistema, tiene brechas o depende de mecanismos compensatorios. |
| **NO IMPLEMENTADO** | No existe control o no hay evidencia de él. |
| **NO APLICA** | No corresponde al alcance o arquitectura actual. |

> **Nota ASVS:** esta matriz no declara cumplimiento de ningún capítulo ASVS 5.0; identifica el estado real y las brechas que deben cerrarse o evidenciarse. Los hallazgos asociados están en `04-hallazgos-y-vulnerabilidades.md`.

---

## 1. Arquitectura, gobernanza y superficie

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| ARQ-01 | Inventario de componentes y flujos actualizado | **PARCIAL** | `docs/seguridad/02-arquitectura-y-flujos-de-informacion.md`; código y Azure CLI | Documentación generada en esta fase; mantener inventario vivo y diagrama actualizado |
| ARQ-02 | Separación de funciones y mínimo privilegio de componentes | **PARCIAL** | Un solo proceso `Ibr.Web` con UI+API+jobs; identidad App Service solo `Key Vault Secrets User`; DB user datareader/datawriter | Escalar app escala todo; Jobs comparten identidad/proceso; integraciones con configuración libre |
| ARQ-03 | Superficie pública mínima y revisada | **PARCIAL** | `Program.cs`; control deladores; `ExternalCesesEndpoints.cs`; Azure App Service | App Service público sin restricciones de entrada; portal externo y hub Blazor anónimo a nivel transporte |
| ARQ-04 | Límites de confianza documentados | **PARCIAL** | `02-arquitectura...` | Depende de controles de red y Entra pendientes |
| ARQ-05 | Inventario de datos personales y clasificación | **PARCIAL** | `02-arquitectura...`; esquema BD | Falta validación formal del responsable de protección de datos y retención |

---

## 2. Identidad y autenticación (Entra ID, sesiones, cookies)

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| IAM-01 | Autenticación única con proveedor corporativo (Entra ID) | **IMPLEMENTADO Y VERIFICADO** | `AuthController.cs:18-37`; `Login.razor`; `Program.cs:178-209` | Solo hay challenge OIDC Microsoft; no existe endpoint de login con contraseña |
| IAM-02 | Flujo OIDC seguro (`code + PKCE`, state/nonce framework) | **IMPLEMENTADO Y VERIFICADO** | `Program.cs:184-185` (`ResponseType=code`, `UsePkce=true`) | Revisar configuración de cookies OIDC y redirect URIs en Entra corporativo |
| IAM-03 | Validación de emisor, tenant y `tid` | **IMPLEMENTADO Y VERIFICADO** | `EntraIssuerValidator.cs`; `EntraOidcEvents.cs:61-75`; `EntraOptions.cs` | Confirmar que `AdditionalTenants` solo contiene directorios corporativos autorizados |
| IAM-04 | Validación de audiencia y firma del token | **IMPLEMENTADO Y VERIFICADO** | Middleware OIDC estándar (`Program.cs:178-209`); `Authority`/`ClientId` configurados | La validación de audiencia usa valores por defecto del handler OIDC sobre `ClientId`; no se desactiva |
| IAM-05 | Scopes mínimos y no almacenamiento de tokens de usuario | **IMPLEMENTADO Y VERIFICADO** | `Program.cs:187-190`; `EntraOptions.Scopes = openid profile email` | No se llama a Graph con token de usuario |
| IAM-06 | MFA y Conditional Access | **IMPLEMENTADO SIN VERIFICAR** | Control externo en tenant Entra | La app no valida `amr`/`acrs`; depende de política corporativa. Solicitar evidencia a Entra |
| IAM-07 | Permisos de app registration (login y Graph Mail) | **IMPLEMENTADO SIN VERIFICAR** | `MailOptions.cs`; `GraphMailService.cs`; `docs/operaciones/despliegue.md` | Verificar `Mail.Send` restringido por RBAC for Applications al buzón remitente y consentimiento de scopes OIDC |
| IAM-08 | Cookie de sesión endurecida | **IMPLEMENTADO Y VERIFICADO** | `Program.cs:130-151`; `SecurityOptions.cs`; `appsettings.json` | Producción usa `__Host-`, `HttpOnly`, `Secure`, `SameSite=Lax`, `Path=/`; en Development se relaja cookie/Secure |
| IAM-09 | Expiración por inactividad y absoluta | **IMPLEMENTADO Y VERIFICADO** | `Program.cs:148-151`; `ConfiguredCookieEvents.cs:33-39`; `SecurityOptions.cs` | 30 min inactividad / 8 h absoluta; sliding expiration |
| IAM-10 | Revalidación de cuenta activa en cookie | **IMPLEMENTADO Y VERIFICADO** | `ConfiguredCookieEvents.cs:74-88`; `UserSessionValidator.cs` | Cachea resultado 5 min (`RevalidationMinutes`); desactivación no es instantánea |
| IAM-11 | Revocación efectiva de sesión abierta en Blazor Server | **PARCIAL** | `ConfiguredCookieEvents.cs`; `PortalLayout.razor`; `CurrentUserAccessor.cs`; `SecurityOptions.cs` | El circuito interactivo ya establecido no reejecuta por sí mismo la validación de cookie en cada acción; puede conservar capacidades hasta navegación/expiración. Requiere prueba local y diseño de revocación (H-08) |
| IAM-12 | Cierre de sesión completo | **PARCIAL** | `AuthController.cs:30-37`; `UserMenu.razor:135-140`; `auth.js:37` | Cierra cookie de app; no revoca token/sesión en Entra ni invalida circuitos activos; logout sin antiforgery |
| IAM-13 | Desactivación de cuentas corta acceso | **PARCIAL** | `AuthService.cs:44`; `PortalAccessService.cs:24`; `ConfiguredCookieEvents.cs` | Nuevos logins y validación HTTP quedan bloqueados; circuitos abiertos pueden persistir (H-08) |
| IAM-14 | Autenticación alternativa/local | **NO APLICA** | No hay ruta de contraseña; `AuthController`/`Login.razor`; `Usuarios` sin PasswordHash | Existe código legado no usado (`PasswordPolicy`, `LoginAttemptGuard`) y valores `AuthenticationSource='Local'` históricos; retirar/limpiar (H-19) |
| IAM-15 | Bloqueo/limitación de intentos de autenticación | **NO IMPLEMENTADO** | `ILoginAttemptGuard`/`LoginAttemptGuard` registrados pero sin call sites; OIDC delega en Entra | Depende de Entra; no hay rate limiting en `/api/auth/microsoft`; no hay registro de fallos en app |
| IAM-16 | Protección de sesión externa de ceses | **IMPLEMENTADO Y VERIFICADO** | `ExternalCesesEndpoints.cs:63-73`; `ExternalCesesAccessService.cs`; `Program.cs:153-170` | Cookie `ExternalPortalCookies`, path `/externo`, 30 min sin sliding; OTP PBKDF2, máx. 5 intentos, expiración; token hash SHA-256 |
| IAM-17 | Identificación del usuario autenticado y separación actor/efectivo | **IMPLEMENTADO Y VERIFICADO** | `AuthPrincipalFactory.cs:15-38`; `CurrentUserExtensions.cs`; `EffectiveUserContext.cs`; `CurrentUserAccessor.cs` | Claims consistentes; bajo suplantación se distingue actor/efectivo |

---

## 3. Autorización y segregación de información

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| AUT-01 | Denegación por defecto en endpoints | **IMPLEMENTADO Y VERIFICADO** | `Program.cs:96-103,229-235`; `EndpointAuthorizationArchitectureTests.cs` | Filtro global `AuthorizeFilter`, `FallbackPolicy` authenticated; prueba exige política/rol explícito por acción |
| AUT-02 | Política explícita por endpoint/controlador | **IMPLEMENTADO Y VERIFICADO** | `Program.cs:229-275`; controladores en `src/Ibr.Api/Controllers`; prueba de arquitectura | Revisión estática confirmó políticas en todos los controladores |
| AUT-03 | Permisos por portal resueltos en servidor | **IMPLEMENTADO Y VERIFICADO** | `PortalAccessHandler.cs`; `PortalAccessService.cs`; `PortalService.cs:46-136`; `PortalConfiguration.cs` | Acceso por `UserPortals` o rol de `Portals.RoleID`; no se confía en UI |
| AUT-04 | Roles administrativos verificados en servidor | **PARCIAL** | `EffectiveAuthorizationHandlers.cs`; `Program.cs:252-274`; `MaestrosService.cs:75-110`; `MasterData.razor:98`; `IntegrationConnections.razor` | Varias acciones administrativas Blazor invocan servicios directamente y no exigen `EffectiveStaff`/`IntegrationsAdmin` en el servicio, solo acceso al portal GM (H-03) |
| AUT-05 | Alcance jerárquico en Vacaciones/Planificación | **IMPLEMENTADO Y VERIFICADO** | `VacationTeamController.cs`; `VacationsController.cs`; `PlanificacionController.cs`; `VacationTeamService.cs` | Usuario ordinario limitado a su árbol; Admin/RRHH con alcance global; valida empleado IBR |
| AUT-06 | Separación entre empresas | **PARCIAL** | `RemuneracionesController.cs:44,58`; `VacationLedgerAuditController.cs:26-27`; `VacationsController.cs:70-86`; `CesesController.cs`; `VacationMovementsController.cs` | Varios endpoints de Ceses y Movimientos no validan `CompanyID=2`; servicios cargan por ID; posible IDOR/BOLA cross-company (H-04) |
| AUT-07 | Prevención de escalamiento horizontal/vertical | **PARCIAL** | Ver AUT-04 y AUT-06 | Control base por portal/rol existe; brechas en acciones directas Blazor y objetos por ID |
| AUT-08 | Manipulación de identificadores de colaboradores | **PARCIAL** | `VacationsController.IsInScopeAsync`; `VacationTeamController`; `VacationMovementsController` (sin scope); `CesesController` | Vacaciones y Planificación validan scope; Movimientos y varias acciones de Ceses no validan empresa; `CesesController.Update` guarda antes de responder 404 por empresa |
| AUT-09 | Acceso directo a API sin pasar por UI | **PARCIAL** | Políticas por controlador + cookies; pruebas de autorización existentes | Endpoints directos exigen sesión/portal; no hay antiforgery en todas las mutaciones; los servicios Blazor directos no pasan por la capa API |
| AUT-10 | Acceso a PDFs, vistas previas y documentos | **PARCIAL** | PDFs generados en memoria/`data:` base64; `VacationAlertPdfPayloadCodec`; `PlanificacionEnvioService`; `Vacaciones_Notificaciones.CuerpoHtml` | Depende de autorización de la página/servicio; datos embebidos en BD/HTML y data URL; no hay endpoint de descarga independiente; validar retención y exposición en DOM |
| AUT-11 | Suplantación de solo lectura | **IMPLEMENTADO Y VERIFICADO** | `ImpersonationWriteGuard.cs`; `ImpersonationReadOnlyFilter.cs`; `ImpersonationService.cs`; pruebas `ImpersonationWriteGuardTests` | Guard bloquea escrituras en servicios y filtro bloquea mutaciones `/api`; excepción Development desactivada por defecto (`AllowImpersonationWritesForDevelopment=false`) |
| AUT-12 | Auditoría de suplantación | **IMPLEMENTADO Y VERIFICADO** | `Log_Impersonation` (222 filas productivas, 1 admin, 0 abiertas); `ImpersonationService.cs`; `ImpersonationController.cs` | Inicio/fin/renovaciones/IP/motivo; no duplicar tabla; falta vínculo explícito con acciones funcionales reales/efectivas |
| AUT-13 | Restricción de suplantación a usuarios autorizados | **PARCIAL** | `ImpersonationService.cs:37-40,64-75`; `Usuarios.CanImpersonate` (1 en producción) | Requiere `CanImpersonate`; no prohíbe suplantar cuentas con roles admin salvo `CanImpersonate`; deuda documentada sobre separación de permisos/QA (`docs/operaciones/deuda.md`) |
| AUT-14 | Autorización de administración de usuarios/roles/portales | **PARCIAL** | `PortalPolicies`; `PortalManagement.razor`; `MaestrosService.cs` | Portal 2 asignado por rol `System_Admin` (1 usuario en producción), pero asignación directa `UserPortals` permitiría administrar sin rol efectivo verificado en servicio (H-03) |
| AUT-15 | Autorización de integraciones y correo de prueba | **PARCIAL** | `IntegrationsController.cs:20`; `MailController.cs:15`; `MasterData.razor`/`IntegrationConnections.razor` | API exige `IntegrationsAdmin`; UI Blazor de conexiones/ejecución manual no aplica esa política en todos los casos (solo `cache-refresh` la verifica) |
| AUT-16 | Separación de lectura/escritura en Remuneraciones | **IMPLEMENTADO Y VERIFICADO** | Políticas `RemuneracionesRead`/`Write`/`Admin`; controladores | Escrituras con políticas distintas; guard de suplantación en servicios |

---

## 4. Seguridad de aplicación

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| APP-01 | Prevención de SQL Injection | **IMPLEMENTADO Y VERIFICADO** | Revisión estática: EF Core LINQ parametrizado; no `FromSqlRaw`/SQL dinámico; único `ExecuteSqlRaw("SELECT 1")` constante en `HealthController.cs` | Mantener prohibición de SQL dinámico; no se encontraron consultas concatenadas |
| APP-02 | Prevención de XSS almacenado/reflejado | **IMPLEMENTADO Y VERIFICADO** | Razor codifica por defecto; sin `Html.Raw`/`MarkupString`/`innerHTML`; correos usan `WebUtility.HtmlEncode` (`VacationAlertEmailBuilder.cs`, `PlanificacionEnvioDocumentBuilder.cs`, `CesesInvitacionEmail.cs`) | Revisar futuros componentes/JS; no se encontró sink XSS en el alcance |
| APP-03 | Protección CSRF en operaciones mutantes | **PARCIAL** | `ValidateAntiforgeryHeaderAttribute.cs`; `ImpersonationController` POST; `AuthController.Logout` `[IgnoreAntiforgeryToken]`; formularios externos con `<AntiforgeryToken />` | APIs mutantes de Ceses/Remuneraciones/Vacaciones/Integraciones/Mail/Config no validan antiforgery explícito; mitigado por cookie `SameSite=Lax` (H-13) |
| APP-04 | Prevención IDOR / Broken Access Control | **PARCIAL** | Ver AUT-06/AUT-08; `RemuneracionesController`, `VacationLedgerAuditController`, `VacationsController`; `CesesController`, `VacationMovementsController` | Brechas confirmadas en Ceses/Movimientos; resto con validaciones de scope/empresa |
| APP-05 | Prevención SSRF | **NO IMPLEMENTADO / PARCIAL** | `IntegrationClientFactory.cs`; `ConnectionSecretResolver.cs`; `IntegrationAuthenticators.cs`; `IntegrationConnectionTester.cs` | `BaseUrl`, `SecretKey` y `TokenEndpoint` configurables sin allowlist; conexión de prueba ejecuta GET saliente; sin restricción de egress (H-02) |
| APP-06 | Validación de entradas | **PARCIAL** | Validaciones manuales en servicios y controladores; límites de longitud en casos concretos; sin anotaciones/validadores globales | Revisión estática no encontró inyecciones; añadir validación consistente y límites en DTOs para reducir errores/abuso |
| APP-07 | Carga de archivos | **NO APLICA** | No se encontraron `IFormFile` ni endpoints de carga | Si se incorpora la funcionalidad, exigir controles de tipo/tamaño/antivirus/almacenamiento |
| APP-08 | Generación de HTML y PDF segura | **PARCIAL** | `SkiaSharp` para PDF; HTML escapado en correos/documentos; `data:` URL para vista previa/download | PDFs y HTML pueden contener datos personales/remunerativos; validar retención y acceso a notificaciones/almacenamiento |
| APP-09 | Manejo de excepciones y no exposición de trazas | **PARCIAL** | `Program.cs:285-289`; `Error.razor`; controladores con `exception.Message` en `BadRequest/Problem` | El error handler de producción es genérico, pero algunos controladores devuelven mensajes internos de dominio/Graph (H-16) |
| APP-10 | CORS seguro | **IMPLEMENTADO Y VERIFICADO** | No hay `AddCors`/`UseCors`; Azure `siteConfig.cors=null` | Política same-origin por defecto; no se requiere CORS para la arquitectura actual |
| APP-11 | Cabeceras de seguridad HTTP | **PARCIAL** | `Program.cs:284-299` (`HSTS` solo no-Development, `UseHttpsRedirection`); sin middleware CSP/XFO/Referrer-Policy/Permissions-Policy | Falta endurecimiento de cabeceras (H-10); HSTS no aplica en Development |
| APP-12 | Rate limiting y abuso de endpoints | **PARCIAL** | `Program.cs:212-220` (`ExternalCeses` fixed window 30/min); `ExternalCesesEndpoints.cs` | Solo portal externo; limitador global sin partición por IP; sin límites para login/API/health (H-14) |
| APP-13 | Seguridad de WebSockets y circuitos Blazor | **PARCIAL** | `BlazorEndpointExtensions.cs`; `Program.cs:306-314`; `ConfiguredCookieEvents.cs`; `PortalLayout.razor` | Hub `_blazor` anónimo a nivel transporte con autorización por página/componente; no hay revocación de circuito ya abierto; App Service con WebSockets deshabilitado (H-08/H-20) |
| APP-14 | Dependencias y componentes vulnerables | **PARCIAL** | `dotnet list src/Ibr.Web/Ibr.Web.csproj package --vulnerable --include-transitive`: sin vulnerabilidades reportadas; Bootstrap 5.3.3 local; `wwwroot/lib` y JS propios | Sin SCA de JS ni inventario formal de componentes; fuentes externas Google Fonts en App/email (H-18); repetir escaneo periódicamente |
| APP-15 | Secretos no incluidos en código/appsettings/historial | **IMPLEMENTADO Y VERIFICADO** | `appsettings*.json` sin secretos; `.gitignore` excluye `.env`/pfx/etc.; escaneo de árbol/historial no encontró secretos literales fuera de docs/tests; `scripts/publish.ps1` incluye escáner | No se hallaron secretos reales; no se debe bajar la guardia; revisar resultados de escaneo en cada release |
| APP-16 | Redacción de headers sensibles en logs HTTP | **IMPLEMENTADO Y VERIFICADO** | `SensitiveHeadersProvider.cs`; `DependencyInjection.cs:179-182`; `MailServiceCollectionExtensions.cs:30-33`; `SensitiveHeadersProviderTests` | Redacta `Authorization`/headers registrados; revisar futuros clientes HTTP |

---

## 5. Credenciales, secretos y criptografía

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| SEC-01 | Almacenamiento de secretos en Key Vault/entorno/User Secrets | **IMPLEMENTADO Y VERIFICADO** | `Program.cs:62-66`; `KeyVault__Uri`; `appsettings`; Azure Key Vault `kv-ibrmanagement-prod` | Secretos productivos en Key Vault; appsettings solo contiene IDs no secretos y configuración |
| SEC-02 | Managed Identity para acceso a Key Vault | **IMPLEMENTADO Y VERIFICADO** | App Service SystemAssigned + rol `Key Vault Secrets User` sobre Key Vault | Correcto; evitar credenciales de servicio adicionales |
| SEC-03 | RBAC de Key Vault y protección de borrado | **IMPLEMENTADO Y VERIFICADO** | `enableRbacAuthorization=true`; `enableSoftDelete=true` (90 días); `enablePurgeProtection=true` | Usuarios con roles `Key Vault Data Access Administrator`/`Secrets Officer` son humanos; revisar mínimo privilegio y MFA/CA |
| SEC-04 | Rotación y vencimiento de secretos | **NO IMPLEMENTADO / PARCIAL** | `az keyvault secret list`: secretos habilitados sin fecha de expiración visible; creados entre nov-dic 2026 | Definir periodicidad y automatización de rotación; no hay evidencia de rotación (H-12) |
| SEC-05 | Cifrado en tránsito | **IMPLEMENTADO Y VERIFICADO** | App Service HTTPS/TLS 1.2; SQL TLS 1.2; clientes externos HTTPS; `Azure.Identity` | Verificar TLS en proveedores externos y correo corporativo |
| SEC-06 | Cifrado en reposo | **IMPLEMENTADO Y VERIFICADO** | Azure SQL TDE `Enabled` y DMK AES-256; Key Vault estándar; discos gestionados Azure | Confirmar cifrado de respaldos/Log Analytics/correo con Azure/corporativo |
| SEC-07 | Credenciales de SQL | **IMPLEMENTADO Y VERIFICADO** | Azure SQL `azureAdOnlyAuthentication=true`; principal de app `app-ibrmanagement-prod` con `db_datareader`/`db_datawriter` (sin db_owner) | La app usa identidad administrada/AD; no hay SQL auth habilitada |
| SEC-08 | Gestión de secretos de integraciones | **PARCIAL** | `ConnectionSecretResolver.cs`; `IntegrationConnections.SecretKey`; Key Vault | Los valores viven en Key Vault, pero el nombre de la clave es editable y resoluble para cualquier ruta de configuración; falta allowlist (H-02) |

---

## 6. Seguridad de Azure e infraestructura

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| AZ-01 | HTTPS obligatorio | **IMPLEMENTADO Y VERIFICADO** | App Service `httpsOnly=true`; `Program.cs:294`; HSTS no-Development | Correcto |
| AZ-02 | Versión mínima TLS | **IMPLEMENTADO Y VERIFICADO** | App Service `minTlsVersion=1.2`; SQL `minimalTlsVersion=1.2` | Considerar TLS 1.3 donde el servicio lo permita; documentar excepciones |
| AZ-03 | Certificados y dominios | **IMPLEMENTADO Y VERIFICADO** | Hostnames `ibr.pe`, `www.ibr.pe` con `SniEnabled`; certificados expiran 2027-06-10; App Service hostname por defecto | Monitorear renovación y retirar/limitar acceso al hostname `azurewebsites.net` si no es necesario |
| AZ-04 | Acceso público y restricciones de red | **PARCIAL / NO IMPLEMENTADO** | App Service `publicNetworkAccess=Enabled`; `ipSecurityRestrictions` Allow all; Key Vault `defaultAction=Allow`; sin private endpoints | Evaluar App Service access restrictions/WAF/Front Door/Private Endpoint; restringir SCM y Key Vault según política |
| AZ-05 | Firewall de Azure SQL | **PARCIAL** | Reglas individuales `/32` (IPs App Service + IPs oficina/cliente); sin regla `AllowAzureServices 0.0.0.0` observada | Reducir reglas históricas de cliente; preferir Private Endpoint/VNet; revisar periódicamente |
| AZ-06 | Identidades administradas | **IMPLEMENTADO Y VERIFICADO** | App Service SystemAssigned; SQL server SystemAssigned; Key Vault RBAC para app | No se observaron asignaciones excesivas de Azure RBAC para la app |
| AZ-07 | Permisos RBAC de Azure | **PARCIAL** | Role assignments consultados: app solo `Key Vault Secrets User`; humanos con roles de KV | Revisar accesos de humanos/operadores de suscripción y aplicar PIM/Just-in-time si corporativo lo exige |
| AZ-08 | Autenticación de despliegue FTP/SCM | **PARCIAL** | Basic Auth SCM=false, FTP=false; `ftpsState=FtpsOnly`; `scmIpSecurityRestrictions` Allow all | Deshabilitar FTP si no se usa (`Disabled`); restringir SCM por red/Entra; no se verificó si hay credenciales de publicación heredadas |
| AZ-09 | Configuración de diagnóstico y centralización de logs | **NO IMPLEMENTADO** | `az monitor diagnostic-settings list`: vacío para App Service, SQL, Key Vault y AI component | Activar diagnostic settings a Log Analytics/SIEM y retención definida (H-06) |
| AZ-10 | Azure SQL Auditing | **NO IMPLEMENTADO** | `az rest .../auditingSettings/default`: `state=Disabled`, `retentionDays=0`, Azure Monitor target false | Activar auditoría SQL y envío a Log Analytics/Storage con retención (H-06) |
| AZ-11 | Microsoft Defender for Cloud | **NO IMPLEMENTADO / PARCIAL** | `pricings`: AppServices, SqlServers, KeyVaults, StorageAccounts, etc. en `Free`; `Discovery`/`FoundationalCspm` en Standard | Evaluar activar planes relevantes (App Service, SQL, Key Vault, Storage) y alertas (H-06) |
| AZ-12 | Cifrado de datos en reposo | **IMPLEMENTADO Y VERIFICADO** | Azure SQL TDE Enabled/AES-256; DMK encryption_state=3; `is_encrypted=True` | Confirmar cifrado de respaldos, snapshots y Log Analytics |
| AZ-13 | Respaldos, retención y restauración | **PARCIAL** | PITR `retentionDays=7`, `diffBackupIntervalInHours=12`; LTR weekly/monthly/yearly `PT0S`; backup redundancy `Local`; `zoneRedundant=false`; `earliestRestoreDate` 2026-12-08 | Sin LTR ni geo-redundancia; no hay evidencia de prueba de restauración (H-07) |
| AZ-14 | Application Insights | **PARCIAL** | Recurso `app-ibrmanagement-prod`; agente `~3`; ingesta LogAnalytics; retención 90 días; sin SDK/eventos custom | Útil para diagnóstico técnico; no usar como analítica de negocio; revisar scrubbing de PII y costos; sin diagnostic settings asociados |
| AZ-15 | Alertas de seguridad | **NO IMPLEMENTADO / SIN VERIFICAR** | Existe action group “Application Insights Smart Detection”; no se consultaron reglas de alerta específicas | Definir alertas de seguridad/operación y evidenciarlas |

---

## 7. Protección de datos personales y minimización

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| DAT-01 | Inventario de datos personales/laborales/remunerativos | **PARCIAL** | `02-arquitectura...`; tablas del esquema | Requiere validación del responsable corporativo de protección de datos |
| DAT-02 | Acceso según necesidad funcional | **PARCIAL** | Políticas por portal/rol; alcance jerárquico en Vacaciones; brechas en Ceses/Movimientos y Gestión Maestros | Corregir H-03/H-04 y revisar asignaciones reales de portales |
| DAT-03 | Minimización de datos en logs y telemetría | **PARCIAL / NO IMPLEMENTADO** | `ZohoKardexSyncService.cs:106` y `ZohoTrasladoSyncService.cs:116` registran documento; `BukJobs.cs:114` incluye documentos en notas de `IntegrationRuns`; `CesesController` query `documento`; token externo en URL; App Insights sin scrubbing | Redactar documento/PII, evitar query strings sensibles, configurar telemetry initializer/retention (H-09) |
| DAT-04 | Exposición en exportaciones y PDFs | **PARCIAL** | `VacationBalances.razor:684-710` CSV con nombre/correo; PDFs base64; correos Graph con PDFs | Controlar autorización y trazabilidad de exportaciones; neutralizar CSV; validar finalidad con protección de datos (H-17) |
| DAT-05 | Retención y eliminación | **NO IMPLEMENTADO / PARCIAL** | Sin política/job de limpieza para logs/auditorías/notificaciones; backups PITR 7 días; accesos externos expiran; `StaleIntegrationRunsCleanup` solo ejecuciones colgadas | Definir retención por tipo de dato/log y respaldo; documentar y automatizar (H-15) |
| DAT-06 | Cifrado en tránsito y almacenamiento | **IMPLEMENTADO Y VERIFICADO** | HTTPS/TLS 1.2, SQL TDE AES-256, Key Vault | Validar correo corporativo, Log Analytics y respaldos |
| DAT-07 | Integraciones externas y transferencias | **PARCIAL** | Buk/Zoho/Graph; contratos y RBAC corporativos no revisados | Solicitar a protección de datos/legal evaluación de proveedores y transferencias |
| DAT-08 | Riesgos de exposición por correo | **PARCIAL** | `GraphMailService.SaveToSentItems=true`; PDFs/HTML con datos laborales; enlaces externos Google Fonts en HTML de correo | Validar destinatarios/dominios, RBAC del buzón, retención de Sent Items y minimización de adjuntos |

---

## 8. Auditoría, trazabilidad y respuesta a incidentes

| ID | Control | Estado | Evidencia | Brecha / observación |
|---|---|---|---|---|
| AUD-01 | Registro de accesos al sistema (login exitoso) | **NO IMPLEMENTADO** | `EntraOidcEvents.cs`; `AuthService.cs`; no hay tabla de sesiones/logins | No se puede saber quién ingresó, cuándo ni cuántas veces desde la app; App Insights no es fuente autoritativa |
| AUD-02 | Registro de errores/denegaciones de autenticación | **NO IMPLEMENTADO / PARCIAL** | `AuthService.cs` logs de consola con correo enmascarado; `LoginAttemptGuard` sin uso; sin persistencia | No hay evidencia persistente de intentos fallidos/denegados en app; depende de Entra |
| AUD-03 | Registro de accesos denegados a recursos | **NO IMPLEMENTADO** | Controladores/`PortalLayout` no registran denegaciones | No se puede investigar intentos de acceso no autorizado desde la app |
| AUD-04 | Auditoría de operaciones funcionales | **PARCIAL** | Tablas funcionales listadas en `04-hallazgos`; actores en texto libre; Sin auditoría en Maestros/conexiones/roles/usuarios | No hay auditoría transversal; actores no siempre vinculados a `UserID`/empleado real |
| AUD-05 | Auditoría de actividad administrativa | **NO IMPLEMENTADO / PARCIAL** | `MaestrosService.cs:75-110` no registra cambios ni actor; `AutomationAdminService`/`FlowAutomationAdminService` sin auditoría de cambios | Crítico para investigar cambios de usuarios, roles, portales, conexiones y automatizaciones |
| AUD-06 | Auditoría de suplantación | **IMPLEMENTADO Y VERIFICADO** | `Log_Impersonation` (222 filas, 1 admin, 0 abiertas; vida completa) | Sólida; no duplicar; falta vínculo con operaciones funcionales reales/efectivas |
| AUD-07 | Auditoría de ejecuciones automáticas | **IMPLEMENTADO Y VERIFICADO** | `IntegrationRuns`/`IntegrationFlowRuns` con trigger, estado y usuario disparador; `SyncBukLog`, `ZohoSyncLog` | Cobertura de jobs de integración; no cubre cambios administrativos ni accesos |
| AUD-08 | Posibilidad de reconstruir “quién accedió / quién modificó / cuándo / si fue suplantación” | **PARCIAL** | `Log_Impersonation`; auditorías funcionales; falta login/navegación/accesos denegados/administrativos | Respuesta: parcial. Operaciones auditadas sí tienen datos; accesos y cambios administrativos no; actores en texto libre |
| AUD-09 | Detección/alertamiento de incidentes | **NO IMPLEMENTADO / SIN VERIFICAR** | Sin diagnostic settings; Defender Free; no se consultaron reglas de alerta | Requiere centralización, alertas y procedimiento de respuesta |
| AUD-10 | Separación entre auditoría funcional y analítica de adopción | **PARCIAL** | Tablas funcionales tienen semántica de negocio; no hay analítica de adopción | No usar tablas funcionales como métrica de uso; definir diseño de analítica separado sin duplicar auditorías |

---

## 9. Resumen de estados por dominio

| Dominio | Implementado y verificado | Implementado sin verificar | Parcial | No implementado | No aplica |
|---|---:|---:|---:|---:|---:|
| Arquitectura | 0 | 0 | 4 | 0 | 0 |
| Identidad/autenticación | 11 | 2 | 3 | 1 | 1 |
| Autorización | 8 | 0 | 7 | 0 | 0 |
| Seguridad de aplicación | 5 | 0 | 8 | 1 | 1 |
| Secretos/criptografía | 6 | 0 | 2 | 0 | 0 |
| Azure/infraestructura | 8 | 0 | 5 | 3 | 0 |
| Protección de datos | 2 | 0 | 4 | 1 | 0 |
| Auditoría/incidentes | 2 | 0 | 3 | 4 | 0 |

> Los conteos son orientativos y reflejan las filas de esta matriz; los estados “PARCIAL” incluyen controles con implementación real pero brechas identificadas. Los hallazgos y remediación están en `04-hallazgos-y-vulnerabilidades.md` y `06-plan-de-remediacion.md`.

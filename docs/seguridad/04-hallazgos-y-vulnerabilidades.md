# 04 — Hallazgos y vulnerabilidades

**Fecha:** 2026-12-15.  
**Clasificación de severidad:** crítica, alta, media, baja, informativa.  
**Tipo:** se distingue **vulnerabilidad confirmada** (evidencia directa en código/configuración/consultas de solo lectura), **riesgo potencial** (depende de una condición de explotación o de configuración externa) y **brecha de cumplimiento/trazabilidad** (control ausente o insuficiente para ASVS/Azure).  
**Restricciones respetadas:** sin cambios de código/infraestructura, sin migraciones, sin escrituras productivas, sin pentesting activo, sin envío de correos, sin exponer secretos ni datos personales.  
**Esfuerzo estimado:** S = ≤ 1 día; M = 2–5 días; L = > 5 días (orientativo, incluye diseño/pruebas/coordinación).

---

## 1. Resumen por severidad

| Severidad | Cantidad | IDs |
|---|---:|---|
| Crítica | 0 | — |
| Alta | 6 | H-01 a H-06 |
| Media | 9 | H-07 a H-15 |
| Baja | 3 | H-16 a H-18 |
| Informativa | 3 | H-19 a H-21 |

No se identificaron vulnerabilidades críticas explotables sin autenticación en el alcance revisado. Los hallazgos altos se concentran en confianza de red/cabeceras, configuración de integraciones, autorización administrativa, aislamiento entre empresas y trazabilidad/monitoreo.

---

## 2. Hallazgos altos

### H-01 — Confianza indiscriminada en cabeceras `X-Forwarded-*` y origen calculado desde la petición

- **Severidad:** Alta.
- **Tipo:** Vulnerabilidad confirmada de configuración/código (impacto principal en integridad de auditoría y manejo de origen; explotación completa limitada por validación de redirect URI en Entra).
- **Evidencia y ubicación:**
  - `src/Ibr.Web/Program.cs:43-52`: `ForwardedHeadersOptions` habilita `X-Forwarded-For`, `X-Forwarded-Proto` y `X-Forwarded-Host`, y limpia `KnownIPNetworks`/`KnownProxies` (acepta cabeceras reenviadas sin lista de proxies confiables).
  - `src/Ibr.Web/Auth/EntraOidcEvents.cs:24-33`: `RequestOrigin.Resolve(request, options.PublicOrigin)` construye el `RedirectUri` con el host/esquema de la petición.
  - `src/Ibr.Web/Auth/PublicOriginMiddleware.cs` y `RequestOrigin.cs`: solo normalizan loopback; un host no-loopback inyectado se usa tal cual.
  - Azure App Service tiene `publicNetworkAccess=Enabled`, sin restricciones de entrada (`ipSecurityRestrictions` Allow all) y hostname público `*.azurewebsites.net`, además de los dominios personalizados.
- **Impacto:** un cliente que alcance el App Service puede influir en el host/origen percibido y en la IP registrada en `Log_Impersonation.Ip`, `PortalExternoConsultaLog.Ip` y logs. El `redirect_uri` ante Entra está limitado por los redirect URIs registrados en la app, pero el control de confianza es incorrecto y puede facilitar manipulación de enlaces/auditoría si se añaden redirect URIs amplios o proxies mal configurados.
- **Recomendación:** restringir `KnownProxies`/`KnownNetworks` a los proxies reales (o usar configuración de App Service/ForwardedHeaders con límite de saltos y proxy conocido), fijar el origen público en producción, no confiar en `X-Forwarded-*` desde Internet directo y aplicar restricciones de acceso al hostname por defecto de App Service.
- **Esfuerzo:** S/M.
- **Responsable sugerido:** Arquitecto/Dev Backend + DevOps Azure.

### H-02 — SSRF y posible exfiltración de secretos mediante configuración de integraciones

- **Severidad:** Alta.
- **Tipo:** Riesgo potencial alto, confirmado en código; requiere acceso a Gestión Maestros/edición de conexiones.
- **Evidencia y ubicación:**
  - `src/Ibr.Infrastructure/Integrations/IntegrationClientFactory.cs:46-51`: `client.BaseAddress` se construye con `connection.BaseUrl` (texto libre, sin allowlist ni bloqueo de IP privadas/metadatos).
  - `src/Ibr.Infrastructure/Integrations/ConnectionSecretResolver.cs:13-43,87-106`: `connection.SecretKey` (texto libre en BD) se usa directamente como clave de `IConfiguration`; con sufijos se resuelven claves hermanas.
  - `src/Ibr.Infrastructure/Integrations/IntegrationAuthenticators.cs:55-104`: `ApiKeyHeader` envía el secreto en el header configurado (`AuthHeaderName` libre); `OAuth2RefreshToken` usa `TokenEndpoint` configurable desde `Parent:TokenEndpoint`.
  - `src/Ibr.Infrastructure/Integrations/IntegrationConnectionTester.cs:46-49`: ejecuta `GET` saliente contra la conexión configurada.
  - `src/Ibr.Infrastructure/Maestros/MaestrosCatalogRegistry.cs` (catálogos `conexiones`/`endpoints`) y `IntegrationConnections.razor:168-196`: edición y prueba desde la UI; `MaestrosService.cs:75-110` solo aplica guard de suplantación, no política de rol.
  - No hay integración de App Service en VNet ni restricción de salida que bloquee destinos internos/metadatos.
- **Impacto:** una cuenta con acceso al portal Gestión Maestros (o el compromiso de una cuenta admin) podría apuntar una conexión a un destino interno/externo arbitrario, hacer que el servidor realice peticiones (SSRF) y enviar como header un valor de configuración resuelto mediante `SecretKey` (p. ej. apuntando a una clave sensible si conoce/supone su nombre), exfiltrando secretos o alcanzando servicios internos. El catálogo de endpoints/flujos permite además ejecutar corridas manuales.
- **Recomendación:** lista blanca de dominios/hosts por proveedor y bloqueo de rangos privados/loopback/metadata; validar `BaseUrl` https y sin redirecciones; no permitir `SecretKey`/`AuthHeaderName`/`TokenEndpoint` arbitrarios desde UI (asociar secretos por proveedor/conexión con nombres predefinidos o validar prefijo permitido); exigir `IntegrationsAdmin`/`System_Admin` en el servicio de guardado/ejecución; restringir egress/Private Endpoint/VNet; deshabilitar o mover a Development la prueba de conexión en producción.
- **Esfuerzo:** M/L.
- **Responsable sugerido:** Arquitecto/Dev Backend + DevOps Azure + Seguridad.

### H-03 — Acciones administrativas Blazor sin verificación de rol en el servidor

- **Severidad:** Alta.
- **Tipo:** Vulnerabilidad confirmada de autorización (depende de que una cuenta obtenga acceso al portal Gestión Maestros; actualmente solo hay un usuario `System_Admin`, pero la asignación directa `UserPortals` es posible).
- **Evidencia y ubicación:**
  - `src/Ibr.Infrastructure/Maestros/MaestrosService.cs:75-110`: `SaveAsync`/`DeleteAsync` solo verifican `EnsureCanWriteAsync` (suplantación); no exigen `EffectiveStaff`/`System_Admin` ni `IntegrationsAdmin`.
  - `src/Ibr.Web/Components/Portals/GestionMaestros/MasterData.razor:4,92-130`: página con `[Authorize]` genérico; solo `cache-refresh` verifica `PortalPolicies.IntegrationsAdmin`; las demás ejecuciones manuales de endpoints llaman directamente a `IIntegrationRunner`.
  - `IntegrationConnections.razor:6,168-196`: `[Authorize]` genérico; guarda/elimina conexiones y ejecuta `Tester.TestAsync` directamente.
  - `PortalManagement.razor:3`, `PortalManagementDetail.razor:3`, `PortalSections.razor:5`, `AutomationCenter.razor:5`: `[Authorize]` genérico; gestionan portales/secciones/automatizaciones desde el circuito.
  - `Program.cs:229-275`: existen políticas `EffectiveStaff` e `IntegrationsAdmin`, pero no se aplican a estas llamadas directas de Blazor Server.
- **Impacto:** un usuario con acceso explícito al portal Gestión Maestros (aunque no tenga rol `System_Admin`/`RRHH`) podría administrar usuarios, roles, portales, conexiones y automatizaciones, y ejecutar endpoints manualmente. Es un riesgo de escalamiento vertical y de bypass de las políticas de API, que sí están bien definidas en los controladores.
- **Recomendación:** aplicar verificación de autorización en los servicios de aplicación/infraestructura invocados por Blazor (no solo en controladores), usando `IAuthorizationService`/política `IntegrationsAdmin`/`EffectiveStaff` para catálogos sensibles; validar también en UI solo como refuerzo; añadir pruebas de autorización de servicios Blazor y de páginas administrativas.
- **Esfuerzo:** M.
- **Responsable sugerido:** Dev Backend + Arquitecto.

### H-04 — Posible IDOR/BOLA entre empresas en Ceses y Movimientos de Vacaciones

- **Severidad:** Alta.
- **Tipo:** Vulnerabilidad confirmada de control de acceso (requiere usuario autenticado con acceso a Remuneraciones/Ceses; actualmente solo un usuario en producción, pero los datos de varias empresas existen en la BD).
- **Evidencia y ubicación:**
  - `src/Ibr.Api/Controllers/CesesController.cs`: `List` filtra `CompanyID` en memoria después de leer (`:34`); `Get`/`Create`/`Update` tienen validaciones parciales; `Deactivate` (`:129-144`), `VerificarActivos` (`:147-160`), `EvaluarLiberacion` (`:163-176`), `ConfirmarLiberacion` (`:179-193`), `ConfirmarAusenciaActivos` (`:196-210`), `ActualizarLiquidacion` (`:213-227`), `RegistrarGestionFinanzas` (`:230-244`), `RegistrarPago` (`:247-261`), `CorregirPago` (`:264-278`) y `SincronizarZoho` (`:280-295`) no validan que el expediente objetivo pertenezca a IBR (`CompanyID=2`).
  - `CesadoService.UpdateAsync` (`CesadoService.cs:1063-1145`) carga el expediente solo por `CesadoProcesoID`, permite modificar `CompanyID` y persiste antes de que el controlador devuelva `NotFound` si la empresa no es IBR (`CesesController.cs:120-121`). `DeactivateAsync` (`CesadoService.cs:1148-1185`) también carga por ID sin filtro de empresa. `LiberacionService.EvaluateAsync` y `ActivoVerificacionService.VerifyCoreAsync` cargan el expediente por ID sin filtro de empresa.
  - `CesesController.Diagnostico` (`:37-40`) devuelve el diagnóstico completo sin filtrado de empresa; `CesadoService.DiagnoseAsync` agrega todos los expedientes.
  - `VacationMovementsController.cs:17-74`: `GetSaldo(employeeId)` y todos los POST reciben `employeeId`/DTOs sin validar que el empleado pertenezca a IBR; `VacationMovementService.GetBalanceAsync` (`VacationMovementService.cs:33-56`) filtra solo por `EmployeeId` y estado; los métodos de escritura no validan empresa.
  - Contraste: `RemuneracionesController.cs:44,58`, `VacationLedgerAuditController.cs:26-27`, `VacationsController.cs:70-86` y `VacationTeamController` sí validan IBR/scope.
- **Impacto:** un usuario con política `RemuneracionesRead/Write` o `RemuneracionesAdmin` podría consultar saldos/movimientos o mutar expedientes de cese de empleados de otra empresa adivinando/conociendo IDs; en `Update` la mutación queda persistida aunque la respuesta sea 404. Afecta confidencialidad e integridad y la separación entre empresas.
- **Recomendación:** centralizar validación de empresa en los controladores y/o servicios (obtener `CompanyID=2` obligatorio para todos los recursos de ceses y empleados de movimientos); devolver 404 antes de cualquier escritura; filtrar `Diagnostico` y listados en consulta; añadir pruebas de autorización cross-company; documentar si el portal Remuneraciones será multiempresa.
- **Esfuerzo:** M.
- **Responsable sugerido:** Dev Backend + QA.

### H-05 — Trazabilidad de seguridad insuficiente para autenticación, accesos denegados y administración

- **Severidad:** Alta.
- **Tipo:** Brecha confirmada de auditoría/respuesta a incidentes (ASVS/Azure logging).
- **Evidencia y ubicación:**
  - `EntraOidcEvents.OnTokenValidated` y `AuthService.ResolveEntraUserAsync`: no persisten login exitoso, fecha, IP, user-agent ni resultado; `AuthService` solo escribe logs de consola en rechazos (correo enmascarado).
  - No existe tabla de sesiones/logins; `Usuarios.UpdatedAt` no es “último acceso” (lo modifican sincronizaciones Buk y cambios de vínculo; `BukSyncService.cs:982-998,1432-1434,1632-1642`).
  - `ILoginAttemptGuard`/`LoginAttemptGuard` están registrados (`DependencyInjection.cs:124`) pero sin llamadas; no hay bloqueo local de intentos.
  - Accesos denegados por autorización/portal no se registran en BD; `NotFound`/403 no generan bitácora de seguridad.
  - `MaestrosService` guarda/elimina sin registrar actor ni cambio; `AutomationAdminService`/`FlowAutomationAdminService` modifican endpoints/flujos sin auditoría de cambios.
  - Auditorías funcionales existentes usan `Actor`/`CreadoPor`/`Usuario` como texto libre y no siempre vinculan `UserID`/empleado real (p. ej. Ceses usa `User.Identity.Name` u `Actor` del request; `CESED` histórico incluye usuario `Sistema`; `Vacaciones_Movimientos.CreadoPor` mezcla humanos y procesos).
- **Impacto:** no se puede responder con evidencia propia “quién accedió, quién fue rechazado, quién modificó usuarios/roles/portales/conexiones/automatizaciones, cuándo y si fue por suplantación”. Se depende de logs de plataforma/Entra que no están configurados de forma centralizada (H-06).
- **Recomendación:** registrar eventos de seguridad mínimos y sin PII excesiva: login exitoso con `UserID`, timestamp y origen (o sesión), fallos/denegaciones con motivo/código correlacionable, cambios administrativos con actor y before/after resumido; llevar `UserID` real y, si aplica, `ImpersonationLogID` en nuevas auditorías; definir retención y acceso restringido. No duplicar `Log_Impersonation`, solo referenciarlo.
- **Esfuerzo:** M/L.
- **Responsable sugerido:** Arquitecto + Dev Backend + Seguridad.

### H-06 — Auditoría nativa y monitoreo de Azure deshabilitados

- **Severidad:** Alta.
- **Tipo:** Brecha confirmada de configuración Azure / cumplimiento.
- **Evidencia y ubicación (Azure CLI/Azure REST solo lectura):**
  - Azure SQL `auditingSettings/default`: `state=Disabled`, `retentionDays=0`, `isAzureMonitorTargetEnabled=false`.
  - `az monitor diagnostic-settings list` devolvió `[]` para App Service, Azure SQL Server, Key Vault y recurso Application Insights.
  - Defender for Cloud (`Microsoft.Security/pricings`): `AppServices`, `SqlServers`, `KeyVaults`, `StorageAccounts` y otros en `Free`; solo `Discovery` y `FoundationalCspm` en `Standard`.
  - No se observaron reglas de alerta de seguridad configuradas en el alcance consultado; existe un action group de Smart Detection de Application Insights.
- **Impacto:** baja capacidad de detección, investigación forense y correlación de incidentes; posible incumplimiento de requisitos corporativos de registro/auditoría de Azure; pérdida de eventos ante incidentes.
- **Recomendación:** activar Azure SQL Auditing con destino Log Analytics/Storage y retención definida; configurar diagnostic settings de App Service, SQL, Key Vault y Application Insights hacia Log Analytics/SIEM; evaluar activar Defender for App Service, SQL y Key Vault; definir alertas (fallos de auth, cambios administrativos, accesos denegados, ejecuciones fallidas, picos de error) y retención acordada con seguridad corporativa.
- **Esfuerzo:** M (coordinación Azure).
- **Responsable sugerido:** DevOps Azure + Seguridad corporativa.

---

## 3. Hallazgos medios

### H-07 — Respaldos y recuperación limitados

- **Severidad:** Media.
- **Tipo:** Brecha confirmada de configuración Azure / continuidad.
- **Evidencia y ubicación:** Azure SQL `sqldb-ibrmanagement`: PITR `retentionDays=7`, `diffBackupIntervalInHours=12`, `earliestRestoreDate=2026-12-08`; LTR `weeklyRetention=PT0S`, `monthlyRetention=PT0S`, `yearlyRetention=PT0S`; backup redundancy `Local`; `zoneRedundant=false`; SKU `GP_S_Gen5_1`.
- **Impacto:** solo se puede restaurar a un punto dentro de los últimos 7 días aproximadamente; no hay retención de largo plazo para auditoría/legal ni copia geográfica; un incidente regional o corrupción descubierta tarde puede causar pérdida de datos. No hay evidencia de pruebas de restauración.
- **Recomendación:** acordar RPO/RTO con negocio; ampliar retención PITR y habilitar LTR/geo-redundancia según criticidad; documentar y ejecutar pruebas de restauración periódicas en entorno aislado; considerar zona redundante si el SLA corporativo lo exige.
- **Esfuerzo:** S/M (coordinación Azure/DBA).
- **Responsable sugerido:** DBA/DevOps Azure + Dueño de negocio.

### H-08 — Revocación de sesión en circuitos Blazor abiertos y cierre de sesión incompleto

- **Severidad:** Media.
- **Tipo:** Riesgo potencial confirmado por diseño (requiere prueba local de comportamiento de circuito).
- **Evidencia y ubicación:** `Program.cs:130-151` (cookie y eventos); `ConfiguredCookieEvents.ValidatePrincipal` se ejecuta en peticiones HTTP; `PortalLayout.razor:269-358` resuelve usuario efectivo por navegación; `CurrentUserAccessor.cs` cachea contexto 60 s; `UserSessionValidator` solo se invoca desde eventos de cookie; las acciones de servicios en circuito no revalidan cuenta activa; `AuthController.Logout` solo cierra cookie de app; `AuthController.Logout` tiene `[IgnoreAntiforgeryToken]`.
- **Impacto:** si una cuenta se desactiva o cambia de permisos mientras un circuito Blazor interactivo sigue abierto, las operaciones del circuito podrían seguir ejecutándose hasta la próxima navegación/expiración/desconexión; no hay revocación centralizada de circuitos. Un logout CSRF podría cerrar la sesión del usuario (bajo impacto) y no revoca tokens en Entra.
- **Recomendación:** validar el comportamiento en entorno local; implementar comprobación de sesión/cuenta activa en cada operación sensible o a intervalos cortos en circuito; invalidar circuitos por versión de sesión/usuario; añadir antiforgery al logout o confirmar que el endpoint no es vulnerable; documentar que el logout local no cierra la sesión de Entra.
- **Esfuerzo:** M.
- **Responsable sugerido:** Dev Blazor/Backend.

### H-09 — PII en URLs, logs, notas de integración y telemetría

- **Severidad:** Media (riesgo de privacidad; confirmado en código, ingestión efectiva en Application Insights debe verificarse).
- **Tipo:** Vulnerabilidad/riesgo de privacidad confirmado en rutas de código; impacto regulatorio potencial.
- **Evidencia y ubicación:**
  - `CesesController.DiagnosticoDocumento` recibe `documento` por query string (`[FromQuery] string documento`) en `GET /api/ceses/diagnostico/documento`; Application Insights de plataforma está activo (agente `~3`, ingesta Log Analytics, retención 90 días) y no hay `TelemetryInitializer` que elimine query strings.
  - Portal externo de ceses usa token en query string `?t=...` (`ExternalCesesEndpoints.cs`, `ExternoAcceso.razor`, `ExternoVerificacion.razor`); puede quedar en historial del navegador, logs de proxy/App Insights y referrer.
  - `BukJobs.cs:114` agrega números de documento a `Notes`, que `IntegrationRunner.cs:191` persiste en `IntegrationRuns.ErrorMessage`.
  - `ZohoKardexSyncService.cs:106` y `ZohoTrasladoSyncService.cs:116` registran `{Documento}` en logs de error.
  - `PortalExternoConsultaLog` almacena IP, User-Agent, ruta y resultado; `Log_Impersonation` almacena IP; sin política de retención en código.
  - `Vacaciones_Notificaciones`/`Planificacion_Envios` almacenan HTML y PDFs embebidos (base64) con datos laborales; `GraphMailService` guarda copia en buzón remitente (`SaveToSentItems=true`).
- **Impacto:** exposición de datos personales (documento, correo, datos laborales/remunerativos) a logs, telemetría, historial o terceros con acceso a esos sistemas; posible incumplimiento de Ley 29733/política corporativa.
- **Recomendación:** redactar PII en logs y notas (documento, correo, nombre); evitar PII en query string (usar POST/body o hash/ID opaco cuando aplique); configurar scrubbing/telemetry initializer en Application Insights o limitar query strings; revisar retención de Log Analytics y logs de App Service; usar token en fragmento/POST si el flujo lo permite o aceptar riesgo con controles de acceso/expiración; validar retención de notificaciones/PDF/Sent Items con protección de datos.
- **Esfuerzo:** S/M.
- **Responsable sugerido:** Dev Backend + Seguridad + Responsable de Protección de Datos.

### H-10 — Cabeceras de seguridad HTTP incompletas

- **Severidad:** Media.
- **Tipo:** Brecha de endurecimiento confirmada.
- **Evidencia y ubicación:** `Program.cs:284-299`: HSTS solo fuera de Development, `UseHttpsRedirection`, `UseExceptionHandler`; no hay middleware que agregue `Content-Security-Policy`, `X-Content-Type-Options`, `Referrer-Policy`, `Permissions-Policy` ni `X-Frame-Options`/`frame-ancestors`. `App.razor` usa estilos/scripts locales y fuentes externas Google Fonts.
- **Impacto:** mayor superficie para clickjacking (sin frame-ancestors), fuga de referrer, carga de contenido no autorizado o ejecución de scripts si aparece un XSS; menor defensa en profundidad.
- **Recomendación:** añadir cabeceras con valores compatibles con Radzen/Blazor (CSP con nonces/hashes o al menos `frame-ancestors 'none'`, `nosniff`, `Referrer-Policy`, `Permissions-Policy`), evaluar HSTS en todos los entornos HTTPS y documentar excepciones por fuentes/iframes.
- **Esfuerzo:** S/M.
- **Responsable sugerido:** Dev Web + Seguridad.

### H-11 — Superficie pública y reglas de red

- **Severidad:** Media.
- **Tipo:** Brecha de configuración Azure / superficie de ataque.
- **Evidencia y ubicación:** App Service `publicNetworkAccess=Enabled`, `ipSecurityRestrictions` Allow all, `scmIpSecurityRestrictions` Allow all, `ftpsState=FtpsOnly`, Basic Auth SCM/FTP deshabilitado; Key Vault `publicNetworkAccess=Enabled`, `networkAcls.defaultAction=Allow`, sin private endpoint; Azure SQL `publicNetworkAccess=Enabled`, reglas de firewall `/32` de App Service y varias IPs de oficina/clientes (incluyendo IPs históricas de cliente); no hay VNet/Private Endpoint ni WAF/Front Door en el alcance observado.
- **Impacto:** mayor exposición a Internet de endpoints de administración/SCM, SQL y Key Vault; reglas de firewall históricas amplían origen permitido; FTPS habilitado sin uso justificado; sin inspección/Web Application Firewall.
- **Recomendación:** revisar y depurar reglas de firewall SQL; evaluar Private Endpoint/VNet para SQL y Key Vault si la política corporativa lo exige; restringir App Service/SCM por red o acceso corporativo; deshabilitar FTP (`Disabled`) si no se usa; evaluar WAF/Front Door o Access Restrictions; confirmar necesidad del hostname `azurewebsites.net`.
- **Esfuerzo:** M/L (infraestructura).
- **Responsable sugerido:** DevOps Azure + Seguridad.

### H-12 — Secretos sin vencimiento y sin rotación formal

- **Severidad:** Media.
- **Tipo:** Brecha de gestión de secretos.
- **Evidencia y ubicación:** `az keyvault secret list --vault-name kv-ibrmanagement-prod` muestra secretos habilitados sin expiración visible, creados entre 2026-11-27 y 2026-12-02: `Auth--EntraId--ClientSecret`, `ConnectionStrings--Default`, `Integrations--Buk--Main--Token`, `Zoho--ClientSecret`, `Zoho--RefreshToken`, `Zoho--Inventory--ClientId`, `Zoho--Inventory--ClientSecret`, `Zoho--Inventory--RefreshToken`. No hay procedimiento/automatización de rotación en el repositorio (solo carga inicial/despliegue). Key Vault tiene soft delete y purge protection.
- **Impacto:** secretos de larga vida incrementan el impacto de una filtración; falta de rotación dificulta respuesta a incidentes y cumplimiento; no se puede demostrar periodicidad ante auditoría.
- **Recomendación:** definir propietario y política de rotación por secreto; establecer expiración/alertas y rotación automatizada (Key Vault + Managed Identity); documentar procedimiento de emergencia; no imprimir valores; verificar que el App registration/Graph/RBAC permitan rotación sin indisponibilidad.
- **Esfuerzo:** M.
- **Responsable sugerido:** DevOps Azure + Seguridad + dueño de integraciones.

### H-13 — CSRF parcial en APIs mutantes

- **Severidad:** Media/Baja (mitigado por cookie `SameSite=Lax` y `__Host-` en producción).
- **Tipo:** Brecha de defensa en profundidad / control parcial.
- **Evidencia y ubicación:** `ValidateAntiforgeryHeaderAttribute` solo se aplica en `ImpersonationController` (`Start`/`Renew`/`Stop`); controladores con POST/PUT como `CesesController`, `RemuneracionesController`, `VacationMovementsController`, `VacationConfigController`, `IntegrationsController`, `MailController` no aplican antiforgery explícito; `AuthController.Logout` usa `[IgnoreAntiforgeryToken]`; endpoints externos sí incluyen `<AntiforgeryToken />` en formularios, pero los minimal APIs leen el form manualmente.
- **Impacto:** aunque `SameSite=Lax` y el prefijo `__Host-` reducen el riesgo de CSRF cross-site en navegadores modernos, no existe defensa en profundidad uniforme; si cambia la política de cookies, hay subdominios comprometidos o un navegador no respeta SameSite, las mutaciones podrían ser inducidas. Logout CSRF de bajo impacto.
- **Recomendación:** validar antiforgery (header+token) en todos los endpoints mutantes autenticados o configurar filtro global con excepciones justificadas; documentar la aceptación de `SameSite=Lax` como control compensatorio si no se implementa; proteger logout o hacerlo idempotente/confirmado.
- **Esfuerzo:** S/M.
- **Responsable sugerido:** Dev Backend.

### H-14 — Rate limiting insuficiente

- **Severidad:** Media/Baja.
- **Tipo:** Brecha de protección ante abuso.
- **Evidencia y ubicación:** `Program.cs:212-220` registra solo `AddFixedWindowLimiter("ExternalCeses", PermitLimit=30, Window=1min)` sin partición por IP; `ExternalCesesEndpoints.cs:21-24` aplica `RequireRateLimiting` a los 4 POST; no hay rate limiting en `/api/auth/microsoft`, `/api/*`, login OTP/API ni en el resto de endpoints; `ExternalCesesEndpoints` es público.
- **Impacto:** un atacante puede agotar el cupo global del portal externo (DoS para usuarios legítimos) y distribuir intentos de fuerza bruta/abuso; APIs internas y challenge OIDC no tienen límites de tasa propios (mitigación parcial por Entra y tamaño de la organización).
- **Recomendación:** particionar por IP/usuario/endpoint, definir límites diferenciados para auth, API y portal externo; monitorear 429 y alertar; revisar si el limitador global actual puede afectar disponibilidad del portal externo.
- **Esfuerzo:** S/M.
- **Responsable sugerido:** Dev Backend + DevOps.

### H-15 — Retención, minimización y gobierno de datos sin política formal

- **Severidad:** Media.
- **Tipo:** Brecha de privacidad/cumplimiento.
- **Evidencia y ubicación:** No hay job/política de limpieza para `Log_Impersonation`, `PortalExternoConsultaLog`, `Planificacion_Conciliacion_Log`, `Remuneraciones_Historico_Auditoria`, `Vacaciones_Movimientos`, `Vacaciones_Notificaciones` (HTML/PDF embebidos) ni logs; `StaleIntegrationRunsCleanup` solo cierra ejecuciones colgadas; backups PITR 7 días; `PortalExternoAcceso` expira por configuración; `Planificacion_Envios`/`Vacaciones_Notificaciones` guardan contenido HTML/PDF con datos laborales; `scripts/publish.ps1`/`.gitignore` excluyen insumos locales con datos personales, pero no definen retención de BD/logs.
- **Impacto:** acumulación indefinida de datos personales/laborales y logs; mayor impacto ante fuga; dificultad para atender derechos de supresión/retensión; posible incumplimiento de política corporativa/Ley 29733.
- **Recomendación:** inventario formal de tratamientos con el responsable de protección de datos; definir finalidad, base legal, plazos de retención por tabla/log/backup y mecanismo de eliminación/anonimización; evitar almacenar PDF/HTML duplicado si no es necesario; documentar acceso y exportaciones; revisar Sent Items del buzón remitente.
- **Esfuerzo:** M/L (negocio + técnico).
- **Responsable sugerido:** Responsable de Protección de Datos + Arquitecto + Dev/DBA.

---

## 4. Hallazgos bajos e informativos

### H-16 — Mensajes internos de excepción expuestos en respuestas

- **Severidad:** Baja.
- **Tipo:** Divulgación de información técnica (sin trazas de pila).
- **Evidencia:** `CesesController.cs` devuelve `BadRequest(new { message = exception.Message })` en numerosas acciones; `IntegrationsController.cs:63`, `VacationConfigController.cs:27`, `MailController.cs:46-64` devuelven `Problem(detail: exception.Message)`, incluidos mensajes de Graph (recortados a 400 caracteres). `Error.razor` es genérico.
- **Impacto:** puede revelar nombres de conexiones, estados internos o detalles de Graph a usuarios autenticados; facilita reconocimiento.
- **Recomendación:** mapear excepciones de dominio a códigos/mensajes seguros y correlacionar con un `traceId`; registrar detalle solo en logs internos.
- **Esfuerzo:** S.
- **Responsable sugerido:** Dev Backend.

### H-17 — Exportación CSV sin neutralización de fórmulas

- **Severidad:** Baja.
- **Tipo:** Riesgo de inyección de fórmulas en hoja de cálculo.
- **Evidencia:** `VacationBalances.razor:684-710`: CSV separado por `;` con nombre/correo/días; `Csv()` solo escapa si contiene `;` y comillas, no antepone `'`/neutraliza valores que inicien con `=`, `+`, `-`, `@`; descarga local vía `export.js`.
- **Impacto:** si un nombre/campo malicioso se abre en Excel, podría ejecutar fórmula/interpretarse como comando; requiere que el usuario abra el archivo y que el dato provenga de fuente manipulable (p. ej. Buk).
- **Recomendación:** neutralizar valores que inicien con caracteres de fórmula, escapar comillas/campos correctamente y documentar uso seguro.
- **Esfuerzo:** S.
- **Responsable sugerido:** Dev Frontend/Backend.

### H-18 — Gobierno de dependencias JavaScript y recursos externos

- **Severidad:** Baja.
- **Tipo:** Brecha de cadena de suministro/SCA.
- **Evidencia:** NuGet `Ibr.Web` sin vulnerabilidades reportadas en el escaneo; `wwwroot/lib/bootstrap` es Bootstrap 5.3.3 local; no hay `package.json`/SCA JS; `App.razor` carga Google Fonts desde `fonts.googleapis.com`/`fonts.gstatic.com`; `VacationAlertEmailBuilder` incluye `@import` de Google Fonts en correos.
- **Impacto:** sin inventario/escaneo continuo de JS y sin control de integridad de recursos externos, una dependencia futura o proveedor externo podría introducir riesgo; Google Fonts expone conexiones a terceros en clientes de correo/usuarios.
- **Recomendación:** inventariar JS/CSS, fijar versiones/hashes, revisar actualizaciones y CSP; evaluar autoalojar fuentes o eliminar import externo en correos por privacidad.
- **Esfuerzo:** S.
- **Responsable sugerido:** Dev Web + Seguridad.

### H-19 — Código legado de autenticación local no utilizado

- **Severidad:** Informativa.
- **Tipo:** Deuda técnica / superficie potencial.
- **Evidencia:** `PasswordPolicy.cs`, `ILoginAttemptGuard.cs`, `LoginAttemptGuard.cs` siguen registrados/compilados, pero no hay call sites; `Usuarios.AuthenticationSource` admite `Local` y 732 cuentas productivas tienen `Local`/proveedor nulo por datos históricos; no hay endpoint/página de login local.
- **Impacto:** bajo hoy (no hay ruta de autenticación alternativa), pero puede confundir auditoría y facilitar reactivación accidental.
- **Recomendación:** retirar código/configuración muerta cuando no interfiera con otros frentes; documentar migración de valores `Local` en una migración autorizada si se decide normalizar el dato; mantener evidencia de que no existe login local.
- **Esfuerzo:** S.
- **Responsable sugerido:** Dev Backend + Arquitecto.

### H-20 — Configuración de transporte/observabilidad de App Service a validar

- **Severidad:** Informativa.
- **Tipo:** Operación/disponibilidad.
- **Evidencia:** App Service `webSocketsEnabled=false`, `http20Enabled=false`, `healthCheckPath=null`, sin `alwaysOn` issue (está activo); Blazor Server puede operar con transporte alternativo según navegador, pero debe validarse.
- **Impacto:** no es una vulnerabilidad directa; puede afectar rendimiento/experiencia o salud si se depende de WebSockets/health check.
- **Recomendación:** validar transporte de circuitos en producción/QA, configurar health check si la plataforma lo soporta y documentar decisión sobre WebSockets/HTTP2.
- **Esfuerzo:** S.
- **Responsable sugerido:** DevOps Azure + Dev Web.

### H-21 — Controles corporativos de Entra ID/Azure pendientes de evidencia

- **Severidad:** Informativa (pendiente de verificación, no hallazgo de vulnerabilidad confirmada).
- **Tipo:** Evidencia externa requerida.
- **Evidencia:** No es posible verificar desde el repositorio/Azure CLI actual: políticas de MFA/Conditional Access, permisos/consentimientos del App registration, redirect URIs exactos, RBAC for Applications del buzón Graph, sign-in logs/retención, alertas y reglas de Defender/diagnóstico a nivel corporativo.
- **Impacto:** sin esta evidencia no se puede afirmar cumplimiento de controles de identidad corporativos ni completar respuesta a incidentes.
- **Recomendación:** solicitar evidencias al equipo corporativo de Entra/Azure y anexarlas en `05-evidencias-para-auditoria.md`.
- **Esfuerzo:** S (coordinación).
- **Responsable sugerido:** Seguridad corporativa / Entra ID / Azure.

---

## 5. Pruebas y controles sin hallazgos confirmados

| Área revisada | Resultado |
|---|---|
| SQL Injection | No se encontraron `FromSqlRaw`/SQL dinámico; EF parametrizado; único `ExecuteSqlRaw` constante `SELECT 1` en health |
| XSS en servidor | Sin `Html.Raw`/`MarkupString`/`innerHTML`; Razor codifica; HTML de correos con `WebUtility.HtmlEncode` en los puntos revisados |
| Carga de archivos | No existen endpoints `IFormFile`/`ReadFormAsync` en el alcance revisado |
| CORS | No hay `AddCors`/`UseCors`; Azure `cors=null` |
| Secretos en árbol actual | Sin secretos literales reales; `appsettings` sin cadenas/secretos; escaneo de historial solo encontró referencias a documentación/pruebas con placeholders |
| SQL | TDE AES-256 y `is_encrypted=True`; `azureAdOnlyAuthentication=true`; principal de app limitado a `db_datareader`/`db_datawriter` |
| Dependencias NuGet | Escaneo de vulnerabilidades de `Ibr.Web` sin hallazgos reportados |
| Suplantación | Guard/filtro de solo lectura y auditoría de ciclo de vida implementados; prueba de guard revisada |
| Autorización de controladores | Prueba de arquitectura exige política/rol explícito; controladores revisados cumplen |

**Limitaciones de esta fase:** no se ejecutó pentesting activo ni pruebas de carga; no se ejecutó la suite completa de pruebas; no se inspeccionaron valores de secretos ni datos personales productivos; no se verificó el contenido real de Application Insights/Log Analytics ni configuraciones de Entra ID más allá de lo permitido por Azure CLI; los riesgos potenciales deben confirmarse en entorno local autorizado y con el equipo corporativo.

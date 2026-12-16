# 01 — Resumen ejecutivo de preauditoría de ciberseguridad

**Aplicación:** iBr EKOS (`Ibr.Web` / `Ibr.Management`)  
**Alcance:** aplicación, API, Blazor Server, Azure App Service, Azure SQL, Key Vault, Microsoft Entra ID, Microsoft Graph, integraciones Buk/Zoho y portal externo de ceses.  
**Referencias:** OWASP ASVS 5.0 y recomendaciones oficiales de seguridad de Microsoft Azure.  
**Fecha de corte:** 2026-12-15.  
**Naturaleza de esta fase:** diagnóstico exclusivamente estático y de solo lectura. No se modificó código funcional, infraestructura ni base de datos; no se ejecutaron migraciones, escrituras productivas, pruebas destructivas, pentesting activo ni envío de correos. No se expusieron secretos ni datos personales.

> **Criterio de verificación:** en este documento, “verificado” significa comprobado mediante revisión de código, configuración de Azure en solo lectura, metadatos/consultas `SELECT` en Azure SQL o revisión de pruebas automatizadas existentes. No implica pentesting ni certificación de cumplimiento ASVS.

---

## 1. Posición general

iBr EKOS parte de una base de seguridad **razonablemente sólida en identidad y autorización de acceso**, con controles bien resueltos en el servidor para portales, roles, suplantación de solo lectura, cookies, Entra ID, cifrado de Azure SQL y almacenamiento de secretos. No se identificaron vulnerabilidades críticas explotables sin autenticación en el alcance revisado.

Sin embargo, la aplicación **no está lista para declarar un cumplimiento alto de ASVS 5.0** ni para una auditoría corporativa sin cerrar brechas en:

1. **Confianza excesiva en cabeceras `X-Forwarded-*`** desde cualquier origen.
2. **Gestión de integraciones con URL base, clave de secreto y endpoint OAuth configurables sin lista blanca**, con riesgo de SSRF y exfiltración de secretos.
3. **Acciones administrativas ejecutadas desde circuitos Blazor que no verifican rol en el servidor** (algunas solo dependen de tener acceso al portal Gestión Maestros).
4. **Aislamiento incompleto entre empresas en Ceses y Movimientos de Vacaciones**, con posibles accesos/mutaciones por identificador (`IDOR/BOLA`).
5. **Trazabilidad de seguridad insuficiente**: no hay registro persistente de logins exitosos/fallidos, accesos denegados ni cambios administrativos; Azure SQL Auditing y diagnostic settings están deshabilitados.
6. **Respaldos y recuperación con retención corta**: PITR de 7 días, sin retención de largo plazo, redundancia local y sin evidencia de pruebas de restauración.
7. **Riesgo de privacidad por PII en URLs, logs y telemetría**, incluido Application Insights de plataforma sin scrubbing de query strings.
8. **Endurecimiento incompleto de sesiones Blazor, cabeceras HTTP, CSRF, rate limiting y red pública de Azure/Key Vault**.

---

## 2. Fortalezas verificadas

| Fortaleza | Evidencia principal |
|---|---|
| Autenticación exclusivamente con Microsoft Entra ID; no existe ruta de login con contraseña local | `AuthController.cs`, `Login.razor`, `AuthService.cs`, `Program.cs` (OIDC) |
| Flujo OIDC con `code + PKCE`, sin guardar tokens de usuario y con scopes mínimos `openid profile email` | `Program.cs:178-209` |
| Validación estricta de emisor y `tid` contra inquilinos permitidos; autoridad `organizations` solo cuando hay multitenencia configurada | `EntraIssuerValidator.cs`, `EntraOptions.cs`, `EntraOidcEvents.cs` |
| Cookies endurecidas en producción: prefijo `__Host-`, `HttpOnly`, `Secure`, `SameSite=Lax`, `Path=/` | `Program.cs:130-151`, `appsettings.json` |
| Caducidad de sesión por inactividad y absoluta, con revalidación de cuenta activa | `ConfiguredCookieEvents.cs`, `SecurityOptions.cs` |
| Autorización denegada por defecto y política explícita por controlador; prueba de arquitectura que exige regla por acción | `Program.cs:229-275`, `EndpointAuthorizationArchitectureTests.cs`, controladores |
| Permisos por portal resueltos en servidor desde BD; no se confía en la UI | `PortalAccessHandler.cs`, `PortalAccessService.cs`, `PortalService.cs` |
| Separación de usuario real y usuario efectivo; suplantación solo lectura absoluta con guard y filtro de API | `CurrentUserAccessor.cs`, `ImpersonationWriteGuard.cs`, `ImpersonationReadOnlyFilter.cs` |
| Suplantación auditada en `Log_Impersonation` con inicio, fin, renovaciones, IP y motivo de cierre | `ImpersonationLog.cs`, `ImpersonationService.cs`, `ImpersonationController.cs` |
| Acceso jerárquico a colaboradores validado en servidor en Vacaciones/Planificación | `VacationTeamController.cs`, `VacationsController.cs`, `PlanificacionController.cs`, `VacationTeamService.cs` |
| Consultas EF Core parametrizadas; sin SQL dinámico identificado; un único `ExecuteSqlRaw("SELECT 1")` constante | Revisión estática; `HealthController.cs` |
| Sin `Html.Raw`/`MarkupString`/`innerHTML` identificados; plantillas de correo escapan HTML con `WebUtility.HtmlEncode` | Revisión estática; `VacationAlertEmailBuilder.cs`, `PlanificacionEnvioDocumentBuilder.cs`, `CesesInvitacionEmail.cs` |
| Sin CORS abierto; no hay `AddCors`/`UseCors` | `Program.cs` |
| Sin endpoints de carga de archivos (`IFormFile`) identificados | Revisión estática |
| Secretos fuera del repositorio: Key Vault, User Secrets o variables de entorno; sin secretos confirmados en árbol actual ni historial | Revisión de árbol/historial, `appsettings*.json`, scripts de despliegue |
| Dependencias NuGet del artefacto `Ibr.Web` sin vulnerabilidades conocidas en el escaneo realizado | `dotnet list src/Ibr.Web/Ibr.Web.csproj package --vulnerable --include-transitive` |
| Azure SQL solo con autenticación Azure AD, TDE AES-256 activo y usuario de aplicación con solo `db_datareader`/`db_datawriter` | Azure CLI read-only; consultas de solo lectura a `sys.*` |
| Key Vault con RBAC, soft delete de 90 días y purge protection; identidad administrada de App Service con `Key Vault Secrets User` | Azure CLI read-only |
| HTTPS obligatorio, TLS mínimo 1.2, certificados SNI activos y Basic Auth de SCM/FTP deshabilitado | Azure CLI read-only |

---

## 3. Hallazgos prioritarios

El detalle completo está en `04-hallazgos-y-vulnerabilidades.md`. La clasificación de severidad es: **crítica, alta, media, baja e informativa**.

### 3.1 Hallazgos altos

| ID | Hallazgo | Tipo | Impacto resumido |
|---|---|---|---|
| **H-01** | Confianza indiscriminada en cabeceras `X-Forwarded-*` y origen calculado desde la petición | Vulnerabilidad confirmada de configuración/código | Suplantación de IP en auditoría, manipulación de host/origen y posible influencia en `redirect_uri`; mitigado parcialmente por validación de redirect URI en Entra |
| **H-02** | SSRF y posible exfiltración de secretos mediante configuración de conexiones de integración | Riesgo potencial alto, confirmado en código | Una cuenta con acceso a Gestión Maestros/conexiones puede apuntar `BaseUrl`/`TokenEndpoint` a destinos internos o externos y usar `SecretKey` para resolver cualquier clave de configuración |
| **H-03** | Acciones administrativas Blazor sin verificación de rol en servidor | Vulnerabilidad confirmada de autorización | Usuarios con acceso explícito al portal Gestión Maestros podrían administrar usuarios, roles, portales, conexiones y ejecutar endpoints; varias páginas solo tienen `[Authorize]` |
| **H-04** | Posible IDOR/BOLA entre empresas en Ceses y Movimientos de Vacaciones | Vulnerabilidad confirmada de control de acceso | Acceso o mutación de expedientes/movimientos de otra empresa por identificador; en `CesesController.Update` la escritura ocurre antes de validar la empresa |
| **H-05** | Trazabilidad de seguridad insuficiente para autenticación, accesos denegados y administración | Brecha confirmada de auditoría/respuesta | No se puede reconstruir quién inició sesión, quién fue rechazado ni quién modificó catálogos administrativos |
| **H-06** | Auditoría nativa y monitoreo de Azure deshabilitados | Brecha confirmada de visibilidad/incumplimiento | Azure SQL Auditing deshabilitado; sin diagnostic settings en App Service, SQL, Key Vault ni Application Insights; Defender for App Service/SQL/Key Vault en tier Free |

### 3.2 Hallazgos medios relevantes

| ID | Hallazgo | Impacto resumido |
|---|---|---|
| **H-07** | Respaldos y recuperación limitados | PITR 7 días, backup diferencial cada 12 h, sin LTR, redundancia local, sin zona redundante ni evidencia de pruebas de restauración |
| **H-08** | Revocación de sesión en circuitos Blazor y cierre de sesión | Un circuito interactivo ya abierto puede conservar capacidades tras desactivar la cuenta; cierre de sesión sin antiforgery |
| **H-09** | PII en URLs, logs y telemetría | Número de documento en query string, token externo en URL, documentos en logs/notas de integración; Application Insights de plataforma sin scrubbing de query string |
| **H-10** | Cabeceras de seguridad HTTP incompletas | Sin CSP, `X-Frame-Options`/`frame-ancestors`, `Referrer-Policy` ni `Permissions-Policy` |
| **H-11** | Superficie pública y reglas de red | App Service y Key Vault con acceso público sin restricciones/private endpoint; SQL público con reglas IP históricas; FTPS aún habilitado |
| **H-12** | Secretos sin vencimiento/rotación formal | Secretos de Key Vault sin fecha de expiración y sin evidencia de rotación periódica |
| **H-13** | CSRF parcial en APIs mutantes | Solo suplantación valida antiforgery; resto depende de `SameSite=Lax`; logout sin antiforgery |
| **H-14** | Rate limiting insuficiente | Solo portal externo tiene limitador global; sin límites en login/API; el limitador global no está particionado por IP |
| **H-15** | Retención y minimización de datos sin política formal | Logs/tablas de auditoría sin limpieza; HTML/PDF embebidos en notificaciones; IP/User-Agent en logs externos; requiere validación del responsable de datos |

### 3.3 Hallazgos bajos e informativos

- **H-16 (baja):** mensajes internos de excepción expuestos en respuestas `BadRequest/Problem` de algunos controladores.
- **H-17 (baja):** exportación CSV sin neutralización de fórmulas al abrir en Excel.
- **H-18 (baja):** gobierno de dependencias JavaScript y recursos externos (Google Fonts) sin SCA/control de integridad.
- **H-19 (informativa):** código legado de autenticación local (`PasswordPolicy`, `LoginAttemptGuard`, valores `AuthenticationSource='Local'`) no expuesto, pero pendiente de retiro.
- **H-20 (informativa):** `webSocketsEnabled=false` y `http20Enabled=false` en App Service; validar transporte de circuitos Blazor y salud.
- **H-21 (informativa):** no se pudo verificar desde el repositorio el cumplimiento de controles administrados por el equipo corporativo de Entra ID (MFA, Conditional Access, permisos de app registration, consentimiento, logs de inicio de sesión, RBAC de Graph).

---

## 4. Controles que requieren evidencia corporativa externa

La aplicación depende de controles que **no son administrados por EKOS desde el código** y deben evidenciarse con el equipo corporativo de Microsoft Entra / Azure:

1. MFA y Conditional Access aplicados al App registration y a los usuarios.
2. Permisos de API de la app de login (solo `openid profile email`) y de la app de correo (permiso `Mail.Send` restringido por RBAC for Applications al buzón remitente).
3. Redirect URIs registrados (deben coincidir con `https://ibr.pe/signin-microsoft`, `www.ibr.pe` y entornos autorizados).
4. Restricción de inquilinos permitidos (`TenantId` + `AdditionalTenants`): confirmar que solo directorios corporativos están en la lista.
5. Sign-in logs y retención en Entra ID / Log Analytics para investigación de incidentes.
6. Alertas, Defender for Cloud y diagnóstico a nivel de suscripción/tenant.
7. Política de retención, respaldo y restauración de Azure SQL a nivel corporativo.
8. Validación del responsable de protección de datos sobre tratamiento, retención, exportaciones y correos.

---

## 5. Recomendación ejecutiva

1. **Antes de la auditoría:** preparar el paquete de evidencias de `05-evidencias-para-auditoria.md` y coordinar con el equipo corporativo de Entra/Azure las evidencias pendientes.
2. **Remediación inmediata (0–30 días):** restringir confianza de cabeceras reenviadas; cerrar autorización por rol en servicios administrativos; añadir validación de empresa en Ceses/Movimientos; activar Azure SQL Auditing y diagnostic settings; acordar retención/backups.
3. **Remediación estructural (30–90 días):** lista blanca de integraciones y secretos; revocación efectiva de circuitos Blazor; scrubbing de PII en logs/telemetría; cabeceras y CSRF; restricciones de red/private endpoint si la política corporativa lo exige.
4. **No declarar cumplimiento ASVS 5.0 completo** hasta cerrar los hallazgos altos/medios y obtener las evidencias de Entra/Azure. El estado actual es **parcialmente conforme con controles sólidos en identidad y autorización base, pero con brechas relevantes en administración, red, monitoreo, respaldo y privacidad operativa**.

---

## 6. Documentos de esta entrega

| Documento | Contenido |
|---|---|
| `01-resumen-ejecutivo.md` | Este resumen |
| `02-arquitectura-y-flujos-de-informacion.md` | Arquitectura, límites de confianza, endpoints, jobs y datos |
| `03-matriz-de-controles-de-seguridad.md` | Matriz de controles con estado ASVS-oriented |
| `04-hallazgos-y-vulnerabilidades.md` | Hallazgos priorizados con evidencia, impacto, recomendación, esfuerzo y responsable |
| `05-evidencias-para-auditoria.md` | Evidencia técnica verificable y solicitudes de evidencia externa |
| `06-plan-de-remediacion.md` | Plan por fases, esfuerzo y responsables |
| `07-preguntas-y-respuestas-para-auditoria.md` | Guion de respuestas para la auditoría corporativa |

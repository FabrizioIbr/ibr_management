# 07 — Preguntas y respuestas para la auditoría corporativa

**Uso:** guion de respuestas técnicas y gerenciales basadas en evidencia de esta preauditoría. Cuando la respuesta es “no verificado” o “pendiente”, no debe presentarse como cumplimiento.  
**Fecha:** 2026-12-15.  
**Regla:** no incluir secretos ni datos personales en respuestas orales/escritas; referenciar los documentos `03-matriz-de-controles-de-seguridad.md`, `04-hallazgos-y-vulnerabilidades.md` y `05-evidencias-para-auditoria.md`.

---

## A. Arquitectura y alcance

**1. ¿Cómo está desplegada la aplicación?**  
Como un único proceso `Ibr.Web` en Azure App Service Linux .NET 10, que contiene Blazor Server, API REST, autenticación y jobs internos. No hay workers, gateway ni WAF separados. Evidencia: `02-arquitectura-y-flujos-de-informacion.md`, `Program.cs`, App Service read-only.

**2. ¿Qué componentes de Azure utilizan?**  
App Service (`app-ibrmanagement-prod`), Azure SQL (`sql-ibrmanagement-prod`/`sqldb-ibrmanagement`), Key Vault (`kv-ibrmanagement-prod`), Application Insights y Microsoft Entra ID corporativo. No se observaron otros recursos en el grupo de recursos, salvo Action Group de Smart Detection y certificados.

**3. ¿Cuál es la superficie pública?**  
Login y challenge OIDC (`/login`, `/api/auth/microsoft`), logout (`/api/auth/logout`), health (`/health`, `/health/live`), página `/not-found`, portal externo de ceses (`/externo/ceses/*` con token+OTP y rate limit), hub Blazor `/_blazor` anónimo a nivel de transporte con autorización por página/componente, y assets estáticos. Todo lo demás exige autenticación y política explícita.

**4. ¿Cómo aíslan el portal externo de ceses de la aplicación interna?**  
Es un esquema de autenticación/cookie propio (`ExternalPortal`), cookie con path `/externo`, sesión de 30 min, token aleatorio hasheado, OTP PBKDF2 con salt/intentos/expiración y logs propios (`PortalExternoAcceso`, `PortalExternoConsultaLog`). Hay un rate limiter específico, pero es global y el token viaja en query string (H-09/H-14).

**5. ¿Los jobs están aislados del proceso web?**  
No. `IntegrationSchedulerService`, `StaleIntegrationRunsCleanup`, `DatabaseWarmupService` y los jobs corren en el mismo App Service/identidad. Las ejecuciones quedan en `IntegrationRuns`/`IntegrationFlowRuns`; el escalado afecta todo conjuntamente.

**6. ¿Qué integraciones externas existen?**  
Producción muestra conexiones activas Buk (ApiKeyHeader con secreto en Key Vault) y una conexión interna sin credencial. El código soporta Zoho CRM/Inventory con OAuth refresh tokens en Key Vault y Graph Mail con client credentials. Google Drive/Gmail está soportado por código, pero no hay conexión activa en la consulta productiva.

**7. ¿Qué datos personales procesan?**  
Identidad/contacto (nombre, documento, correo corporativo; correo personal de cesado enmascarado/destino), datos laborales/organizacionales, vacaciones/planificación, remuneraciones/ledger/ceses, documentos PDF/HTML y logs de seguridad (IP/User-Agent/hashes). El inventario está en `02-arquitectura...`; requiere validación del DPO (DAT-01/DAT-05).

---

## B. Identidad y autenticación

**8. ¿Existe login con usuario y contraseña?**  
No. El único flujo es Microsoft Entra ID (`AuthController`/`Login.razor`); no hay endpoint de contraseña ni campo de contraseña en `Usuarios`. Existe código legado no usado y valores históricos `AuthenticationSource='Local'` que deben retirarse/documentarse (H-19).

**9. ¿Cómo validan el token de Microsoft?**  
El handler OIDC valida firma/emisor/audiencia con configuración estándar; adicionalmente `EntraIssuerValidator` exige que el emisor coincida exactamente con un tenant permitido y `EntraOidcEvents` verifica `tid`, `oid` y email. La autoridad es el tenant principal o `organizations` cuando hay multitenencia configurada.

**10. ¿Cómo evitan que usuarios de otro tenant entren?**  
Doble control: validación de emisor contra `AllowedTenants` y verificación del claim `tid` en `OnTokenValidated`. Además, el usuario debe existir activo en `Usuarios` y coincidir por email único. Debe confirmarse que `AdditionalTenants` solo contiene directorios corporativos (H-21).

**11. ¿Validan la audiencia del token?**  
Sí, por el comportamiento estándar del handler OIDC con el `ClientId` configurado; no se desactiva la validación. La evidencia es la configuración de `Program.cs:178-209` y `EntraOptions`.

**12. ¿Usan PKCE?**  
Sí: `ResponseType=code`, `UsePkce=true` (`Program.cs:184-185`).

**13. ¿Guardan tokens de Microsoft de los usuarios?**  
No: `SaveTokens=false` y `GetClaimsFromUserInfoEndpoint=false` (`Program.cs:187-189`). La app usa la identidad del `id_token`, no llama a Graph con token de usuario.

**14. ¿Qué permisos tiene la app de login?**  
Scopes `openid profile email`. Los permisos efectivos del App registration/consentimiento deben evidenciarse con el equipo corporativo de Entra (H-21).

**15. ¿Cómo se protege la cookie de sesión?**  
En producción: nombre `__Host-ibr.auth`, `HttpOnly`, `Secure`, `SameSite=Lax`, `Path=/`; expiración deslizante 30 min y absoluta 8 h; revalidación de cuenta activa cada 5 min. En Development se relaja Secure/nombre para pruebas locales.

**16. ¿MFA y Conditional Access están aplicados?**  
La app delega en Entra ID y no implementa MFA propia ni valida `amr`/`acrs`. La aplicación de MFA/CA es un control corporativo que debe evidenciarse con Entra ID (H-21).

**17. ¿Cómo revocan el acceso de un usuario desactivado?**  
En nuevos logins `AuthService` exige `IsActive=true`; en peticiones HTTP `ConfiguredCookieEvents` revalida contra BD cada 5 min y rechaza si no está activo. En circuitos Blazor ya abiertos puede haber una ventana de persistencia hasta navegación/expiración; identificado como H-08 y pendiente de prueba local.

**18. ¿Cómo cierran sesión?**  
La UI llama `/api/auth/logout`, que cierra la cookie de la app. No se revoca la sesión de Entra ni se invalidan centralmente circuitos abiertos; el endpoint no exige antiforgery (bajo impacto). Ver H-08/H-13.

**19. ¿Cómo protegen el portal externo de ceses?**  
Token aleatorio de 32 bytes hasheado SHA-256, OTP de 6 dígitos hasheado PBKDF2 con salt, comparación de tiempo constante, máximo 5 intentos, expiración de OTP/enlace, revocación de accesos previos, cookie `ExternalPortal` limitada a `/externo` y 30 min, rate limiter. Debilidades: token en query string y rate limiter global sin partición (H-09/H-14).

**20. ¿Hay cuentas técnicas?**  
No hay un campo formal de “cuenta técnica”. Producción tiene 865 cuentas activas ligadas a empleados; solo 6 con identidad Entra vinculada y 1 con `CanImpersonate`. En auditorías funcionales, actores como “Sistema” o procesos Buk se guardan como texto libre (H-05/H-19).

---

## C. Autorización y segregación

**21. ¿La autorización se valida en el servidor?**  
Sí para controladores y servicios de dominio: `FallbackPolicy` exige autenticación, cada controlador tiene política explícita (prueba `EndpointAuthorizationArchitectureTests`), y el acceso por portal se resuelve desde BD (`PortalAccessService`). Excepción: algunas acciones administrativas invocadas directamente por circuitos Blazor no verifican rol en el servicio (H-03).

**22. ¿Cómo funcionan los permisos por portal?**  
Cada portal tiene `Code`, `RoleID` y usuarios directos en `UserPortals`. `PortalAccessService` deniega si la cuenta está inactiva o si no existe asignación directa ni rol coincidente. `PortalLayout` y los controladores usan la misma fuente.

**23. ¿Los roles administrativos se exigen en el servidor?**  
En los controladores que usan `EffectiveStaff`, `IntegrationsAdmin` o `RemuneracionesAdmin`, sí. En varias páginas de Gestión Maestros los servicios se invocan directamente desde el circuito y solo se exige acceso al portal; es un hallazgo alto (H-03).

**24. ¿Cómo se impide que un jefe vea colaboradores fuera de su equipo?**  
En Vacaciones/Planificación se usa `EffectiveUserContext` y `unrestricted:false`; un usuario ordinario queda limitado a su árbol (`VacationTeamService`), mientras Admin/RRHH mantienen alcance global. Los controladores validan empleado IBR y devuelven 404/Forbidden según corresponda.

**25. ¿Cómo se separan los datos entre empresas?**  
Parcialmente. Remuneraciones (workbench/detalle/ledger), Vacaciones, Planificación y Auditoría FIFO validan `CompanyID=2` o scope; **Ceses y Movimientos de Vacaciones no validan empresa en varios endpoints/servicios**, y `CesesController.Update` persiste antes del 404 por empresa. Es un hallazgo alto (H-04) que debe corregirse antes de considerar la segregación multiempresa completa.

**26. ¿Puede un usuario manipular un `employeeId` en la URL?**  
En Vacaciones/Planificación se valida scope y empresa; en RemuneracionesController se valida empleado IBR; en Movimientos de Vacaciones y varios endpoints de Ceses no hay esa validación (H-04). Los servicios de Ceses cargan por ID sin filtro de empresa.

**27. ¿Se puede acceder directamente a la API sin pasar por la interfaz?**  
Sí, la API es parte del mismo host y está pensada para ser invocada por HTTP/Blazor; exige cookie de sesión y política por endpoint. No hay autenticación de máquina separada; se debe proteger la cookie y el antiforgery (H-13). Las rutas de Gestión Maestros son páginas Blazor, no API REST.

**28. ¿Cómo se protegen PDFs, vistas previas y exportaciones?**  
Se generan en memoria/`SkiaSharp`; las vistas previas usan data URL base64 y el CSV se descarga desde el navegador. El acceso depende de la autorización de la página/servicio; no se encontró endpoint de descarga independiente. Los datos también quedan embebidos en HTML/notificaciones en BD y en correos; revisar retención/exportación con DPO (H-15/H-17).

**29. ¿La suplantación es de solo lectura?**  
Sí. `ImpersonationReadOnlyFilter` bloquea mutaciones `/api` bajo suplantación (excepto auth/impersonación) y `ImpersonationWriteGuard` lo verifica en servicios de Blazor/API consultando `Log_Impersonation`; la excepción de Development está desactivada por defecto. La ventana de suplantación es 30 min, máximo 2 renovaciones (tope 90 min).

**30. ¿La suplantación está auditada?**  
Sí, en `Log_Impersonation` con admin, empleado suplantado, cuenta resuelta, modo, IP, inicio/fin, renovaciones y motivo de cierre. Producción tenía 222 registros, 1 administrador y 0 abiertas a la fecha de corte. No se debe duplicar esa tabla; falta vincular operaciones funcionales al actor real/efectivo en nuevas auditorías (H-05/AUD-06).

**31. ¿Cómo se evita que un administrador suplante a otro administrador?**  
`ImpersonationService` rechaza si el objetivo tiene `CanImpersonate`; exige cuenta activa y empleado de IBR. La deuda de separar permisos de administración/suplantación y QA está documentada en `docs/operaciones/deuda.md` y debe revisarse (AUT-13).

---

## D. Seguridad de aplicación

**32. ¿Hay riesgo de SQL Injection?**  
La revisión estática no encontró SQL dinámico ni `FromSqlRaw`; se usa EF Core parametrizado. El único `ExecuteSqlRaw` es `SELECT 1` constante en health. No se realizó pentesting activo en esta fase.

**33. ¿Hay riesgo de XSS?**  
No se encontraron `Html.Raw`, `MarkupString`, `innerHTML`, `document.write` ni `eval`; Razor codifica por defecto y los builders de correo revisados escapan con `WebUtility.HtmlEncode`. Debe mantenerse revisión al añadir componentes/JS.

**34. ¿Hay CSRF?**  
Parcialmente mitigado: cookie `SameSite=Lax` + `__Host-` en producción reducen el riesgo cross-site; solo `ImpersonationController` valida antiforgery explícitamente y el logout lo ignora. No hay antiforgery uniforme en APIs mutantes; es H-13 y debe cerrarse o documentar aceptación compensatoria.

**35. ¿Hay IDOR/Broken Access Control?**  
Sí, en Ceses y Movimientos de Vacaciones por falta de filtro de empresa; no se encontró en Vacaciones/Planificación/RemuneracionesController (que validan scope/empresa). Ver H-04.

**36. ¿Hay SSRF?**  
El código usa clientes HTTP con URLs configuradas en BD/configuración; no hay llamadas HTTP con URL arbitraria de usuario final, pero un usuario con acceso a Gestión Maestros/conexiones puede configurar `BaseUrl`, `TokenEndpoint` y `SecretKey` sin allowlist ni bloqueo de IPs privadas/metadatos. Es un riesgo alto confirmado en código (H-02).

**37. ¿Hay carga de archivos?**  
No se encontraron endpoints `IFormFile` ni carga de archivos en el alcance revisado; no aplica control de antivirus/validación de archivos por ahora.

**38. ¿La generación de PDF/HTML es segura?**  
Los PDFs se generan con SkiaSharp (no interpretan HTML); los correos/HTML revisados escapan contenido dinámico. El riesgo principal es privacidad/retención de PDFs/HTML con datos laborales y su exposición en BD/correos (H-15).

**39. ¿Se exponen trazas o información técnica?**  
`Error.razor`/`UseExceptionHandler` en Producción son genéricos; sin embargo algunos controladores devuelven `exception.Message` o mensajes de Graph a usuarios autenticados (H-16, bajo). No se observaron stack traces al cliente en la revisión.

**40. ¿Hay CORS abierto?**  
No. No existe `AddCors`/`UseCors` y Azure `siteConfig.cors=null`; prevalece same-origin.

**41. ¿Tienen cabeceras de seguridad?**  
HTTPS/HSTS (no-Development) y redirección HTTPS sí; faltan CSP, `X-Frame-Options`/`frame-ancestors`, `X-Content-Type-Options`, `Referrer-Policy` y `Permissions-Policy` explícitos (H-10).

**42. ¿Hay rate limiting?**  
Solo en los 4 POST del portal externo de ceses (fixed window 30/min global, sin partición por IP). No hay rate limiting en login/API general; es H-14.

**43. ¿Los circuitos Blazor/WebSockets son seguros?**  
El hub `_blazor` es anónimo a nivel transporte por necesidad de negociación, pero la autorización real es por cookie/OIDC y `[Authorize]` por página/componente. No se revalida la cookie en cada acción del circuito y un circuito abierto puede sobrevivir a desactivación hasta navegación/expiración (H-08). App Service tiene `webSocketsEnabled=false`; validar transporte (H-20).

**44. ¿Las dependencias tienen vulnerabilidades conocidas?**  
El escaneo NuGet de `Ibr.Web` (incluyendo transitivas) no reportó paquetes vulnerables a la fecha. Bootstrap local es 5.3.3; no hay SCA JS ni inventario formal (H-18). Repetir escaneo en cada release y añadir SCA JS.

---

## E. Secretos y Azure

**45. ¿Hay secretos en el código, appsettings o historial Git?**  
No se encontraron secretos literales en el árbol actual; `appsettings` no contiene cadena de conexión ni client secrets; `.gitignore` y `scripts/publish.ps1` incluyen controles; el historial solo mostró referencias a documentación/pruebas/placeholders. Los secretos productivos están en Key Vault. No se imprimieron valores.

**46. ¿Cómo accede la app a Key Vault?**  
App Service tiene identidad administrada SystemAssigned con rol `Key Vault Secrets User` sobre `kv-ibrmanagement-prod`; `KeyVault__Uri` está configurado como app setting. Key Vault tiene RBAC, soft delete 90 días y purge protection.

**47. ¿Los secretos se rotan y expiran?**  
No hay evidencia de expiración/rotación formal: los 8 secretos listados están habilitados sin fecha de expiración visible y fueron creados entre nov-dic 2026. Es H-12; definir política y automatización.

**48. ¿Azure SQL está cifrado y usa autenticación segura?**  
Sí: `azureAdOnlyAuthentication=true` (sin SQL auth), TDE `Enabled` con AES-256 y `is_encrypted=true`, TLS mínimo 1.2. El usuario de app `app-ibrmanagement-prod` es external user con solo `db_datareader`/`db_datawriter`, sin `db_owner`.

**49. ¿El firewall de Azure SQL está restringido?**  
Tiene red pública habilitada y 17 reglas `/32` (IPs de salida de App Service, una IP de oficina y tres IPs históricas de cliente), sin `AllowAzureServices 0.0.0.0` observada. Es funcional pero requiere depuración y evaluación de Private Endpoint/VNet (H-11).

**50. ¿Hay HTTPS obligatorio y TLS mínimo?**  
Sí: App Service `httpsOnly=true`, `minTlsVersion=1.2`; SQL `minimalTlsVersion=1.2`; certificados SNI activos para `ibr.pe` y `www.ibr.pe` con vencimiento 2027-06-10.

**51. ¿Está habilitado el despliegue FTP/SCM?**  
Basic Auth de SCM y FTP está deshabilitado (`allow=false`), pero `ftpsState=FtpsOnly` mantiene FTPS habilitado y `scmIpSecurityRestrictions` permite Any. Recomendación: deshabilitar FTP si no se usa y restringir SCM por red/Entra (H-11). No se consultaron credenciales de publicación.

**52. ¿Azure SQL Auditoría y diagnostic settings están activos?**  
No. `auditingSettings/default` está `Disabled` (retención 0, sin destino Azure Monitor) y `diagnostic settings` devolvió vacío para App Service, SQL, Key Vault y Application Insights. Defender for App Service/SQL/Key Vault está en Free. Es H-06, alto.

**53. ¿Hay respaldos y capacidad de restauración?**  
Sí hay PITR de 7 días con backup diferencial cada 12 h y `earliestRestoreDate` reciente, pero sin LTR (weekly/monthly/yearly 0), redundancia `Local`, sin zona redundante y sin evidencia de prueba de restauración. Es H-07.

**54. ¿Application Insights está configurado?**  
Sí a nivel plataforma: recurso `app-ibrmanagement-prod`, agente App Service `~3`, modo `Recommended`, ingesta LogAnalytics, retención 90 días. No hay SDK ni eventos custom en código; no sirve como analítica de negocio y requiere revisar scrubbing de PII en query strings (H-09).

**55. ¿Hay WAF/Front Door/Private Endpoint?**  
No se observaron en el grupo de recursos/consultas realizadas. App Service y Key Vault tienen acceso público; SQL tiene red pública con firewall. Es una brecha de endurecimiento a evaluar según política corporativa (H-11).

---

## F. Privacidad, auditoría y respuesta a incidentes

**56. ¿Pueden saber quién accedió al sistema?**  
Hoy no de forma completa desde la aplicación: no hay tabla de logins/sesiones; el único indicador indirecto es `ExternalSubject` (6 cuentas vinculadas). Se depende de Entra sign-in logs/Application Insights de plataforma, no integrados ni retenidos como evidencia de auditoría. Es H-05/AUD-01.

**57. ¿Pueden saber quién realizó una operación y qué modificó?**  
Parcialmente. Existen auditorías funcionales (conciliación, histórico de remuneraciones, historial de ceses, movimientos, planes, integraciones, suplantación) con fecha y actor; sin embargo el actor es texto libre en varios casos, no hay auditoría de Gestión Maestros/cambios administrativos ni de accesos/lecturas. Ver AUD-04/AUD-05.

**58. ¿Pueden saber si una acción ocurrió durante suplantación?**  
El ciclo de suplantación sí está en `Log_Impersonation` (inicio/fin/renovaciones/IP); las operaciones funcionales no siempre guardan `ImpersonationLogID` ni actor real/efectivo. Además la suplantación es de solo lectura, por lo que no debería haber escrituras bajo suplantación en producción.

**59. ¿Registran accesos denegados y errores de autenticación?**  
No en BD. Hay logs de consola en algunos rechazos de `AuthService` (correo enmascarado), pero no persistencia ni correlación; `LoginAttemptGuard` no se usa. Se debe activar monitoreo centralizado/alertas (H-05/H-06).

**60. ¿Registran actividades administrativas?**  
No de forma completa. Cambios en usuarios, roles, portales, secciones, conexiones y automatizaciones desde Gestión Maestros no generan bitácora con actor; algunas tablas tienen `UpdatedAt` pero no identidad. Es H-03/H-05.

**61. ¿Registran ejecuciones automáticas?**  
Sí: `IntegrationRuns`/`IntegrationFlowRuns` guardan trigger (Cron/Flow/Manual), estado, conteos, inicio/fin y `TriggeredByUserID` cuando es manual; también `SyncBukLog`, `ZohoSyncLog`/`ZohoSyncEstado`. No cubren accesos ni cambios administrativos.

**62. ¿Pueden detectar incidentes de seguridad?**  
Limitadamente. Sin diagnostic settings, SQL auditing ni Defender activo (salvo Foundational CSPM/Discovery), la detección depende de Application Insights y revisión manual; no hay alertas de seguridad verificadas. Es H-06.

**63. ¿Hay PII en logs o telemetría?**  
Sí hay rutas de riesgo: número de documento en query string de un GET de ceses, token externo en URL, documentos en notas de `IntegrationRuns`, documentos en logs de error Zoho, e IP/User-Agent en logs. Application Insights de plataforma sin scrubbing puede capturar query strings. Es H-09/H-15.

**64. ¿Cuál es la política de retención de datos y logs?**  
No hay política formal ni job de limpieza para logs/auditorías/notificaciones; los backups tienen 7 días; los accesos externos expiran por configuración. Requiere definición con el DPO (H-15). No afirmar cumplimiento de retención hasta contar con política aprobada.

**65. ¿Los correos y PDFs exponen datos sensibles?**  
Sí, contienen datos laborales/remunerativos y se envían por Microsoft Graph con copia en Sent Items; hay PDFs/HTML embebidos en BD. Están cifrados en tránsito por HTTPS/TLS, pero deben validarse destinatarios, RBAC del buzón, retención y base legal con protección de datos (DAT-07/DAT-08).

---

## G. Cierre para el auditor

**66. ¿La aplicación cumple OWASP ASVS 5.0?**  
No se declara cumplimiento total. La matriz `03-matriz-de-controles-de-seguridad.md` muestra controles implementados/verificados y brechas (H-01 a H-21). Existe una base sólida en autenticación OIDC, cookies, autorización por portal/rol, suplantación de solo lectura y cifrado Azure, pero hay hallazgos altos y medios que deben remediarse o evidenciarse antes de afirmar conformidad.

**67. ¿Qué deben presentar primero a la auditoría?**  
1) `03-matriz-de-controles-de-seguridad.md`; 2) `04-hallazgos-y-vulnerabilidades.md` con plan de remediación; 3) `05-evidencias-para-auditoria.md`; 4) evidencias corporativas de Entra/Azure/DPO pendientes; 5) evidencia de cierre de H-01 a H-06 y pruebas de regresión.

**68. ¿Qué no se pudo verificar en esta fase y debe declararse como pendiente?**  
MFA/Conditional Access, permisos/consentimiento/redirect URIs del App registration, RBAC for Applications de Graph, sign-in logs, alertas y diagnóstico a nivel tenant, contrato/DPA con proveedores, aprobación de retención/minimización por DPO, y pruebas activas de penetración o carga (no autorizadas en esta fase).

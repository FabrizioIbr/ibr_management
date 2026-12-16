# 02 — Arquitectura y flujos de información

**Alcance:** arquitectura lógica/física, límites de confianza, superficie de exposición, jobs, integraciones y datos procesados.  
**Fuentes:** código `src/`, `appsettings*.json`, documentación operativa, consultas `SELECT` de solo lectura a `sqldb-ibrmanagement` y consultas de solo lectura a Azure CLI.

---

## 1. Resumen de arquitectura

iBr EKOS se despliega como **un único artefacto/proceso** `Ibr.Web` en Azure App Service (Linux, .NET 10). Ese proceso contiene:

- UI **Blazor Server** con componentes Radzen.
- API REST ASP.NET Core (`Ibr.Api`).
- Autenticación OIDC contra **Microsoft Entra ID** y cookie de sesión de la aplicación.
- Servicios de dominio/aplicación/infraestructura (`Ibr.Application`, `Ibr.Infrastructure`, `Ibr.Domain`).
- **Jobs internos** ejecutados en el mismo proceso: planificador de integraciones (`IntegrationSchedulerService`), limpieza de ejecuciones colgadas (`StaleIntegrationRunsCleanup`), calentamiento de BD (`DatabaseWarmupService`) y jobs de integración/automatización.

No existe un worker separado, API gateway, WAF ni microservicio independiente. Escalar la app escala conjuntamente UI, API, jobs y conexiones a BD.

### 1.1 Componentes de infraestructura verificados (solo lectura)

| Componente | Configuración observada | Observación de seguridad |
|---|---|---|
| Azure App Service | `app-ibrmanagement-prod`, Linux `DOTNETCORE\|10.0`, `alwaysOn=true`, estado Running, `httpsOnly=true`, `minTlsVersion=1.2`, `ftpsState=FtpsOnly`, `remoteDebuggingEnabled=false`, `webSocketsEnabled=false`, `http20Enabled=false` | HTTPS/TLS correctos; SCM y FTP con Basic Auth deshabilitado; FTPS aún habilitado; sin restricciones de entrada (`Allow all`); red pública habilitada |
| Dominios y certificados | `ibr.pe` y `www.ibr.pe` con `SniEnabled`; certificados válidos hasta 2027-06-10 | Renovación futura debe monitorearse; no hay evidencia de HSTS preload |
| Azure SQL | `sql-ibrmanagement-prod` / `sqldb-ibrmanagement`, `GP_S_Gen5_1`, `azureAdOnlyAuthentication=true`, TLS mínimo 1.2, red pública habilitada | TDE AES-256 activo; sin auditoría SQL activa; PITR 7 días; sin LTR; redundancia local; sin zona redundante |
| Identidad de App Service | Identidad administrada asignada por el sistema; rol `Key Vault Secrets User` sobre Key Vault | Correcto para lectura de secretos; no se observaron roles adicionales de Azure en el alcance consultado |
| Key Vault | `kv-ibrmanagement-prod`, SKU Standard, RBAC habilitado, soft delete 90 días, purge protection activo, acceso público habilitado, `defaultAction=Allow`, sin private endpoint | Controles de borrado/RBAC correctos; falta restricción de red/private endpoint si la política lo exige; secretos sin fecha de expiración |
| Microsoft Entra ID | Login OIDC multitenant permitido solo para inquilinos configurados (`TenantId` y `AdditionalTenants`); scopes `openid profile email`; sin tokens de usuario guardados | MFA/Conditional Access/permisos de app deben evidenciarse con el equipo corporativo de Entra |
| Microsoft Graph | Servicio `GraphMailService` con `client_credentials` y `Mail.Send` sobre buzón remitente (restricción por RBAC for Applications según código/documentación) | Verificar permiso mínimo y restricción al buzón con el equipo corporativo; `SaveToSentItems=true` conserva copias en buzón remitente |
| Application Insights | Recurso `app-ibrmanagement-prod` (Chile Central), agente de App Service `~3`, modo `Recommended`, ingesta en Log Analytics, retención 90 días | Telemetría técnica de plataforma; no hay SDK/eventos personalizados en código; riesgo de query strings con PII sin scrubbing |
| Integraciones | Buk (header `auth_token`, secreto en Key Vault), Zoho CRM/Inventory (OAuth refresh token en Key Vault), conexión interna `Sistema (interno)` sin credencial; Google Drive/Gmail soportado por código pero sin conexión activa en producción | URLs, claves de secreto y endpoints OAuth configurables desde Gestión Maestros; sin lista blanca de destino |
| Alertas / correo | Microsoft Graph `sendMail` desde buzón corporativo; PDFs adjuntos generados por `SkiaSharp` | Datos laborales/remunerativos salen por correo; validar con protección de datos |

---

## 2. Diagrama de arquitectura y seguridad

```mermaid
flowchart TB
    subgraph Internet["Internet / usuarios"]
        U["Usuarios internos<br/>navegador"]
        EXT["Extrabajador cesado<br/>navegador"]
        ATT["Posible atacante<br/>no autenticado"]
    end

    subgraph Entra["Microsoft Entra ID (corporativo)"]
        OIDC["App registration login<br/>OIDC code + PKCE<br/>openid profile email"]
        GRAPH["Microsoft Graph<br/>sendMail (client credentials)"]
        CA["MFA / Conditional Access<br/>administrado por corporativo"]
    end

    subgraph Azure["Suscripción Azure / rg-ibrmanagement-prod"]
        APP["Azure App Service<br/>app-ibrmanagement-prod<br/>Linux .NET 10<br/>Blazor Server + API + Jobs"]
        AI["Application Insights<br/>agente ~3 / Log Analytics<br/>retención 90 días"]
        KV["Azure Key Vault<br/>kv-ibrmanagement-prod<br/>RBAC · soft delete · purge protection"]
        SQL["Azure SQL<br/>sqldb-ibrmanagement<br/>TDE AES-256 · AD-only"]
        SQLFW["Firewall SQL<br/>IPs App Service + IPs oficina/cliente"]
    end

    subgraph Ext["Terceros / integraciones"]
        BUK["Buk<br/>API empleados/vacaciones"]
        ZOHO["Zoho CRM / Inventory<br/>Kardex y solicitudes"]
        MAILBOX["Buzón remitente<br/>portal-management"]
    end

    U -->|HTTPS 443<br/>cookie __Host-ibr.auth| APP
    EXT -->|HTTPS 443<br/>link token + OTP<br/>cookie /externo| APP
    ATT -.->|HTTPS<br/>superficie pública| APP

    APP -->|OIDC challenge/callback| OIDC
    OIDC -->|id_token| APP
    CA -.-> OIDC
    APP -->|client credentials| GRAPH
    GRAPH -->|sendMail| MAILBOX
    MAILBOX -->|correo / PDF| U
    MAILBOX -->|correo / PDF| EXT

    APP -->|Managed Identity<br/>secretos| KV
    APP -->|TDS 1433 TLS 1.2<br/>usuario externo db_datareader/db_datawriter| SQL
    SQLFW --> SQL
    APP -->|HTTPS salida<br/>token en header| BUK
    APP -->|HTTPS salida<br/>OAuth refresh token| ZOHO
    APP -->|telemetría HTTP/servidor| AI

    classDef boundary fill:#f8fafc,stroke:#334155,stroke-dasharray: 5 5;
    classDef azure fill:#eff6ff,stroke:#1d4ed8;
    class Internet,Entra,Ext,Azure boundary;
    class APP,AI,KV,SQL,SQLFW azure;
```

### 2.1 Límites de confianza

| Límite | Dentro | Fuera | Controles existentes | Brechas relevantes |
|---|---|---|---|---|
| Internet ↔ App Service | Proceso `Ibr.Web` | Usuarios, extrabajadores, atacantes | HTTPS obligatorio, TLS 1.2, cookie segura, OIDC, `[Authorize]`, políticas | App Service público sin restricciones de entrada; confianza total en `X-Forwarded-*`; sin WAF; falta CSP/headers |
| App Service ↔ Entra ID | App | Directorio corporativo | PKCE, validación de emisor/tenant, `tid` doble verificación, scopes mínimos | MFA/CA y permisos de app no verificables desde repositorio; multitenencia debe confirmarse |
| App Service ↔ Key Vault | App | Vault | Managed Identity + RBAC `Key Vault Secrets User`; soft delete/purge | Vault público con `defaultAction=Allow`; secretos sin expiración |
| App Service ↔ Azure SQL | App | SQL | AD-only, TDE, usuario de app solo lectura/escritura, sin `db_owner` | SQL público con firewall de IPs; sin auditoría SQL; sin private endpoint; retención de backups corta |
| App Service ↔ proveedores externos | App | Buk, Zoho, Graph | HTTPS, credenciales en memoria/Key Vault, redacción de headers sensibles en logs | `BaseUrl`/`TokenEndpoint`/`SecretKey` configurables sin allowlist → SSRF/exfiltración |
| App Service ↔ correo | App | Buzón/Graph | HTML escapado, remitente configurado, reintentos | Correos con datos personales/remunerativos y PDFs; validar cifrado en tránsito corporativo y retención del buzón |
| Portal externo ceses | Mismo App Service, cookie `/externo` | Extrabajador cesado | Token aleatorio hasheado, OTP PBKDF2, intentos limitados, expiración, rate limiter | Token en query string; rate limiter global no particionado; logs con IP/User-Agent |
| Circuitos Blazor | Proceso App | Navegador autenticado | Hub anónimo solo transporte; cookie/OIDC; `[Authorize]` por componente; layout resuelve portal | Acciones administrativas invocadas directamente en circuito no siempre verifican rol; revocación de sesión en circuito abierto |
| Jobs internos | Mismo proceso App | Datos DB/proveedores | Planificador persistente, ejecuciones en `IntegrationRuns`/`IntegrationFlowRuns`, `AllowManualRun` | Algunas reglas se invocan desde UI sin política de rol; ejecuciones manuales pueden ser iniciadas desde Gestión Maestros |

---

## 3. Superficie de exposición

### 3.1 Endpoints públicos / anónimos

| Superficie | Método / ruta | Control | Observación |
|---|---|---|---|
| Página de login | `GET /login` | `[AllowAnonymous]`, layout vacío | Solo muestra botón Microsoft; sin contraseña local |
| Inicio OIDC | `GET /api/auth/microsoft` | `[AllowAnonymous]` | Sanitiza `returnUrl`; inicia challenge OIDC |
| Logout | `POST /api/auth/logout` | `[AllowAnonymous]`, `[IgnoreAntiforgeryToken]` | Cierra cookie; susceptible de logout CSRF (bajo) |
| Health live | `GET /health`, `/health/live` | `[AllowAnonymous]` | Respuesta mínima `{status:ok}`; no toca BD |
| Health ready | `GET /health/ready` | `Authenticated` | Comprueba BD con `SELECT 1` constant |
| Página no encontrada | `GET /not-found` | `[AllowAnonymous]` | Reejecutada por status code pages; no expone trazas |
| Portal externo ceses | `/externo/ceses/*` (páginas GET y POST de auth) | `[AllowAnonymous]`, cookie `ExternalPortalCookies`, rate limit `ExternalCeses` | Acceso por token + OTP; `RequireRateLimiting` en endpoints POST |
| Hub Blazor | `/_blazor` y subrutas | Anónimo a nivel de transporte por convención | Autenticación real por cookie/OIDC y autorización por componente/página; revisar endurecimiento |
| Assets estáticos | `MapStaticAssets()` | `[AllowAnonymous]` | Solo CSS/JS/imágenes/fuentes |

### 3.2 Superficie autenticada y administrativa

Todos los controladores exigen política explícita (prueba de arquitectura `EndpointAuthorizationArchitectureTests`) y las páginas/componentes usan `[Authorize]` o política de portal. Resumen por controlador:

| Controlador / módulo | Política | Uso |
|---|---|---|
| `VacationTeamController` (`api/vacaciones`) | `Portal:ControlVacaciones` | Dashboard, saldos, solicitudes, periodos y resumen de colaborador con alcance jerárquico |
| `PlanificacionController` (`api/planificacion/matriz`) | `Portal:ControlVacaciones` | Matriz del equipo del usuario efectivo IBR |
| `VacationsController` (`api/vacations`) | `Portal:ControlVacaciones` | KPIs, solicitudes, búsqueda y detalle con alcance por rol/empresa |
| `RemuneracionesController` (`api/remuneraciones`) | `RemuneracionesRead` / `RemuneracionesWrite` | Empleados, periodos, detalle y edición de celda de ledger; valida empresa IBR |
| `VacationMovementsController` (`api/vacaciones/movimientos`) | `RemuneracionesRead` / `RemuneracionesWrite` | Saldo y escritura de movimientos; **no valida CompanyID en controlador** |
| `VacationLedgerAuditController` (`api/vacaciones/colaborador`) | `RemuneracionesRead` | Auditoría FIFO; valida empresa IBR |
| `CesesController` (`api/ceses`) | `RemuneracionesRead/Write/Admin` | Expedientes, diagnóstico, activos, liquidaciones, pagos, Buk/Zoho; varios POST/PUT **no validan empresa** |
| `VacationConfigController` (`api/configuracion/vacaciones`) | `EffectiveStaff` (rol efectivo `System_Admin` o `RRHH`) | Lectura/escritura de configuración de vacaciones |
| `IntegrationsController` (`api/integrations`) | `IntegrationsAdmin` (portal GM + `System_Admin` efectivo) | Prueba de conexión solo Development; ejecución manual de endpoints |
| `MailController` (`api/mail/test`) | `IntegrationsAdmin` | Envío de correo de prueba |
| `MasterDataController` (`api/base-maestra`) | `EffectiveStaff` | Endpoints retirados que devuelven error funcional |
| `ImpersonationController` (`api/impersonation`) | `ActorCanImpersonate` + antiforgery en POST | Inicio/renovación/fin de suplantación y estado |
| `HealthController` (`/health/ready`) | `Authenticated` | Sonda de BD |
| Gestión Maestros (Blazor) | `[Authorize]` + acceso a portal Gestión Maestros (Portal 2) | Usuarios, roles, portales, secciones, empleados, conexiones, endpoints, automatizaciones; acciones sensibles invocan servicios directamente desde el circuito |
| Remuneraciones / Ceses / Control Vacaciones (Blazor) | `[Authorize]` y/o políticas `RemuneracionesAdmin`, `RemuneracionesRead/Write` | Vistas y acciones funcionales; el layout exige acceso al portal de la ruta |

> **Observación de exposición:** el portal de Gestión Maestros concentra funciones administrativas y de integraciones. En producción solo existe un usuario con rol `System_Admin`, pero el diseño de autorización de varias acciones administrativas depende del acceso al portal y no de una verificación de rol en el servicio.

### 3.3 Jobs y procesos automáticos

Hosted services en `Ibr.Web` (`Program.cs`):
- `IntegrationSchedulerService` (cada minuto; ejecuta endpoints/flujos por cron).
- `StaleIntegrationRunsCleanup` (al arrancar; cierra ejecuciones colgadas).
- `DatabaseWarmupService` (calentamiento de modelo/conexión al arrancar).

Endpoints/jobs registrados en `IntegrationEndpoints` (producción, consulta `SELECT`):

| Endpoint | Categoría | Cron / ejecución | Manual | Observación |
|---|---|---|---|---|
| `companies` | Integración externa Buk | Sin cron | Sí | Empresas |
| `vacation-employee` | Integración externa Buk | Sin cron | Sí | Habilitado=false en producción |
| `vacations` | Integración externa Buk | `0 3,12,17 * * *` | Sí | Solicitudes/períodos |
| `vacation-definitions` | Integración externa Buk | Sin cron | Sí | Definiciones |
| `indicators-snapshot` | Proceso interno | `0 5 * * *` | Sí | Snapshots de indicadores |
| `employees` | Integración externa Buk | `0 4 * * *` | Sí | Empleados/organización |
| `employees-history` | Integración externa Buk | Sin cron | Sí | Historial por documentos (máx. 500) |
| `vacation-alerts-generate` | Comunicación automática | `0 6 15 * *` | Sí | Generación de alertas |
| `vacation-alerts-send` | Comunicación automática | `0 7 * * 1` | No | Envío de advertencias |
| `ceses-autosync` | Proceso interno | `0 8,13,18 * * *` | Sí | Sincronización de ceses |
| `vacation-consolidation` | Integración externa Buk | `0 7 * * *` | Sí | Consolidación vacacional |
| `indicators-opening` | Proceso interno | `0 5 * * *` | Sí | Apertura de ciclo |
| `cache-refresh` | Proceso interno | Sin cron | Sí | Refresco de caché general |

Los jobs registrados en DI incluyen Buk (`employees`, `employees-history`, `vacations`, `companies`, `vacation-definitions`, `vacation-employee`, `vacation-ledger`, `vacation-consolidation`), indicadores, alertas, ceses, `cache-refresh` y runners de flujos (`IntegrationFlowRunner`). Las ejecuciones automáticas/manuales quedan en `IntegrationRuns`/`IntegrationFlowRuns` con trigger, estado e identificador de usuario que disparó (cuando fue manual).

---

## 4. Flujos de información

### 4.1 Autenticación de usuarios internos

1. Usuario entra a `/login` y pulsa “Iniciar sesión con Microsoft”.
2. `AuthController.Microsoft` redirige a Entra con authorization code + PKCE y `returnUrl` sanitizado.
3. Entra autentica (MFA/CA según política corporativa) y devuelve `id_token` al callback `/signin-microsoft`.
4. `EntraOidcEvents.OnTokenValidated` valida `tid`, `oid`, email, emisor autorizado y tenant permitido; `AuthService.ResolveEntraUserAsync` busca en `Usuarios` un registro activo por `EmailCorporativo`, exige vínculo inmutable de `ExternalSubject` (`tid:oid`), actualiza `ExternalProvider/ExternalSubject/AuthenticationSource` si es el primer acceso y cierra suplantaciones abiertas.
5. `AuthPrincipalFactory.Create` construye claims: `UserID`, email, nombre, `EmployeeID` real, roles, `CanImpersonate`, `ExternalSubject`.
6. Cookie `__Host-ibr.auth` (producción) con `HttpOnly`, `Secure`, `SameSite=Lax`, expiración deslizante 30 min y tope absoluto 8 h.
7. En cada petición HTTP, `ConfiguredCookieEvents.ValidatePrincipal` valida caducidad absoluta, revalida cuenta activa contra BD (cacheada 5 min) y valida suplantación si existe.
8. La UI Blazor y la API autorizan con claims/políticas; `CurrentUserAccessor` resuelve el usuario efectivo (suplantado si aplica) para permisos y datos.

**Datos del flujo:** identidad Entra (email, nombre, `tid`, `oid`), `UserID`, rol, empleado, estado activo. No se persiste el token de Entra (`SaveTokens=false`).

### 4.2 Suplantación (modo Camaleón)

1. Administrador con `CanImpersonate=true` invoca `POST /api/impersonation` con antiforgery.
2. `ImpersonationService.StartAsync` valida actor activo, permiso, empleado objetivo de IBR (`CompanyID=2`), cuenta activa objetivo y que el objetivo no pueda suplantar; cierra suplantaciones abiertas del actor; inserta fila en `Log_Impersonation` con `AdminUserID`, `ImpersonatedEmployeeID`, `ResolvedAppUserID`, `ResolutionMode`, `Ip`, `StartedAt`.
3. Se reemite la cookie con claims de suplantación (`ImpersonatedEmployeeId`, `ImpersonationLogId`, expiración, renovaciones); el claim `EmployeeID` real no cambia.
4. `ImpersonationWriteGuard` y `ImpersonationReadOnlyFilter` bloquean escrituras en servicios y `/api`; ventana inicial 30 min, máximo 2 renovaciones (tope 90 min), validación contra el log en cada decisión.
5. Fin manual, expiración o nuevo login cierran la fila con `EndedAt`/`CloseReason`.

**Datos:** identidad del admin, empleado suplantado, cuenta resuelta, IP, marcas de tiempo. Es la única bitácora de suplantación y no debe duplicarse; las auditorías funcionales no registran siempre actor real vs efectivo.

### 4.3 Navegación y operaciones funcionales

- `PortalLayout` carga `Portals`/`PortalSections` y resuelve la ruta a portal/sección mediante `PortalDto.MatchLength`; no registra eventos de navegación.
- Las operaciones de Vacaciones/Remuneraciones/Ceses se ejecutan vía servicios de aplicación/infraestructura con `IImpersonationWriteGuard`.
- Algunas escrituras dejan evidencia en tablas funcionales (`Log_Impersonation`, `Planificacion_Conciliacion_Log`, `Remuneraciones_Historico_Auditoria`, `CesadoProcesoHistorial`, `PortalExternoConsultaLog`, `Vacaciones_Movimientos`, `Planificacion_Vacaciones`, `IntegrationRuns`, `IntegrationFlowRuns`, `MPAV_Auditoria`); otras solo quedan en logs estructurados o no tienen trazabilidad de actor (Gestión Maestros, edición manual de ledger).
- El detalle de brechas está en `03-matriz-de-controles-de-seguridad.md` y `04-hallazgos-y-vulnerabilidades.md`.

### 4.4 Portal externo de ceses

1. Remuneraciones genera un acceso externo para un expediente de cese; se crea fila en `PortalExternoAcceso` con `TokenHash` (SHA-256), `CodigoHash`/`CodigoSalt`, correo destino/enmascarado, expiración y estado; se envía un enlace con token en query string (`?t=...`) por correo Graph.
2. El extrabajador solicita OTP; se genera código de 6 dígitos, hash PBKDF2 con salt, expiración y límite de intentos; envío por Graph.
3. Al verificar OTP, se emite cookie del esquema `ExternalPortal` limitada a `/externo`, con claims de acceso y recurso; sesión de 30 min, sin sliding, expiración rígida.
4. Cada solicitud/consulta/denegación se registra en `PortalExternoConsultaLog` con IP, User-Agent, ruta, resultado, acceso y cese; el número de documento se maneja con hash cuando aplica.
5. El expediente se consulta solo si `CompanyID` es IBR y el acceso está vigente/no revocado.

**Datos:** correo personal del extrabajador (destino/enmascarado), token hash, OTP hash, IP, User-Agent, ruta y resultado. **Riesgo:** token en URL y logs con IP/User-Agent sin política de retención explícita.

### 4.5 Integraciones y correo

- **Buk:** conexión `BukPeru` con `ApiKeyHeader`, token en Key Vault; jobs consumen empleados, organizaciones, vacaciones, definiciones y consolidación; escrituras en tablas locales y bitácoras `SyncBukLog`/`IntegrationRuns`.
- **Zoho CRM / Inventory:** OAuth refresh token en Key Vault; sincronización de Kardex y solicitudes para ceses; logs `ZohoSyncLog`/`ZohoSyncEstado`.
- **Graph Mail:** `GraphMailService` obtiene token de aplicación con client credentials y envía correos HTML/PDF a destinatarios internos (alertas, planificación) y externos (invitaciones/OTP de ceses). Los destinatarios se validan por dominio en opciones de alertas/planificación.
- **Configuración de conexiones:** fila en `IntegrationConnections` guarda `BaseUrl`, `Provider`, `AuthType`, `AuthHeaderName` y `SecretKey` (nombre de la clave, no valor); el valor se resuelve de `IConfiguration` (Key Vault/entorno/User Secrets). `BaseUrl` y `SecretKey` son texto libre; `OAuth2RefreshToken` permite `TokenEndpoint` desde configuración hermana.

---

## 5. Datos personales, laborales y remunerativos tratados

Sin exponer valores concretos, la plataforma procesa las siguientes categorías:

| Categoría | Ejemplos de campos/tablas | Finalidad | Observaciones de privacidad |
|---|---|---|---|
| Identidad y contacto | Nombre, documento, correo corporativo, correo personal de cesado enmascarado/destino | Autenticación, gestión laboral, comunicación | Documento es PII sensible; correo personal de cesado es dato de contacto externo |
| Datos laborales y organizacionales | Empresa, área, cargo, jefe, fechas de ingreso/cese, tipo de contrato, régimen, jornada, estado | Gestión de vacaciones, ceses, reportes | Segmentación por empresa/área; datos de 419 empleados sin usuario app no acceden a plataforma |
| Vacaciones y planificación | Saldos, ledger, movimientos, planes, solicitudes, alertas, aprobaciones | Gestión vacacional | Datos de desempeño/ausencia; exportables a CSV/PDF/correo |
| Remuneraciones y ceses | Ledger remunerativo, convenios, acuerdos de compra, liquidaciones, netos, fechas de pago, estados de activos | Procesos de remuneraciones y cese | Datos financieros/laborales de alto impacto; acceso restringido a portal Remuneraciones/Ceses |
| Documentos y evidencias | PDFs de informes de gestión, HTML embebido con PDF/logo en notificaciones, Kardex/solicitudes de activos | Comunicación y sustento | PDFs/HTML almacenados en `Vacaciones_Notificaciones`/`Planificacion_Envios`; validar retención |
| Seguridad y auditoría | IP, User-Agent, correo enmascarado, hashes de documento/token, marcas de tiempo, actor, cambios | Trazabilidad y seguridad | Retención no definida; PII en algunos logs/notas; requiere validación del responsable de protección de datos |
| Credenciales y secretos | Tokens Buk/Zoho, client secrets de Entra/Graph, cadena de conexión SQL | Autenticación e integraciones | Almacenados en Key Vault; no expuestos en repositorio; sin expiración formal |

### 5.1 Flujos de salida de datos

- **Correos Microsoft Graph:** alertas de vacaciones, planificación, invitaciones/OTP de ceses; incluyen nombres, correos, saldos/fechas y PDFs; copia en Sent Items del buzón remitente (`SaveToSentItems=true`).
- **Exportaciones UI:** CSV de planificación de vacaciones (nombre, correo, días, vencimiento, prioridad, solicitudes) descargado en el navegador; PDFs de informe mostrados/descargados como data URL base64.
- **Integraciones salientes:** Buk/Zoho reciben solo lo necesario para sincronización; validar contratos, alcance de datos y tratamiento de proveedores con protección de datos.
- **Logs y telemetría:** consola/App Service, Application Insights y tablas de auditoría; revisar minimización y retención.

---

## 6. Activos críticos y clasificación sugerida

| Activo | Criticidad | Motivo |
|---|---|---|
| Cuentas y roles en `Usuarios`/`Usuarios_Roles` | Alta | Controlan acceso a datos laborales/remunerativos y administración |
| `Log_Impersonation` | Alta | Evidencia de suplantación y acceso privilegiado |
| Ledger de vacaciones, movimientos, planes y ceses | Alta | Integridad de datos laborales/remunerativos |
| Secretos en Key Vault (SQL, Entra, Graph, Buk, Zoho) | Crítica | Comprometerían datos e integraciones completas |
| Base Azure SQL y respaldos | Crítica | Confidencialidad, integridad y disponibilidad de datos personales/laborales |
| App Service y su identidad administrada | Crítica | Ejecuta toda la lógica y accede a secretos/BD/servicios externos |
| Portal externo de ceses | Alta | Expone datos de extrabajadores a Internet mediante token + OTP |
| Configuración de conexiones/endpoints/flujos | Alta | Puede dirigir tráfico saliente, ejecutar procesos y resolver secretos |

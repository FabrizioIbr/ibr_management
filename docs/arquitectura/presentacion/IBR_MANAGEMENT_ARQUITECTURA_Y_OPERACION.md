# iBr Management — Documento Maestro de Arquitectura y Operación

**Audiencia:** gerencia de IBR y equipos técnicos
**Estado del documento:** consolidado a partir del código vigente del repositorio
**Fecha de corte:** 1 de diciembre de 2026
**Alcance:** arquitectura, módulos funcionales, integraciones, seguridad, infraestructura Azure y operación en producción

> Este documento describe lo que el sistema **hace hoy**. Distingue de forma explícita entre lo
> **implementado y operativo**, lo **implementado pero no habilitado** y lo **proyectado**. No se
> documentan funcionalidades retiradas, tablas eliminadas ni arquitecturas históricas como si
> estuvieran activas. No contiene credenciales, tokens, identificadores sensibles, datos de
> empleados ni cadenas de conexión.

---

## Cómo leer este documento

Cada capacidad se etiqueta con uno de estos estados:

| Etiqueta | Significado |
|---|---|
| **Operativo** | Implementado en el código y habilitado por configuración para ejecutarse en producción. |
| **Implementado** | Existe en el código y puede ejecutarse, pero requiere una acción manual o una configuración para activarse. |
| **No habilitado** | Existe la capacidad técnica, pero la configuración de producción la mantiene desactivada. |
| **Proyectado** | Diseñado o previsto, pero no existe implementación verificable en el repositorio. |
| **Limitación** | Restricción real conocida que condiciona el diseño o la operación. |

La fuente principal es el código de las cinco capas (`Domain`, `Application`, `Infrastructure`,
`Api`, `Web`), los scripts de `db/migrations/` y la documentación de `docs/`. Cuando la
documentación y el código difieren, prevalece el código.

---

## 1. Resumen ejecutivo

### 1.1 Qué es iBr Management

iBr Management es la plataforma interna de IBR para **seguridad, organización, maestros, control de
vacaciones, gestión de ceses y liquidaciones, y administración de integraciones**. Se ejecuta como
una única aplicación web (`Ibr.Web`) construida sobre **.NET 10, Blazor Server y Radzen**, con una
API REST montada en el mismo proceso y una base de datos **SQL Server preexistente**.

La plataforma:

- autentica a los colaboradores exclusivamente con **Microsoft Entra ID** (sin contraseña local);
- expone **portales** cuya visibilidad y secciones se administran desde la base de datos;
- sincroniza información de RRHH desde **Buk**, activos y solicitudes desde **Zoho CRM**, y envía
  correo y códigos de verificación con **Microsoft Graph**;
- mantiene una **bitácora de ejecuciones** de integraciones y una **trazabilidad de cambios** en los
  procesos sensibles (vacaciones, ceses, liquidaciones, activos);
- se despliega en **Azure App Service (Linux)** con **Azure SQL Database** y **Azure Key Vault**.

### 1.2 Problemas empresariales que resuelve

| Problema | Respuesta de la plataforma |
|---|---|
| Información de personal dispersa entre Buk, planillas y archivos manuales | Maestros de empleados, áreas, cargos, empresas y usuarios alimentados desde Buk y administrados en un solo lugar. |
| Control de vacaciones basado en hojas de cálculo, sin saldo único ni trazabilidad | Modelo de ledger de vacaciones por empleado, periodo y tipo de bolsa, con conciliación contra Buk, planificación y conciliación de planes. |
| Riesgo de pérdida de días por vencimiento | Indicadores mensuales de riesgo y devengo, alertas por aprobador y planificación asistida. |
| Ceses gestionados por correo, sin control de activos ni de liquidación | Expediente de cese con verificación de activos en Zoho, seguimiento de liberación y liquidación, y portal externo para el colaborador. |
| Accesos y permisos heterogéneos | Autenticación corporativa con Entra ID, autorización por portal y rol, y suplantación controlada de solo lectura. |
| Integraciones "cableadas" y difíciles de auditar | Motor genérico de conexiones y endpoints, credenciales por nombre en Key Vault, ejecución manual/programada y bitácora. |

### 1.3 Objetivos de la plataforma

1. **Unificar** la información laboral y de gestión en una sola fuente operativa.
2. **Automatizar** la sincronización con sistemas corporativos sin intervención manual.
3. **Trazar** cada cambio relevante: quién lo hizo, cuándo y con qué evidencia.
4. **Proteger** el acceso con identidad corporativa y mínimo privilegio.
5. **Escalar funcionalmente** incorporando portales y conexiones sin reescribir el núcleo.
6. **Operar con bajo costo** en una arquitectura sencilla de un solo proceso.

### 1.4 Valor para la organización

- **Eficiencia operativa:** elimina la doble digitación y reduce el trabajo manual de consolidación.
- **Control y cumplimiento:** saldos, vencimientos, ceses y devoluciones de activos quedan registrados.
- **Seguridad:** no hay contraseñas locales; el acceso se gobierna con Entra ID y políticas explícitas.
- **Auditabilidad:** bitácoras de ejecución, historiales de cambios y mensajes públicos controlados.
- **Continuidad:** despliegue reproducible, verificación de integridad del paquete y rollback documentado.
- **Evolución:** agregar un proveedor o un portal es una extensión acotada, no un rediseño.

---

## 2. Arquitectura tecnológica

### 2.1 Stack tecnológico y versiones reales

| Componente | Tecnología / versión | Uso |
|---|---|---|
| Runtime | **.NET 10** (`net10.0`) | Todos los proyectos de la solución. |
| UI | **Blazor Server** + **Radzen.Blazor 12.1.7** | Portal interactivo, grillas y formularios. |
| API | **ASP.NET Core MVC** | Controladores REST montados dentro del host. |
| Persistencia | **EF Core 10.0.14** + **Microsoft.Data.SqlClient** | Acceso a SQL Server. |
| Base de datos | **SQL Server** (Azure SQL en producción) | Esquema preexistente, tablas en español. |
| Programación | **Cronos 0.13.0** | Interpretación de expresiones CRON. |
| Integraciones HTTP | **IHttpClientFactory** + **Microsoft.Extensions.Http.Resilience 10.11.1** (Polly) | Reintentos, circuit breaker y timeout por intento. |
| Límite de tasa | **System.Threading.RateLimiting** | Token bucket por proceso para llamadas salientes. |
| Excel | **ClosedXML 0.105.1** | Generación de documentos y lectura de la Base Maestra. |
| Identidad | **Microsoft.AspNetCore.Authentication.OpenIdConnect 10.0.14** | OIDC code flow + PKCE contra Entra ID. |
| Secretos | **Azure.Extensions.AspNetCore.Configuration.Secrets 1.5.2**, **Azure.Identity 1.21.0** | Key Vault con `DefaultAzureCredential`. |
| Hash local | **Konscious.Security.Cryptography.Argon2 1.3.1** | Componente heredado de hashing; el acceso actual es Entra ID. |
| Pruebas | **xUnit** + SQLite en memoria + reloj fijo | Suite automatizada. |

> La aplicación es **host único**: UI, API, autenticación, planificador y limpieza de ejecuciones
> comparten un mismo proceso y un mismo pool de base de datos.

### 2.2 Estructura de la solución

```
Ibr.Management.slnx
├─ src/
│  ├─ Ibr.Domain/          Entidades POCO y catálogos de dominio. Sin dependencias externas.
│  ├─ Ibr.Application/     Contratos, DTOs, políticas, reloj de Perú y lógica pura reutilizable.
│  ├─ Ibr.Infrastructure/  EF Core, servicios, integraciones, correo, Zoho, ceses, vacaciones.
│  ├─ Ibr.Api/             Controladores REST (biblioteca, no servicio independiente).
│  └─ Ibr.Web/             Host ASP.NET Core + Blazor Server + servicios hospedados.
├─ tests/Ibr.Tests/        Pruebas con SQLite en memoria y FixedClock.
├─ db/migrations/          Scripts SQL idempotentes, orden numérico y fecha.
├─ docs/                   Arquitectura, portales, convenciones, deuda y este documento.
├─ scripts/                publish.ps1 y deploy.ps1.
└─ tools/                  Utilidades de diagnóstico y mantenimiento.
```

La solución contiene **seis proyectos**: cinco de aplicación y uno de pruebas. `Ibr.Api` es una
**biblioteca de controladores**, montada en `Ibr.Web` con `AddApplicationPart`; no se despliega como
servicio aparte.

### 2.3 Capas, responsabilidades y dependencias

| Capa | Responsabilidad | Depende de | No debe contener |
|---|---|---|---|
| **Domain** | Entidades, enums y reglas de negocio puras. | Nadie | EF Core, HTTP, configuración. |
| **Application** | Contratos de casos de uso, DTOs, políticas de autorización, `PeruTime`, lógica pura (FIFO de bolsas, MPAV, embudo de indicadores). | Domain | Acceso directo a base de datos. |
| **Infrastructure** | Implementación de contratos: `IbrDbContext`, configuraciones EF, servicios de negocio, integraciones, correo, Zoho, jobs de Buk. | Application, Domain | UI. |
| **Api** | Controladores HTTP con políticas explícitas y DTOs. | Application, Infrastructure | Reglas de negocio. |
| **Web** | Host: Blazor, pipeline HTTP, autenticación, autorización, planificador, warm-up, layouts y páginas. | Application, Infrastructure, Api | Persistencia directa desde `.razor`. |

La regla es **dependencias hacia adentro**: `Domain` no conoce a nadie; `Web` conoce a todos. Las
respuestas de la API nunca exponen entidades: siempre DTOs de `Application`.

### 2.4 Patrones arquitectónicos implementados

| Patrón | Dónde se ve |
|---|---|
| **Arquitectura en capas / Clean Architecture** | Separación Domain → Application → Infrastructure → Web/Api. |
| **Inyección de dependencias con composición central** | `Ibr.Infrastructure/DependencyInjection.cs` + `Ibr.Web/Program.cs`. |
| **Repository vía DbContext Factory** | `IDbContextFactory<IbrDbContext>`: un contexto por operación, evitando compartir instancias entre esperas de Blazor. |
| **Unit of Work implícito** | `DbContext` con `SaveChangesAsync`, transacciones explícitas donde el dominio lo exige. |
| **Strategy / resolución por clave** | Jobs de integración resueltos por `Provider` + `Code`; autenticadores por `AuthType`. |
| **Factory** | `IntegrationClientFactory` crea un `HttpClient` configurado por conexión. |
| **Template Method** | `IntegrationRunner` orquesta validación, bitácora y cierre; el job concreto ejecuta la sincronización. |
| **Circuit breaker** | Polly en el pipeline HTTP y breaker de nómina en la sincronización de Buk. |
| **Cache-aside** | Menú de portales en `IMemoryCache` (5 minutos por usuario), opciones de catálogo (30 segundos). |
| **Feature toggles por configuración** | `BackgroundServices:*:Enabled`, `CesesAutoSync:Enabled`, `Vacations:EnableRegularizacion`. |
| **Guard de escritura transversal** | `IImpersonationWriteGuard.EnsureCanWriteAsync` en todo servicio que escribe. |

### 2.5 Diagrama 1 — Arquitectura general del sistema

```mermaid
flowchart TB
    subgraph ACT["Usuarios"]
        U1["Colaborador"]
        U2["Analista RRHH"]
        U3["Administrador"]
        U4["Colaborador externo<br/>(portal de ceses)"]
    end

    subgraph HOST["Ibr.Web · un único proceso"]
        UI["Blazor Server + Radzen<br/>HubLayout · PortalLayout"]
        HTTP["Pipeline HTTP<br/>ForwardedHeaders · Antiforgery · RateLimiter"]
        AUTH["Autenticación y autorización<br/>Entra ID · cookie __Host- · políticas"]
        API["API REST<br/>controladores de Ibr.Api"]
        SCHED["IntegrationScheduler<br/>tick de 1 minuto"]
        CLEAN["StaleIntegrationRunsCleanup<br/>al arrancar"]
        WARM["DatabaseWarmupService<br/>precalentamiento"]
    end

    subgraph CORE["Contratos y dominio"]
        APP["Ibr.Application<br/>contratos · DTOs · políticas · lógica pura"]
        DOM["Ibr.Domain<br/>entidades POCO"]
    end

    subgraph INFRA["Ibr.Infrastructure"]
        SVC["Servicios de negocio<br/>vacaciones · ceses · maestros · usuarios"]
        INTEG["Motor de integraciones<br/>IntegrationRunner · jobs · client factory"]
        EF["IbrDbContext<br/>EF Core 10"]
    end

    subgraph EXT["Sistemas externos"]
        DB[("Azure SQL<br/>ibr_management")]
        KV["Azure Key Vault"]
        ENTRA["Microsoft Entra ID"]
        GRAPH["Microsoft Graph"]
        BUK["Buk API"]
        ZOHO["Zoho CRM v8"]
    end

    U1 --> UI
    U2 --> UI
    U3 --> UI
    U4 --> HTTP
    UI --> HTTP
    HTTP --> AUTH
    AUTH --> API
    UI --> SVC
    API --> SVC
    API --> INTEG
    SVC --> EF
    INTEG --> EF
    APP --> DOM
    EF --> DOM
    EF ==> DB
    AUTH --> ENTRA
    SVC --> GRAPH
    INTEG --> BUK
    SVC --> ZOHO
    AUTH --> KV
    INTEG --> KV
    SCHED -.-> INTEG
    CLEAN -.-> EF
    WARM -.-> EF
```

### 2.6 Diagrama 2 — Arquitectura de capas

```mermaid
flowchart TB
    subgraph WEB["Ibr.Web · presentación y host"]
        PAGES["Páginas y componentes Razor"]
        LAYOUT["Layouts y navegación"]
        HOSTED["Servicios hospedados"]
    end

    subgraph API["Ibr.Api · superficie HTTP"]
        CTRL["Controladores REST"]
        DTOIN["DTOs de entrada/salida"]
    end

    subgraph APP["Ibr.Application · contratos y reglas puras"]
        IFACE["Interfaces de servicio"]
        DTOS["DTOs"]
        POL["Políticas y reloj"]
        PURE["Lógica pura: FIFO, MPAV, embudo"]
    end

    subgraph INFRA["Ibr.Infrastructure · implementación"]
        SERVICES["Servicios de negocio"]
        PERSIST["Persistencia EF Core"]
        INTEGR["Integraciones y jobs"]
    end

    subgraph DOMAIN["Ibr.Domain · núcleo"]
        ENT["Entidades y catálogos"]
    end

    PAGES --> IFACE
    LAYOUT --> IFACE
    HOSTED --> IFACE
    CTRL --> IFACE
    CTRL --> DTOIN
    IFACE --> DTOS
    IFACE --> PURE
    SERVICES -.->|"implementa"| IFACE
    SERVICES --> PERSIST
    INTEGR --> PERSIST
    PERSIST --> ENT
    PURE --> ENT
    DTOS --> ENT
    API --> APP
    INFRA --> APP
    WEB --> API
    WEB --> INFRA
```

> Lectura: las flechas punteadas indican que la infraestructura **implementa** contratos de la capa
> de aplicación; la presentación nunca accede directamente a la base de datos.

---

## 3. Arquitectura modular

### 3.1 Sistema de portales y secciones

El menú y las tarjetas de acceso **no están cableados en el código**: viven en la base de datos.

| Tabla | Función | Campos relevantes |
|---|---|---|
| `Portals` | Registro del portal | `PortalID`, `Code`, `Name`, `RoleID`, `Status`, `IsActive`, `DeletedAt`. |
| `PortalSections` | Secciones del portal | `SectionID`, `PortalID`, `Title`, `Route`, `SectionGroup`, `DisplayOrder`, `IsActive`. |
| `UserPortals` | Asignación directa usuario–portal | `UserID`, `PortalID`, `AssignedAt` (tabla puente N:N). |

- Un usuario accede a un portal si se le asignó en `UserPortals` **o** si su rol coincide con
  `Portals.RoleID`. El acceso está restringido por defecto: sin asignación ni rol, no hay acceso.
- `PortalService` proyecta solo los campos del menú, con `AsNoTracking`, y cachea **5 minutos por
  usuario**. Guardar o eliminar en Gestión Maestros invalida la caché.
- La `Route` de cada página `@page` debe coincidir exactamente con la `Route` registrada; si no, el
  sidebar no muestra la página.
- `PortalLayout` resuelve el portal por la URL, valida el acceso y arma el sidebar agrupado. En
  suplantación aplica modo de solo lectura.

### 3.2 Configuración dinámica de accesos

1. **Identidad:** el usuario debe existir y estar activo en `AppUsers` (cuenta real).
2. **Portal:** se evalúa pertenencia al portal por asignación o rol.
3. **Sección:** solo se listan secciones activas del portal; las no disponibles se muestran como
   "Pronto".
4. **Política de área:** los controladores y páginas declaran una política (`Portal:ControlVacaciones`,
   `Portal:GestionMaestros`, `Portal:Remuneraciones:*`) que se resuelve contra el `Code` del portal.

> **Limitación:** no existe herencia jerárquica de roles. La autorización es pertenencia a nombres de
> rol (`System_Admin`, `RRHH`) o al rol configurado en el portal, no una jerarquía padre/hijo.

### 3.3 Módulos vigentes

| Portal | Estado | Contenido principal |
|---|---|---|
| **Control de Vacaciones** | Operativo | Dashboard, saldos, planificación (incluye MPAV), indicadores, alertas, excepciones, configuración. |
| **Gestión de Maestros** | Operativo | Catálogos, usuarios, portales/secciones, conexiones y endpoints, Base Maestra. |
| **Ceses y Liquidaciones** | Operativo | Dashboard, expedientes, activos, conciliación, liquidaciones, auditoría, configuración. |
| **Remuneraciones** | Operativo | Saldos, conciliaciones, indicadores, convenios y mesa de trabajo del ledger. |
| **Portal externo de Ceses** | Operativo | Acceso por enlace + OTP; seguimiento público del expediente. |

Carpetas reales de la UI: `src/Ibr.Web/Components/Portals/{ControlVacaciones, GestionMaestros,
CesesLiquidaciones, Remuneraciones}` y `src/Ibr.Web/Components/External/Ceses` para el portal externo.

### 3.4 Comunicación entre módulos

- **Dentro del proceso:** los módulos comparten contratos de `Ibr.Application` y servicios de
  `Ibr.Infrastructure`; no se llaman por HTTP entre sí.
- **Componentes comunes:** lo usado por dos o más portales se promueve a `Components/Shared`
  (`SchemaDataGrid`, `SchemaFormDialog`, `PageHeader`, `StatCard`, etc.). Un portal no importa
  componentes de otro.
- **Datos compartidos:** empleados, empresas, áreas y cargos son maestros comunes; vacaciones, ceses
  y remuneraciones los consumen a través de servicios, no de consultas ad hoc.
- **Escritura transversal:** toda escritura relevante pasa por `EnsureCanWriteAsync` para respetar la
  suplantación de solo lectura.

### 3.5 Escalabilidad para nuevos procesos

Para incorporar un proceso empresarial nuevo:

1. Registrar el portal y sus secciones en `Portals` / `PortalSections`.
2. Crear páginas en `Components/Portals/<NuevoPortal>/` con `@page`, `@layout PortalLayout` y
   `[Authorize]`.
3. Definir contrato en `Ibr.Application/<NuevoPortal>/` e implementación en
   `Ibr.Infrastructure/<NuevoPortal>/`; registrar en `AddInfrastructure`.
4. Si requiere autorización por área, agregar su `PortalArea`, `PortalCodes`, política y handler.
5. Si requiere integración, implementar un `IIntegrationJob` y registrar el proveedor.

Este modelo permite **agregar módulos sin tocar los existentes**, siempre que se respete la regla de
promoción a `Shared` y no se duplique lógica.

---

## 4. Motor de conexiones e integraciones

### 4.1 Visión general

El motor es **genérico y dirigido por datos**. Ningún proveedor está cableado en el flujo central:
cada integración es una fila de `IntegrationConnections`, con uno o varios `IntegrationEndpoints`.

| Tabla | Rol |
|---|---|
| `IntegrationConnections` | Sistema externo: nombre, proveedor, `BaseUrl`, tipo de autenticación, header del token, **nombre** de la clave del secreto, estado. |
| `IntegrationEndpoints` | Recurso concreto: `Code`, ruta relativa, `CronExpression`, `TimeZoneId`, `PageSize`, `SettingsJson`, `AllowManualRun`, estado. |
| `IntegrationRuns` | Bitácora de ejecuciones: disparador, usuario, estado, fechas, conteos y mensaje de error. |

La relación es `Connection 1 — N Endpoints 1 — N Runs`.

### 4.2 Administración de conexiones

Se administran desde **Gestión de Maestros → Integraciones** (`/admin/conexiones` y
`/admin/endpoints`) o mediante los catálogos genéricos.

- **Conexión:** proveedor, URL base, tipo de autenticación, header del token, clave de configuración
  del secreto y estado (habilitada/inhabilitada).
- **Endpoint:** código del job, ruta, cron, zona horaria, tamaño de página, opciones JSON y permiso de
  ejecución manual.
- **Diagnóstico:** `POST /api/integrations/connections/{id}/test` verifica si la clave tiene valor y
  qué responde el proveedor. Devuelve solo estado, nunca el token. **Solo existe en Development**; en
  producción responde `404`.

### 4.3 Configuración de endpoints

- `BaseUrl` define el host y el prefijo; la barra final se normaliza para no perder el último segmento
  de la ruta.
- `Path` es relativo a la URL base y puede incluir parámetros.
- `PageSize` se acota entre 25 y 100 en el cliente de Buk.
- `SettingsJson` permite parámetros propios del job. Ejemplo real: el endpoint `vacation-employee`
  lee `{"employeeId": 1234}`.
- `CronExpression = null` significa **solo ejecución manual**.
- `AllowManualRun` controla si el endpoint puede lanzarse a mano.

### 4.4 Autenticación de servicios externos

| `AuthType` | Comportamiento | Uso actual |
|---|---|---|
| `ApiKeyHeader` | Envía un token fijo en el header definido por la conexión. | Buk (`auth_token`). |
| `OAuth2RefreshToken` | Canjea un refresh token por un access token y envía `Authorization: Bearer`. | Integraciones OAuth 2.0 (Gmail/Drive según configuración). |
| `None` | No envía credencial. | APIs públicas o procesos internos. |

Para OAuth, los secretos hermanos se resuelven reemplazando el último segmento de la clave
(`…:Token` → `…:ClientId`, `…:ClientSecret`, `…:RefreshToken`). El token de acceso se cachea en
memoria hasta poco antes de vencer; nunca se persiste ni se registra.

### 4.5 Gestión de credenciales

- La base de datos guarda **el nombre de la clave**, no el valor (`SecretKey`).
- El valor vive en **User Secrets** (desarrollo) o **Azure Key Vault** (producción).
- En Key Vault, el separador `:` se representa como `--`.
- Si la clave no tiene valor, la conexión **se guarda igual** y la UI muestra «Secreto no
  configurado» con el nombre de la clave faltante. Un token nunca aparece en logs, mensajes de error
  ni repositorios.
- Rotar un token no requiere redeploy: basta actualizar el secreto.

### 4.6 Ejecución manual y automática

| Disparador | Mecanismo | Requisitos |
|---|---|---|
| **Programada** | `IntegrationSchedulerService` revisa cada minuto los endpoints habilitados con cron. | Endpoint y conexión habilitados; cron válido; zona válida. |
| **Manual** | `POST /api/integrations/endpoints/{id}/run` | Sesión y política `Portal:Integrations:Admin`; `AllowManualRun`. |
| **Diagnóstico** | `POST /api/integrations/connections/{id}/test` | Solo Development. |

El disparador queda registrado en `IntegrationRuns.TriggerType` (`Cron` o `Manual`) y, si es manual,
con el usuario que lo lanzó.

### 4.7 Transformación y persistencia de datos

1. `IntegrationRunner` valida endpoint, conexión, estado y ausencia de una corrida `Running`.
2. Crea la corrida en estado `Running`.
3. Resuelve el job por **`Provider` + `Code`**.
4. Construye un `IntegrationJobContext` con `ConnectionId`, `EndpointId`, `Provider`, `Code`, `Path`,
   `PageSize`, `SettingsJson` y documentos opcionales.
5. El job descarga, normaliza y hace **upsert** por claves naturales (por ejemplo, ID de Buk o
   `ZohoRecordId`), por lotes, sin abrir una transacción global.
6. Al terminar, cierra la corrida como `Success` o `Failed` con conteos (`Fetched`, `Inserted`,
   `Updated`, `Unchanged`, `Missing`) y mensaje.
7. Los procesos con bitácora propia (por ejemplo, `SyncBukLog` o `ZohoSyncLog`) registran el detalle
   adicional.

### 4.8 Historial de ejecuciones

`IntegrationRuns` conserva:

- endpoint y tipo de disparo;
- usuario que disparó (si fue manual);
- estado (`Running`, `Success`, `Failed`);
- `StartedAt` y `FinishedAt` en UTC;
- conteos de registros y mensaje de error/nota (truncado a 1000 caracteres).

Las ejecuciones que quedan en `Running` por un reinicio se cierran como `Failed` al arrancar
(`StaleIntegrationRunsCleanup`) con el mensaje "Interrumpida: la aplicación se reinició antes de
terminar."

### 4.9 Tratamiento de errores

- Un fallo de un endpoint **no detiene el planificador**: se registra y el ciclo continúa.
- El runner cierra la corrida como `Failed` incluso si el token de apagado ya se disparó.
- Los mensajes de error **nombran claves, nunca valores**. Ejemplos: "revisa la clave de
  configuración", "la conexión está inhabilitada", "HTTP 429".
- El pipeline HTTP aplica reintentos con backoff exponencial y jitter para 429/5xx/timeouts, circuit
  breaker y timeout por intento (90 s) y total (4 min).
- El cliente de Buk distingue 401/403, 404 y 429 con mensajes accionables.
- Zoho reintenta hasta 3 veces ante 429 o 5xx respetando `Retry-After`.
- Graph reintenta hasta 4 veces con manejo específico de `401`, `403`, `429` y `503`.

### 4.10 Trazabilidad de sincronizaciones

| Nivel | Dónde |
|---|---|
| Ejecución | `IntegrationRuns` (todas las integraciones). |
| Buk empleados | `SyncBukLog` (detalle de la corrida). |
| Zoho | `ZohoSyncLog` y `ZohoSyncEstado` (por módulo y documento). |
| Vacaciones | Movimientos, ledger, conciliación y planes con historial. |
| Ceses | Historial del expediente, evidencias de activos y log de acceso externo. |
| Suplantación | `Log_Impersonation` (inicio, renovación y cierre). |

### 4.11 Flujo completo: de la configuración a la persistencia

```mermaid
flowchart TD
    A["Administrador registra la conexión<br/>proveedor · BaseUrl · AuthType · SecretKey"] --> B["Administrador registra el endpoint<br/>Code · Path · Cron · TimeZone · Settings"]
    B --> C{"¿La clave del secreto<br/>tiene valor en la configuración?"}
    C -- "No" --> C1["La conexión se guarda igual<br/>UI muestra «Secreto no configurado»"]
    C -- "Sí" --> D["Ejecución manual o disparo del cron"]
    D --> E["IntegrationRunner valida<br/>endpoint y conexión habilitados"]
    E --> F{"¿Existe una corrida Running<br/>para este endpoint?"}
    F -- "Sí" --> F1["Se rechaza: ya hay una ejecución en curso"]
    F -- "No" --> G["Se crea IntegrationRun = Running"]
    G --> H["Resuelve IIntegrationJob por Provider + Code"]
    H --> I["IntegrationClientFactory crea HttpClient<br/>con BaseUrl y credencial de la conexión"]
    I --> J["Descarga y normaliza datos<br/>paginación · reintentos · rate limit"]
    J --> K["Upsert por clave natural<br/>por lotes"]
    K --> L["Persistencia en SQL Server<br/>+ bitácora específica"]
    L --> M["Cierre de IntegrationRun<br/>Success · conteos"]
    J -.->|"error"| N["Cierre de IntegrationRun<br/>Failed · mensaje sin secretos"]
```

---

## 5. Planificador de integraciones

### 5.1 Arquitectura del scheduler

`IntegrationSchedulerService` es un `BackgroundService` del host:

- Espera **10 segundos** al arranque para no tocar la base antes de que la aplicación esté lista.
- Usa un `PeriodicTimer` de **1 minuto**.
- En cada ciclo consulta endpoints `IsEnabled` con `CronExpression` no nulo y conexión habilitada.
- No conoce proveedores: solo endpoint, cron y zona horaria.
- Ejecuta los endpoints vencidos mediante `IIntegrationRunner`.

### 5.2 Configuración de horarios y expresiones CRON

- `CronExpression` se interpreta con **Cronos**.
- Se aceptan **5 campos** (formato estándar, resolución de minutos) y **6 campos** (incluye segundos).
- Un cron inválido o una zona inválida **no rompe el ciclo**: se registra una advertencia y el
  endpoint se omite.
- Sin cron, el endpoint **solo corre a mano**.

### 5.3 Zonas horarias

- `TimeZoneId` define la zona con la que se interpreta el cron; por defecto `America/Lima`.
- En hosts sin base de zonas IANA se usa el equivalente `SA Pacific Standard Time`.
- Las fechas de auditoría se guardan en UTC; las fechas de negocio usan `DateOnly` y
  `clock.PeruToday()`.

### 5.4 Ejecuciones programadas y manuales

| Aspecto | Programada | Manual |
|---|---|---|
| Disparador | `Cron` | `Manual` |
| Quién | Sistema | Usuario con política de integraciones |
| Requisito | Endpoint habilitado + cron | `AllowManualRun` |
| Registro | `IntegrationRuns` | `IntegrationRuns` + usuario |

### 5.5 Estados de ejecución

`Running` → `Success` o `Failed`. No hay estado "cancelado" persistido. La cancelación por apagado se
cierra como `Failed` o se registra como cancelación esperada en logs, según el caso.

### 5.6 Manejo de fallos y control de concurrencia

- **Fallo aislado:** se registra y el planificador continúa con el siguiente endpoint.
- **Corrida concurrente:** el runner rechaza un segundo disparo si ya existe una fila `Running` para
  el mismo endpoint.
- **Corrida huérfana:** al arrancar, `StaleIntegrationRunsCleanup` cierra las `Running` como `Failed`.
- **Control de concurrencia real:** el runner **no usa un lock distribuido**; se apoya en la
  verificación de `Running` en base de datos y en `_lastFired` en memoria.

### 5.7 Activación y desactivación

| Nivel | Cómo |
|---|---|
| Servicio completo | `BackgroundServices:IntegrationScheduler:Enabled = false` desactiva el planificador. |
| Limpieza de huérfanas | `BackgroundServices:StaleIntegrationRunsCleanup:Enabled = false`. |
| Conexión | `IntegrationConnections.IsEnabled = false`. |
| Endpoint | `IntegrationEndpoints.IsEnabled = false`. |
| Ejecución manual | `IntegrationEndpoints.AllowManualRun = false`. |

### 5.8 Implementado frente a habilitado en producción

| Capacidad | Estado |
|---|---|
| Planificador genérico por cron | **Implementado y operativo** (habilitado por defecto). |
| Cierre de corridas huérfanas al arrancar | **Operativo**. |
| Warm-up de modelo, conexión y consultas de portales | **Operativo**. |
| Auto-sincronización de ceses (`CesesAutoSyncService`) | **Implementado, no habilitado y sin planificador que lo invoque**. Su `Cron` configurado no se consume. |
| Envío automático de notificaciones de ceses | **No habilitado**; además no existe despachador automático implementado. |
| Generación automática de alertas de vacaciones | **Implementado como servicio, sin invocador programado**. |
| Job `indicators-snapshot` | **Implementado**; se ejecuta si se registra como endpoint con cron. |

> **Limitación de escalado horizontal:** el planificador guarda `_lastFired` en memoria y asume una
> sola instancia. Con varias instancias, el chequeo de `Running` evita duplicados pero hace fallar la
> segunda corrida. Para escalar, el planificador debe salir a un job externo (WebJob, Function) o
> tomar un lock en base de datos.

### 5.9 Diagrama 4 — Ciclo de ejecución del planificador

```mermaid
flowchart TD
    A["Arranque del host"] --> B["Espera 10 segundos"]
    B --> C["PeriodicTimer: cada 1 minuto"]
    C --> D["Consulta endpoints<br/>habilitados · con cron · conexión habilitada"]
    D --> E{"¿Es la primera vez<br/>que ve este endpoint?"}
    E -- "Sí" --> E1["Registra referencia en memoria<br/>no dispara al arrancar"]
    E -- "No" --> F["Calcula próxima ocurrencia<br/>Cronos + TimeZone"]
    F --> G{"¿La ocurrencia<br/>ya venció?"}
    G -- "No" --> C
    G -- "Sí" --> H["Marca _lastFired"]
    H --> I["IntegrationRunner.RunAsync"]
    I --> J{"¿Hay corrida Running?"}
    J -- "Sí" --> J1["Rechaza y sigue"]
    J -- "No" --> K["Crea run Running"]
    K --> L["Ejecuta job"]
    L --> M{"¿Éxito?"}
    M -- "Sí" --> N["run = Success + conteos"]
    M -- "No" --> O["run = Failed + mensaje"]
    N --> C
    O --> C
    C -.->|"apagado"| P["Detiene el ciclo"]
    J1 --> C
    E1 --> C
```

---

## 6. Integraciones externas

### 6.1 BUK

**Sistema fuente de verdad:** Buk es la fuente maestra de **empleados, estructura organizacional,
correos corporativos, información laboral, periodos de vacaciones y solicitudes de vacaciones**.
iBr Management **solo lee** de Buk y mantiene un espejo local para operar; no escribe en Buk.

| Área | Qué se sincroniza | Destino local |
|---|---|---|
| Empleados | Vínculos activos, documento, nombre, estado, fechas, empresa, área, cargo, jefe. | `Employees`, `Areas`, `Cargos`, `Companies`. |
| Estructura organizacional | Áreas y cargos (se excluyen áreas marcadas como eliminadas). | `Areas`, `Cargos`. |
| Correos corporativos | Correo del empleado; se usan para crear o vincular cuentas. | `AppUsers`. |
| Vacaciones | Periodos ganados, proporcionales, compensaciones, vencimientos y solicitudes. | `Vacaciones_ApiBuk`, `Vacaciones_LedgerFinal`, `Vacaciones_Solicitudes`. |
| Información laboral | Fechas de ingreso/cese, motivo de cese, estado. | `Employees`, expedientes de cese. |

**Jobs disponibles:**

| `Code` | Función |
|---|---|
| `employees` | Consulta `employees/active` y solo guarda empleados de la empresa IBR configurada (por defecto `2`). Upsert de áreas, cargos, relaciones y empleados; crea usuarios nuevos por correo. |
| `employees-history` | Importa vínculos históricos **solo para los documentos indicados** (máximo 500 por corrida). Exige al menos un documento. |
| `vacations` | Sincroniza periodos y solicitudes de vacaciones de la nómina objetivo. |
| `companies` | Upsert de la tabla local `Companies`. |
| `vacation-definitions` | Catálogo de definiciones de vacaciones. |
| `vacation-employee` | Vacaciones de un colaborador; el ID va en `SettingsJson`. |

**Comportamiento de sincronización de empleados:**

- Procesa y guarda **por lotes de 100** para no retener bloqueos de tabla.
- Un vínculo ausente acumula `MissingSyncs`; se inactiva a la tercera corrida.
- **Circuit breaker:** si falta más del 5 % de la nómina activa en `employees/active`, no aplica bajas
  no confirmadas y lo deja visible en la bitácora.
- Reconciliación por `PersonID`/documento: un `EmployeeID` nuevo de una persona ya presente inactiva
  el vínculo anterior, sin mover historial.
- No elimina registros locales ni toca la tabla de empresas salvo el job `companies`.
- Cada corrida queda en `SyncBukLog` e `IntegrationRuns`.

**Reglas de resiliencia:** paginación concurrente controlada, token bucket (10 req/s por defecto),
pausa configurable entre detalles de empleado, reintentos y mensajes claros por código HTTP.

### 6.2 Zoho

**Sistema fuente de verdad:** Zoho CRM es la fuente maestra del **Kardex de activos** (módulo
`Sin_t_tulo3`), de las **solicitudes de traslado/asignación/devolución** (`SOLICITUD_FINANZAS`) y de
los **estados de activos** por trabajador. iBr Management **solo lee** de Zoho y persiste un espejo
para el seguimiento interno y el portal externo; no escribe en Zoho.

| Área | Qué se lee | Destino local |
|---|---|---|
| Kardex de activos | Cabecera del trabajador y detalle de equipos (`DETALLE_DE_EQUIPOS`): tipo, identificador/serie, estado, fechas de asignación/desasignación. | `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial`. |
| Solicitudes | Ticket, tipo, estado general, validaciones, fechas de atención, cese, pago y liberación. | `TrasladoActivos`, `TrasladoActivosHistorial`. |
| Asignaciones y devoluciones | Estados normalizados: asignado, asignado temporal, desasignado, desasignado temporal, baja, cambio, desconocido. | Estados de activo y mensajes públicos. |
| Integración con expedientes de cese | Asociación de solicitudes al expediente por documento, fecha de cese o ventana temporal. | `TrasladoActivos.CesadoID`. |

**Mecánica:**

- Búsqueda por documento normalizado (`Name:equals`); paginación de 50 registros, máximo 20 páginas.
- Autenticación OAuth 2.0 con refresh token; access token en memoria con margen de renovación.
- Hasta 3 intentos ante 429/5xx respetando `Retry-After`.
- **Idempotencia por hash:** si el contenido no cambió, se omite la actualización.
- Si una respuesta llega incompleta, **no se borran** registros previos.
- La asociación a un expediente solo se hace cuando es **inequívoca**; si hay ambigüedad, queda sin
  asociar y se reporta.
- Cada sincronización deja `ZohoSyncLog` y actualiza `ZohoSyncEstado` por módulo.

### 6.3 Microsoft Graph

**Sistema fuente de verdad:** Microsoft Graph es el canal de **envío de correo** y, por tanto, de
**notificaciones, invitaciones y códigos OTP**. No es fuente de datos de negocio.

| Uso | Implementación |
|---|---|
| Correos electrónicos | `GraphMailService`: `POST /users/{sender}/sendMail` con client credentials. |
| Notificaciones | Se usan para invitaciones al portal externo y comunicación de planificación de vacaciones. |
| Invitaciones | Enlace de acceso al portal de ceses, generado y enviado manualmente desde la UI interna. |
| Códigos OTP | Código de 6 dígitos enviado al correo autorizado; hash PBKDF2 con salt. |

**Seguridad y robustez:**

- Token de aplicación cacheado en memoria y renovado con margen; varios envíos concurrentes producen
  una sola llamada al endpoint de token.
- Hasta 4 intentos con manejo específico de `401`, `403` (`ErrorAccessDenied`), `429` y `503`.
- Nunca se registra el secreto ni el token.
- El estado "Aceptado" significa **aceptado por Graph**, no entregado.

### 6.4 Diagrama 5 — Flujo de sincronización BUK

```mermaid
sequenceDiagram
    participant SCH as Planificador
    participant RUN as IntegrationRunner
    participant FAC as Client Factory
    participant BUK as Buk API
    participant SVC as Servicio de sync
    participant DB as SQL Server

    SCH->>RUN: RunAsync(endpoint, Cron)
    RUN->>DB: Crea IntegrationRun = Running
    RUN->>FAC: Crea HttpClient de la conexión
    FAC->>DB: Lee BaseUrl y AuthType
    FAC->>FAC: Aplica credencial (header del token)
    RUN->>SVC: Ejecuta job employees / vacations / companies
    SVC->>BUK: GET paginado (áreas, cargos, empleados, periodos, solicitudes)
    BUK-->>SVC: JSON por página
    SVC->>DB: Upsert por lotes (100 filas)
    SVC->>DB: Registra SyncBukLog
    SVC-->>RUN: Conteos y notas
    RUN->>DB: Cierra run = Success/Failed
    Note over SVC,DB: Circuit breaker si falta > 5 % de la nómina
    Note over SVC,DB: Inactiva vínculo tras 3 ausencias consecutivas
```

### 6.5 Diagrama 6 — Flujo de integración Zoho

```mermaid
flowchart TD
    A["Expediente de cese o sincronización manual"] --> B["Se obtiene el documento normalizado"]
    B --> C["ZohoAuthService: refresh token → access token"]
    C --> D["ZohoKardexReader<br/>Search API por documento"]
    D --> E["Kardex: módulo Sin_t_tulo3"]
    D --> F["Solicitudes: SOLICITUD_FINANZAS"]
    E --> G["Upsert idempotente por ZohoRecordId<br/>hash de cabecera y detalle"]
    F --> H["Upsert idempotente por ZohoRecordId<br/>hash de solicitud"]
    G --> I["Historial de cambios de estado de activo"]
    H --> J{"¿Asociación inequívoca<br/>a un expediente?"}
    J -- "Sí" --> K["TrasladoActivos.CesadoID"]
    J -- "No" --> L["Queda sin asociar y se reporta"]
    I --> M["ZohoSyncLog + ZohoSyncEstado"]
    K --> M
    L --> M
    M --> N["Verificación de activos y liberación"]
    M --> O["Portal externo: seguimiento público"]
```

### 6.6 Resumen de fuentes de verdad

| Información | Fuente de verdad | iBr Management |
|---|---|---|
| Empleados, áreas, cargos, empresas | Buk | Espejo local de lectura. |
| Correos corporativos | Buk / Entra ID | Se usan para cuentas y autenticación. |
| Periodos y solicitudes de vacaciones | Buk | Espejo + ledger operativo conciliado. |
| Saldos y reglas locales de vacaciones | iBr Management (ledger y convenios) | Fuente para planificación e indicadores. |
| Kardex y solicitudes de activos | Zoho CRM | Espejo local de lectura. |
| Identidad y autenticación | Microsoft Entra ID | Consumidor OIDC. |
| Correo saliente y OTP | Microsoft Graph | Consumidor. |
| Expedientes de cese, liquidación y seguimiento | iBr Management | Fuente propia. |

---

## 7. Módulos funcionales

### 7.1 Control de Vacaciones

#### Bolsas y saldos

El módulo mantiene un **ledger final** (`Vacaciones_LedgerFinal`) con una fila por empleado, periodo y
tipo de bolsa. Los tipos principales son:

- **Legales:** días legales corrientes.
- **Legales vencidas:** días vencidos aún no rescatados.
- **Legales acumuladas:** días vencidos rescatados por convenio.

La fórmula de saldo se centraliza en el dominio:

- Legales: `Ganadas − Tomadas − Compensadas − Vencidas + Truncas`.
- Vencidas: `Ganadas − Tomadas − Compensadas + Acumuladas`.

Las **adelantadas no se restan** porque representan el mismo consumo físico que las tomadas. El
"máximo goce" se calcula como fin de periodo + 1 año si no viene del origen.

Además del ledger, convive un **libro de movimientos** usado por Remuneraciones para proponer
asignaciones FIFO, borradores y detectar descuadres. La conciliación entre ambas representaciones es
explícita, no automática.

#### Riesgo y devengo

- Se genera un **snapshot mensual** (`Indicadores_Snapshot_Mensual`) por empleado y mes con:
  días necesarios, planificados, registrados y ejecutados; saldo disponible; días de devengo; área,
  cargo y jefe; y estado de cierre.
- El **embudo** calcula lo necesario como los tramos que vencen dentro de la ventana de alerta, no el
  saldo total; el disponible es el resto.
- El devengo se calcula como excedente sobre el tope de 30 días.
- El primer mes válido es **noviembre de 2026**.
- Los meses cerrados solo se reescriben en modo recálculo.
- La consulta respeta la jerarquía del jefe cuando el usuario no tiene alcance global.

#### Planificación

- **Planes operativos** (`VacationPlan`): fechas, días, estado (`Pendiente`/`Confirmado`), origen
  (`Aprobador`, `BukEspejo`, `BukIncorporado`), desglose de bolsas, vínculo a solicitud, `ConnectId`
  para planes de pares y borrado lógico.
- **Validaciones:** fecha de inicio no anterior a hoy, fin posterior al inicio, máximo 366 días, sin
  solapamiento con solicitudes o planes, control de piso y vencimiento.
- **Borradores:** solo escriben `Vacaciones_AsignacionBorrador`; no alteran saldos ni crean goces.
- **Vista previa:** aplica cambios sintéticos en memoria sin escribir.
- **MPAV:** motor de planificación adaptativa con bloques, secuencia, auditoría before/after y control
  de deriva por hash. Persiste en tablas `MPAV_*` propias.
- **Reconciliación con Buk:** `VacationPlanReconciler` asocia automáticamente solo cuando hay una
  única solicitud y un único plan con fechas idénticas; crea planes espejo para solicitudes sin plan;
  no resuelve ambigüedades (quedan para conciliación manual).
- **Conciliación manual:** clasifica en `Coincide`, `Descuadre`, `Por solicitar`, `Solicitud sin
  planificación`, `Asociación ambigua`, `Resuelto` e `Histórica regularizada`; permite adaptar,
  mantener, emparejar o incorporar, con log before/after.
- **Envío de planificación:** genera HTML y Excel, calcula huella SHA-256 del snapshot, evita envíos
  duplicados y envía por Graph al **colaborador** (el jefe figura como responsable en el documento).

#### Conciliación con BUK e indicadores históricos

- **Consolidación:** espeja el Excel crudo en el ledger final, agrega truncas proporcionales,
  acumulaciones por convenio y compras, y recalcula saldos.
- **Auditoría:** cinco filtros (legales, vencidas, solicitudes, compras, acumulaciones) comparan el
  Excel, el espejo de Buk y las tablas locales; las discrepancias se registran en
  `Vacaciones_Conciliacion`.
- **Indicadores históricos:** snapshots mensuales con dimensión de riesgo, gestión general y devengo,
  consultables por periodo y jerarquía.

#### Seguimiento y trazabilidad

- Movimientos con auditoría, planes con historial y log de conciliación.
- Alertas por aprobador con detalle por empleado y estado (`Pendiente`, `Parcial`, `Planificado`,
  `Ejecutado`, `Devengo`).
- Toda escritura pasa por `EnsureCanWriteAsync`.

#### Limitaciones reales

- **Dos fuentes coexistentes:** ledger final para planificación/indicadores y libro de movimientos
  para Remuneraciones; la conciliación entre ambas es manual/explícita.
- **Periodos de administración vacíos:** tras el rediseño de cuatro capas, el detalle por periodo y
  el límite de planificación por vencimiento quedan sin datos en algunos caminos.
- **Cutoff maestro inactivo:** la cadena maestra del motor FIFO legacy está implementada pero no se
  activa en runtime.
- **MPAV no es el flujo operativo diario:** la planificación del portal sigue usando `VacationPlan`;
  MPAV persiste en tablas propias y algunos métodos de su fachada siguen en modo legacy.
- **Alertas:** el servicio de generación existe, pero no se encontró un job o botón que lo invoque
  programáticamente; las notificaciones quedan en estado `Pendiente` y no hay despachador de correo de
  alertas.
- **Ajustes de vacaciones en archivo local:** `App_Data/vacaciones-config.json` es local a la
  instancia; no apto para múltiples instancias sin persistencia externa.

### 7.2 Gestión de Ceses

#### Expediente

- Entidad `CesadoProceso` con snapshot laboral (fechas, empresa, vínculo, motivo), clave de
  expediente SHA-256, estado general, estado de verificación de activos y bandera de seguimiento.
- **Estados generales:** abierto, en verificación, verificado, observado, cerrado, anulado.
- **Estados de activos:** sin verificar, con activos, sin activos confirmados, sin evidencia, en
  devolución, discrepancia, liberado.
- **Creación:** desde Buk (valida empresa IBR, vínculo único, fechas y estado de cese) o manual/local
  (exige empleado y fechas; evita duplicados exactos y superpuestos).
- **Actualización:** registra cambios campo a campo en el historial y recalcula la clave si cambian
  fechas o empresa.
- **Desactivación:** exige motivo, desactiva el seguimiento y anula el expediente salvo que esté
  cerrado.

#### Validación del vínculo laboral

- `VinculoLaboralId` se construye como `BUK:{EmployeeID}:{fechaIngreso}`.
- La creación desde Buk exige exactamente un vínculo que coincida con empleado, empresa IBR, fechas,
  estado cesado y no activo.
- Se revalida contra Buk antes de persistir.
- **Limitación:** el estado `EstadoVerificacionBUK` existe y se filtra, pero no hay flujo que lo
  actualice a confirmado/discrepancia; la verificación BUK real no está implementada como escritura.

#### Control de activos

- Se consulta Zoho por documento y se sincroniza Kardex y solicitudes.
- La verificación evalúa activos asignados, temporales, desasignados, solicitudes abiertas y
  discrepancias.
- Usa un semáforo por expediente para evitar verificaciones concurrentes.
- Si Zoho falla y no hay evidencia, conserva el estado previo y no borra evidencia.
- Las evidencias se guardan con clave hash (no serial ni documento) y origen `Kardex`; los orígenes
  `Solicitud`, `Manual` y `Excel` están modelados pero no se generan en este flujo.
- Elimina evidencias obsoletas que ya no aparecen en la respuesta actual.

#### Seguimiento de liquidación

- Fechas de envío de lista y macros a finanzas, descuento de equipo, validación de `RowVersion`.
- Registro de pago con fecha obligatoria y no futura; impide un segundo pago y permite corrección con
  motivo.
- Confirmación de liberación solo cuando la evaluación lo permite; graba fecha oficial, estado
  liberado y cierre del expediente.
- Historial con mensajes públicos controlados para el colaborador.

#### Portal externo

- Enlace único con token aleatorio de 32 bytes; en base de datos solo se guarda su **hash SHA-256**.
- Invitación por correo con Microsoft Graph.
- Verificación por **OTP de 6 dígitos**, hash PBKDF2-SHA256 con salt y comparación en tiempo constante.
- Vigencia del enlace configurable (`AccessDays`, por defecto 7) y del OTP (`OtpMinutes`, 5).
- Límite de intentos, intervalo de reenvío, revocación con motivo y correo enmascarado.
- Sesión externa con cookie separada, `Path=/externo`, claims de portal/acceso/recurso y revalidación
  contra la base.
- Rate limiting de 30 peticiones por minuto.
- Proyección pública restrictiva: no expone IDs internos, seriales ni documento.

#### Limitaciones reales

- **Auto-sync de ceses no programado:** existe el servicio, pero no está registrado como hosted
  service ni hay endpoint/UI que lo dispare; su cron no se consume.
- **Notificaciones automáticas no implementadas:** las opciones existen y están deshabilitadas por
  defecto; solo se envían invitación y OTP de forma efectiva.
- **Sesión externa fija a 30 minutos** independientemente de la configuración.
- **Rate limit global**, no por IP o token.
- **Reenvío de OTP reinicia el contador de intentos.**
- **Creación manual no fuerza empresa IBR**; el filtro se aplica en lecturas, creación desde Buk y
  portal externo.
- **Origen del expediente** se persiste siempre como `Auto` en los flujos implementados.
- **No hay fusión automática de duplicados**, solo diagnóstico y backfill manual.

### 7.3 Gestión de Maestros y Administración

#### Entidades gestionadas

Catálogos registrados en `MaestrosCatalogRegistry`:

| Grupo | Catálogos |
|---|---|
| Seguridad | `usuarios` (legacy), `roles`, `permisos`, `usuarios-app` (cuentas reales). |
| Organización | `empresas`, `empleados`, `areas`, `cargos`, `posiciones` (legacy). |
| Configuración | `portales`, `secciones`. |
| Integraciones | `conexiones`, `endpoints`. |

Cada catálogo declara metadatos (tipo, obligatoriedad, longitud, FK, borrado lógico) y se publica con
la grilla y formulario genéricos. No se crean páginas por tabla.

#### Configuración, usuarios y permisos

- Las cuentas reales viven en `AppUsers`; se vinculan a un empleado, tienen roles y la bandera
  `CanImpersonate`.
- No hay alta automática: un correo no registrado no puede entrar.
- La administración de usuarios, roles y permisos es por catálogo; no existe un CRUD REST separado de
  usuarios (el controlador es solo directorio de lectura).
- Los roles usados explícitamente por las políticas son `System_Admin` y `RRHH`.

#### Conexiones y auditoría

- Conexiones y endpoints se administran como catálogos con ejecución manual desde la grilla.
- La UI muestra el estado del secreto sin revelar el valor.
- La auditoría se distribuye en bitácoras por proceso (`IntegrationRuns`, `SyncBukLog`,
  `ZohoSyncLog`, historiales de vacaciones y ceses, `Log_Impersonation`).
- **Limitación:** la edición de celdas del ledger de remuneraciones deja log estructurado, pero no una
  tabla de bitácora persistente; las tablas de staging de remuneraciones existen en el esquema pero no
  tienen servicio, controlador ni página que las use.

### 7.4 Diagrama 8 — Flujo de planificación de vacaciones

```mermaid
flowchart TD
    A["Ledger final por empleado, periodo y bolsa"] --> B["Clasificación en cuatro bolsas<br/>Vencida · Acumulada · Disponible · Adelantada"]
    B --> C["Motor FIFO de bolsas"]
    C --> D{"¿Modo de planificación?"}
    D -- "Plan operativo" --> E["VacationPlan<br/>Pendiente / Confirmado"]
    D -- "MPAV" --> F["Bloques MPAV<br/>secuencia · fechas · auditoría"]
    E --> G["Validaciones<br/>fechas · solapamientos · piso · vencimiento"]
    F --> G
    G --> H["Borradores y vista previa<br/>sin alterar saldos"]
    H --> I["Conciliación con solicitudes Buk<br/>reconciliador automático"]
    I --> J{"¿Coincidencia exacta y única?"}
    J -- "Sí" --> K["Asocia y confirma"]
    J -- "No" --> L["Conciliación manual<br/>adaptar · mantener · emparejar · incorporar"]
    K --> M["Indicadores y alertas"]
    L --> M
    M --> N["Envío de planificación por Graph<br/>HTML + Excel + huella SHA-256"]
```

### 7.5 Diagrama 9 — Flujo de expedientes de cese

```mermaid
flowchart TD
    A["Cese detectado en Buk<br/>o registro manual"] --> B["Expediente de cese<br/>snapshot laboral + clave única"]
    B --> C["Verificación de activos"]
    C --> D["Zoho: Kardex + solicitudes por documento"]
    D --> E["Evaluación de activos<br/>asignados · devoluciones · discrepancias"]
    E --> F{"¿Estado de activos?"}
    F -- "Con activos / en devolución" --> G["Seguimiento de devolución"]
    F -- "Sin activos / liberado" --> H["Evaluación de liberación"]
    F -- "Discrepancia / sin evidencia" --> I["Revisión manual"]
    G --> H
    I --> H
    H --> J{"¿Puede liberarse?"}
    J -- "Sí" --> K["Confirmar liberación<br/>fecha oficial + cierre"]
    J -- "No" --> I
    K --> L["Seguimiento de liquidación<br/>envío a finanzas · pago"]
    B --> M["Generar acceso externo<br/>token + correo enmascarado"]
    M --> N["Invitación por Microsoft Graph"]
    N --> O["Colaborador solicita OTP"]
    O --> P["OTP por correo<br/>hash PBKDF2 + intentos + vigencia"]
    P --> Q["Sesión externa<br/>solo lectura del seguimiento público"]
```

---

## 8. Seguridad

### 8.1 Microsoft Entra ID como único proveedor de identidad

- OIDC **code flow + PKCE**; no se guardan tokens; no se usan permisos de Graph para el login.
- Scopes mínimos: `openid profile email`.
- El arranque falla si falta `TenantId` o `ClientId`. El `ClientSecret` vive en User Secrets o Key
  Vault.
- Soporte **multinquilino**: un App registration puede atender varios directorios; la autoridad pasa a
  `organizations` y el emisor se valida contra la lista de inquilinos permitidos.
- Validación doble: emisor exacto y claim `tid` permitido antes de resolver la cuenta.
- La cuenta se vincula una sola vez por `{tid}:{oid}`; no se reescribe.
- Si el correo no está registrado o la cuenta está inactiva, el ingreso se rechaza.

### 8.2 Autenticación y autorización

- **Deny by default:** toda petición exige sesión salvo `[AllowAnonymous]` explícito.
- En Blazor, cada página nueva necesita `[Authorize]` salvo login y not-found.
- Los controladores llevan un `AuthorizeFilter` global y un filtro de solo lectura para suplantación.
- Las políticas se declaran por endpoint/controlador (`Portal:ControlVacaciones`,
  `Portal:GestionMaestros`, `Portal:Remuneraciones:Read`, `Portal:Remuneraciones:Write`,
  `Portal:Integrations:Admin`, `Effective:Staff`, `Actor:CanImpersonate`,
  `Portal:Remuneraciones:Admin`).
- El hub de Blazor es anónimo a nivel de transporte para negociar el circuito; la autorización real
  se mantiene por cookie y `[Authorize]`.

### 8.3 Roles y permisos

- La autorización combina **pertenencia al portal** (asignación o rol del portal) y **rol efectivo**
  (`System_Admin`, `RRHH`).
- El rol efectivo es el del usuario suplantado, no el del actor, cuando aplica.
- No existe herencia de roles; se comparan nombres exactos.
- Las políticas de lectura/escritura de Remuneraciones y Ceses están separadas para permitir ajustes
  futuros de privilegio.

### 8.4 Seguridad por jerarquía

- La jerarquía organizacional se resuelve con un CTE recursivo sobre `Empleados`, usando
  `BossIDMap` como override interno sobre `BossID`.
- Solo considera empleados activos de la empresa IBR y limita a 50 niveles para evitar ciclos.
- Los usuarios con alcance global (`System_Admin`, `RRHH`) ven toda la nómina; el resto ve su árbol.
- La jerarquía se aplica en vacaciones, indicadores y alertas.

### 8.5 Suplantación controlada ("Modo Camaleón")

- Solo para usuarios con `CanImpersonate`.
- El claim del empleado real no se toca; se agrega `impersonated_employee_id`.
- El objetivo debe ser de la empresa IBR, estar activo y no tener `CanImpersonate`.
- Cada inicio, renovación y cierre queda en `Log_Impersonation` (UTC).
- **Solo lectura absoluta:** cualquier mutación se bloquea con 403 en HTTP y con
  `ImpersonationWriteDeniedException` en servicios. No existe flag de escritura.
- Ventana de 30 minutos por renovación, con máximo de 2 renovaciones (tope de 90 minutos).
- La barra de suplantación permite volver a la cuenta propia y renovar.

### 8.6 Portal externo

- Esquema de autenticación separado y cookie con `Path=/externo`.
- No usa Entra ID: el acceso es por enlace con token + OTP enviado al correo autorizado.
- Claims de portal, acceso y recurso; la sesión se revalida contra la base en cada consulta.
- Token y OTP se almacenan hasheados; el correo se muestra enmascarado.
- Endpoints anónimos protegidos por rate limiting.
- Se restringen las páginas externas a GET.

### 8.7 Cookies y sesiones

| Aspecto | Cookie interna | Cookie externa |
|---|---|---|
| Nombre | `__Host-ibr.auth` (producción) | `ExternalPortalCookies` |
| Path | `/` | `/externo` |
| HttpOnly | Sí | Sí |
| SameSite | Lax | Lax |
| Secure | Siempre en producción | Siempre en producción |
| Expiración | Inactividad 30 min; absoluta 8 h | 30 min; sin sliding |
| Revalidación | Cada 5 min contra la base | Contra el acceso y el recurso |

- La cookie `__Host-` obliga a HTTPS válido, `Path=/` y sin `Domain`; sin HTTPS, el login no funciona.
- En desarrollo se usa `ibr.auth.dev` y `SecurePolicy = SameAsRequest`.

### 8.8 Protección de credenciales

- Sin secretos en el repositorio ni en `appsettings.json`.
- Cadena de conexión y tokens en User Secrets o Key Vault.
- Managed Identity con rol **Key Vault Secrets User** para leer secretos en producción.
- Redacción de headers sensibles en el logging del pipeline HTTP.
- Diagnóstico de conexión solo en Development y sin exponer el token.
- `publish.ps1` **bloquea** la publicación si detecta claves privadas, `ClientSecret`,
  `Password=`/`Pwd=`, `AccountKey`, tokens SAS o bearer tokens literales.

### 8.9 Diagrama 7 — Flujo de autenticación con Microsoft Entra ID

```mermaid
sequenceDiagram
    participant U as Usuario
    participant WEB as Ibr.Web
    participant ENTRA as Microsoft Entra ID
    participant DB as SQL Server

    U->>WEB: GET /login
    WEB-->>U: Botón "Iniciar sesión con Microsoft"
    U->>WEB: GET /api/auth/microsoft
    WEB-->>U: Redirect a Entra (code + PKCE)
    U->>ENTRA: Autentica y consiente
    ENTRA-->>U: Redirect a /signin-microsoft con code
    U->>WEB: GET /signin-microsoft?code=...
    WEB->>ENTRA: Canjea code por id_token
    ENTRA-->>WEB: id_token
    WEB->>WEB: Valida emisor y tenant permitido
    WEB->>DB: Busca AppUser por correo corporativo
    alt Cuenta existe y está activa
        WEB->>DB: Vincula ExternalSubject si es primera vez
        WEB-->>U: Emite cookie __Host-ibr.auth
        U->>WEB: Accede a /dashboard
    else Cuenta no registrada o inactiva
        WEB-->>U: Redirige a /login?error=not_registered
    else Tenant no permitido
        WEB-->>U: Redirige a /login?error=wrong_tenant
    end
```

---

## 9. Arquitectura Azure

### 9.1 Topología

| Recurso | Rol | Evidencia / consideración |
|---|---|---|
| **Azure App Service (Linux)** | Hospeda el único proceso `Ibr.Web` (UI + API + scheduler). | Los scripts validan `kind = linux` y `linuxFxVersion = .NET 10`. |
| **Plan B1** | SKU de App Service. | **Configuración de infraestructura en Azure**; no está fijada en el repositorio. Debe verificarse en el portal/suscripción. |
| **Runtime .NET 10** | Ejecución framework-dependent. | `deploy.ps1` bloquea si el App Service no tiene .NET 10 y el paquete no es self-contained. |
| **Azure SQL Database** | Persistencia (`ibr_management`). | Cadena con autenticación de Managed Identity en producción; el preflight rechaza credenciales explícitas. |
| **Azure Key Vault** | Secretos: cadena de conexión, ClientSecret de Entra y tokens de integración. | Managed Identity con rol **Key Vault Secrets User**. |
| **Managed Identity** | Autenticación sin contraseña hacia Key Vault y Azure SQL. | Validada por `deploy.ps1`. |
| **Microsoft Entra ID** | Identidad de usuarios y App registration OIDC. | Requerido al arrancar. |
| **Microsoft Graph** | Correo saliente y OTP. | Client credentials; permisos de aplicación `Mail.Send`. |
| **Application Insights** | Observabilidad de plataforma. | **No está cableado en el código ni en la configuración del repositorio.** Puede habilitarse a nivel de App Service, pero no debe presentarse como telemetría propia implementada. La aplicación sí emite logs estructurados y expone sondas de salud. |

### 9.2 Separación entre aplicación, persistencia y secretos

- **Aplicación:** App Service Linux; un solo artefacto.
- **Persistencia:** Azure SQL; la aplicación **no crea ni migra** el esquema.
- **Secretos:** Key Vault; la aplicación los carga al arrancar con `DefaultAzureCredential` antes de
  construir servicios.
- **Configuración no secreta:** variables de entorno del App Service (`KeyVault__Uri`,
  `Auth__EntraId__TenantId`, `Auth__EntraId__ClientId`, etc.).

### 9.3 Desarrollo local conectado a Azure SQL

- En Development se puede usar `Database:UseAzureCliAccessToken = true` para autenticarse con la sesión
  de Azure CLI (`az login`) cuando la cadena usa `Active Directory Default` y apunta a
  `*.database.windows.net`.
- El proveedor elimina `Authentication`, usuario y contraseña, y usa un interceptor que inyecta el
  access token de Azure CLI.
- **Nunca debe estar activo en producción:** `deploy.ps1` lo bloquea si `Database__UseAzureCliAccessToken`
  está en `true`.
- Alternativa local: SQL Server/Express con autenticación integrada y la base ya creada.
- Los secretos locales van en User Secrets del proyecto `Ibr.Web` (único con `UserSecretsId`).

### 9.4 Observabilidad y salud

| Sonda | Acceso | Comportamiento |
|---|---|---|
| `GET /health` | Anónima | Alias de `live`; responde `200 {"status":"ok"}` sin tocar la base. |
| `GET /health/live` | Anónima | Proceso vivo, mínimo. |
| `GET /health/ready` | Requiere sesión | Ejecuta `SELECT 1`; `200` si la base responde, `503` si no. |

- Logs estructurados con nivel configurable.
- Mensajes del planificador: inicio/fin de integración con estado y conteos.
- No hay trazas distribuidas ni métricas de aplicación propias en el código.

### 9.5 Diagrama 3 — Arquitectura de infraestructura Azure

```mermaid
flowchart TB
    subgraph USERS["Usuarios"]
        INT["Usuarios internos<br/>navegador"]
        EXT["Colaborador externo<br/>navegador"]
    end

    subgraph AZURE["Suscripción Azure · resource group de producción"]
        subgraph APP["Azure App Service Linux · plan B1"]
            WEB["Ibr.Web<br/>.NET 10 · un solo proceso<br/>UI + API + scheduler"]
        end
        SQL[("Azure SQL Database<br/>ibr_management")]
        KV["Azure Key Vault<br/>ConnectionStrings · Auth · Integrations"]
        MI["Managed Identity<br/>Key Vault Secrets User"]
        AI["Application Insights<br/>(opcional de plataforma,<br/>no cableado en la app)"]
    end

    ENTRA["Microsoft Entra ID"]
    GRAPH["Microsoft Graph"]
    BUK["Buk API"]
    ZOHO["Zoho CRM v8"]

    INT -->|"HTTPS"| WEB
    EXT -->|"HTTPS /externo"| WEB
    WEB -->|"EF Core / TDS"| SQL
    WEB -->|"lee secretos"| KV
    MI -.->|"identidad"| WEB
    WEB -.->|"telemetría de plataforma"| AI
    WEB -->|"OIDC"| ENTRA
    WEB -->|"HTTPS REST"| GRAPH
    WEB -->|"HTTPS REST"| BUK
    WEB -->|"HTTPS REST"| ZOHO
```

---

## 10. Publicación y operación

### 10.1 Compilación Release y pruebas

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

La suite usa SQLite en memoria y un reloj fijo. El criterio de entrega es **sin errores ni
advertencias nuevas** y suite verde.

### 10.2 Empaquetado compatible con Linux

`publish.ps1`:

1. Verifica .NET SDK 10 y la existencia de `src/Ibr.Web/Ibr.Web.csproj`.
2. Informa rama, commit y cambios pendientes (no bloquea).
3. Advierte sobre scripts SQL nuevos o modificados.
4. Revisa la configuración no secreta de `appsettings.json`.
5. Escanea el código en busca de secretos hardcodeados y **bloquea** si encuentra.
6. Confirma que `Ibr.Web.csproj` excluye `App_Data` y archivos sensibles.
7. Ejecuta `dotnet publish` en Release, **framework-dependent**, en un directorio temporal limpio
   fuera del repositorio.
8. Comprime solo el resultado con nombres de entrada normalizados a `/`.
9. Inspecciona el ZIP y **bloquea** si contiene `App_Data`, logs, temporales, cachés de Azure CLI,
   `secrets.json`, certificados, datos de prueba o cualquier entrada con backslash.
10. Confirma DLL, `wwwroot`, `appsettings.json` y archivos de ejecución.
11. Genera **SHA256** y un sidecar `<zip>.sha256.txt`.
12. Conserva versiones anteriores con nombre fechado.

Para App Service sin runtime .NET 10 se puede publicar self-contained `linux-x64`.

### 10.3 Preflight de despliegue

`deploy.ps1` valida antes de desplegar:

- Azure CLI instalado y sesión activa.
- Suscripción, existencia y estado del App Service.
- Runtime .NET 10 o paquete self-contained.
- Managed Identity habilitada.
- App settings requeridas: `ASPNETCORE_ENVIRONMENT=Production`, `KeyVault__Uri`,
  `Auth__EntraId__TenantId`, `Auth__EntraId__ClientId`, y que `Database__UseAzureCliAccessToken` no
  esté activo.
- Existencia de los secretos en Key Vault **sin imprimir valores**.
- Que la cadena de conexión use Managed Identity.
- Esquema de tablas requeridas en **solo lectura** (lista curada); excluye tablas retiradas.
- **SHA256** del ZIP contra el sidecar y contenido sin backslash.
- Migraciones SQL pendientes (solo advierte).
- Estado de los servicios automáticos.

Si hay bloqueadores, cancela con código 1. Si todo está correcto, solicita escribir literalmente
`DEPLOY` antes de ejecutar `az webapp deploy`.

### 10.4 Verificación posterior

| Comprobación | Esperado |
|---|---|
| `GET /health/live` | `200`. |
| Login | Redirección a `/dashboard` tras autenticar. |
| Cookie | `__Host-ibr.auth` con `Secure`, `HttpOnly`, `SameSite=Lax`. |
| `GET /health/ready` con sesión | `200` si la base responde. |
| `/admin/conexiones` | Sin «Secreto no configurado». |
| Logs del planificador | Sin errores de arranque. |

### 10.5 Gestión de cambios SQL

- La aplicación **no aplica migraciones** al arrancar.
- Los scripts viven en `db/migrations/` con prefijo numérico y fecha; son idempotentes.
- Se ejecutan **a mano, en orden**, antes de desplegar la versión que los necesita.
- Los cambios son aditivos; un ZIP antiguo suele seguir funcionando si el esquema solo añadió
  columnas/tablas.
- Verificación: consultar `sys.tables` u objetos creados.

### 10.6 Rollback

- **Con deployment slots:** swap al slot anterior.
- **Sin slots:** desplegar el ZIP anterior con `deploy.ps1 -ZipPath`.
- Verificar el SHA256 del ZIP restaurado.
- Los scripts SQL **no se revierten automáticamente**; documentar cualquier cambio no retrocompatible.

### 10.7 Operación sensible al servidor

1. **Ajustes de vacaciones en archivo local:** `App_Data/vacaciones-config.json` es escribible pero
   local a la instancia. Con una sola instancia funciona; para escalar debe moverse a base de datos o
   App Configuration.
2. **Planificador de una instancia:** `_lastFired` vive en memoria; para escalar debe salir a un job
   externo o tomar un lock en base de datos.

### 10.8 Diagrama 10 — Pipeline de publicación y despliegue

```mermaid
flowchart TD
    A["publish.ps1"] --> B["Verifica SDK .NET 10<br/>rama · commit · SQL pendiente"]
    B --> C["Escaneo de secretos hardcodeados"]
    C --> D{"¿Encuentra secretos?"}
    D -- "Sí" --> D1["BLOQUEA la publicación"]
    D -- "No" --> E["dotnet publish Release<br/>framework-dependent · directorio temporal"]
    E --> F["Empaqueta ZIP<br/>rutas con / (Linux)"]
    F --> G["Inspecciona contenido<br/>sin App_Data · logs · secretos · backslash"]
    G --> H{"¿Contenido válido?"}
    H -- "No" --> H1["BLOQUEA y elimina el ZIP"]
    H -- "Sí" --> I["Genera SHA256 + sidecar"]
    I --> J["deploy.ps1 · preflight"]
    J --> K["Azure CLI · suscripción · App Service<br/>runtime · Managed Identity"]
    K --> L["App settings requeridas<br/>y ausencia de UseAzureCliAccessToken"]
    L --> M["Key Vault: existencia de secretos<br/>sin imprimir valores"]
    M --> N["SQL: cadena con Managed Identity<br/>esquema en solo lectura"]
    N --> O["Verifica SHA256 y contenido del ZIP"]
    O --> P{"¿Bloqueadores?"}
    P -- "Sí" --> P1["Cancela con código 1"]
    P -- "No" --> Q["Confirmación literal: DEPLOY"]
    Q --> R["az webapp deploy --type zip"]
    R --> S["Consulta /health/live con reintentos"]
    S --> T["Checklist funcional manual"]
```

---

## 11. Escalabilidad y evolución

### 11.1 Incorporación de nuevos módulos

- Registrar portal y secciones en base de datos; crear páginas y servicios por capas.
- Reutilizar `SchemaDataGrid`, `SchemaForm`, layouts y tema.
- Promover a `Shared` solo lo usado por dos o más portales.
- Añadir política de área y handler si el módulo requiere autorización propia.

### 11.2 Incorporación de nuevas conexiones

- Crear la fila en `IntegrationConnections` con `Provider`, `BaseUrl`, `AuthType` y `SecretKey`.
- Crear el endpoint con su `Code`, ruta y, si aplica, cron.
- Implementar `IIntegrationJob` (`Provider` + `Code`) y registrarlo.
- Guardar el secreto en Key Vault o User Secrets con el nombre exacto de la clave.
- **No se toca** el planificador ni el runner.

### 11.3 Separación de cargas de procesamiento

Hoy todo comparte un proceso. Las mejoras con mayor impacto:

1. **Scheduler externo:** mover el disparo de integraciones a WebJob/Function o a un lock en base de
   datos para permitir múltiples instancias.
2. **Jobs pesados fuera del host web:** sincronizaciones de Buk, generación de snapshots y
   consolidaciones compiten con las peticiones de usuario.
3. **Configuración de vacaciones a base de datos o App Configuration**, eliminando el estado local.
4. **Notificaciones y alertas** con un despachador persistente y deduplicación.
5. **Observabilidad de aplicación** (Application Insights u OpenTelemetry) si se requiere telemetría
   propia; hoy no está cableada.

### 11.4 Capacidad actual

- **Una sola instancia** de App Service con un proceso que atiende UI, API y scheduler.
- **Un pool de conexiones** con tope de 200 y mínimo de 5; MARS activo; timeout de comando de 60 s.
- **Paginación concurrente** y token bucket en llamadas salientes (10 req/s por defecto).
- **Caché en memoria** para menú de portales (5 min) y opciones de catálogo (30 s).
- La base de datos es el componente con mayor probabilidad de convertirse en cuello de botella bajo
  cargas concurrentes de sincronización y consultas de usuario.

### 11.5 Oportunidades de evolución tecnológica

| Oportunidad | Beneficio | Estado |
|---|---|---|
| Scheduler distribuido o externo | Escalado horizontal seguro. | **Proyectado**. |
| Settings de vacaciones en BD | Consistencia multi-instancia. | **Proyectado**. |
| Despachador de alertas/notificaciones de ceses | Automatización real con deduplicación. | **Proyectado**. |
| Telemetría de aplicación (App Insights/OpenTelemetry) | Diagnóstico proactivo y métricas. | **Proyectado**. |
| Separación de workers | Aislamiento de cargas pesadas. | **Proyectado**. |
| Consolidación de fuentes de saldo (ledger vs movimientos) | Menos conciliación manual. | **Mejora interna priorizable**. |
| Limpieza de rutas legacy inertes | Menor complejidad y deuda. | **Mejora interna priorizable**. |

---

## 12. Matriz de estado: implementado, operativo y limitaciones

| Capacidad | Implementado | Operativo | Observación |
|---|---|---|---|
| Login con Entra ID | Sí | Sí | Único proveedor de identidad. |
| Portales dinámicos desde BD | Sí | Sí | Acceso restringido por defecto. |
| Motor genérico de integraciones | Sí | Sí | Cron + manual + bitácora. |
| Planificador cada minuto | Sí | Sí | Asume una instancia. |
| Sincronización de empleados/vacaciones Buk | Sí | Sí | Solo lectura; upsert por lotes. |
| Zoho Kardex y solicitudes | Sí | Sí | Solo lectura; asociación por evidencia. |
| Correo y OTP con Graph | Sí | Sí | Client credentials. |
| Suplantación de solo lectura | Sí | Sí | Auditoría en `Log_Impersonation`. |
| Portal externo de ceses | Sí | Sí | Token + OTP + sesión separada. |
| Auto-sync de ceses | Sí | **No** | Sin planificador que lo invoque. |
| Notificaciones automáticas de ceses | Parcial | **No** | Opciones existen; sin despachador. |
| Generación programada de alertas de vacaciones | Servicio sí | **No** | Sin invocador programado. |
| Job de snapshot de indicadores | Sí | Condicional | Requiere endpoint con cron. |
| Ajustes de vacaciones | Sí | Sí | Archivo local por instancia. |
| Application Insights | **No en la app** | No | Solo posible a nivel de plataforma. |
| Staging de remuneraciones | Tablas sí | **No** | Sin servicio/UI/controlador. |
| MPAV como flujo operativo diario | Parcial | Parcial | Convive con `VacationPlan`. |
| Migraciones automáticas de BD | No | No | Scripts manuales. |
| Herencia de roles | No | No | Solo nombres de rol. |

---

## 13. Glosario

| Término | Definición |
|---|---|
| **Blazor Server** | Modelo de UI donde el componente se ejecuta en el servidor y el navegador mantiene un circuito SignalR. |
| **BUK** | Sistema de RRHH corporativo, fuente de empleados, estructura, periodos y solicitudes de vacaciones. |
| **C4** | Modelo de diagramas de arquitectura por contexto, contenedores, componentes y código. |
| **Cron** | Expresión que define la periodicidad de una ejecución programada. |
| **Cuatro capas (vacaciones)** | Modelo de datos que separa Excel crudo, espejo Buk, tablas locales y ledger final. |
| **Devengo** | Días de vacaciones acumulados que exceden un tope y representan un riesgo de pérdida. |
| **Endpoint (integración)** | Recurso concreto de una conexión, con su código, ruta y programación. |
| **Entra ID** | Servicio de identidad de Microsoft usado para autenticar a los usuarios. |
| **FIFO** | "First In, First Out": consumo de días priorizando los más antiguos o próximos a vencer. |
| **Guard de escritura** | Componente que bloquea escrituras cuando hay una suplantación activa. |
| **IntegrationRun** | Registro de una ejecución de integración con estado, conteos y error. |
| **Key Vault** | Almacén de secretos de Azure. |
| **Ledger final** | Tabla consolidada de saldos de vacaciones por empleado, periodo y tipo de bolsa. |
| **Managed Identity** | Identidad administrada de Azure para autenticarse sin contraseñas. |
| **MPAV** | Motor de planificación adaptativa de vacaciones por bloques. |
| **OTP** | Código de un solo uso para verificar el acceso al portal externo. |
| **PKCE** | Extensión de OAuth 2.0 que protege el intercambio de código en clientes públicos. |
| **Riesgo (vacaciones)** | Días que vencen dentro de la ventana de alerta y que conviene planificar. |
| **Suplantación** | Modo en que un administrador ve el sistema como otro empleado, siempre en solo lectura. |
| **Upsert** | Operación que inserta si el registro no existe o actualiza si ya existe. |
| **Zoho CRM** | Sistema de gestión comercial usado como fuente del Kardex de activos y solicitudes. |

---

## 14. Propuesta de índice para presentación ejecutiva (15 diapositivas)

| # | Diapositiva | Mensaje clave |
|---|---|---|
| 1 | **Portada** | iBr Management: una plataforma, un proceso, una fuente de verdad. |
| 2 | **Contexto y problema** | Información dispersa, control manual y riesgo operativo antes de la plataforma. |
| 3 | **Qué es iBr Management** | Portal interno integrado sobre .NET 10, Blazor Server y SQL Server. |
| 4 | **Valor para el negocio** | Eficiencia, control, seguridad, auditabilidad y continuidad. |
| 5 | **Arquitectura general** | Un solo proceso, capas claras y sistemas externos integrados. |
| 6 | **Portales y módulos** | Vacaciones, Ceses, Remuneraciones y Maestros con accesos dinámicos. |
| 7 | **Motor de integraciones** | Conexiones configurables, secretos por nombre y bitácora de ejecuciones. |
| 8 | **Planificador** | Cron por zona horaria, ejecución manual y control de concurrencia. |
| 9 | **Integración con Buk** | Empleados, estructura organizacional y vacaciones como fuente maestra. |
| 10 | **Integración con Zoho y Graph** | Activos y solicitudes desde Zoho; correo y OTP con Microsoft Graph. |
| 11 | **Control de Vacaciones** | Saldos, riesgo, devengo, planificación y conciliación con Buk. |
| 12 | **Gestión de Ceses** | Expediente, activos, liquidación y portal externo con OTP. |
| 13 | **Seguridad** | Entra ID, mínimo privilegio, suplantación de solo lectura y cookies endurecidas. |
| 14 | **Infraestructura y operación Azure** | App Service Linux, Azure SQL, Key Vault, Managed Identity y publicación verificada. |
| 15 | **Evolución y hoja de ruta** | Escalado del scheduler, settings en BD, notificaciones y observabilidad. |

---

## Anexo A. Fuentes consultadas

- Código de `src/Ibr.Domain`, `src/Ibr.Application`, `src/Ibr.Infrastructure`, `src/Ibr.Api`,
  `src/Ibr.Web`.
- `src/Ibr.Web/Program.cs`, `src/Ibr.Infrastructure/DependencyInjection.cs`.
- `src/Ibr.Web/Services/IntegrationSchedulerService.cs`,
  `src/Ibr.Web/Services/StaleIntegrationRunsCleanup.cs`.
- `src/Ibr.Infrastructure/Integrations/*`, `src/Ibr.Infrastructure/Buk/*`,
  `src/Ibr.Infrastructure/Zoho/*`, `src/Ibr.Infrastructure/Mail/*`,
  `src/Ibr.Infrastructure/Ceses/*`, `src/Ibr.Infrastructure/External/Ceses/*`.
- `src/Ibr.Infrastructure/Vacations/*`, `src/Ibr.Application/Vacations/*`.
- `src/Ibr.Infrastructure/Auth/*`, `src/Ibr.Web/Auth/*`, `src/Ibr.Infrastructure/Portals/*`,
  `src/Ibr.Infrastructure/Maestros/*`.
- `README.md`, `docs/arquitectura/README.md`, `docs/estandares/estructura.md`, `docs/operaciones/portales.md`,
  `docs/estandares/convenciones.md`, `docs/operaciones/despliegue.md`, `docs/operaciones/deuda.md`, `docs/database/*`,
  `docs/modulos/ceses-liquidaciones/*`.
- `scripts/publish.ps1`, `scripts/deploy.ps1`, `scripts/README.md`.
- `db/migrations/` y `db/LEEME.md`.

## Anexo B. Convenciones de este documento

- Los importes, conteos y métricas concretas de producción **no** se incluyen salvo que estén
  respaldados por el código o la documentación.
- Los nombres de tablas y columnas se citan en español cuando son relevantes para operación.
- Las rutas de configuración se citan por **nombre de clave**, nunca por valor.
- Las capacidades no verificadas se marcan como **Proyectado** o **Limitación**.

---

*Fin del documento.*

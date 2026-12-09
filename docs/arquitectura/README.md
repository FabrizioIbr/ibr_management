# Arquitectura tecnológica · Ibr.Management

Diagramas derivados por **análisis estático del repositorio**, no de una plantilla: se leyeron `Ibr.Management.slnx`, los seis `.csproj`, `Program.cs`, `DependencyInjection.cs`, los controladores, `IbrDbContext` y sus configuraciones, las páginas Razor y los jobs de integración. Todo lo dibujado existe en el código.

← Volver al [README principal](../../README.md)

## Contenido

| Archivo | Qué contiene |
|---|---|
| [`arquitectura-tecnologica.html`](arquitectura-tecnologica.html) | Visor interactivo: pestañas, zoom, arrastre, copiar Mermaid y descargar SVG |
| [`flujo-tecnologico.mmd`](flujo-tecnologico.mmd) | Flujo técnico con límites por capa, layout **ELK** y estilos de línea |
| [`c4-nivel1-contexto.mmd`](c4-nivel1-contexto.mmd) | C4 N1 · actores y sistemas externos |
| [`c4-nivel2-contenedores.mmd`](c4-nivel2-contenedores.mmd) | C4 N2 · procesos, bibliotecas y almacenes |
| [`c4-nivel3-integraciones.mmd`](c4-nivel3-integraciones.mmd) | C4 N3 · componentes del motor de integraciones |

## Cómo leerlos

1. **Contexto (N1)** → quién usa el sistema y de qué terceros depende. Para una conversación con negocio.
2. **Contenedores (N2)** → qué se despliega y qué es biblioteca. La respuesta corta: **una sola app**.
3. **Componentes (N3)** → cómo se ejecuta una integración de punta a punta.
4. **Flujo técnico** → la vista de capas con el estilo de cada comunicación (síncrona, asíncrona, persistencia).

## Resumen

Ibr.Management es una aplicación **Blazor Server (.NET 10)** desplegada como **un único proceso**: `Ibr.Web` hospeda la UI, el pipeline HTTP y los controladores de `Ibr.Api` (biblioteca, no servicio aparte). Las capas siguen `Domain → Application → Infrastructure → Web/Api`, con EF Core 10 sobre una **base SQL Server preexistente** cuyos nombres en español se resuelven en las configuraciones EF. Lo más crítico: el **host único** (UI + API + dos servicios hospedados conviviendo), el **motor de integraciones genérico** (`IntegrationRunner` + jobs resueltos por `Provider`/`Code`) y el **modelo de seguridad** (cookie `__Host-`, Argon2id, revalidación de sesión contra la BD).

## Hallazgos que importan

| Componente | Por qué es crítico | Implicancia |
|---|---|---|
| **Host único** (`Ibr.Web`) | UI, API, scheduler y limpieza comparten proceso y pool | Un solo despliegue que escalar; una sincronización pesada de Buk compite con las peticiones de los usuarios |
| **`Ibr.Api` es biblioteca** | No hay superficie HTTP separada ni versionado independiente | No se puede desplegar la API aparte; los controladores se montan con `AddApplicationPart` |
| **BD heredada** | Nombres en español fijos en 18 `IEntityTypeConfiguration` | Renombrar en SQL rompe el modelo; toda diferencia se resuelve en el mapeo |
| **Motor de integraciones** | Job resuelto por `Provider` + `Code`, credencial por conexión | Proveedor nuevo = una clase `IIntegrationJob`; no se toca scheduler ni runner |
| **Secretos por nombre** | `SecretKey` guarda la clave, nunca el valor | Rotar un token no requiere redeploy; el diagnóstico nombra la clave, jamás el valor |
| **Scheduler** | `IntegrationSchedulerService` conserva `_lastFired` en memoria | Asume **una sola instancia**; con varias, el chequeo de corrida `Running` evita duplicados pero hace fallar la segunda (observación a validar antes de escalar) |

## Leyenda de líneas

| Estilo | Significado |
|---|---|
| Continua `-->` | Llamada **síncrona**: en proceso, inyección de dependencias o request/response HTTP |
| Discontinua `-.->` | Flujo **asíncrono o de arranque**: `BackgroundService`, cron, `IHostedService` |
| Gruesa `==>` | **Persistencia**: lectura/escritura vía EF Core contra SQL Server |

Colores: azul = host de aplicación · violeta = contratos y dominio · verde = infraestructura · naranja = sistemas externos · rojo = almacén de datos.

---

## Flujo técnico (layout ELK)

```mermaid
%%{init: {"flowchart": {"defaultRenderer": "elk", "htmlLabels": true}, "theme": "base", "themeVariables": {"fontFamily": "Segoe UI, system-ui, sans-serif", "fontSize": "14px"}} }%%
flowchart TB

  subgraph ACT["Usuarios internos"]
    A1["Colaborador"]
    A2["Analista RRHH"]
    A3["Administrador"]
  end

  subgraph HOST["Ibr.Web · host único Blazor Server"]
    UI["UI Blazor + Radzen<br/>HubLayout · PortalLayout<br/>SchemaDataGrid · SchemaForm"]
    PIPE["Pipeline HTTP<br/>Routing · Antiforgery<br/>RateLimiter"]
    AUTH["Autenticación<br/>Cookie __Host- · Argon2id<br/>revalidación de sesión"]
    API["Ibr.Api · 8 controladores<br/>auth · users · vacaciones<br/>planificación · integrations"]
    SCHED["IntegrationScheduler<br/>BackgroundService<br/>tick 1 min · Cronos"]
    CLEAN["StaleRunsCleanup<br/>IHostedService (arranque)<br/>cierra corridas huérfanas"]
  end

  subgraph CORE["Contratos y dominio"]
    APP["Ibr.Application<br/>contratos · DTOs<br/>AuthPolicies · PeruTime"]
    DOM["Ibr.Domain<br/>18 entidades POCO<br/>sin dependencias"]
  end

  subgraph INFRA["Ibr.Infrastructure"]
    SVC["Servicios de negocio<br/>Auth · Maestros · Portales<br/>Users · Vacaciones"]
    INTEG["Motor de integraciones<br/>IntegrationRunner<br/>5 jobs Buk · BukApiClient"]
    HTTPF["IntegrationClientFactory<br/>un HttpClient<br/>por conexión"]
    SEC["ConnectionSecretResolver<br/>User Secrets · Key Vault<br/>resuelve por nombre"]
    EF["IbrDbContext<br/>EF Core 10<br/>18 DbSet · configuraciones"]
  end

  subgraph EXT["Datos y sistemas externos"]
    DB[("SQL Server<br/>ibr_management")]
    BUK["Buk API<br/>employees · vacations<br/>companies"]
    KV["Azure Key Vault<br/>secretos"]
    CFG["appsettings.json<br/>Auth · Buk<br/>Integrations"]
  end

  A1 -->|"Consulta"| UI
  A2 -->|"Gestiona"| UI
  A3 -->|"Configura"| UI

  UI -->|"HTTP"| PIPE
  PIPE -->|"Cookie"| AUTH
  AUTH -->|"Sesión"| API
  UI -->|"Servicios"| SVC

  API -->|"Casos de uso"| SVC
  API -->|"Integración"| INTEG
  API -->|"Contratos"| APP
  SVC -->|"Contratos"| APP

  SVC -->|"EF Core"| EF
  INTEG -->|"Bitácora"| EF
  INTEG -->|"HttpClient"| HTTPF
  HTTPF -->|"Credencial"| SEC

  APP -->|"DTOs"| DOM
  EF -->|"Entidades"| DOM

  EF ==>|"TDS"| DB
  HTTPF -->|"REST"| BUK
  SEC -->|"Lee clave"| KV
  SEC -->|"Lee config"| CFG

  SCHED -.->|"Cron"| INTEG
  CLEAN -.->|"Arranque"| EF

  classDef actor fill:#eef2ff,stroke:#4338ca,stroke-width:1.5px,color:#1e1b4b
  classDef host fill:#eff6ff,stroke:#2563eb,stroke-width:1.5px,color:#0c2d57
  classDef core fill:#f5f3ff,stroke:#7c3aed,stroke-width:1.5px,color:#2e1065
  classDef infra fill:#ecfdf5,stroke:#059669,stroke-width:1.5px,color:#064e3b
  classDef ext fill:#fff7ed,stroke:#ea580c,stroke-width:1.5px,color:#7c2d12
  classDef store fill:#fef2f2,stroke:#dc2626,stroke-width:1.5px,color:#7f1d1d

  class A1,A2,A3 actor
  class UI,PIPE,AUTH,API,SCHED,CLEAN host
  class APP,DOM core
  class SVC,INTEG,HTTPF,SEC,EF infra
  class BUK,KV,CFG ext
  class DB store
```

## C4 · Nivel 1 — Contexto

```mermaid
C4Context
    title Ibr.Management · Diagrama de Contexto (C4 · Nivel 1)

    Person(colaborador, "Colaborador iBr", "Consulta sus vacaciones, saldos y solicitudes desde el portal interno")
    Person(rrhh, "Analista de RRHH", "Gestiona periodos, solicitudes y planificación de vacaciones")
    Person(admin, "Administrador del sistema", "Administra maestros, portales, conexiones y endpoints de integración")

    System(ibr, "Ibr.Management", "Portal interno de seguridad, organización, maestros, control de vacaciones e integraciones sobre .NET 10")

    System_Ext(buk, "Buk API", "Sistema de RRHH corporativo: empleados, áreas, cargos, empresas, periodos y solicitudes")
    SystemDb_Ext(sql, "SQL Server · ibr_management", "Base de datos preexistente, con tablas y columnas en español que no se renombran")
    System_Ext(kv, "Azure Key Vault", "Cadena de conexión y tokens de integración, leídos con Managed Identity")
    System_Ext(entra, "Microsoft Entra ID", "Único proveedor de identidad: OIDC con MFA corporativo. Sin contraseña local")

    Rel(colaborador, ibr, "Consulta vacaciones", "HTTPS")
    Rel(rrhh, ibr, "Gestiona solicitudes", "HTTPS")
    Rel(admin, ibr, "Administra maestros", "HTTPS")

    Rel(ibr, buk, "Sincroniza RRHH", "REST/JSON")
    Rel(ibr, sql, "Lee y escribe", "EF Core 10")
    Rel(ibr, kv, "Lee secretos", "HTTPS")
    Rel(ibr, entra, "Autentica usuarios", "OIDC + PKCE")
```

## C4 · Nivel 2 — Contenedores

```mermaid
C4Container
    title Ibr.Management · Diagrama de Contenedores (C4 · Nivel 2)

    Person(usuario, "Usuario interno", "Colaborador, analista de RRHH o administrador autenticado por cookie")

    System_Boundary(ibr, "Ibr.Management · un único proceso de aplicación") {
        Container(web, "Ibr.Web", "ASP.NET Core 10 · Blazor Server · Radzen", "Host único: UI interactiva, pipeline HTTP, autenticación por cookie, rate limiting y servicios en segundo plano")
        Container(api, "Ibr.Api", "Biblioteca de controladores MVC", "8 controladores REST montados dentro del host: auth, usuarios, vacaciones, planificación, integraciones y health")
        Container(infra, "Ibr.Infrastructure", "Biblioteca .NET 10 · EF Core 10 · Argon2id", "Persistencia, servicios de negocio, autenticación local, integraciones y jobs de Buk")
        Container(app, "Ibr.Application", "Biblioteca .NET 10", "Contratos de casos de uso, DTOs, políticas y reloj de Perú")
        Container(domain, "Ibr.Domain", "Biblioteca .NET 10", "Entidades POCO del negocio, sin dependencias externas")
    }

    ContainerDb(db, "SQL Server · ibr_management", "SQL Server", "18 DbSet mapeados a tablas reales, en su mayoría en español")
    System_Ext(buk, "Buk API", "REST/JSON · paginación y token en header")
    System_Ext(kv, "Azure Key Vault", "Secretos de conexión y de integraciones")

    Rel(usuario, web, "Usa el portal", "HTTPS")
    Rel(web, api, "Hospeda /api", "en proceso")
    Rel(web, infra, "Compone DI", "AddInfrastructure")
    Rel(api, infra, "Resuelve contratos", "DI")
    Rel(infra, app, "Implementa", "referencia .NET")
    Rel(app, domain, "Expone DTOs", "referencia .NET")
    Rel(infra, domain, "Persiste entidades", "referencia .NET")
    Rel(infra, db, "EF Core", "TDS")
    Rel(infra, buk, "Sincroniza", "HTTPS REST")
    Rel(web, kv, "Carga secretos", "HTTPS")
```

## C4 · Nivel 3 — Componentes del módulo de integraciones

```mermaid
C4Component
    title Módulo de integraciones · Componentes (C4 · Nivel 3)

    Person(admin, "Administrador del sistema", "Aprueba conexiones y dispara corridas manuales")
    Person(cron, "Reloj / cron", "Dispara las corridas programadas")

    Container_Boundary(host, "Ibr.Web") {
        Component(ctrl, "IntegrationsController", "ASP.NET Core MVC", "POST /api/integrations/connections/{id}/test y /endpoints/{id}/run")
        Component(sched, "IntegrationSchedulerService", "BackgroundService · Cronos", "Cada minuto evalúa CronExpression + TimeZoneId de cada endpoint")
    }

    Container_Boundary(infra, "Ibr.Infrastructure") {
        Component(runner, "IntegrationRunner", "IIntegrationRunner", "Valida endpoint y conexión, evita corridas concurrentes y escribe la bitácora")
        Component(jobs, "IIntegrationJob · 5 jobs de Buk", "Provider + Code", "employees, vacations, companies, vacation-definitions, vacation-employee")
        Component(sync, "BukSyncService · VacationSyncService · CompanySyncService", "Servicios de sincronización", "Upsert de áreas, cargos, empleados, usuarios, empresas, periodos y solicitudes")
        Component(bukApi, "BukApiClient", "IBukApiClient", "Paginación y reintentos; recibe ConnectionId, nunca un token ni una URL")
        Component(factory, "IntegrationClientFactory", "IIntegrationClientFactory", "Un HttpClient por conexión, apuntado y autenticado con los datos de esa fila")
        Component(auth, "IIntegrationAuthenticator", "ApiKeyHeader · OAuth2RefreshToken · None", "Aplica la credencial de la conexión")
        Component(secret, "ConnectionSecretResolver", "IConnectionSecretResolver", "Resuelve el nombre de clave en User Secrets / Key Vault")
        Component(tester, "IntegrationConnectionTester", "IIntegrationConnectionTester", "Diagnóstico de conectividad sin exponer el secreto")
    }

    ContainerDb(db, "SQL Server", "IntegrationConnections · IntegrationEndpoints · IntegrationRuns", "Configuración y bitácora")
    System_Ext(buk, "Buk API", "REST/JSON")
    System_Ext(kv, "Configuración de secretos", "User Secrets · Azure Key Vault")

    Rel(admin, ctrl, "Prueba / ejecuta", "HTTPS")
    Rel(cron, sched, "Tick 1 min", "PeriodicTimer")
    Rel(ctrl, runner, "Trigger manual", "en proceso")
    Rel(sched, runner, "Trigger cron", "en proceso")
    Rel(ctrl, tester, "Diagnostica", "en proceso")
    Rel(runner, jobs, "Provider + Code", "en proceso")
    Rel(runner, db, "Bitácora", "EF Core")
    Rel(jobs, sync, "Sincroniza", "en proceso")
    Rel(sync, bukApi, "Pide páginas", "en proceso")
    Rel(bukApi, factory, "Pide cliente", "en proceso")
    Rel(factory, auth, "Aplica credencial", "en proceso")
    Rel(auth, secret, "Resuelve clave", "en proceso")
    Rel(secret, kv, "Lee secreto", "HTTPS")
    Rel(factory, buk, "Llama API", "HTTPS REST")
    Rel(tester, factory, "Reutiliza", "en proceso")
```

---

## Cómo visualizarlo

**Opción A — HTML interactivo.** Abre `docs/arquitectura/arquitectura-tecnologica.html` con doble clic. Teclas `1`–`4` para cambiar de diagrama, `Ctrl` + rueda para zoom, arrastrar para desplazar. Carga Mermaid y el layout ELK desde jsDelivr: si ELK no está disponible, cae solo al layout estándar.

**Opción B — los `.mmd`.** [mermaid.live](https://mermaid.live) (recomendado para exportar), VS Code con *Markdown Preview Mermaid Support*, o los bloques de este README en GitHub / Azure DevOps.

## Exportar PNG en alta resolución

1. Pega el bloque en <https://mermaid.live>.
2. Verifica que el diagrama salió en capas ortogonales (ELK). Si aparece un error de layout, borra la primera línea `%%{init: ...}%%`.
3. **Actions → PNG**, ancho **2400–3200 px**, fondo blanco. Para impresión, exporta **SVG** y rasteriza a 300 ppp.

## Qué no muestra

- El detalle página por página de la UI (para eso está [`docs/estandares/ui-standards.md`](../estandares/ui-standards.md)).
- Columnas y tipos de cada tabla: eso vive en `Configurations/*.cs` y en `db/migrations/`.
- Topología de red, App Service, Key Vault y Managed Identity (solo se dibujan como dependencias externas).
- Versiones de paquetes NuGet más allá del framework y de las librerías relevantes.

## Evidencia usada

| Elemento del diagrama | Fuente en el repositorio |
|---|---|
| Proyectos y dependencias | `Ibr.Management.slnx`, `*.csproj` |
| Host único y pipeline | `src/Ibr.Web/Program.cs` |
| Composición de servicios | `src/Ibr.Infrastructure/DependencyInjection.cs` |
| Controladores y rutas | `src/Ibr.Api/Controllers/*.cs` (8 controladores) |
| Modelo de datos | `src/Ibr.Infrastructure/Persistence/IbrDbContext.cs` + `Configurations/*.cs` (18 `DbSet`) |
| Servicios hospedados | `Services/IntegrationSchedulerService.cs`, `Services/StaleIntegrationRunsCleanup.cs` |
| Integraciones | `Integrations/*.cs`, `Buk/*.cs`, entidades `IntegrationConnection` / `Endpoint` / `Run` |
| UI y portales | `Components/Pages/*.razor`, `HubLayout`, `PortalLayout` |
| Secretos y entornos | `README.md`, `appsettings*.json`, `Program.cs` (Key Vault) |

## Regenerarlos

Los diagramas se produjeron leyendo el código, sin herramienta automática (el ejecutor de comandos no estaba disponible para instalar `repoarch`). Si cambias la estructura —nuevo proyecto, nuevo servicio hospedado, nueva capa— actualiza el `.mmd` correspondiente y vuelve a pegar el bloque en este README y en el visor HTML. La tabla de *Evidencia usada* es la lista de archivos que hay que revisar.

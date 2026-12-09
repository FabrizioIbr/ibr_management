# Estructura del repositorio

Regla base: **un portal = una carpeta**. Todo lo que pertenece a un portal vive junto; lo transversal vive en `Shared/` o en las capas .NET. Así, cuando existan varios portales —cada uno con su propio sistema y lógica— se pueden tocar sin rozarse.

## Repositorio

```
ibr_management/
├─ src/
│  ├─ Ibr.Domain/          entidades POCO (sin EF Core)
│  ├─ Ibr.Application/     contratos por módulo: Auth/ Buk/ Integrations/ Maestros/ Portals/ Users/ Vacations/
│  ├─ Ibr.Infrastructure/  implementaciones con la misma forma que Application + Persistence/
│  ├─ Ibr.Api/             controladores, una carpeta por área (Controllers/)
│  └─ Ibr.Web/             host Blazor Server
├─ tests/Ibr.Tests/
├─ docs/                   índice central en docs/README.md
│  ├─ arquitectura/        diagramas C4, especificación Ledger y visor HTML
│  ├─ modulos/             reglas funcionales por módulo (vacaciones, ceses, administración, indicadores)
│  ├─ integraciones/       motor de conexiones
│  ├─ database/            auditoría de datos y diccionario oficial
│  ├─ estandares/          convenciones, UI y estructura del repositorio
│  ├─ operaciones/         despliegue, portales y deuda
│  ├─ decisiones/          ADR
│  ├─ auditoria/           auditorías estructurales y de datos
│  └─ historico/           documentos cerrados o superados
├─ db/migrations/          scripts idempotentes con fecha (AAAA-MM-DD_descripcion.sql)
└─ tools/                  scripts de mantenimiento del repositorio
```

## Aplicación web

```
src/Ibr.Web/
├─ Components/
│  ├─ App.razor · Routes.razor · _Imports.razor · RedirectToLogin.razor
│  ├─ Layout/              MainLayout · HubLayout · PortalLayout · NavMenu · UserMenu · EmptyLayout · ReconnectModal
│  ├─ Shared/              componentes reutilizables: SchemaDataGrid · SchemaForm · PageHeader · StatCard · …
│  ├─ Pages/               páginas del sistema: Home · Login · Dashboard · PortalHome · Error · NotFound
│  └─ Portals/
│     ├─ ControlVacaciones/   páginas + componentes propios del portal
│     ├─ GestionMaestros/     maestros, secciones de portal e integraciones
│     └─ <NuevoPortal>/       misma forma que las anteriores
├─ Services/               servicios hospedados y utilidades del host
├─ Auth/                   eventos de cookie
└─ wwwroot/
   ├─ img/brand/           logos y favicon
   ├─ css/                 ibr-theme.css · app.css
   ├─ js/                  auth.js · export.js · monaco-json.js
   └─ lib/                 dependencias de terceros (bootstrap)
```

Reglas de `wwwroot/`: **ningún archivo suelto en la raíz**. Cada asset va en `img/`, `css/` o `js/`.

## Anatomía de un portal

Un portal son tres piezas que deben coincidir:

| Pieza | Dónde | Quién lo define |
|---|---|---|
| Registro y navegación | Tablas `Portals`, `PortalSections`, `UserPortals` | Gestión Maestros → Portales / Secciones (UI) |
| Páginas y componentes | `Components/Portals/<Portal>/` | Código |
| Lógica de negocio | `Ibr.Application/<Portal>/` (contratos y DTOs) + `Ibr.Infrastructure/<Portal>/` (implementación) | Código |

La `Route` de cada `@page` **tiene que ser exactamente** la `Route` guardada en `PortalSections`; si no, `PortalLayout` arma el sidebar pero la página no aparece.

### Crear un portal nuevo

1. Registrar el portal y sus secciones en la BD (Gestión Maestros → Portales / Secciones), con su `Route`.
2. Crear `src/Ibr.Web/Components/Portals/<Portal>/` y dentro las páginas:

   ```razor
   @page "/<ruta-registrada>"
   @layout PortalLayout
   @attribute [Authorize]

   <PageHeader Title="…" />
   ```

3. Si el portal tiene lógica propia, crear el contrato en `Ibr.Application/<Portal>/`, la implementación en `Ibr.Infrastructure/<Portal>/` y registrarla en `AddInfrastructure`.
4. No crear tablas ni renombrar columnas: el esquema se pide explícitamente y va en `db/migrations/`.
5. Si dos portales necesitan lo mismo, **se promueve** a `Components/Shared/` o a `Ibr.Application/`, nunca se copia.

## Convenciones de nombres

| Elemento | Convención | Ejemplo |
|---|---|---|
| Carpeta de portal | PascalCase, sin espacios | `ControlVacaciones` |
| Página | PascalCase, una por archivo | `VacationBalances.razor` |
| Componente compartido | PascalCase con prefijo de dominio cuando aplique | `SchemaDataGrid` |
| Servicio de aplicación | `I…Service` / `…Service` | `IVacationAdminService` |
| Script SQL | fecha + descripción en snake_case | `2026-11-05_appusers_identidad_externa.sql` |

## Nota de vigencia

La estructura de `docs/` se reorganizó el 2026-12-09 (ver `docs/auditoria/03-reorganizacion-documental.md`).
`tools/historico/reorganizar.ps1` fue una utilidad de una sola ejecución para ordenar assets y portales; se conserva
como referencia histórica y no debe volver a ejecutarse sin revisar su alcance.

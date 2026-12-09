> **Nota de vigencia (2026-12-09):** documento historico. Se conserva fiel a su fecha de elaboracion y no es fuente oficial vigente. Indice central: docs/README.md.

# Auditoría de estructura de Ibr.Web (Fase 1)

Rama: `refactor-estructura` (desde `bloque-1-2b-identidad`). Solo lectura: no se movió código.

## 1. Árbol actual

```
Ibr.Web/
  Auth/            seguridad (cookie, OIDC, guard, filtro)      -> Shell
  Components/
    App.razor, Routes.razor, RedirectToLogin.razor, _Imports    -> Shell
    Layout/        HubLayout, PortalLayout, UserMenu, Login?    -> Shell
    Pages/         Dashboard (hub), Login, Error, NotFound, Home, PortalHome -> Shell
    Shared/        componentes reutilizables                     -> Shared
    Portals/
      ControlVacaciones/  páginas y diálogos de vacaciones      -> Portal CV
      GestionMaestros/    maestros, integraciones, portales     -> Portal GM
      Remuneraciones/     ledger, convenios, acuerdos, paneles  -> Portal REM
      PortalUi.cs         utilidades de presentación de portales-> Shared
      VacationUi.cs       mapeos de estados de vacaciones       -> Portal CV (hoy mal ubicado)
  Services/       hosted/jobs de UI (scheduler, warmup, cron)   -> Shell
```

## 2. Clasificación

| Clase | Componentes |
|---|---|
| Shell | `App`, `Routes`, `RedirectToLogin`, `HubLayout`, `PortalLayout`, `MainLayout`, `EmptyLayout`, `UserMenu`, `ImpersonationBar`, `ImpersonationPicker`, `Dashboard`, `Login`, `Error`, `NotFound`, `Home`, `PortalHome`, `Services/*`, `Auth/*` |
| Shared (2+ portales) | `Avatar` (11 refs: Layout, CV, REM), `PageHeader` (14: CV, GM, REM, Pages), `StatCard` (7: CV, GM), `SchemaDataGrid` (4: GM, REM), `SchemaForm` (4: GM + Components), `PortalUi` (PortalLayout, PortalCard) |
| Portal CV | `Indicators`, `VacationBalances`, `VacationDashboard`, `VacationExceptions`, `VacationPeriods`, `VacationRequests`, `VacationSettings`, `VacationPlanDialog`, `VacationRiskDialog`, `VacationRequestDetail`, `MatrixBlock`, `MonthNavigator`, `ClassificationGuideDialog`, `CollaboratorDetailDialog`, `FifoAllocationDialog`, `BalanceDetailDialog`, `VacationDefinitionLegend`, `VacationUi.cs` |
| Portal GM | `MasterData`, `BaseMaestra`, `PortalSections`, `IntegrationConnections`, `SchemaDetailDialog`, `CatalogGrid`, `CatalogUiText`, `CronEditor`, `MonacoJsonEditor`, `IntegrationRunInfo` |
| Portal REM | `VacacionesLedgerPanel`, `VacacionesConveniosPanel`, `VacacionesConciliacionPanel`, `VacacionesAuditoriaGlobalPanel`, `RemuneracionesVacaciones`, `ConvenioAcumulacionDialog`, `AcuerdoCompraDialog`, `EditableLedgerCell` |

Componentes mal clasificados hoy en `Shared`: `VacationDefinitionLegend` (solo CV), `IntegrationRunInfo` (solo GM), `CatalogGrid`/`CatalogUiText`/`CronEditor`/`MonacoJsonEditor`/`SchemaDetailDialog` (solo GM).

## 3. Dependencias cruzadas

No se encontraron referencias directas de un portal a componentes de otro. `EditableLedgerCell` vive en REM y solo lo usa REM. `VacationUi` se usa solo en CV aunque está en `Components/Portals/` (raíz). `PortalUi` lo usan Shell y Shared.

## 4. Huérfanos, duplicados y tamaño

- Huérfanos reales: `BalanceDetailDialog.razor` (sin referencias), `NavMenu.razor` (plantilla sin uso). `MainLayout` lo usa `NotFound`; `EmptyLayout`, `Login`.
- Duplicados de mapeo de estados Buk en 3 lugares (ledger, solicitudes, detalle de colaborador); debe quedar solo `VacationUi.BukStatus`.
- >300 líneas: `VacationBalances` 1205, `Indicators` 938, `VacationDashboard` 593, `VacationPeriods` 421, `VacacionesLedgerPanel` 376, `PortalLayout` 373, `VacacionesConveniosPanel` 346, `CollaboratorDetailDialog` 339, `SchemaDetailDialog` 328, `SchemaDataGrid` 323, `VacacionesConciliacionPanel` 311.
- Lógica/servicios/DB dentro de `.razor`: `VacationBalances`, `Indicators`, `VacationDashboard`, `VacationPeriods`, `VacationExceptions`, `VacationRequests`, `VacationSettings`, `VacationPlanDialog`, paneles de REM, `MasterData`, `PortalSections`, `IntegrationConnections`, `PortalLayout`.

## 5. Nombres e idioma

Carpetas estructurales en inglés (`Components`, `Layout`, `Pages`, `Portals`, `Services`); portales con nombres en español (`ControlVacaciones`, `GestionMaestros`, `Remuneraciones`). Componentes mayormente en inglés (`Vacation*`, `MasterData`) con excepciones en español (`BaseMaestra`, `Convenio*`, `Acuerdo*`). Prefijos mezclados: `Vacation*` vs `Vacaciones*` dentro del mismo dominio; `VacationUi` en la raíz de `Portals`.

## 6. `sql/`

Referenciada en `README.md` (líneas 9, 71, 103-113, 129, 203, 226, 307, 344), `AGENTS.md` (38) y `docs/operaciones/despliegue.md` (5, 80, 105-116, 208). Orden documentado: base `bloque1 → bloque2 → bloque2b → bloque3a → bloque3b → bloque3c`, más scripts históricos con fecha. No hay manifiesto único; el orden se deduce por fecha y por el README. La app no ejecuta scripts.

## 7. Propuesta final

```
Ibr.Web/
  Shell/        App, Routes, Layouts (Hub/Portal/Main/Empty), UserMenu,
                ImpersonationBar, ImpersonationPicker, Pages del hub/login/error
  Shared/       Avatar, PageHeader, StatCard, StatusBadge, TextSearch, Schema*,
                PortalCard, PortalUi.cs, IconView/SvgIcon
  Portals/
    ControlVacaciones/{Pages,Components,Services}
    GestionMaestros/{Pages,Components,Services}
    Remuneraciones/{Pages,Components,Services}
```

Movimientos propuestos: `PortalLayout` → `Shell`; páginas con `@page` → `Portals/{P}/Pages`; diálogos/paneles → `Portals/{P}/Components`; `VacationUi.cs` → `Portals/ControlVacaciones/Services` o `Shared/Text`; `PortalUi.cs` → `Shared`; promocionar a `Shared` solo lo usado por 2+ portales (`Avatar`, `PageHeader`, `StatCard`, `Schema*`); lo específico de GM sale de `Shared`; eliminar `BalanceDetailDialog` y `NavMenu` (o documentarlos como retirados). `sql/` → `db/migrations/` con prefijo numérico y `LEEME.md`.

# Scripts consolidados (pendientes)

Esta carpeta contendrá los scripts SQL del baseline **cuando se disponga de los metadatos de
producción**. No hay scripts generados todavía.

## Orden y dominios previstos

| Orden | Script | Dominio |
|---:|---|---|
| 10 | `10_core_catalogs.sql` | Catálogos núcleo preexistentes (Áreas, Cargos, Empresas, Permisos, Portales, Roles, etc.) |
| 20 | `20_identity_portals.sql` | Identidad, usuarios, roles, portales, secciones y accesos |
| 30 | `30_employees_sync.sql` | Empleados, periodos laborales y sincronización |
| 40 | `40_vacations_ledger.sql` | Vacaciones, movimientos, ledger, apertura y staging |
| 50 | `50_planning_mpav.sql` | Planificación y MPAV |
| 60 | `60_fractionation_consolidation.sql` | Fraccionamiento y consolidación |
| 70 | `70_integrations_automation.sql` | Integraciones y motor de automatizaciones |
| 80 | `80_indicators_alerts.sql` | Indicadores, políticas y alertas |
| 90 | `90_ceses_external_portal.sql` | Ceses, Zoho y portal externo |
| 95 | `95_views.sql` | Vistas y objetos calculados |

> El orden exacto se ajustará a las dependencias reales (FK) observadas en los metadatos de producción.
> No se debe crear un único archivo monolítico ni fragmentar en exceso.

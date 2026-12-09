# Deuda conocida

- Componentes >300 líneas: `VacationBalances` (1205), `Indicators` (938), `VacationDashboard` (593),
  `VacationPeriods` (421), `VacacionesLedgerPanel` (376), `PortalLayout` (373), `VacacionesConveniosPanel` (346),
  `CollaboratorDetailDialog` (339), `SchemaDetailDialog` (328), `SchemaDataGrid` (323), `VacacionesConciliacionPanel` (311).
- Lógica y acceso a BD dentro de `.razor` (ver `docs/historico/auditoria-estructura.md`).
- Defaults `getdate()` de auditoría en configuraciones EF de varias tablas (hora del servidor).
- `Portals.Status` mezcla valores/idioma; revisar contrato.
- `Portals.Code` es NOT NULL con fallback en script; normalizar en próxima migración.
- `Reason` de suplantación: diferido, sin columna ni script.
- Componentes mal ubicados en `Shared`: `VacationDefinitionLegend` (CV), `IntegrationRunInfo`,
  `CatalogGrid`, `CatalogUiText`, `CronEditor`, `MonacoJsonEditor`, `SchemaDetailDialog` (GM).
- Huérfanos sin referencias: `BalanceDetailDialog.razor`, `NavMenu.razor` (retirar tras validar).
- Saldos UI (diferido tras el rediseño de pasos): barra superior fija (`SummaryBar`), skeletons de carga,
  accesibilidad fina (foco programático, atajos de teclado, revisión de contraste) y captura automatizada
  de la pantalla real con sesión autenticada.

- EF Core 10622 (`VacationPlan` ↔ `PlanificacionEnvioDetalle`): `VacationPlan` tiene filtro global `DeletedAt == null` y la FK `Planificacion_Envios_Detalle.PlanID` es requerida. Riesgo latente: una consulta que navegue desde el detalle hacia el plan puede omitir detalles históricos de planes con borrado lógico. Las consultas actuales (`PlanificacionEnvioService.LoadSendDetailsAsync`) no navegan a `Plan` y no están afectadas. Resolución definitiva diferida: evaluar FK opcional o `IgnoreQueryFilters` dirigido; no cambiar esquema sin aprobación.

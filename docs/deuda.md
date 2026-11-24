# Deuda conocida

- Componentes >300 líneas: `VacationBalances` (1205), `Indicators` (938), `VacationDashboard` (593),
  `VacationPeriods` (421), `VacacionesLedgerPanel` (376), `PortalLayout` (373), `VacacionesConveniosPanel` (346),
  `CollaboratorDetailDialog` (339), `SchemaDetailDialog` (328), `SchemaDataGrid` (323), `VacacionesConciliacionPanel` (311).
- Lógica y acceso a BD dentro de `.razor` (ver `docs/auditoria-estructura.md`).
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

# Deuda conocida

- Invalidación centralizada temporal (`cache-refresh`): elimina cachés funcionales en memoria y marca estados de carga de vistas solo dentro de la instancia que ejecuta el proceso. En despliegues con varias instancias, las demás conservan sus entradas hasta expirar o refrescarse localmente; la bitácora de ejecución sí queda compartida en `IntegrationRuns`. Pendiente: invalidación versionada distribuida, sin incluir sesiones, autenticación ni credenciales.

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

- Suplantación y escritura QA: existe un opt-in temporal, apagado por defecto y limitado a `Development`, para permitir QA con usuarios suplantados. Deuda pendiente: separar permisos de administración y suplantación; restringir la suplantación a usuarios expresamente autorizados; diferenciar suplantación de consulta y suplantación para QA; establecer controles según entorno y base de datos; auditar la identidad real y suplantada durante las operaciones; retirar la excepción antes de habilitar nuevos administradores. Estas mejoras no se implementan todavía.

- 7.4.6 (pendiente): guardado y actualizacion de la vista tardaron aproximadamente 23 segundos; eliminacion y actualizacion de la vista, aproximadamente 20 segundos. Se observaron notificaciones repetidas durante el guardado y tarjetas mensuales demasiado extensas. Mantener pendiente para la fase 7.4.6; no resolver como parte de 7.4.4.

- 7.4.6 (seguimiento técnico): la cabecera por período, el resumen mensual, la carga bajo demanda de envío/conciliación/historial y la protección contra doble envío están implementados. Se eliminaron una lectura duplicada de balances y una consulta de disponibilidad que no alimentaba la vista. Se añadieron tiempos en logs para contexto, matriz, fraccionamiento, ritmo, simulación, bloqueos, validación, commit, snapshot, períodos/historial, envío, conciliación y refresco visual. Las referencias manuales de 23 s al guardar y 20 s al eliminar siguen como línea base; los objetivos de <3 s y <2 s no están verificados y deben medirse en QA autenticado antes de cerrar la deuda.
# Ibri deferred advisor
- Ibri en Control de Vacaciones (primera versión): mantener solo las categorías informativas y educativas "Aprende a utilizar el portal" y "Resuelve tus dudas". El asesor de planificación, sus recomendaciones y simulaciones MPAV quedan reservados para una fase futura; revisar su alcance y presentación antes de volver a habilitarlos en Ibri. Su implementación reutilizable se conserva.

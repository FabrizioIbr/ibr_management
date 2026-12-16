# Diagnóstico de cifras del informe de Erick Escalante

Revisión estática del correo de vista previa `docs/vacaciones/vistas-previas-correo/07_objetivo_gestion_erick.html`, ciclo diciembre 2026. No se modificaron fórmulas.

## Resultado de contraste

Las cifras citadas para revisión (necesidad trimestral 23, objetivo 61.88, gestionados 22, por planificar 58 y responsabilidades 88) **no corresponden a la vista previa local disponible**. El artefacto actual muestra: objetivo del ciclo 73.13 días, gestionados 23, pendientes 56; resumen preventivo de 95 días; distribución de responsabilidades 22 + 73 + 0 = 95. El día 25 reporta 95 días por planificar. Para el día 30 indica que el ciclo oficial no está disponible y presenta `—`.

Por ello, no es posible certificar aritméticamente las cinco cifras citadas usando este artefacto. Se necesita la versión del correo/PDF donde aparecen esos valores para ligar cada número a su corrida y alcance. En particular, 61.88 − 22 = 39.88, no 58; esa resta solo sería una inconsistencia si «gestionados» y «por planificar» fueran componentes exhaustivos del mismo objetivo. Los datos visibles separan snapshots preventivos, objetivo de gestión y responsabilidades.

## Significado y origen en el código

- **Necesidad trimestral**: suma de `NecesidadTrimestral.Necesidad` por colaborador incluido. Es la necesidad oficial del horizonte móvil del trimestre, no el saldo preventivo de riesgo. Origen: `VacationAlertReports.NecesidadTrimestral` y `VacationAlertEmailBuilder`.
- **Objetivo de gestión**: `VacationManagementGoalResult.ConsumptionTargetDays`, calculado sobre el alcance elegible, ventana de planificación y porcentaje/version de tasa. No equivale a necesidad trimestral.
- **Días gestionados**: `TotalEligibleCoverageDays`, cobertura elegible reconocida dentro del cálculo del objetivo; no es necesariamente el mismo agregado que planificación válida o solicitudes Buk.
- **Días por planificar (objetivo)**: `PendingPlanningDays`, brecha del objetivo de gestión después de aplicar la cobertura elegible usada por ese cálculo. No es idéntico al pendiente preventivo del informe.
- **Resumen de responsabilidades**: agrega días preventivos por alcance personal, equipo directo e indirecto. En el HTML actual, las filas suman 22 + 73 + 0 = 95; el texto advierte que no representa una meta trimestral oficial.
- **Día 25**: hito de cobertura/planificación hasta la fecha límite; presenta la cantidad pendiente del alcance usado por ese bloque.
- **Día 30**: hito de registro y aprobación en Buk. Depende del snapshot oficial de necesidad/cobertura; cuando no está disponible, el correo lo indica y no calcula avance.

## Evaluación

Hay una diferencia legítima de alcance y terminología entre objetivo gerencial, necesidad trimestral, saldo preventivo y cobertura por responsabilidades. Para el conjunto citado, la igualdad `61.88 = 22 + 58` no se cumple (restan 39.88 frente a 58), pero no demuestra por sí sola un error porque las etiquetas podrían pertenecer a agregados distintos. La vista previa vigente tampoco reproduce ese conjunto. Mantener fórmulas intactas hasta contrastar el artefacto exacto y su snapshot de entrada.

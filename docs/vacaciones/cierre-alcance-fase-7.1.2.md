# Cierre de alcance — Fase 7.1.2

## Decisión de alcance

La certificación integral de planificación conjunta se difiere a la segunda versión de MPAV. La primera versión se limita a planificación fraccionada individual, sin recomendaciones MPAV ni mínimos mensuales obligatorios. La planificación conjunta queda **pendiente de certificación**; no debe considerarse aprobada.

Para la primera versión se implementó `PlanificacionControl:JointPlanningEnabled`, con valor predeterminado `false`. Este control es independiente de `MpavRecommendationsEnabled` y `MpavEnforceMinimum`.

## Mejoras implementadas en 7.1.2

- `PlanificarConjuntoAsync` y `ActualizarConjuntoAsync` ejecutan la validación de fraccionamiento existente antes de guardar.
- La validación conjunta evalúa los días agrupados por período y, al editar, excluye los IDs de los dos tramos sustituidos.
- La creación conjunta guarda ambas filas dentro de una transacción; una validación fallida ocurre antes de iniciar escrituras. La edición conjunta también conserva sus escrituras transaccionales.
- Las operaciones individuales conservan la validación de fraccionamiento existente. El comportamiento de validación no se habilita ni deshabilita con los controles MPAV.
- No se modificó el motor de fraccionamiento.
- Con `JointPlanningEnabled=false`, la UI no ofrece creación ni edición conjunta, las dos operaciones conjuntas rechazan escrituras en backend y la edición individual rechaza cualquier plan con `ConnectId`.
- Los planes conjuntos existentes no se eliminan, dividen ni reescriben. Sus rutas de consulta, historial, conciliación y envío no dependen de este guard de escritura.
- Con `JointPlanningEnabled=true`, se conserva el flujo conjunto anterior. Esto solo habilita su uso funcional; no certifica su preparación para producción.

## Certificación conjunta pendiente

Se deben agregar pruebas funcionales exitosas de creación y edición conjunta para FixedFlexible7815, LegacyFlexible y CustomEntitlement. Deben incluir exclusión efectiva de todos los tramos sustituidos, consumos previos sin duplicar compromisos, distribución válida entre períodos, precisión decimal, ambos controles MPAV apagados y comparación de resultados con la operación individual.

También queda pendiente verificar si la agrupación por período conserva la información necesaria de continuidad para políticas que exigen bloques consecutivos.

## Riesgo de continuidad no confirmado

`VacationFractionationService.SimulatePlansAsync` suma los días de cada período y construye un rango sintético desde el inicio del primer tramo (`syntheticEnd`). La simulación resultante puede no representar las fechas ni la continuidad real de cada tramo. No se confirmó con una prueba que esto produzca una distribución incorrecta; no se amplió la implementación ni se cambió el motor. Debe cubrirse antes de certificar planificación conjunta.

## Entradas conjuntas y disponibilidad para la primera versión

| Entrada | Estado observado | Acción necesaria para la primera versión |
|---|---|---|
| Selector “Dividir en 2 partes” en `PlanificacionColaborador.razor` | Se muestra solo si `JointPlanningEnabled` está activo y se cumplen las condiciones de modo. | Deshabilitado cuando el control es falso. |
| Edición de un grupo existente | `StartEditPlan` no abre edición si el bloque tiene `ConnectId` y el control está apagado. | Deshabilitada en la UI; el plan sigue visible. |
| Creación conjunta desde el componente | `SaveConjuntoAsync` también verifica el control antes de invocar el servicio. | Deshabilitada en la UI. |
| Servicio `IVacationTeamService` | Expone `PlanificarConjuntoAsync` y `ActualizarConjuntoAsync`; `VacationTeamService` implementa ambas. No se encontró un endpoint HTTP en `Ibr.Api` para estas operaciones. | Ambas operaciones rechazan la llamada en backend cuando el control está apagado. Si hay consumidores internos fuera del repositorio, deben respetar la opción. |
| Edición individual de un tramo de grupo | `ActualizarPlanAsync` comprueba `ConnectId` y rechaza el guardado individual del tramo. | Bloqueada para evitar eludir la edición de grupo. |
| `SwitchToConjunto` | Método privado localizado en el componente; no se encontraron invocaciones. | No es un punto de entrada activo según las referencias del repositorio. |

Por tanto, con `JointPlanningEnabled=false`, creación y edición conjunta quedan deshabilitadas en UI y backend. La interfaz conserva la consulta de filas existentes y las operaciones de historial, conciliación y envío.

## Independencia de planificación individual

La ruta individual llama a `ValidarFraccionamientoAsync` con un único rango desde `PlanificarAsync` y `ActualizarPlanAsync`. Las rutas conjuntas llaman al overload de conjunto y a `SimulatePlansAsync`. La operación individual no consume ni depende del resultado de agrupación conjunta ni de `syntheticEnd`; se bloquea únicamente la edición individual de filas que pertenezcan a un grupo. El flujo individual continúa disponible con el control conjunto apagado.

## Validación de deshabilitación V1

- Compilación de `Ibr.Application`, `Ibr.Infrastructure` e `Ibr.Web`: correcta, sin advertencias ni errores.
- Regresión focalizada de planificación conjunta, controles MPAV, edición individual y servicios/motor de fraccionamiento: 74 aprobadas, 0 fallidas.
- La certificación integral del comportamiento conjunto permanece pendiente para V2.

# Implementación Fase 4.3 — Control de activos, solicitudes Zoho y liberación

Fecha: 2026-11-30
Alcance: bandeja de activos, tres pestañas del detalle y confirmación administrativa manual.

> No se modificaron `Portals` ni `PortalSections`, no se crearon tablas, no se ejecutaron migraciones, no se escribió en BUK/Zoho, no se activaron cron jobs, no se enviaron correos y no se hizo commit ni despliegue.

## 1. Ruta y pestañas

- Nueva vista: `/ceses/activos`.
- Pestañas habilitadas en `/ceses/expedientes/{id}`:
  - Activos tecnológicos.
  - Solicitudes Zoho.
  - Liberación administrativa.
- Navegación directa: `/ceses/expedientes/{id}?tab=activos|solicitudes|liberacion`.

No se modificó el menú dinámico; la sección ya existía.

## 2. Archivos creados

- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesActivos.razor`
- `CesesActivos.razor.css`
- `CesesEquipoItem.razor`
- `CesesEquipoItem.razor.css`
- `CesesSolicitudTimeline.razor`
- `CesesSolicitudTimeline.razor.css`
- `CesesLiberacionResult.razor`
- `CesesLiberacionResult.razor.css`

## 3. Archivos modificados

- `src/Ibr.Application/Ceses/CesesDtos.cs`
  - Indicadores de devolución, liberación y discrepancias.
  - Filtros de devolución, liberación, discrepancias y tipo de documento.
  - `Kardex` local en detalle, historial de solicitudes y `ZohoKardexRecordId`.
  - `ConfirmarAusenciaActivosRequest`.
- `src/Ibr.Application/Ceses/ICesesServices.cs`: confirmación manual de ausencia.
- `src/Ibr.Infrastructure/Ceses/CesadoService.cs`
  - Proyección y filtros de activos.
  - Carga de Kardex local y todas las solicitudes del documento (incluidas no asociadas).
  - Confirmación manual auditada.
- `src/Ibr.Infrastructure/Ceses/ActivoVerificacionService.cs`: bloqueo de ejecuciones concurrentes por expediente.
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesUi.cs`: estados de equipos, solicitudes y devolución.
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/ExpedienteDetalle.razor` y CSS: pestañas y acciones.
- Pruebas: `CesesFase3Tests.cs` y `CesesUiTests.cs`.

## 4. Servicios reutilizados

- `ICesadoService.SearchAsync` para la bandeja, con paginación, filtros, ordenamiento e indicadores.
- `ICesadoService.GetAsync` para el detalle, ahora con Kardex local y solicitudes completas.
- `IActivoVerificacionService.VerifyAsync` para la acción explícita “Verificar activos en Zoho”.
- `IZohoKardexSyncService` y `IZohoTrasladoSyncService` dentro de la verificación existente; no se duplicó la sincronización.
- `ILiberacionService.EvaluateAsync` y `CesesEvaluador` para la evaluación consolidada.
- `ICesadoService.ConfirmarLiberacionAsync` para la confirmación con fecha oficial.
- `ICesadoService.ConfirmarAusenciaActivosAsync` nuevo, acotado a la confirmación manual auditada.
- `CesesHistorialWriter` para auditoría.

## 5. Bandeja de activos

- Encabezado y acción “Actualizar listado” solo local.
- Cuatro indicadores clicables:
  - Pendientes de verificar.
  - Activos pendientes confirmados.
  - Devolución en proceso.
  - Pendientes de liberación.
- `TieneActivoEmpresa` nunca cuenta como activo pendiente confirmado.
- Filtros: nombre/documento, tipo y número de documento, periodo, verificación, devolución, liberación, discrepancias y seguimiento.
- No se solicita `EmployeeID`.
- Columnas: colaborador, cese, activos declarados, activos verificados, equipos pendientes, estado de devolución, liberación, última verificación y acciones.
- Acciones: abrir activos o liberación con pestaña contextual.
- Paginación, ordenamiento y filtros del lado servidor.
- Sin consultas N+1 y sin consultar Zoho al cargar.

## 6. Pestaña Activos tecnológicos

- Estado de verificación y declaración original del Excel.
- Resultado verificado, equipos vinculados, pendientes, devueltos y última consulta.
- Tarjetas de equipos con tipo, identificador, serie, estado Zoho, fechas, modalidad, origen y verificación.
- Dos fuentes separadas:
  - Fotografía del expediente (`CesadoProcesoActivos`).
  - Kardex local sincronizado (`ZohoKardex`).
- El Kardex se marca “Asociado” o “No asociado” según las fechas del vínculo. Un Kardex no asociado no se presenta como evidencia del expediente.
- Discrepancias y errores de consulta visibles.
- Acción “Verificar activos en Zoho”:
  - Requiere `RemuneracionesWrite`.
  - Usa el servicio existente, persiste evidencia y auditoría.
  - Bloquea doble ejecución concurrente por expediente.
  - Refresca el detalle y la evaluación.
- No sincroniza otros empleados ni escribe en Zoho.

## 7. Pestaña Solicitudes Zoho

- Se muestran todas las solicitudes locales del documento, incluidas las no asociadas.
- Cada solicitud presenta correlativo, tipo, detalle, fechas, estado, Kardex asociado y última sincronización.
- No se elige automáticamente la solicitud más reciente.
- Al seleccionar una solicitud se muestra su timeline real.
- El timeline usa `TrasladoActivosHistorial`, con estado, fecha oficial, fecha de detección, origen y mensaje público/interno.
- Se usa `SolicitudEstadoCatalogo`; estados desconocidos se muestran neutros.
- `SIN CONTABILIZAR` se conserva como evidencia, aunque no participe en el cálculo automático.
- No se inventan etapas ni se marcan hitos sin evento.

## 8. Pestaña Liberación administrativa

- Se reutiliza `ILiberacionService`/`CesesEvaluador`.
- Se muestran resultado, propuesta, activos pendientes, solicitudes relevantes/resueltas, pendientes y observaciones.
- Se distingue liberación histórica declarada, pendiente, propuesta, confirmada y revisión requerida.
- `AdministracionPunto = Liberado` se mantiene como declaración histórica.
- `CARGO REGISTRADO` no se interpreta como liberación del expediente si quedan activos o solicitudes pendientes.
- Acción “Confirmar liberación” con fecha oficial explícita y guard de suplantación.
- No se modifican pagos ni importes de liquidación.

## 9. Confirmación manual sin evidencia digital

Se agregó `ConfirmarAusenciaActivosAsync`:

- Requiere `RemuneracionesAdmin` en la interfaz (`System_Admin` + acceso al portal).
- Motivo obligatorio, máximo 1000 caracteres.
- Confirmación explícita en pantalla.
- Responsable y fecha UTC de verificación.
- Evento de auditoría con origen `Manual` y `EsPublico = false`.
- Preserva `TieneActivoEmpresa` (declaración original).
- No crea equipos ficticios.
- No se ejecuta automáticamente por ausencia de Kardex.
- Deja `EstadoVerificacionActivos = SinActivosConfirmados` y `TieneActivoVerificado = true` por evidencia administrativa.

La autorización se aplica con la política existente `RemuneracionesAdmin` en la vista. No se crearon roles ni permisos.

## 10. Seguridad

- Bandeja y detalle: `RemuneracionesRead`.
- Verificación y confirmación de liberación: `RemuneracionesWrite`.
- Confirmación manual: `RemuneracionesAdmin`.
- Guard de suplantación aplicado por los servicios.
- Filtro de empresa IBR en las consultas y validaciones.
- Validación de URL directa mediante `PortalLayout`.
- Mensajes públicos e internos diferenciados en el timeline.
- No se exponen tokens ni respuestas sensibles.

## 11. Pruebas

- **582 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nuevas pruebas:
  - Indicadores de devolución y liberación.
  - Confirmación manual que preserva la declaración y audita.
  - Estados de equipo y solicitud con representación neutra.
- Pruebas existentes cubren Kardex vacío/inexistente, múltiples activos, desasignación, temporal, reingreso, solicitudes múltiples, CARGO REGISTRADO, excepcionales, SIN CONTABILIZAR, ambigüedad, error Zoho, idempotencia y preservación.
- Escrituras de prueba en SQLite en memoria; no se modificaron expedientes reales.

## 12. Compilación

- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias; compilada a directorio temporal por el proceso en ejecución.
- `Ibr.Tests`: correcta.

## 13. Limitaciones

- La bandeja de activos usa información local; la consulta viva solo ocurre con “Verificar activos en Zoho”.
- La confirmación manual está autorizada en la interfaz mediante `RemuneracionesAdmin`; el servicio aplica el guard de suplantación, pero no vuelve a evaluar roles al no existir un endpoint específico.
- La política actual no separa “usuarios que solo gestionan activos” de Remuneraciones; el detalle sigue mostrando liquidación a usuarios con `RemuneracionesRead`. La bandeja de activos no muestra importes.
- El timeline muestra solicitudes locales del documento; las solicitudes no asociadas se identifican por `CesadoID` y no se vinculan automáticamente.
- No se implementaron Liquidaciones y pagos ni el portal externo.
- No se modificaron los 325 expedientes históricos.

## 14. Preparación para Fase 4.4

Quedan disponibles:

- Evidencia local de Kardex y solicitudes.
- Acción de verificación persistente.
- Timeline reutilizable.
- Evaluación de liberación y confirmación manual.
- Auditoría de verificación y confirmación.

La siguiente fase puede implementar Liquidaciones y pagos, Historial completo y el portal externo con datos públicos autorizados.

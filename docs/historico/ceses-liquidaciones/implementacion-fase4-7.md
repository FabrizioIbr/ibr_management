# Implementación Fase 4.7 — Auditoría de expedientes

Fecha: 2026-11-30
Alcance: consulta de auditoría general y pestaña Historial del expediente.

> No se crearon tablas ni migraciones, no se modificaron `Portals`/`PortalSections`, no se alteraron eventos históricos, no se generaron eventos ficticios, no se escribió en BUK/Zoho, no se enviaron correos, no se activó cron, no se implementó Configuración ni portal externo, y no se hizo commit ni despliegue.

## 1. Rutas implementadas

- `/ceses/auditoria`.
- Pestaña `Historial` en `/ceses/expedientes/{id}`.

## 2. Archivos creados

- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesAuditoria.razor`
- `CesesAuditoria.razor.css`
- `CesesAuditoriaTimeline.razor`
- `CesesAuditoriaTimeline.razor.css`

## 3. Archivos modificados

- `src/Ibr.Application/Ceses/CesesDtos.cs`
  - `CesesAuditoriaQuery`, `CesesAuditoriaPageDto`, `CesesAuditoriaIndicadoresDto`, `CesesAuditoriaItemDto`.
- `src/Ibr.Application/Ceses/ICesesServices.cs`: `SearchAuditoriaAsync`.
- `src/Ibr.Infrastructure/Ceses/CesadoService.cs`
  - Consulta local paginada de `CesadoProcesoHistorial`.
  - Categorización y traducción de campos.
  - Redacción financiera antes de filtrar, contar y paginar.
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/ExpedienteDetalle.razor` y CSS
  - Pestaña Historial activa.
  - Filtros por categoría y fecha.
- `CesesDashboard.razor`: manual actualizado para Auditoría.
- Pruebas: `CesesFase3Tests.cs`.

## 4. Fuentes de eventos

La auditoría general y el Historial del expediente usan `CesadoProcesoHistorial`, la bitácora operativa del expediente.

No se duplican los historiales específicos de Zoho:

- `ZohoKardexHistorial` sigue disponible en la pestaña de activos.
- `TrasladoActivosHistorial` sigue disponible en el timeline de solicitudes.

De esta manera se evita contar dos veces el mismo evento y se mantiene una única fuente para la auditoría operativa del expediente.

## 5. Indicadores

- Movimientos registrados.
- Actualizaciones de expedientes.
- Verificaciones realizadas.

Se calculan sobre los eventos filtrados y con la misma redacción financiera. No se inventan eventos ni se incluyen acciones no auditadas.

## 6. Filtros

- Nombre del colaborador.
- Tipo y número de documento.
- Periodo.
- Rango de fechas del evento.
- Usuario responsable.
- Tipo de acción/categoría.
- Origen de información.
- Expediente, desde la pestaña Historial.

No se solicita `EmployeeID`.

Los filtros financieros y sus categorías se ocultan y se excluyen del backend para usuarios sin autorización.

## 7. Clasificación visual

- Registro de expedientes.
- Información laboral.
- Verificación BUK.
- Verificación Zoho.
- Activos y devoluciones.
- Liberación administrativa.
- Información de liquidación.
- Envíos a Finanzas.
- Pagos registrados.
- Correcciones.
- Confirmaciones manuales.
- Seguimiento del expediente.
- Actualización del expediente.
- Otros movimientos.

Los tipos desconocidos caen en “Otros movimientos” con representación neutral.

## 8. Detalle del movimiento

Se muestra, cuando existe:

- Campo modificado, traducido a lenguaje empresarial.
- Valor anterior y nuevo.
- Fecha y hora.
- Usuario responsable.
- Origen.
- Motivo.
- Expediente.

Se preservan los valores:
- No registrado.
- Sí.
- No.
- Importe cero.
- Importe no determinado.

No se muestra JSON ni nombres internos de propiedades al usuario operativo.

## 9. Pestaña Historial

- Timeline cronológico reutilizable.
- Filtros por categoría y rango de fechas.
- Creación, verificaciones, cambios administrativos, cambios financieros autorizados, correcciones y confirmaciones.
- Mensaje específico cuando no hay movimientos, incluyendo la advertencia sobre expedientes históricos importados.
- No se generan movimientos retroactivos.
- La ausencia de auditoría no se interpreta como ausencia de actividad histórica.

## 10. Seguridad

- Página y pestaña con `RemuneracionesRead`.
- Sin acciones de escritura.
- Filtro de empresa IBR.
- Redacción financiera antes de contar, filtrar y paginar:
  - Se excluyen eventos de pago y cambios de campos financieros.
  - No se exponen importes, fechas de pago, descuentos, comentarios financieros ni valores anteriores/nuevos restringidos.
  - Los indicadores no cuentan eventos ocultos.
- Se conservan las políticas existentes; no se crearon roles.

## 11. Rendimiento

- Consulta exclusiva a SQL Server local.
- Sin llamadas a BUK/Zoho.
- Filtros y ordenamiento en la consulta, con paginación del lado servidor.
- Proyección de campos necesarios.
- Sin N+1.
- Sin cargar todos los historiales de todos los expedientes en memoria.

## 12. Manual de uso

En `/ceses/dashboard`, el apartado Auditoría ya no está marcado como “Próximamente”. Incluye:

- Qué permite consultar.
- Cuándo utilizarla.
- Aviso de que el historial es de solo consulta.
- Acceso directo a `/ceses/auditoria`.

Configuración permanece como “Próximamente”.

## 13. Pruebas

- **586 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nueva prueba: auditoría conserva movimientos del expediente y filtra información financiera sin autorización.
- Pruebas existentes cubren filtros, paginación, seguridad, dashboard e historiales.
- No se modificaron expedientes reales.

## 14. Compilación

- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias (salida temporal por proceso en ejecución).
- `Ibr.Tests`: correcta.

## 15. Limitaciones

- La auditoría general usa la bitácora operativa del expediente; los timelines específicos de Zoho se consultan en sus pestañas para no duplicar eventos.
- No se implementó búsqueda avanzada por valor anterior/nuevo.
- No se implementó exportación.
- No se implementó Configuración.
- La revisión fina de permisos ordinarios de Remuneraciones sigue pendiente para Fase 4.8.

## 16. Preparación para Fase 4.8

La base de auditoría queda lista para:

- Revisión y ajuste de permisos por capacidad.
- Configuración operativa.
- Exportaciones autorizadas.
- Portal externo con seguimiento público aprobado.

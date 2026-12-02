# Implementación Fase 4.4 — Liquidaciones y pagos

Fecha: 2026-11-30
Alcance: bandeja financiera, pestaña de liquidación/pago y contratos acotados de actualización.

> No se crearon tablas ni migraciones, no se modificaron `Portals`/`PortalSections`, no se escribió en BUK/Zoho, no se ejecutaron pagos bancarios, no se enviaron correos, no se activó cron, no se modificaron vacaciones/MPAV/remapeo y no se hizo commit ni despliegue.

## 1. Ruta y pestaña

- Nueva vista: `/ceses/liquidaciones`.
- Pestaña habilitada: `Liquidación y pago` en `/ceses/expedientes/{id}`.
- Navegación contextual: `?tab=liquidacion`.

## 2. Archivos creados

- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesLiquidaciones.razor`
- `CesesLiquidaciones.razor.css`

## 3. Archivos modificados

- `src/Ibr.Application/Ceses/CesesDtos.cs`
  - Campos financieros en resumen y detalle.
  - Filtros e indicadores financieros.
  - `RowVersion` en detalle.
  - Requests: `ActualizarLiquidacionRequest`, `RegistrarGestionFinanzasRequest`, `RegistrarPagoRequest`, `CorregirPagoRequest`.
- `src/Ibr.Application/Ceses/ICesesServices.cs`
  - `ActualizarLiquidacionAsync`.
  - `RegistrarGestionFinanzasAsync`.
  - `RegistrarPagoAsync`.
  - `CorregirPagoAsync`.
- `src/Ibr.Infrastructure/Ceses/CesadoService.cs`
  - Proyección de campos financieros.
  - Filtros/indicadores de evaluación, pago, macros y descuento.
  - Escrituras financieras con `RowVersion`, auditoría y validaciones.
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/ExpedienteDetalle.razor` y CSS
  - Resumen financiero protegido.
  - Pestaña Liquidación y pago con cuatro bloques.
- Pruebas: `CesesFase3Tests.cs`.

## 4. Bandeja `/ceses/liquidaciones`

- Encabezado y acción “Actualizar listado” solo local.
- KPIs clicables:
  - Pendientes de evaluación (`Liquidacion = null`).
  - Pendientes de liberación.
  - Listos para gestión de pago.
  - Pagos registrados.
- Filtros: nombre/documento, tipo/número de documento, periodo, fecha de cese, liquidación, liberación, descuento, macros, pago, origen y seguimiento.
- Columnas: colaborador, cese, periodo, liquidación, neto LBS, liberación, descuento, macros, pago y acción.
- Paginación, ordenamiento y filtros del lado servidor.
- Sin consultas N+1 ni llamadas a BUK/Zoho.
- `Liquidacion = null` no se presenta como `No`.
- `NetoLbs = null` se muestra como no determinado; `0` como importe cero.

## 5. Contratos de escritura

### Actualizar liquidación

`ActualizarLiquidacionAsync(id, ActualizarLiquidacionRequest)`

- `Liquidacion`: `null` pendiente, `true` sí, `false` no.
- `NetoLbs`: admite `null`, `0` y positivo; valida máximo dos decimales.
- `TieneDescuentoEquipo`: declaración, no cálculo.
- `ComentariosRemuneraciones`: máximo 1000.
- Si `Liquidacion = false` con importe o pago existente exige `ConfirmarInconsistencia`.
- Audita cada campo modificado con valor anterior/nuevo, actor y fecha.
- No calcula importes ni descuentos.

### Gestión con Finanzas

`RegistrarGestionFinanzasAsync(id, RegistrarGestionFinanzasRequest)`

- Fecha de envío de lista.
- Macros enviadas.
- Declaración de descuento.
- No asume pago por fecha de envío ni inventa fecha de macros.

### Registrar pago

`RegistrarPagoAsync(id, RegistrarPagoRequest)`

- Fecha explícita, no automática.
- Rechaza fechas futuras.
- Si ya existe pago, exige corrección con motivo.
- No verifica transacción bancaria.

### Corregir pago

`CorregirPagoAsync(id, CorregirPagoRequest)`

- Exige motivo.
- Audita valor anterior/nuevo.
- No elimina pagos históricos.

## 6. Concurrencia y auditoría

- `RowVersion` expuesto en el detalle y exigido en escrituras cuando SQL Server lo genera.
- Conflicto de concurrencia se informa como “expediente modificado”; no se guarda silenciosamente.
- `CesadoProcesoHistorial` registra campo, anterior, nuevo, actor, fecha, origen `Manual` y motivo.
- Sin cambios reales no se generan eventos.
- Correcciones de pago generan evento específico con motivo.
- Pago histórico se conserva aunque exista falta de evidencia de activos.

## 7. Pestaña Liquidación y pago

Cuatro bloques:

1. **Información de liquidación**: Liquidación, Neto LBS, descuento declarado y comentarios.
2. **Situación administrativa**: resumen de liberación reutilizando `ILiberacionService`/`CesesEvaluador`, con enlace a la pestaña de liberación.
3. **Gestión con Finanzas**: fecha de lista, macros y descuento.
4. **Confirmación de pago**: fecha real, registro o corrección con motivo.

La pestaña y el bloque financiero del resumen solo se renderizan para usuarios con `RemuneracionesAdmin`. El guard de suplantación se aplica en los servicios.

## 8. Seguridad financiera

- La ruta `/ceses/liquidaciones` exige `RemuneracionesAdmin`.
- La pestaña financiera del detalle se oculta si el usuario no cumple esa política.
- No se crearon roles ni permisos nuevos.
- `RemuneracionesAdmin` exige `System_Admin` + acceso al portal de Remuneraciones.
- Se mantiene el filtro de empresa IBR y el guard de suplantación.

Limitación de arquitectura: no existe un rol específico de Finanzas ni una política separada de “solo activos” frente a “finanzas”. Para no ampliar permisos automáticamente, la capacidad financiera quedó restringida a `System_Admin`. La separación fina de DTOs/endpoints internos queda pendiente para una fase de infraestructura de permisos.

## 9. Pruebas

- **583 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nueva prueba: liquidación/null/cero, descuento declarado, pago, rechazo de fecha futura, corrección con motivo y auditoría.
- Pruebas existentes cubren filtros, paginación, indicadores, expedientes históricos, liberación y activos.
- Escrituras de prueba sobre SQLite en memoria; no se modificaron expedientes reales.

## 10. Compilación

- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias (salida temporal por proceso en ejecución).
- `Ibr.Tests`: correcta.

## 11. Limitaciones

- No existe motor de cálculo de beneficios sociales ni integración bancaria.
- No se generan archivos macro ni correos.
- `EnviadoPorPlataforma` conserva su significado; no se usa como prueba de pago.
- No se separaron aún políticas para “solo activos” y “finanzas”; la restricción actual es conservadora (`System_Admin`).
- La bandeja no muestra una columna de fecha de envío de lista; está disponible en el detalle.
- No se implementó el portal externo ni la pestaña Historial.

## 12. Preparación para Fase 4.5

La base financiera queda lista para:

- Historial completo del expediente.
- Exportaciones autorizadas.
- Separación fina de roles/políticas financieras.
- Portal externo con información pública aprobada.
- Integración futura con archivos macro o medios de pago, sin habilitarla todavía.

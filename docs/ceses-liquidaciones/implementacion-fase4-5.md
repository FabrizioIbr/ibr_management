# Implementación Fase 4.5 — Conciliación de datos y calidad de expedientes

Fecha: 2026-11-30
Alcance: bandeja de conciliación, clasificación de discrepancias, comparación individual y acciones de diagnóstico/verificación.

> No se crearon tablas ni migraciones, no se modificaron `Portals`/`PortalSections`, no se eliminaron expedientes, no se ejecutaron conciliaciones masivas, no se escribió en BUK/Zoho, no se activó cron, no se enviaron correos y no se hizo commit ni despliegue.

## 1. Ruta implementada

`/ceses/conciliacion` — sección existente del menú dinámico.

## 2. Archivos creados

- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesConciliacion.razor`
- `CesesConciliacion.razor.css`

## 3. Archivos modificados

- `src/Ibr.Application/Ceses/CesesDtos.cs`
  - `CesesConciliacionQuery`, `CesesConciliacionPageDto`, `CesesConciliacionIndicadoresDto` y `CesesConciliacionItemDto`.
  - `IncludeFinancial` en consultas de expedientes.
- `src/Ibr.Application/Ceses/ICesesServices.cs`
  - `SearchConciliacionAsync`.
  - `GetAsync` con control de exposición financiera.
- `src/Ibr.Infrastructure/Ceses/CesadoService.cs`
  - Clasificación centralizada de conciliación.
  - Redacción financiera en resumen, detalle e historial.
  - Proyección sin N+1 de candidatos y solicitudes sin asociar.
  - Filtros e indicadores de conciliación.
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesUi.cs`
  - Estados visuales de conciliación y activos.
- `src/Ibr.Api/Controllers/CesesController.cs`
  - Endpoints financieros y de confirmación manual con `RemuneracionesAdmin`.
  - Endpoints de lectura usan el detalle redactado por defecto.
- `Expedientes.razor`: KPI de pago visible solo para autorización financiera.
- `ExpedienteDetalle.razor`: carga financiera solo con autorización.
- `CesesLiquidaciones.razor`: consulta con `IncludeFinancial = true`.
- Pruebas: `CesesFase3Tests.cs`.

## 4. Bandeja de conciliación

- KPIs clicables:
  - Pendientes de verificar.
  - Discrepancias detectadas.
  - Sin evidencia suficiente.
  - Conciliados.
- Filtros:
  - Nombre.
  - Tipo/número de documento.
  - Periodo.
  - Origen.
  - Verificación BUK.
  - Verificación de activos.
  - Tipo de discrepancia.
  - Estado de conciliación.
  - Seguimiento activo.
- Los tipos financieros de discrepancia se ocultan sin autorización financiera.
- Columnas: colaborador, cese, origen, activos declarados, activos verificados, tipo de inconsistencia, estado de conciliación, última verificación y acciones.
- Paginación, filtros y ordenamiento del lado servidor.
- Sin consultas externas al cargar.
- Sin consultas N+1: una consulta de candidatos con activos/traslados y una consulta agregada de solicitudes sin asociar.

## 5. Clasificación de discrepancias

La clasificación se centraliza en backend y devuelve códigos/mensajes; no se recrean reglas en Razor.

### Información laboral

- BUK sin verificar (pendiente).
- Discrepancia BUK (confirmada).
- BUK no encontrado (posible).
- Fechas incompletas (posible).
- `ExpedienteClave` ausente (posible, típico histórico).
- Posible duplicidad por mismo empleado e igual ingreso/cese (confirmada).

### Activos

- Activos sin verificar (pendiente).
- Discrepancia de activos (confirmada).
- `Sin evidencia` (información insuficiente, no discrepancia confirmada).
- Declara activos y confirmación administrativa de ausencia (confirmada).
- Declara ausencia y Kardex confirma activos (confirmada).

### Administración y solicitudes

- Liberación histórica sin evidencia digital (posible).
- Liberación con activos pendientes (confirmada).
- Solicitudes relevantes abiertas (posible).
- Solicitudes sin asociación inequívoca (posible).

### Información financiera

Solo se evalúa con `IncludeFinancial = true`:

- Liquidación = No con importe o pago (confirmada).
- Liquidación = Sí sin importe (posible).
- Pago con liquidación o liberación incompleta (posible).

Una ausencia de Kardex/solicitudes no se eleva a discrepancia confirmada. Un reingreso no es discrepancia por sí mismo.

## 6. Estado de conciliación

Precedencia:

1. `Discrepancia` si hay hallazgo confirmado.
2. `Sin evidencia` si no hay confirmación pero falta información.
3. `Pendiente` si hay verificaciones o revisiones posibles.
4. `Conciliado` solo si no hay hallazgos.

No se crean estados persistidos nuevos.

## 7. Comparación individual

Al seleccionar un expediente se muestra:

- Declarado por Remuneraciones.
- Verificado.
- Nivel de certeza.
- Estado de conciliación.
- Motivos de revisión.

La comparación reutiliza los componentes y datos de Fases 4.3/4.4. No se creó otro detalle integral.

Acciones:

- **Consultar diagnóstico**: usa `ICesesDiagnosticoService.DiagnoseExpedienteAsync`; solo lectura, sin persistencia.
- **Verificar y actualizar evidencia**: usa `RefreshAsync` individual de BUK y `IActivoVerificacionService.VerifyAsync`; requiere `RemuneracionesWrite` y guard.
- **Abrir expediente**: navega a `/ceses/expedientes/{id}`.

La verificación con múltiples conexiones BUK se rechaza con indicación de usar el detalle; no se elige una conexión arbitraria.

## 8. Redacción financiera

- `ICesadoService.GetAsync` tiene sobrecarga con `includeFinancial`.
- La sobrecarga por defecto redacta importes, comentarios, macros, descuentos y pago.
- También se filtran eventos financieros del historial.
- `SearchAsync` solo proyecta campos financieros si `IncludeFinancial = true`.
- La bandeja y el detalle financiero pasan `true` únicamente para usuarios con `RemuneracionesAdmin`.
- Los endpoints financieros y la confirmación manual exigen `RemuneracionesAdmin`.
- `CesesDiagnosticoService` no expone información financiera.

## 9. Seguridad

- Lectura general: `RemuneracionesRead`.
- Verificación y actualización: `RemuneracionesWrite`.
- Confirmación manual y operaciones financieras: `RemuneracionesAdmin`.
- Filtro IBR y guard de suplantación conservados.
- No se crearon roles ni permisos.
- Los endpoints sensibles tienen política explícita; la UI no es la única barrera.

## 10. Resolución de discrepancias

- La bandeja enlaza al expediente existente.
- La confirmación de ausencia de activos se realiza desde el detalle con `RemuneracionesAdmin`.
- La verificación de activos se realiza desde el detalle o desde el panel de conciliación.
- Las correcciones financieras usan los contratos de Fase 4.4 con motivo y auditoría.
- Las discrepancias sin contrato seguro se muestran como pendientes.
- No se crean activos/solicitudes ficticias ni se sobrescribe la fotografía histórica.
- La desactivación de expedientes históricos no se expuso como acción masiva; requiere contrato/autorización y se documenta como pendiente.

## 11. Pruebas

- **584 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nueva prueba de conciliación:
  - No marca conciliado un expediente sin evidencia.
  - Detecta declaración de activos contra confirmación de ausencia.
  - No expone discrepancias financieras sin `IncludeFinancial`.
  - Las expone cuando la autorización financiera está presente.
- Pruebas existentes cubren Kardex vacío/inexistente, activos, solicitudes, reingreso, duplicidad, pagos, auditoría, filtros y redacción.
- Escrituras sobre SQLite en memoria; no se modificaron expedientes reales.

## 12. Compilación

- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias (salida temporal por proceso en ejecución).
- `Ibr.Tests`: correcta.

## 13. Limitaciones

- La verificación desde conciliación no ofrece selector de múltiples conexiones BUK; deriva al detalle para elegir.
- La desactivación controlada de expedientes históricos no se agregó como acción de bandeja; se mantiene pendiente de un contrato específico.
- La conciliación por lotes no está implementada.
- No se agregó resolución automática de asociaciones ambiguas.
- La clasificación financiera se omite deliberadamente para usuarios sin `RemuneracionesAdmin`.
- No se implementó el portal externo.

## 14. Preparación para Fase 4.6

Queda lista una base permanente para:

- Conciliación masiva controlada, con revisión previa.
- Desactivación segura de expedientes históricos incorrectos.
- Resolución asistida de asociaciones ambiguas.
- Historial completo y exportaciones autorizadas.
- Portal externo con datos públicos aprobados.

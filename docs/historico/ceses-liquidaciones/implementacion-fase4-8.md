# Implementación Fase 4.8 — Consolidación funcional y técnica

Fecha: 2026-11-30
Alcance: cierre del portal interno de Remuneraciones, preparación de la fecha de macros, ajuste de permisos, atomicidad de creación y matriz de validación externa.

> No se ejecutaron migraciones, no se crearon tablas, no se modificaron `Portals`/`PortalSections`, no se crearon roles, no se implementó Configuración ni portal externo, no se escribió en BUK/Zoho, no se enviaron correos, no se activó cron y no se hizo commit ni despliegue.

## 1. Ajustes realizados

### Fecha de envío de macros

- Se agregó `FechaEnvioMacrosFinanzas` (`DATE NULL`) al modelo, configuración EF y DTOs.
- Se preparó el script aditivo `db/migrations/76_2026-11-30_cesado_proceso_fecha_envio_macros.sql`.
- **No se ejecutó**.
- `MacrosEnviadasFinanzas` se conserva.
- Reglas aplicadas:
  - Fecha informada ⇒ macros enviadas = Sí.
  - Macros enviadas sin fecha ⇒ envío histórico, fecha desconocida.
  - Macros no enviadas con fecha existente ⇒ inconsistencia bloqueada.
- El campo se incorporó a:
  - Entidad y configuración.
  - Resumen y detalle.
  - Gestión con Finanzas.
  - Bandeja de liquidaciones.
  - Pestaña Liquidación y pago.
  - Auditoría.
  - Conciliación.
  - Manual de uso.
- No se hizo backfill ni se inventaron fechas.

### Permisos

- Las operaciones financieras ordinarias pasaron de `RemuneracionesAdmin` a `RemuneracionesWrite`.
- La consulta financiera usa `RemuneracionesRead`.
- `RemuneracionesAdmin` queda para:
  - Corrección de pagos registrados.
  - Confirmación manual de ausencia de activos.
- Se actualizaron páginas y endpoints.
- El backend no acepta `IncludeFinancial` desde el cliente HTTP; los endpoints y páginas lo determinan por autorización.
- Se mantienen filtro IBR y guard de suplantación.

### Terminología administrativa

- Se reemplazó “Confirmar liberación” por “Registrar visto bueno de Administración”.
- La acción registra la fecha comunicada y la observación, sin atribuir la aprobación a Remuneraciones.
- Se conserva `ILiberacionService`/`CesesEvaluador` para la evaluación.
- Se diferencia liberación histórica, propuesta y comunicada/registrada.

### Atomicidad

- Se mantiene el refresco BUK como operación local independiente, válida por sí misma.
- La creación del expediente y su evento de auditoría inicial ahora se ejecutan en una única transacción SQL local.
- Las consultas externas a BUK se realizan antes de la transacción.
- No hay transacción distribuida.
- Se evita un expediente sin evento de creación.
- No se modificó el sincronizador general de BUK.

### Múltiples conexiones BUK

- Conciliación ahora lista conexiones habilitadas.
- Una conexión: selección automática.
- Varias: selector visible.
- Ninguna: mensaje de configuración.
- No se usa `connectionId=1` como constante.
- El backend recibe y utiliza el `connectionId` seleccionado.

## 2. Archivos modificados

- `src/Ibr.Domain/Entities/CesadoProceso.cs`
- `src/Ibr.Infrastructure/Persistence/Configurations/CesadoProcesoConfigurations.cs`
- `src/Ibr.Application/Ceses/CesesDtos.cs`
- `src/Ibr.Application/Ceses/ICesesServices.cs`
- `src/Ibr.Infrastructure/Ceses/CesadoService.cs`
- `src/Ibr.Api/Controllers/CesesController.cs`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesLiquidaciones.razor`
- `CesesConciliacion.razor` y CSS
- `CesesAuditoria.razor`
- `CesesDashboard.razor`
- `ExpedienteDetalle.razor` y CSS
- `Expedientes.razor`
- `CesesUi.cs`
- `CesesFase3Tests.cs`, `CesesUiTests.cs`
- `docs/database/02-diccionario-datos.md`

## 3. Script SQL aditivo

Archivo separado:

`db/migrations/76_2026-11-30_cesado_proceso_fecha_envio_macros.sql`

Contenido:

```sql
ALTER TABLE dbo.CesadoProceso
    ADD FechaEnvioMacrosFinanzas DATE NULL;
```

Características:

- Idempotente (`COL_LENGTH`).
- Transaccional.
- Sin backfill.
- Rollback documentado.
- No crea tablas.

**Orden obligatorio:** aprobar → ejecutar 76 → verificar columna → desplegar el código que la consulta. No desplegar antes.

## 4. Compatibilidad histórica

| MacrosEnviadasFinanzas | Fecha | Interpretación |
|---|---|---|
| false | NULL | Envío no registrado |
| true | NULL | Envío histórico sin fecha conocida |
| true | informada | Envío con fecha conocida |
| false | informada | Inconsistencia, requiere revisión |

El portal no inventa fechas ni sustituye la fecha de pago/liberación/actualización.

## 5. Seguridad financiera

- `RemuneracionesRead`: consulta de expedientes, activos, administración, liquidaciones, pagos e historial permitido.
- `RemuneracionesWrite`: registro de ceses, verificaciones, actualizaciones administrativas, envíos a Finanzas, liquidación y pago informado.
- `RemuneracionesAdmin`: correcciones de pago y confirmación manual excepcional.
- La protección se aplica en servicios, controladores, DTOs, bandejas, dashboard, conciliación y auditoría.
- No se asumió que el acceso al menú concede autorización.
- No se crearon roles ni se asignaron permisos.

## 6. Matriz de validación real de Zoho

La matriz queda preparada. No se consultaron nuevos documentos en esta fase; se mantienen los cinco casos autorizados de la validación Fase 3.1.

| Caso | Estado |
|---|---|
| Kardex inexistente | Cubierto por los 5 casos previos (0 Kardex, 0 solicitudes) |
| Kardex con activos asignados | Pendiente de muestra autorizada |
| Kardex con activos desasignados | Pendiente de muestra autorizada |
| Múltiples equipos | Pendiente de muestra autorizada |
| Múltiples solicitudes | Pendiente de muestra autorizada |
| Solicitud EN TRASLADO | Pendiente de muestra autorizada |
| Solicitud CARGO REGISTRADO | Pendiente de muestra autorizada |
| Evaluación financiera pendiente | Cubierto por pruebas aisladas, pendiente muestra real |
| Reingreso con información histórica | Pendiente de muestra autorizada |

No se consultaron los 325 expedientes ni se modificaron registros reales.

## 7. Consistencia visual

Se revisó consistencia de código y componentes:

- Encabezados y subtítulos homogéneos.
- Acento `#0F766E`.
- Uso de `CesesBadge`, `StatCard`, `PageHeader`, `RadzenDataGrid`.
- CSS aislado por página/componente.
- Filtros y tablas con el mismo patrón.
- Responsive mantenido.

**Limitación:** no se dispone de navegador en esta sesión; no se realizó una revisión visual real. No se afirma lo contrario.

## 8. Manual de uso

Se agregó al manual:

- Registro de fecha de envío de lista y macros.
- Visto bueno comunicado por Administración.
- Registro de fecha de pago informada.
- Diferencia entre información declarada y verificada.
- Recordatorio de que el portal no ejecuta transferencias.

Auditoría ya está disponible. Configuración y portal externo siguen como próximos.

## 9. Pruebas

- **587 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nueva prueba de fecha de macros:
  - Fecha informada actualiza macros a Sí.
  - Se conserva el historial.
  - Macros no enviadas con fecha existente se rechaza.
- Pruebas existentes cubren dashboard, auditoría, conciliación, permisos, redacción, activos, pagos, filtros y paginación.
- Escrituras de prueba en SQLite; no se modificaron expedientes reales.

## 10. Compilación

- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias (salida temporal por proceso en ejecución).
- `Ibr.Tests`: correcta.

## 11. Limitaciones

- La columna `FechaEnvioMacrosFinanzas` aún no existe en la base operativa; el código que la consulta requiere aplicar el script 76 antes del despliegue.
- No hay revisión visual con navegador en esta sesión.
- No se validaron nuevas muestras reales de Zoho.
- No se implementaron roles de Finanzas/Administración ni flujos de aprobación.
- No se implementó Configuración ni portal externo.
- La conciliación masiva y las exportaciones siguen pendientes.

## 12. Requisitos previos al portal externo

### Bloqueantes para el portal externo

1. Aplicar y verificar el script 76.
2. Definir el contrato de datos públicos y la política de privacidad.
3. Implementar autenticación externa (token/OTP) y revocación.
4. Validar la matriz real de Zoho con documentos autorizados.
5. Definir mensajes públicos aprobados y separar datos internos.
6. Confirmar la revisión de permisos de Remuneraciones.

### Bloqueantes para el piloto interno

1. Aplicar el script 76 antes de usar la fecha de macros.
2. Ejecutar revisión visual en navegador.
3. Validar muestras reales de activos/solicitudes.
4. Confirmar que `RemuneracionesRead/Write` representan al personal autorizado.

### Mejoras futuras

- Índice propuesto para auditoría: `IX_CesadoProcesoHistorial_FechaEvento` (`FechaEvento DESC`, `CesadoProcesoID`) y, si el volumen lo exige, índice por `Usuario`/`Origen`. No ejecutado.
- Exportaciones autorizadas.
- Conciliación masiva controlada.
- Configuración operativa.
- Ajuste fino de permisos por capacidad.

## 13. Decisión de atomicidad

Se adopta la opción **A** con refuerzo local:

- El refresco individual de BUK es una operación local independiente y válida; no crea expedientes.
- La creación del expediente y su auditoría inicial son indivisibles mediante transacción SQL local.
- Si la creación falla, no queda expediente sin auditoría.
- Si el refresco previo se completa y la creación falla, el empleado puede quedar actualizado, pero no existe un expediente falso; se documenta como efecto independiente.
- Los reintentos siguen protegidos por la comprobación de duplicidad y la clave única.
- No se abrió transacción durante llamadas HTTP.

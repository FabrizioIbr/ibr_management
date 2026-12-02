# Implementación Fase 6 — Automatización y Configuración

Fecha: 2026-11-30
Alcance: sincronización automática de Zoho, configuración administrativa de solo consulta, notificaciones evaluadas y cierre técnico del proyecto.

> No se crearon tablas, no se ejecutaron migraciones, no se activó cron productivo, no se enviaron correos reales, no se modificaron expedientes reales, no se escribió en BUK/Zoho y no se hizo commit ni despliegue.

## 1. Infraestructura reutilizada

- `IntegrationSchedulerService` como único planificador.
- `IntegrationConnections`, `IntegrationEndpoints`, `IntegrationRuns`.
- `IActivoVerificacionService`, servicios de Kardex/solicitudes y `ZohoSyncEstado`/`ZohoSyncLog`.
- `GraphMailService`/`IMailService`.
- `ExternalCesesOptions`, `CeseSeguimientoPublicoCatalogo` y portal externo de Fase 5.
- `ICesadoService` y auditoría del expediente.
- `Portals`/`PortalSections` sin cambios.

## 2. Tarea de sincronización automática

Se agregó `CesesAutoSyncService` y una extensión acotada de `IntegrationSchedulerService`:

- Se ejecuta solo si `CesesAutoSync:Enabled = true`.
- Frecuencia cron configurable (`CesesAutoSync:Cron`, por defecto `0 * * * *`; zona `America/Lima`).
- Lote configurable (`BatchSize`, por defecto 25).
- Concurrencia limitada (`MaxParallelism`, por defecto 2).
- Prevención de ejecuciones superpuestas mediante semáforo y lock por expediente del verificador.
- No se creó un segundo scheduler ni se tocaron endpoints/credenciales.
- La tarea permanece **deshabilitada** en `appsettings` (`Enabled=false`).

### Elegibilidad

Se incluyen expedientes con seguimiento activo, empresa IBR o sin empresa, y al menos una condición:

- Verificación de activos pendiente.
- Activos pendientes confirmados (`Con activos`).
- Devolución en proceso.
- Discrepancia.
- Sin evidencia.
- Activos verificados con asignaciones pendientes.
- Solicitudes relevantes abiertas.

Se excluyen expedientes resueltos (`Sin activos confirmados`, `Liberado`, sin pendientes/solicitudes), salvo que tengan solicitudes relevantes abiertas. Un pago registrado no excluye un expediente con activos pendientes.

No se incluyen todos los históricos ni se hace backfill.

### Manejo de errores

- Errores de un expediente se aíslan y no detienen el lote.
- `VerifyAsync` ya conserva el último resultado exitoso y no trata HTTP como ausencia.
- Se usan reintentos/límites del lector Zoho existente.
- Resultado agregado: elegibles, procesados, exitosos, fallidos.
- No se implementó cursor `Modified_Time` porque no está confirmado.

## 3. Frecuencia y consumo

Propuesta inicial: una corrida por hora, lote de 25, concurrencia 2. Cada expediente elegible realiza consultas individuales por documento mediante los servicios existentes. El volumen real depende del número de elegibles; no se ejecuta mientras `Enabled=false`.

## 4. Notificaciones

Se revisaron eventos y plantillas, y se expone su estado en Configuración. **No se habilitó el envío automático**:

- No existe una tabla de deduplicación persistente adecuada.
- No se reutiliza `PortalExternoConsultaLog` porque su semántica es de auditoría de consultas.
- No se reutilizó `CesadoProcesoHistorial` como deduplicador para no contaminar la auditoría operativa.
- Se documenta la brecha y se mantiene `CesesNotificaciones:EnvioAutomaticoHabilitado=false`.
- Eventos evaluados: equipos en traslado, equipos recibidos, liberación registrada y pago registrado.
- Destinatario previsto: correo personal autorizado de `PortalExternoAcceso`.
- No se enviarán a accesos revocados, no se incluirán importes ni tokens, y no se usará el correo corporativo.

Propuesta mínima futura: tabla de deduplicación con `EventoClave` único (expediente + tipo + evidencia/fecha), sin almacenar tokens. No se creó en esta fase.

## 5. Configuración

Ruta `/ceses/configuracion`, protegida con `RemuneracionesAdmin`.

### Sincronización

- Estado de configuración Zoho (sin secretos).
- Tarea habilitada/deshabilitada.
- Cron, zona, lote y concurrencia.
- Última ejecución y resultado desde `ZohoSyncLog`.
- Procesados/exitosos/fallidos estimados de la última corrida.
- Sin botón de ejecución masiva y sin exponer credenciales.

### Notificaciones

- Eventos implementados/evaluados.
- Estado habilitado/deshabilitado.
- Plantillas públicas.
- Aviso explícito de que el envío automático está deshabilitado por falta de deduplicación persistente.

### Accesos externos

- Vigencia de enlace, OTP, intentos, reenvío, sesión y URL pública configurada.
- Solo consulta; no se edita `appsettings` desde Razor.

### Mensajes públicos

- Catálogo de estados y mensajes reutilizado.
- Solo consulta.
- No se publican observaciones internas de Zoho automáticamente.

## 6. Seguridad

- Configuración solo con `RemuneracionesAdmin`.
- No se expusieron secretos, tokens ni cadenas de conexión.
- El scheduler corre en contexto de servicio; no se crearon roles ficticios.
- No se expusieron endpoints de sincronización al portal externo.
- Se mantiene el aislamiento de Entra ID y la sesión externa independiente.
- No se modificaron políticas globales.

## 7. Manual

Se actualizó el manual para explicar:

- Actualización de información y fecha real de última actualización.
- Estado deshabilitado de la automatización y de notificaciones.
- Para qué sirve Configuración.
- Generación, envío, renovación y revocación de accesos externos.
- Diferencia entre información declarada y verificada.

Configuración ya no figura como “Próximamente”.

## 8. Pruebas

- **603 pruebas superadas**, 0 fallidas, 0 omitidas.
- Nueva prueba de elegibilidad: incluye pendientes y excluye resueltos; la tarea deshabilitada no ejecuta.
- Pruebas de Fase 5 y 4 conservadas.
- Escrituras en SQLite; no se enviaron correos ni se modificaron expedientes reales.

## 9. Compilación

- `Ibr.Application`: correcta, 0 errores, 0 advertencias.
- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias (salida temporal por proceso en ejecución).
- `Ibr.Tests`: correcta.

## 10. Dependencias de producción

- **76**: `CesadoProceso.FechaEnvioMacrosFinanzas`.
- **77**: `PortalExternoAcceso.CorreoDestino`, `CodigoExpiraEl`, `CodigoEnviadoEl`.
- `PublicBaseUrl` configurado.
- Graph Mail con permisos y buzón autorizado.
- Revisión visual en navegador.
- Validación real de Zoho con documentos autorizados.
- Habilitación explícita de `CesesAutoSync:Enabled` solo tras validación.

## 11. Limitaciones

- La automatización permanece deshabilitada.
- No hay notificaciones automáticas por falta de deduplicación persistente segura.
- Configuración es de solo consulta; no edita parámetros.
- No se implementó sincronización incremental por `Modified_Time`.
- No se ejecutaron migraciones 76/77.
- No se realizó revisión visual en navegador.
- No se enviaron correos ni OTP reales.
- No se implementó Fase 7 ni piloto empresarial.

## 12. Preparación para Fase 7

Fase 7 debe ejecutar validación integral y piloto controlado: aplicar 76/77, configurar URL pública y correo, habilitar la tarea en un entorno aislado, validar muestras Zoho, revisar UX en navegador y confirmar permisos reales de Remuneraciones.

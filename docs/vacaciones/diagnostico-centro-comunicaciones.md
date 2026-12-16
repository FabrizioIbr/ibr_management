# Revisión del centro de comunicaciones de vacaciones

Fecha de revisión: 16/12/2026. Alcance: Gestión de envíos e Historial de comunicaciones.

## Camino de carga encontrado

Antes de la optimización, al entrar directamente a Notificaciones, la página cargaba en serie seguimiento, configuración, gestión de destinatarios e historial. La lista llamaba `VacationAlertReportBuilder.BuildAsync` para todo el ciclo; el constructor producía HTML y PDF embebido para cada aprobador aunque la tabla solo necesitaba datos del destinatario y estado. La resolución de alcance llamaba `TeamHierarchy.GetEmployeeIdsAsync` una vez por aprobador (CTE recursivo por responsable). Además, la resolución de cuentas con acceso consulta `IPortalAccessService` una vez por cada usuario distinto que encuentra; esa comprobación se conserva para respetar la autorización vigente. La preparación del lote volvía a consultar la lista y reconstruía los informes seleccionados.

## Cambios en el camino

- La navegación carga seguimiento y configuración solo al abrir esas pestañas; Gestión de envíos e Historial se cargan al entrar a Notificaciones y, cuando ambos hacen falta, en paralelo. Los cambios de subpestaña reutilizan resultados en memoria.
- `BuildAsync` permite omitir adjuntos. La lista de destinatarios y estados ya no compone HTML, crea PDF ni congela payloads. El filtro de IDs se aplica antes de materializar informes: la vista previa individual compone HTML/PDF solo para el destinatario solicitado. La preparación genera artefactos para los destinatarios elegidos.
- La jerarquía del informe se calcula desde el directorio activo ya cargado en memoria; se elimina el CTE individual por aprobador. La consulta de acceso al portal por usuario distinto permanece como camino N+1 conocido, porque no se alteró el contrato de autorización.
- La confirmación revalida el conjunto seleccionado en una sola reconstrucción sin adjuntos y compara el HTML del informe con el HTML congelado antes de crear o despachar notificaciones. La generación oficial permanece detrás de la confirmación existente.

## Diagnóstico de revisión

`CreateRecipient` marcaba revisión por un bloqueo de informe, pero sustituía el motivo concreto por «informe incompleto». Ahora concatena persona y `Motivo` de cada bloqueo reportado por el constructor, por ejemplo el motivo del Ledger si esa es la causa. El nombre «William Alejandro Aleman Pulido» no aparece en los datos de prueba del repositorio. No se consultó una base de datos real, así que no se certifica qué bloqueo afecta a William en el entorno activo; la fila mostrará el motivo exacto en cuanto se cargue desde esa fuente.

El interruptor de despacho ya no expone `VacationAlerts:EnvioHabilitado` en el texto de interfaz; se muestra un mensaje funcional.

## Tiempos

No hay una medición real anterior disponible en el repositorio ni se ejecutó el portal contra una base de datos autenticada. Por tanto, no se publican milisegundos inventados ni se presenta el tiempo de una suite de pruebas como tiempo de carga UI. El cambio elimina de manera verificable la generación de adjuntos en el camino de lista y las consultas de jerarquía por responsable; el tiempo real antes/después requiere medir la misma carga autenticada y el mismo ciclo en el entorno con datos.

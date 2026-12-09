# Auditoría estructural y diccionario de datos — Zoho CRM e Inventory

**Corte:** 2026-12-04, hora Lima. **Finalidad:** diseño de `ZohoSolicitudes` y `ZohoOrdenesTransferencia`; no es autorización para crear tablas.

## 1. Método, fuentes y límites

Se reutilizan las auditorías reales previas indicadas en Referencias y se ejecutó una nueva lectura de `GET /crm/v8/settings/modules` y `GET /crm/v8/settings/fields?module=SOLICITUD_FINANZAS`, con `tools/Ibr.ZohoDiscovery`, `IConfiguration`, User Secrets y el `IZohoAuthService` existente. Respuesta actual: CRM v8, token válido, scopes concedidos `ZohoCRM.modules.READ`, `ZohoCRM.settings.modules.READ`, `ZohoCRM.settings.fields.READ`; no se pidieron scopes nuevos. La metadata de Solicitudes devolvió 104 campos. No se imprimieron credenciales ni datos de registros en esta consulta.

Las cifras de filas CRM, Inventory y SQL que siguen corresponden a las extracciones reales documentadas al 2026-12-03 (dashboard) y 2026-12-02 (auditoría cuantitativa), no a una nueva enumeración integral al 2026-12-04. Se conservan con ese corte y cobertura; no se mezclan con la metadata viva. La solicitud pedía repetir lecturas actuales. En esta ejecución no se pudo acreditar una nueva lectura de datos de CRM, detalle Inventory ni SQL: por ello estos agregados no se presentan como actuales al 04-12. Los campos/operaciones no comprobados quedan señalados como PENDIENTE, no inferidos.

## 2. Arquitectura y módulos CRM

`settings/modules` confirma los API Names y etiquetas siguientes:

| API Name | Etiqueta | Tipo / acceso observado |
|---|---|---|
| `SOLICITUD_FINANZAS` | SOLICITUD DE TRASLADO | CustomModule60, disponible en API |
| `Sin_t_tulo3` | KARDEX DE ACTIVOS TECN | CustomModule59, disponible en API |
| `PERSONAL_CESADO_SIN_EQUIP` | PERSONAL CESADO SIN EQUIP | CustomModule159, disponible en API |
| `Historial_de_ESTADO_GENERAL` | Historial de ESTADO GENERAL | LinkingModule31, `field_tracker` |
| `Calls` | Llamadas | módulo estándar, separado |
| `Attachments` | Archivos adjuntos | módulo estándar, separado |

La forma `field_tracker` confirma un objeto especial visible en el catálogo, pero no prueba que su endpoint de filas, campos o el historial completo sea accesible con el scope de lectura otorgado. La interfaz Zoho no equivale a un layout recuperado por API. Layouts, visibilidad por perfil, dependencias, fórmulas fuente y blueprint/transiciones no quedan demostrados por `/settings/fields`; requieren endpoints/permisos adicionales. No se solicitaron scopes adicionales.

### Solicitud: campos verificados en metadata

La API reportó 104 campos, incluyendo campos del sistema; los tipos abajo son los tipos devueltos por el descubridor. `readonly` es la marca de lectura de metadata, no una prueba de restricción por perfil. La nulabilidad no se deduce de que `required` no aparezca en el resumen. La longitud máxima configurada debe extraerse del objeto metadata sin truncar (`length`); no está incluida en el resumen de consola y queda pendiente campo a campo.

| Sección de referencia | Campo visible | API Name | Tipo Zoho | Tipo SQL propuesto | Completitud / nulabilidad | Utilidad / decisión |
|---|---|---|---|---|---|---|
| Sistema | ID del registro | `id` | id | varchar(40) | No medida; NOT NULL lógico | Clave remota única. MAESTRO |
| Identificación | NRO SOLICITUD | `NRO_SOLICITUD` | autonumber | nvarchar(100) | No medida; verificar histórico | Mantener como texto por ceros/formato. MAESTRO |
| Identificación | TIPO DE SOLICITUD | `TIPO_DE_SOLICITUD` | picklist | nvarchar(255) | Metadatos con opciones; uso medido en corte previo | Clasificación literal. MAESTRO |
| Identificación | ID KARDEX | `ID_KARDEX` | lookup/jsonobject | varchar(40) + etiqueta opcional | Corte anterior confirma lookup; nulabilidad no medida | RELACION a `Sin_t_tulo3`; almacenar ID, no nombre. |
| Identificación | TICKET | `TICKET` | formula/string, readonly | nvarchar(255) | Fórmula; completitud no medida | DERIVADO/BAJO DEMANDA, conservar solo si tiene valor operativo estable. |
| Identificación | CORRELATIVO | `TICKET_DE_SOLICITUD` | lookup/jsonobject | varchar(40) | No medida | RELACION a módulo de ticket; validar destino exacto. |
| Solicitud | TIPO DE FORMULARIO | `TIPO_DE_FORMULARIO` | text | nvarchar(255) | No medida | Clasificador auxiliar; PENDIENTE validar uso. |
| Solicitud | FECHA Y HORA DE SOLICITUD | `FECHA_Y_HORA_DE_SOLICITUD` | datetime | datetime2 | Historial previo: presente en 10,442 de población de ocho detalles | MAESTRO; auditoría de origen. |
| Solicitud | FECHA ESTIMADA DE ATENCION | `FECHA_ESTIMADA_DE_ATENCION` | date | date | Corte anterior 10,078 de 10,442; 96.5% | MAESTRO para SLA; campo de negocio fecha-only. |
| Solicitud | FECHA Y HORA DE ATENCION | `FECHA_Y_HORA_DE_ATENCION` | datetime | datetime2 | Corte anterior 8,325/10,442; 79.7% | MAESTRO, también estados no atendidos en denominador. |
| Solicitud | NOMBRE Y APELLIDO DEL SOLICITANTE | `NOMBRE_Y_APELLIDO_DEL_SOLICITANTE` | text | nvarchar(255) | Sin medición cuantitativa | PII; EXCLUIDO salvo necesidad justificada. |
| Solicitud | Correo electrónico | no localizado por etiqueta en resumen metadata | no verificado | — | No medida | PII; EXCLUIDO de réplica maestra. |
| Solicitud | TIPO DE DOCUMENTO | `TIPO_DE_DOCUMENTO` | text | nvarchar(100) | En corte 2026-12-03: 8,365/8,366 con etiqueta; un nulo | PII; no copiar a maestro compartido salvo requisito operativo aprobado. |
| Solicitud | NRO DOCUMENTO | `Name` | text | nvarchar(100) | En corte 2026-12-03: 8,366 solicitudes consultadas | PII de alta sensibilidad; EXCLUIDO de la cabecera propuesta. Resolución indirecta por relación local autorizada. |
| Solicitud | ESTADO GENERAL | `ESTADO_GENERAL` | picklist | nvarchar(100) | 10,442 observadas en corte anterior, distribuidas por estados | MAESTRO como valor literal actual; cambios en historial aparte. |
| Actividades | DETALLE DE SOLICITUD | `DETALLE_DE_SOLICITUD` | picklist | nvarchar(255) | 10,442 filas en universo de 8 detalles | Clasificación operativa primaria. MAESTRO |
| Actividades | SUBTIPO DE SOLICITUD | `SUBTIPO_DE_SOLICITUD` | picklist | nvarchar(100) | No medido | Mantener literal si sirve a segmentación. MAESTRO |
| Actividades | TIPO DE SOLICITUD EN SEDE | `TIPO_DE_SOLICITUD_EN_SEDE` | picklist | nvarchar(255) | No medido | Clasificador complementario. MAESTRO cuando aplica. |
| Actividades | VERIFICACION DEL INVENTARIO | `VERIFICACION_DEL_INVENTARIO` | boolean | bit | No medida; false es dato, no ausencia | MAESTRO solo si consumidores usan verificación vigente. |
| Actividades | VERIFICACION INICIAL DE KARDEX | `VERIFICACION_INICIAL_DE_KARDEX_DE_TRASLADO` | boolean | bit | No medida; false es dato | MAESTRO/DERIVADO según semántica empresarial. |
| Actividades | COORDINACION CON COLABORADOR | `COORDINACION_CON_COLABORADOR_EL_TRASLADO` | boolean | bit | No medida; false es dato | PENDIENTE confirmar utilidad común. |
| Actividades | FECHA DE SOLICITUD DE CARGOS | `FECHA_DE_SOLICITUD_DE_CARGOS` | datetime | datetime2 | No medida | MAESTRO si indicador de ceses/SLA lo exige. |
| Actividades | FECHA CARGOS ENTREGADOS A TI | `FECHA_CARGOS_ATENDIDOS_ENTREGADOS_A_TI` | datetime | datetime2 | No medida | MAESTRO para ciclo de atención. |
| Actividades | FECHA CARGOS ENTREGADOS FINANZAS | `FECHA_CARGOS_ATENDIDOS_ENTREGADOS_FINANZAS` | datetime | datetime2 | No medida | MAESTRO para ciclo de atención. |
| Actividades | FECHA VERIFICACION INVENTARIO | `FECHA_VERIFICACION_INVENTARIO` | datetime | datetime2 | No medida | MAESTRO solo fecha UTC/origen preservado y zona validada. |
| Actividades | FECHA INICIAL VERIFICACION KARDEX | `FECHA_INICIAL_DE_VERIFICACION_KARDEX` | datetime | datetime2 | No medida | MAESTRO si requerido por gestión de activos. |
| Actividades | OBSERVACION DE REVISION | `OBSERVACION_DE_REVISION` | text | nvarchar(2000) | No medida | Texto potencialmente sensible; BAJO DEMANDA, no copiar sin política. |
| Detalle | PARA SER ASIGNADO EN | `PARA_SER_ASIGNADO_EN` | picklist | nvarchar(100) | Picklist presente | Maestro solo si Administración lo consume. |
| Detalle | CONDICION DE ACTIVO | `CONDICION_DE_ACTIVO` | picklist | nvarchar(100) | Picklist presente | Campo de activo; candidato DETALLE/BAJO DEMANDA. |
| Detalle | DESPACHO CON | `DESPACHO_CON` | picklist | nvarchar(100) | Picklist presente | BAJO DEMANDA. |
| Detalle | RESPUESTA AL SOLICITANTE | `RESPUESTA_AL_SOLICITANTE` | textarea | nvarchar(max) | No medida | PII/texto libre; EXCLUIDO de maestro general. |
| Detalle | CABLES RECOJIDOS | `CABLES_RECOJIDOS` | multiselectpicklist | JSON normalizado o tabla detalle | Multiselect, vacíos y [] deben distinguirse | DETALLE/BAJO DEMANDA; no aplanar con separador ambiguo. |
| Detalle | SEDE DE ASIGNACION | `SEDE_DE_ASIGNACION` | picklist | nvarchar(150) | Picklist presente | MAESTRO si es necesaria para Administración. |
| Detalle | EQUIPO A ENTREGAR O RECOGER | `EQUIPO_A_ENTREGAR_O_RECOGER` | text | nvarchar(1000) | Texto libre no equivale a serie | EXCLUIDO como verdad de activo; BAJO DEMANDA. |
| Detalle | ACTIVOS TECNOLOGICOS PARA HABILITAR EN SEDE | `ACTIVOS_TECNOLOGICOS_PARA_HABILITAR_EN_SEDE` | text | nvarchar(1000) | No medida | BAJO DEMANDA. |
| Detalle | OBSERVACIONES | `OBSERVACIONES`* | verificar | nvarchar(max) | No medida | Texto libre potencialmente personal; excluido. |
| Llamadas | LLAMADAS | `LLAMADAS` | subform/jsonarray | entidad hija o JSON | Metadata confirma subform; no lectura de filas en esta consulta | DETALLE si negocio requiere trazabilidad; sin crear por ahora. |
| Encuesta | COMUNICACION - TRATO DE PROCURADOR | `COMUNICACION_TRATO_DE_PROCURADOR` | integer | smallint | No medida | PENDIENTE escala, valores y retención; no esencial al maestro. |
| Encuesta | TIEMPO DE ATENCION | `TIEMPO_DE_ATENCION` | integer | int | No medida; posible calculado/manual por validar | DERIVADO si fórmula conocida; no duplicar antes de validarla. |
| Encuesta | OBSERVACIONES SATISFACCION | `OBSERVACIONES_SATISFACCION` | textarea | nvarchar(max) | No medida | BAJO DEMANDA/EXCLUIDO por texto libre. |
| Beetrack | VEHICULO | `VEHICULO` | picklist | nvarchar(100) | Picklist presente | BAJO DEMANDA; integración externa. |
| Beetrack | CANTIDAD | `CANTIDAD` | integer | int | No medida | DETALLE si representa líneas/ítems, verificar semántica. |
| Beetrack | NOMBRE DE ITEM | `NOMBRE_DE_ITEM` | formula/string readonly | nvarchar(255) | Fórmula, no medida | DERIVADO/EXCLUIDO. |
| Beetrack | LATITUD / LONGITUD | `LATITUD` / `LONGITUD` | text | decimal(9,6) tras validar formato | No medida | PII/localización; EXCLUIDO del maestro compartido. |
| Beetrack | ASUNTO | `ASUNTO` | formula/string readonly | nvarchar(255) | Fórmula | DERIVADO/BAJO DEMANDA. |
| Beetrack | CODIGO ITEM | `CODIGO_ITEM` | formula/string readonly | nvarchar(100) | Fórmula | BAJO DEMANDA. |
| Beetrack | IDENTIFICADOR CONTACTO | `IDENTIFICADOR_CONTACTO` | formula/string readonly | nvarchar(100) | Fórmula, identificador personal potencial | EXCLUIDO. |
| Beetrack | NOMBRE CONTACTO | `NOMBRE_CONTACTO` | formula/string readonly | nvarchar(255) | Fórmula, nombre personal | EXCLUIDO. |
| Beetrack | DATOS DE FIRMA | `DATOS_DE_FIRMA` | text | nvarchar(max) | No medida | Datos personales/imagen potencial; EXCLUIDO. |
| Beetrack | CLIENTES | `CLIENTES` | picklist | nvarchar(255) | Picklist presente | BAJO DEMANDA. |
| Beetrack | ENVIADO A BEETRACK | `ENVIADO_A_BEETRACK` | picklist | nvarchar(100) | Picklist presente | Estado integración; MAESTRO solo si monitorización lo requiere. |
| Sistema | Hora de última actividad | `Last_Activity_Time` | datetime | datetime2 | No equivale a Modified_Time | Mantener para auditoría solo si incrementalidad validada. |
| Sistema | Owner | `Owner` | ownerlookup | varchar(40) + etiqueta de auditoría opcional | No medida | RELACION a usuario Zoho; evitar nombre duplicado. |

Los 104 campos incluyen los enumerados y otros campos personalizados/estándar no visibles en la referencia. No se debe tratar esta tabla de decisión como sustituto de la respuesta metadata íntegra: el listado completo de los 104 API Names, `length`, `required`, `read_only`, `unique`, `formula`, `lookup` y `pick_list_values` debe archivarse como anexo técnico estructurado antes de implementar. Se excluyen del extracto de este documento atributos de credenciales y cualquier fila con valores personales.

### Valores de clasificación

Metadata viva encontró opciones de picklist en `TIPO_DE_SOLICITUD`, `DETALLE_DE_SOLICITUD`, `SUBTIPO_DE_SOLICITUD`, `TIPO_DE_SOLICITUD_EN_SEDE`, `ESTADO_GENERAL`, `ESTADO_DE_REVISION`, `MOTIVO_DE_CAMBIO` y otros campos. La interfaz solo muestra ejemplos, no define clasificación canónica. La extracción anterior midió uso por `DETALLE_DE_SOLICITUD` (no por combinación completa) en 10,442 solicitudes desde 2023:

| Detalle literal | Total |
|---|---:|
| SOLICITUD DE ASIGNACION EN DOMICILIO | 2,672 |
| SOLICITUD DE ASIGNACION EN SEDE | 3,028 |
| SOLICITUD DE ASIGNACION TEMPORAL | 2 |
| SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO) EN DOMICILIO | 1,405 |
| SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO) EN SEDE | 1,216 |
| SOLICITUD DE DESASIGNACION EN DOMICILIO | 2,055 |
| SOLICITUD DE DESASIGNACION POR CESE EN DOMICILIO | 7 |
| SOLICITUD DE DESASIGNACION POR CESE EN SEDE | 57 |
| **Total** | **10,442** |

`SOLICITUD DE DESASIGNACION EN SEDE` y `SOLICITUD DE DESASIGNACION TEMPORAL` estaban configurados y tuvieron cero filas en esa extracción. `ASIGNACION EVENTUAL` tuvo 1,035 filas (2025–2026), fuera de la población base. Estados base: ATENDIDO 3,830; ATENDIDO INCONCLUSO 173; CARGO REGISTRADO 1,099; DESISTIDO 905; EN INCIDENCIA 14; EN PROCESO 8; ENTREGADO CARGO A FINANZAS 3,295; ENTREGADO CARGO A TI 8; PENDIENTE 11; RECHAZADO 1,070; SOLICITUD DE CARGO 29.

Clasificación recomendada: conservar los tres campos (`TIPO_DE_SOLICITUD`, `DETALLE_DE_SOLICITUD`, `SUBTIPO_DE_SOLICITUD`) sin normalizar sus literales; usar `DETALLE_DE_SOLICITUD` como primera dimensión de proceso porque discrimina asignación, cambio, recojo/desasignación y cese en los datos previos. `TIPO_DE_SOLICITUD_EN_SEDE` es atributo específico de sede, `TIPO_DE_FORMULARIO` es texto libre hasta demostrar lo contrario. Las combinaciones completas y categorías “renuncia”, “ordinaria” y “eventual” requieren tabla de combinaciones observadas actual y confirmación empresarial. No inferir que “por cese” equivale a todo cese o renuncia.

## 3. Completitud CRM e historial

La extracción cuantitativa anterior enumeró 24,576 IDs CRM únicos, pero su endpoint count devolvió 24,569 (diferencia 7 pendiente). No se reporta este recuento como corte actual. En la población enfocada de 10,442, las tres fechas citadas tuvieron 10,442 (solicitud), 10,078 (estimada) y 8,325 (atención). No hay matriz completa campo×estado×año×detalle documentada, ni valores distintos/longitud observada para los 104 campos. Esas métricas son PENDIENTE y no se interpolan desde muestras. La extracción anterior sí incluyó estados atendidos, pendientes, rechazados y desistidos.

El historial de `ESTADO_GENERAL` aparece como `Historial_de_ESTADO_GENERAL`, generated_type `field_tracker`. No queda demostrado que API de registros permita obtener eventos, fecha, usuario y duración; la prueba de endpoint/relacionado no está en la extracción previa. En consecuencia, duración histórica entre estados y responsable de transición no pueden darse por disponibles. Desde el primer snapshot local se podría construir historial de cambios observados, con limitación de no recuperar transiciones anteriores. No estimar SLA histórico con el estado actual.

## 4. Kardex y PERSONAL CESADO SIN EQUIP

Lookup observado: `ID_KARDEX` en `SOLICITUD_FINANZAS`, destino sugerido por el módulo disponible `Sin_t_tulo3`; etiqueta y cardinalidad no quedaron cuantificadas en el corte actual. Consultas anteriores por documento encontraron registros Kardex y el subformulario `DETALLE_DE_EQUIPOS`; no descargar en masa. Cardinalidad provisional: lookup por solicitud hacia un Kardex; varios registros pueden apuntar al mismo Kardex, pero debe verificarse con IDs reales agregados; varios Kardex por solicitud no se deducen del lookup singular. En el módulo Kardex conservar ID externo y campos de subform en entidad independiente solo si el caso de uso los necesita. Las series son identificadores sensibles de activos; no copiar el subform completo a solicitud.

`PERSONAL CESADO SIN EQUIP` está disponible como `PERSONAL_CESADO_SIN_EQUIP` (CustomModule159), confirmado en modules endpoint. Aún no se obtuvieron en este corte su field metadata, cantidad, completitud o relaciones. El nombre no prueba que represente ausencia de equipos; no se puede recomendar usarlo como fuente autoritativa de ceses hasta comprobar campos, muestras agregadas y significado con RR.HH. Su integración futura debe relacionar por ID de registro CRM y claves laborales verificadas, y conservar estados contradictorios como discrepancia, no como verdad.

## 5. Inventory Transfer Orders

La documentación previa informa extracción real de cabeceras `/inventory/v1/transferorders` y 45 detalles estratificados; no hubo en este turno una llamada Inventory nueva. Cortes documentados difieren (5,374, 5,378 y 5,385 cabeceras según extracción/fecha), por lo que no se combina ni se presenta uno como conteo actual. El corte cuantitativo de 2026-12-02 enumeró 5,378 filas: 811 ENTREGA, 2,117 CAMBIO, 601 RECOJO, 1,805 TRASLADO INTERNO y 44 OBSOLETO. Hay que excluir anuladas solo según decisión de negocio, no de la extracción; estados VOID e IN_TRANSIT existían en la lectura anterior.

Inventory utiliza autenticación/token y `organization_id` independientes. En listas se documentó ID/número, fecha, estado, motivo, área, documento sin tipo, origen/destino, descripción y `last_modified_time`; detalle individual agrega líneas/artículos, cantidades y series. Muestra anterior: 45/45 OT con líneas y series, 83 líneas, 83 con serie. No extrapolar muestra. La metadata previa detectó cuatro campos personalizados, pero este documento no puede afirmar sus API Names, field IDs, tipos o completitud sin payload íntegro archivado. “Motivo de transferencia”, “Número de documento”, “Área de entrega o cambio” y “Diagnóstico” quedan PENDIENTE de validar frente al endpoint `settings/fields`/detalle de Inventory.

**Diccionario provisional de cabecera Inventory:** ID externo (`transfer_order_id`, integer/string de API; almacenar varchar(40)); número (texto); fecha (date); estado (literal texto); motivo (literal texto); área (texto); descripción (texto); referencia/persona (excluir PII); origen y destino/almacén (ID y etiqueta, relación); `created_time` y `last_modified_time` (datetime con offset parseado a UTC); campos personalizados (guardar solo tras confirmar ID, tipo y retención). Completitud para todos los campos: no cuantificada de forma uniforme en documento; estado PENDIENTE. No se recomienda tipo SQL definitivo para cantidad/serie hasta inspeccionar detalles y precisión decimal/unidades.

## 6. Diccionarios objetivo

### ZohoSolicitudes

Clave externa única `ZohoRecordId varchar(40)`. Campos maestros iniciales: NroSolicitud (texto), TipoSolicitud, DetalleSolicitud, SubtipoSolicitud, TipoSolicitudEnSede, EstadoGeneral, fechas de solicitud/estimada/atención, fechas de cargos y cese únicamente si hay consumidor aprobado, lookup `ZohoKardexRecordId`, timestamps de creación/modificación API y `ConsultadoElUtc`. Cada columna debe permitir NULL salvo `ZohoRecordId`; falsos se preservan como `bit 0`, no se convierten a NULL. No incluir por defecto nombre, DNI, correo, teléfono, dirección, coordenadas, firma, notas libres o payload con PII.

| Sección | Campo visible | API Name | Tipo Zoho | Tipo SQL propuesto | Completitud | Nulabilidad | Utilidad | Decisión |
|---|---|---|---|---|---|---|---|---|
| Control | ID | `id` | id | varchar(40) | No medido actualmente | NOT NULL | Upsert idempotente | MAESTRO |
| Identificación | Nro solicitud | `NRO_SOLICITUD` | autonumber | nvarchar(100) | Pendiente actual | NULL | Referencia humana | MAESTRO |
| Clasificación | Tipo / detalle / subtipo / tipo sede | API names arriba | picklist | nvarchar(255) | Detalle medido en universo anterior; otros no | NULL | Filtros de Administración/Ceses | MAESTRO |
| Flujo | Estado general | `ESTADO_GENERAL` | picklist | nvarchar(100) | Anterior: 10,442 valores | NULL | Estado fuente actual | MAESTRO + historial separado |
| Fechas | Solicitud, estimada, atención | API names arriba | datetime/date | datetime2/date | Anterior: 100%, 96.5%, 79.7% en población enfocada | NULL | Gestión/SLA | MAESTRO |
| Fechas | Cargos, rechazo, desistimiento, cese/ingreso | API names metadata | datetime/date | datetime2/date | No medida por campo | NULL | Ceses/Administración | MAESTRO condicionado |
| Relación | Kardex | `ID_KARDEX` | lookup | varchar(40) | No medida | NULL | Acceso a activo/documento | RELACION |
| Auditoría | Owner / Created_Time / Modified_Time | verificar en respuesta completa | owner/datetime | varchar(40), datetime2 | No actual | NULL | responsable y sync incremental | PENDIENTE |
| Subform | Llamadas | `LLAMADAS` | subform | tabla hija | No consultado | — | eventos de contacto | DETALLE o EXCLUIDO según necesidad |
| Personal | Documento, nombre, teléfono, domicilio, correo | varios | text | — | Evitar duplicado | — | Datos identificables | EXCLUIDO |
| Encuesta | puntuación/notas | varios | integer/textarea | — | No medida | — | No requerido al catálogo | BAJO DEMANDA |
| Integración | campos Beetrack y fórmulas | varios | formula/picklist/text | — | No medida | — | integración operativa | DERIVADO/BAJO DEMANDA/EXCLUIDO |

### ZohoOrdenesTransferencia

Clave externa única: ID de transfer order de Inventory. Campos de cabecera: número, motivo literal, estado literal, fecha de OT, creación/modificación, origen/destino (IDs y etiquetas), descripción solo si su retención se aprueba, y custom fields tras confirmar metadata. No almacenar el nombre/documento de persona ni firma para conciliación; evitar guardar datos enmascarados como clave.

| Sección | Campo visible | API Name | Tipo Zoho | Tipo SQL propuesto | Completitud | Nulabilidad | Utilidad | Decisión |
|---|---|---|---|---|---|---|---|---|
| Control | ID Transfer Order | API response `transfer_order_id` (validar exacto) | integer/string | varchar(40) | Corte previo IDs no discrepados dentro de extracción | NOT NULL | Upsert | MAESTRO |
| Identificación | Número | API response `transfer_order_number` (validar exacto) | string | nvarchar(100) | Pendiente campo | NULL | Referencia operativa | MAESTRO |
| Operación | Motivo | custom field por validar | texto/picklist | nvarchar(255) | Conteos previos por motivo | NULL | delimita ENTREGA/CAMBIO/RECOJO | MAESTRO |
| Operación | Estado | API response `status` | string | nvarchar(50) | Conteos previos; incluir anuladas | NULL | estado fuente | MAESTRO |
| Tiempo | Fecha | API response `date` | date | date | Pendiente completa | NULL | cronología | MAESTRO |
| Auditoría | Creación/modificación | response fields por validar | datetime | datetime2 | Pendiente | NULL | watermark e incremental | MAESTRO tras validar |
| Rutas | Almacén origen/destino | IDs y nombres a validar | object | varchar(40)+nvarchar(255) | Muestra previa | NULL | dirección de movimiento | RELACION |
| Artículos | SKU, item, cantidad | detalle individual | array/object/decimal | entidad hija, decimal(18,6) | Solo muestra 45 OT | — | rastreo de activos | DETALLE bajo demanda |
| Series | serial numbers | detalle individual | array/string | nvarchar(255) en entidad hija | 83/83 líneas muestreadas con serie | — | identidad unitaria | DETALLE restringido |
| Campos personalizados | motivo, doc, área, diagnóstico, otros | no verificados en payload actual | custom fields | depende metadata | Sin completitud acreditada | NULL | negocio | PENDIENTE |

## 7. Compatibilidad local, transición y sincronización

No se modificó esquema. La auditoría anterior encontró entidades `TrasladoActivos`, `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial`, `CesadoProceso`, `Empleados` y `EmpleadoPeriodos`. En corte SQL 2026-12-03: `TrasladoActivos` 15 filas, 12 con `CesadoID`; de 1,306 candidatas del dashboard, 2 ya existían y ambas tenían expediente asociado. El código `ZohoTrasladoSyncService` vincula solicitudes al cese y mantiene historial/estado; por tanto no reemplazar su semántica ni usarlo como catálogo compartido sin migración empresarial. En la nueva dirección de diseño, mantener flujo Ceses vigente; introducir `ZohoSolicitudes` como catálogo independiente y leerlo para ambos módulos; durante transición hacer comparación por ID remoto y reconciliar conteos; mantener `CesadoID`, historial y referencias existentes inalteradas. Luego cambiar consumidores en fases, con compatibilidad de lectura y rollback, y autorización de esquema por separado.

Los conteos SQL anteriores documentados al 2026-12-02 fueron: Empleados 1,219; EmpleadoPeriodos 0; CesadoProceso 3; y dashboard 1,224 empleados con tipo/número en la consulta de corte 03-12. Son cortes/criterios distintos, no cifras conciliadas. La consulta `TrasladoActivos` anterior fue SELECT. No se dispone aquí de conteos actualizados actuales para cada entidad solicitada; no ejecutar SQL de escritura.

**Sync futura (sin jobs en esta fase):** clave primaria externa por ID Zoho/Inventory; almacenar Created_Time/Modified_Time reales solo tras verificar endpoint. Inventory `last_modified_time` se observó y permite watermark con solape, página/checkpoint, reintentos 429 y reconciliación integral periódica incluyendo VOID. CRM `Last_Activity_Time` no equivale a Modified_Time; validar soporte de `If-Modified-Since` y deleted records. Evitar confiar en Search incompleto; persistir cursor de página de forma reanudable; distinguir corrida parcial; hacer upsert idempotente; detectar desapariciones vía endpoint deleted/trashed o reconciliación de IDs. No crear jobs aún. Reutilizar Motor de Conexiones y adaptador Zoho Inventory específico, no asumir que autenticación genérica `Bearer` vale para Inventory.

## 8. Entidades complementarias, riesgos y propuesta

Entidades que podrían ser estrictamente necesarias tras aprobación: `ZohoSolicitudEstadoHistorial` solo si field tracker es inaccesible/incompleto y se acepta registrar desde la primera sincronización; `ZohoOrdenTransferenciaDetalle` solo si una operación necesita artículo/serie persistidos y se acuerda minimización; tabla de referencia de relación reconciliada solo si se construye función de conciliación. No replicar llamadas, notas, adjuntos, correos, encuestas o datos de persona por defecto.

Riesgos: discrepancia de conteos entre cortes; API metadata omite configuración de perfiles/layouts y fórmulas completas; valor `false` no es ausencia; listas relacionadas pueden tener API especial; field tracker puede no ofrecer historia integral; API Inventory custom field IDs/nombres no quedaron sustentados con payload del corte; columnas personales o libres elevan riesgo y costo; timestamps y fechas necesitan semántica de zona horaria definida. No se recomienda crear SQL hasta conseguir payload metadata íntegro, métricas campo por campo y validación empresarial de clasificación/retención.

**Propuesta final:** aprobar como candidatos conceptuales dos tablas principales con IDs remotos únicos, campos de negocio minimizados, literal de clasificación y estado fuente, fechas y marcas de sincronización. Dejar PII fuera del maestro compartido. Mantener hijos/historial bajo demanda. No ejecutar SQL ni cambiar tablas. Para convertir esta propuesta en esquema, completar primero las cuatro evidencias pendientes: (1) export anonimizado integral de metadatos CRM (incluye `length`, required, formula, lookups y layout), (2) completitud campo×estado×año para universo y cobertura demostrable, (3) metadata + completitud Inventory de cabeceras/custom fields y muestra estratificada documentada, (4) metadata y relaciones verificadas del módulo de personal cesado y related lists.

## Referencias

- `docs/modulos/administracion/descubrimiento-zoho-inventory.md`
- `docs/modulos/administracion/auditoria-trazabilidad-zoho.md`
- `docs/modulos/administracion/auditoria-cuantitativa-zoho.md`
- `docs/modulos/administracion/auditoria-dashboard-trazabilidad-ot.md`
- `docs/historico/ceses-liquidaciones/descubrimiento-zoho.md`
- `tools/Ibr.ZohoDiscovery/Program.cs` y servicio `IZohoAuthService`.

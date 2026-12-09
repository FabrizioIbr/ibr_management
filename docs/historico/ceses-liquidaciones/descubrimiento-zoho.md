# Descubrimiento técnico Zoho CRM — Fase 2

> **Alcance.** Descubrimiento de solo lectura sobre Zoho CRM v8 con las credenciales ya configuradas. **No** se escribió en Zoho ni en BUK, **no** se ejecutaron migraciones, **no** se implementó portal interno/externo, **no** se hizo commit ni despliegue.
>
> **Fecha:** 2026-11-30 · **Herramienta:** `tools/Ibr.ZohoDiscovery` (ampliada solo para descubrimiento: consultas acotadas, metadata completa y búsqueda por documento).
>
> **Clasificación:** `[Confirmado]` verificado contra la API · `[Hipótesis]` inferido, requiere prueba · `[Sin acceso]` scope/permiso faltante · `[Pendiente de validación empresarial]` decisión de negocio.

---

## 1. Resumen ejecutivo

1. **Zoho es Zoho CRM**, API **v8**, data center **`.com`** (US). La autenticación OAuth refresh token funciona: el token se renovó y los endpoints de metadata respondieron. `[Confirmado]`
2. Se listaron **431 módulos**; no se limitó el descubrimiento a `SOLICITUD_FINANZAS`. `[Confirmado]`
3. Existe una **fuente directa de activos por empleado**: el módulo **`Sin_t_tulo3` — “KARDEX DE ACTIVOS TECN”**, con el subformulario **`DETALLE_DE_EQUIPOS`** (activo, identificador/serie, estado, fechas de asignación/desasignación). `[Confirmado]`
4. **`SOLICITUD_FINANZAS`** (“SOLICITUD DE TRASLADO”) contiene la solicitud y su flujo, pero **no** el detalle individual de equipos; el detalle vive en el **Kardex**. `[Confirmado]`
5. La **búsqueda del lado del servidor por documento funciona** con Search API (`criteria=(Name:equals:{DNI})`). Para el empleado de muestra devolvió **7 solicitudes** y **1 Kardex** con **4 equipos**, todos `DESASIGNADO`. `[Confirmado]`
6. **COQL no está disponible** con los scopes actuales: `HTTP 401 OAUTH_SCOPE_MISMATCH`. `[Sin acceso]`
7. **`Modified_Time` no se devuelve** en la lista/búsqueda de `SOLICITUD_FINANZAS` ni de `Sin_t_tulo3` (sí aparece en el subformulario de equipos y en la metadata de otros módulos). La sincronización incremental por `Modified_Time` **no está confirmada**. `[Hipótesis]`
8. **BUK permite consultar y actualizar localmente de forma individual**, pero el servicio actual solo expone operaciones masivas; para “refrescar un empleado” habría que añadir un método que reutilice la lógica existente. No se requiere escribir en BUK. `[Confirmado]` (capacidades) / `[Hipótesis]` (método individual aún no existe).

---

## 2. BUK — viabilidad de consulta individual y actualización local

**No se modificó BUK.** El cliente (`BukApiClient`) solo expone `GET`.

| Necesidad | Mecanismo existente | Viabilidad | Clasificación |
|---|---|---|---|
| Buscar por `EmployeeID` | `GetEmployeeAsync(connectionId, employeeId)` → `GET employees/{id}` | Sí | `[Confirmado]` |
| Buscar por `NumeroDocumento` | `GetEmployeesByDocumentAsync(...)` → `GET employees?document_number=...` | Sí | `[Confirmado]` |
| Importar histórico individual | `SyncHistoryByDocumentsAsync` (job `employees-history`, hasta 500 documentos por corrida) | Sí, acotado por documento | `[Confirmado]` |
| Actualizar estado laboral local | `UpsertEmployeesAsync` dentro de `BukSyncService` | Sí, pero **solo vía sync** (no hay método unitario público) | `[Confirmado]` / requiere método nuevo `[Hipótesis]` |
| Confirmar `FechaCese` | `ApplyCeseAsync` (verifica `status`/`active_until` y aplica cese) | Sí | `[Confirmado]` |
| Gestionar reingresos | `EmpleadoPeriodos` archiva período previo y limpia cese | Sí, pero **solo guarda** `HireDateAnterior` y `FechaCese` | `[Confirmado]` |

**Conclusión BUK:** es viable un “refresh individual” sin escribir en BUK, reutilizando `GetEmployeeAsync`/`GetEmployeesByDocumentAsync` y la lógica de `BukSyncService`. La brecha es de **servicio**: hoy `SyncHistoryByDocumentsAsync` dispara también áreas/cargos y backfill global de detalles; conviene un método `RefreshEmployeeAsync` que reutilice `ApplyEmployeeDetails`/`ApplyCeseAsync` y persista solo el vínculo solicitado. **No implementar todavía.**

**Limitación de reingresos:** `EmpleadoPeriodos` no guarda `CompanyID`, motivo ni identificador de relación laboral. Para preservar el expediente histórico entre reingresos, la fotografía laboral debe vivir en `CesadoProceso` (Fase 3), como ya se propuso en el diagnóstico inicial.

---

## 3. Ejecución del descubrimiento

### 3.1 Credenciales

- `Zoho:ClientId`, `AccountsUrl`, `ApiDomain`, `ApiVersion` desde `src/Ibr.Web/appsettings.json` (no secretos).
- `Zoho:ClientSecret` y `Zoho:RefreshToken` presentes en **User Secrets** del proyecto `Ibr.ZohoDiscovery` (no se imprimieron ni almacenaron).
- No fue necesario configurar nada adicional. `[Confirmado]`

### 3.2 Comandos usados (reproducibles)

```powershell
# 1) Inventario de módulos
dotnet run --project tools/Ibr.ZohoDiscovery -- --modules-only

# 2) Metadata + picklists de un módulo
dotnet run --project tools/Ibr.ZohoDiscovery -- --module SOLICITUD_FINANZAS --fields-only

# 3) Varios módulos en una sola sesión (evita agotar el límite de tokens)
dotnet run --project tools/Ibr.ZohoDiscovery -- --modules "SOLICITUD_FINANZAS,Sin_t_tulo3,EQUIPOS_ASIGNADOS,DETALLE_DE_EQUIPOS,PERSONAL_CESADO_SIN_EQUIP"

# 4) Consulta individual acotada por documento (sin descarga masiva)
dotnet run --project tools/Ibr.ZohoDiscovery -- --modules "Sin_t_tulo3,SOLICITUD_FINANZAS" --samples 0 --max-scan 0 --document "<DNI>"
```

Se añadieron a la herramienta: `--modules`, `--module`, `--fields-only`, `--samples N`, `--max-scan N`, `--document <DNI[,DNI]>`, `--coql`. El escaneo masivo de valores quedó **desactivado por defecto en estas pruebas** (`--max-scan 0`). No se descargaron los 30,000 registros.

### 3.3 Límites observados

- `SOLICITUD_FINANZAS`: **24,509** registros. `Sin_t_tulo3` (Kardex): **4,335** registros. `[Confirmado]`
- Paginación: `page` hasta ~2,000 y luego `page_token`/`next_page_token`. Search API devuelve `info.count` y `more_records`. `[Confirmado]`
- Zoho limita access tokens por refresh token; se agruparon los módulos en una sola ejecución para no excederlo. `[Confirmado]` por diseño del cliente.

---

## 4. Módulos accesibles y módulos relevantes para activos

Se obtuvieron **431 módulos** vía `GET /settings/modules`. Todos los relevantes tienen `api_supported = true`. El identificador interno numérico no vino en `settings/modules` (se muestra `id=0`); la clave operativa es el **API Name**. `[Confirmado]`

### 4.1 Módulos relevantes (evidencia)

| API Name | Nombre visible | Tipo | Rol aparente | Clasificación |
|---|---|---|---|---|
| `SOLICITUD_FINANZAS` | SOLICITUD DE TRASLADO | custom | Solicitudes de asignación/desasignación/cambio | `[Confirmado]` |
| `Sin_t_tulo3` | KARDEX DE ACTIVOS TECN | custom | **Kardex oficial por trabajador con detalle de equipos** | `[Confirmado]` |
| `DETALLE_DE_EQUIPOS` | DETALLE DE EQUIPOS | subform (`LinkingModule30`) | Detalle individual de activos dentro del Kardex | `[Confirmado]` |
| `EQUIPOS_ASIGNADOS` | EQUIPOS ASIGNADOS | subform (`LinkingModule61`) | Equipos con modelo/marca/serie/IMEI | `[Confirmado]` |
| `CONFIRMACION_INVENTARIO` | CONFIRMACION INVENTARIO | custom | Confirmación/validación de inventario | `[Confirmado]` |
| `PERSONAL_CESADO_SIN_EQUIP` | PERSONAL CESADO SIN EQUIP | custom | Control de cesados y fechas de liquidación | `[Confirmado]` |
| `NUMERO_DE_SOLICITUD` | NUMERO DE SOLICITUD | custom | Correlativo de solicitudes | `[Confirmado]` |
| `GESTION_DE_DEVOLUCION_GM` | GESTION DE DEVOLUCION GM | custom | Devolución de equipos GM | `[Hipótesis]` |
| `CONTROLES_DE_ACTIV_ADM` | CONTROLES DE ACTIV. ADM | custom | Control administrativo | `[Hipótesis]` |
| `KARDEX_CICLICO` | KARDEX CICLICO | subform | Movimientos cíclicos de kardex | `[Hipótesis]` |
| `Historial_de_ESTADO_GENERAL` | Historial de ESTADO GENERAL | field_tracker | Historial de cambios de estado de la solicitud | `[Confirmado]` |
| `Products` / `Price_Books` | Productos / Catálogo de precios | default | Catálogo de productos (posible inventario) | `[Hipótesis]` |
| `CONTROL_DE_LINEAS_MOVILES` | CONTROL DE LINEAS MOVILES | custom | Líneas móviles (no equipos) | `[Hipótesis]` |

> **Módulos descartados por nombre/contexto:** `RETIROS` y `Asignacion_Backoficce` pertenecen al negocio crediticio/vehicular, no a activos de TI. `[Confirmado]`

---

## 5. `SOLICITUD_FINANZAS` — campos reales y estados

**104 campos.** Aquí solo los relevantes; los nombres son **API Names exactos** devueltos por `settings/fields`. `[Confirmado]`

| Concepto | API Name | Tipo | Notas |
|---|---|---|---|
| Documento del colaborador | **`Name`** | text | Etiqueta “NRO DOCUMENTO DE IDENTIDAD”. **Es la clave de búsqueda por DNI.** |
| Tipo de documento | `TIPO_DE_DOCUMENTO` | text | Texto libre (no picklist). |
| Nombre | `NOMBRE` / `NOMBRE_Y_APELLIDO_DEL_SOLICITANTE` | text | Dato personal; no usar como clave. |
| Tipo de solicitud | `TIPO_DE_SOLICITUD` | picklist (18) | Flujo macro. |
| Detalle de solicitud | `DETALLE_DE_SOLICITUD` | picklist (11) | **Coincide con la lista de negocio** (asignación en sede/domicilio, cese, cambio…). |
| Subtipo | `SUBTIPO_DE_SOLICITUD` | picklist | `INDIVIDUAL`, `MASIVO`. |
| Tipo de solicitud en sede | `TIPO_DE_SOLICITUD_EN_SEDE` | picklist (5) | |
| Estado general | `ESTADO_GENERAL` | picklist (17) | Estado principal. |
| Estado TI | `ESTADO_TI` | text | Texto libre. |
| Estado de revisión | `ESTADO_DE_REVISION` | picklist (5) | |
| Confirmación TI | `CONFIRMACION_DE_TI` | picklist | `SI`/`NO`. |
| Caso resuelto | `CASO_RESUELTO` | picklist | `SI`/`NO`. |
| Fecha/hora solicitud | `FECHA_Y_HORA_DE_SOLICITUD` | datetime | |
| Fecha estimada | `FECHA_ESTIMADA_DE_ATENCION` | date | |
| Fecha/hora atención | `FECHA_Y_HORA_DE_ATENCION` | datetime | |
| Fecha/hora desistimiento | `FECHA_Y_HORA_DE_DESESTIMIENTO` | datetime | |
| Fecha rechazo | `FECHA_DE_RECHAZO` | datetime | |
| Fecha cargos a TI | `FECHA_CARGOS_ATENDIDOS_ENTREGADOS_A_TI` | datetime | |
| Fecha cargos a Finanzas | `FECHA_CARGOS_ATENDIDOS_ENTREGADOS_FINANZAS` | datetime | |
| Fecha liberación Finanzas | `FECHA_DE_LIBERACION_FINANZAS` | date | |
| Fecha de cese | `FECHA_DE_CESE` | date | |
| Fecha de ingreso | `FECHA_DE_INGRESO` | date | |
| Fecha reporte Remuneraciones | `FECHA_REPORTE_DE_REMUNERACIONES` | date | |
| Fecha envío macro Remuneraciones | `FECHA_DE_ENVIO_DE_MACRO_REMUNERACIONES` | date | |
| Fecha pago liquidación | `FECHA_DE_PAGO_DE_LIQUIDACION` | date | |
| Equipo a entregar/recoger | `EQUIPO_A_ENTREGAR_O_RECOGER` | text | **Resumen en texto** (ej. `HEADSET; MOUSE; LAPTOP`), **no** detalle individual. |
| Kardex relacionado | `ID_KARDEX` | lookup | Enlace al Kardex. |
| Correlativo | `TICKET_DE_SOLICITUD` | lookup | Enlace a `NUMERO_DE_SOLICITUD`. |
| Control de activos | `TICKET_DE_CONTROL_DE_ACT` | lookup | |
| Sede de asignación | `SEDE_DE_ASIGNACION` | picklist | |
| Para ser asignado en | `PARA_SER_ASIGNADO_EN` | picklist | `INSIDE`, `DOMICILIO`. |
| Condición de activo | `CONDICION_DE_ACTIVO` | picklist | `ACTIVO PROPIO`, `RENTING`. |
| Motivo de cambio | `MOTIVO_DE_CAMBIO` | picklist (35) | |
| Cables recogidos | `CABLES_RECOJIDOS` | multiselect | |
| Subformulario | `LLAMADAS` | subform | Llamadas, no equipos. |
| Archivos | `CARGO_DE_CAMBIO_O_RECOJO`, `SUSTENTO_DE_CASO_RESUELTO` | fileupload | |

### 5.1 Valores reales de picklist (evidencia)

**`ESTADO_GENERAL` (17):** `-None-`, `PENDIENTE`, `EN INCIDENCIA`, `EN PROCESO`, `PENDIENTE APROBACION A GERENCIA`, `SOLICITUD DE CARGO`, `APROBADO POR GERENCIA`, `CARGO EMITIDO`, `EN TRASLADO`, `ATENDIDO`, `ENTREGADO CARGO A TI`, `REVISADO POR TI`, `ENTREGADO CARGO A FINANZAS`, `CARGO REGISTRADO`, `RECHAZADO`, `DESISTIDO`, `ATENDIDO INCONCLUSO`.

**`DETALLE_DE_SOLICITUD` (11):** `-None-`, `SOLICITUD DE ASIGNACION`, `SOLICITUD DE ASIGNACION EN SEDE`, `SOLICITUD DE DESASIGNACION`, `SOLICITUD DE DESASIGNACION EN SEDE`, `SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO)`, `SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO) EN SEDE`, `SOLICITUD DE ASIGNACION TEMPORAL`, `SOLICITUD DE DESASIGNACION POR CESE`, `SOLICITUD DE DESASIGNACION POR CESE EN SEDE`, `SOLICITUD DE DESASIGNACION TEMPORAL`.

**`TIPO_DE_SOLICITUD` (18):** incluye `ASIGNACION DE ACTIVOS TECNOLOGICOS`, `ASIGNACION Y DESASIGNACION`, `DESASIGNACION DE ACTIVOS TECNOLOGICOS`, `DELIVERY OTROS`, `ASIGNACION`, `ASIGNACION POR CONTRATACION-INCREMENTO DE ASIGNACION`, `ASIGNACION POR CONTRATACION-REEMPLAZO`, `DESASIGNACION`, `ASIGNACION EN SEDE POR CONTRATACION-NUEVA CAMPAÑA`, `ASIGNACION EN SEDE POR CONTRATACION-INCREMENTO DE ASIGNACION`, `ASIGNACION EN SEDE POR CONTRATACION-REEMPLAZO`, `DESASIGNACION EN SEDE POR CESE O RENUNCIA`, `ASIGNACION Y DESASIGNACION EN SEDE POR CAMBIO DE EQUIPO`, `ASIGNACION EVENTUAL`, `RESERVA POR BACK UP`, `FIRMA DE REPRESENTANTE LEGAL FISICO`, `FIRMA DE REPRESENTANTE LEGAL DIGITAL`.

**`SUBTIPO_DE_SOLICITUD`:** `INDIVIDUAL`, `MASIVO`.
**`TIPO_DE_SOLICITUD_EN_SEDE` (5):** `ASIGNACION EN SEDE DE ACTIVOS TECNOLOGICOS`, `ASIGNACION Y DESASIGNACION EN SEDE POR CAMBIO DE EQUIPO`, `ASIGNACION EVENTUAL`, `DESASIGNACION EN SEDE POR DESUSO`.
**`ESTADO_DE_REVISION` (5):** `CONFORME`, `OBSERVADO`, `CASO RESUELTO - CONFORME`, `CONFORME - CON OTRO CASO OBS`.
**`SEDE_DE_ASIGNACION`:** `SEDE DE SURQUILLO`, `SEDE DE LIMA`, `SEDE DE SANTA ANITA`.
**`PARA_SER_ASIGNADO_EN`:** `INSIDE`, `DOMICILIO`.
**`CONDICION_DE_ACTIVO`:** `ACTIVO PROPIO`, `RENTING`.

> **`SIN CONTABILIZAR` no aparece en ningún picklist de `SOLICITUD_FINANZAS`.** No debe asumirse como estado del módulo. `[Hipótesis]` que proviene del proceso administrativo/Excel o de otro campo no descubierto. `[Pendiente de validación empresarial]`

---

## 6. `Sin_t_tulo3` (KARDEX DE ACTIVOS TECN) — fuente directa de activos

**60 campos**, **4,335 registros**. Es el hallazgo más importante para el objetivo.

| Concepto | API Name | Tipo |
|---|---|---|
| Documento del trabajador | **`Name`** | text (“NRO DOCUMENTO DE IDENTIDAD”) |
| Nombre completo | `NOMBRE_COMPLETO` | text |
| **Detalle de equipos** | **`DETALLE_DE_EQUIPOS`** | **subform (`LinkingModule30`)** |
| Estatus del trabajador | `ESTATUS_DE_TRABAJADOR` | picklist (8) |
| Estatus de atención | `ESTATUS_DE_ATENCION` | picklist (15) |
| Estatus general del trabajador | `ESTATUS_DE_GENERAL_DE_TRABAJADOR` | picklist (3) |
| Validación Finanzas | `VALIDACION_FINANZAS` | picklist (3) |
| Asignado en | `ASIGNADO_EN` | picklist (4) |
| Asignado en sede / domicilio | `ASIGNADO_EN_SEDE`, `ASIGNADO_EN_DOMICILIO` | picklist SI/NO |
| Sede | `SEDE` | picklist |
| Línea / Departamento | `LINEA`, `DEPARTAMENTO` | picklist |
| Detalle de solicitud | `DETALLE_DE_SOLICITUD` | picklist (10) |
| Fecha de cese / ingreso | `FECHA_DE_CESE`, `FECHA_DE_INGRESO` | date |
| Fecha liberación liquidación | `FECHA_DE_LIBERACI_N_DE_LIQUI` | date |
| Fecha recepción de documento | `FECHA_DE_RECEPCI_N_DE_DOCUMENTO` | datetime |
| Solicitud vinculada | `NRO_DOC_EN_SOLICITUD` | lookup |
| Correlativo Kardex | `CORRELATIVO_NUEVA_SOLICITUD` | autonumber |
| Estado TI | `ESTADO_DE_TI` | text |

### 6.1 Subformulario `DETALLE_DE_EQUIPOS` (11 campos)

| Concepto | API Name | Tipo |
|---|---|---|
| Tipo de activo | `ACTIVO_TECNOLOGICO` | picklist (16) |
| Identificador/serie | `IDENTIFICADOR_O_SERIE_DE_ACT` | text |
| Nº de serie interno | `LinkingModule30_Serial_Number` | bigint |
| Estado del activo | `ESTATUS_DE_ACTIVO_TECNOLOGICO` | picklist (5) |
| Fecha asignación | `FECHA_DE_ASIGNACION` | date |
| Fecha desasignación | `FECHA_DESASIGNACION` | date |
| Asignación en | `ASIGNACION_EN` | picklist (4) |
| Observaciones | `OBSERVACIONES` | text |
| Auditoría | `Created_Time`, `Modified_Time`, `id` | datetime/bigint |

**Valores reales:**
- `ACTIVO_TECNOLOGICO` (16): `HEADSET`, `CPU`, `MONITOR`, `MOUSE`, `TECLADO`, `LAPTOP`, `MODEM`, `IMPRESORA`, `CAMARA`, `ADAPTADOR`, `OTROS`, `SOAT`, `FOTOCHECK`, `EQUIPO MOVIL`, `CHIP`.
- `ESTATUS_DE_ACTIVO_TECNOLOGICO`: `ASIGNADO`, `DESASIGNADO`, `ASIGNADO TEMPORAL`, `DESASIGNADO TEMPORAL`.
- `ASIGNACION_EN`: `SEDE LIMA`, `SEDE SURQUILLO`, `HOMEOFFICE`.

### 6.2 Valores del Kardex

- `ESTATUS_DE_TRABAJADOR` (8): `ASIGNACION`, `REASIGNACION`, `DESASIGNACION`, `DESASIGNADO POR CESE`, `CASO ESPECIAL`, `DESISTIDO`, `DESASIGNADO`.
- `ESTATUS_DE_ATENCION` (15): `PENDIENTE`, `DESISTIDO`, `RECHAZADO`, `CARGO SOLICITADO`, `CARGOS EMITIDOS`, `CARGOS REGISTRADO`, `EMISION OBSERVADA`, `OBSERVADO`, `CONFORME - REVISADO POR TI`, `CONFORME - CASO RESUELTO`, `LIBERADO`, `PROCEDER LIBERACION`, `ATENDIDO`, `EN PROCESO`.
- `ESTATUS_DE_GENERAL_DE_TRABAJADOR`: `ACTIVO`, `INACTIVO`.
- `VALIDACION_FINANZAS`: `PENDIENTE LIBERACION`, `LIBERADO`.
- `ASIGNADO_EN`: `INSIDE`, `DOMICILIO`, `INSIDE Y DOMICILIO`.

---

## 7. Otros módulos de activos

| Módulo | Campos clave | Utilidad |
|---|---|---|
| `EQUIPOS_ASIGNADOS` (10 campos, subform) | `MODELO_DE_EQUIPO`, `MARCA`, `A_O`, `IMEI`, `LINEA_DE_CAMBIO`, `FECHA_ASIGNADO`, `ESTADO` (`ASIGNADO`/`BAJA`/`CAMBIO`) | Inventario básico de equipos (posiblemente móviles). No tiene documento; cuelga de un `Parent_Id`. |
| `CONFIRMACION_INVENTARIO` (51 campos) | `ESTADO_DE_RECEPCION`, `INVENTARIO`, `VALIDADOR`, `RESPONSABLE`, `FINANCIERA`, `PROVEEDOR ASIGNADO` | Confirmación de inventario; útil como control, no como asignación por empleado. |
| `PERSONAL_CESADO_SIN_EQUIP` (21 campos) | `NRO_DE_DOCUMENTO`, `TIPO_DE_DOCUMENTO`, `FECHA_DE_CESE`, `FECHA_DE_INGRESO`, `FECHA_DE_LIBERACION`, `FECHA_DE_PAGO_DE_LIQUIDACION`, `FECHA_DE_ENVIO_DE_MACRO_A_FINANZAS` | Lista de control de cesados; **no** lista equipos. |
| `NUMERO_DE_SOLICITUD` (39 campos) | `CODIGO_UNICO`, `NOMBRE_DEL_SOLICITANTE`, `MES_DE_GESTION` | Correlativo de solicitudes. |
| `Historial_de_ESTADO_GENERAL` (field_tracker) | cambios de `ESTADO_GENERAL` | Auditoría de estados. |
| `GESTION_DE_DEVOLUCION_GM`, `CONTROLES_DE_ACTIV_ADM`, `KARDEX_CICLICO` | por revisar | Posibles fuentes complementarias. |

---

## 8. Consultas individuales (resultados anonimizados)

**Muestra:** registro tomado del Excel operativo `data_cese.xlsx` ya presente en el repositorio; DNI enmascarado. **Confirmar autorización formal del empleado de prueba.** `[Pendiente de validación empresarial]`

### 8.1 Búsqueda por documento — `SOLICITUD_FINANZAS`

- Filtro servidor: `GET /crm/v8/SOLICITUD_FINANZAS/search?criteria=(Name:equals:<DNI>)`.
- Resultado: **7 solicitudes** (`info.count = 7`, consistente con la página). `[Confirmado]`
- Tipos observados (anonimizados): asignación por contratación-reemplazo, cambio de equipo, desasignación por cese/renuncia, delivery.
- Estados: `CARGO REGISTRADO`, `RECHAZADO`, `DESISTIDO`, `ATENDIDO`.
- Fechas: solicitud, atención, cese, liberación Finanzas y envío macro disponibles.
- **No** hay subformulario de equipos en la solicitud; solo `EQUIPO_A_ENTREGAR_O_RECOGER` (texto).

### 8.2 Búsqueda por documento — `Sin_t_tulo3` (Kardex)

- Filtro servidor: `criteria=(Name:equals:<DNI>)` → **1 registro**; `NRO_DOC_EN_SOLICITUD` también devolvió el mismo registro.
- Cabecera: `ESTATUS_DE_GENERAL_DE_TRABAJADOR=INACTIVO`, `ESTATUS_DE_ATENCION=CARGO REGISTRADO`, `ESTADO_DE_TI=CONFORME`, `ASIGNADO_EN=DOMICILIO`, `ASIGNADO_EN_DOMICILIO=SI`, `DETALLE_DE_SOLICITUD=SOLICITUD DE DESASIGNACION`.
- **`DETALLE_DE_EQUIPOS`: 4 ítems**, todos `ESTATUS_DE_ACTIVO_TECNOLOGICO=DESASIGNADO`:
  - `HEADSET` — `FECHA_DE_ASIGNACION=2026-05-06`, `FECHA_DESASIGNACION=2026-10-13`
  - `MOUSE` — `2026-05-06` → `2026-10-13`
  - `LAPTOP` — `2026-06-11` → `2026-10-13`
  - `LAPTOP` — `2026-05-06` → `2026-06-11`
- Cada ítem trae `IDENTIFICADOR_O_SERIE_DE_ACT` (identificador único) y `Modified_Time`. `[Confirmado]`

**Conclusión de la muestra:** el Kardex **sí** responde “qué activos tiene/tuvo el empleado”, con estado y fechas. Para este empleado, los 4 equipos están desasignados.

### 8.3 Otros documentos probados

- Un DNI no tuvo registro en `SOLICITUD_FINANZAS` ni en Kardex → **la ausencia de registros no prueba ausencia de activos** (puede ser dato no migrado/manual). `[Confirmado]`
- Otro DNI tuvo 1 solicitud tipo `DELIVERY OTROS` pero **no** Kardex → confirma la limitación. `[Confirmado]`

---

## 9. Capacidades de filtrado

| Capacidad | Resultado | Clasificación |
|---|---|---|
| Search API con `criteria=(Name:equals:<DNI>)` | Funciona y aplica en servidor | `[Confirmado]` |
| Search API con `word=<DNI>` | Funciona; devuelve el mismo conjunto | `[Confirmado]` |
| `info.count` | Devuelve total de coincidencias | `[Confirmado]` |
| Filtros por estado (`criteria` sobre picklist) | No probado, pero es el mismo mecanismo de Search API | `[Hipótesis]` |
| Filtros por fecha (`criteria` sobre date/datetime) | No probado; validar formato y campo | `[Hipótesis]` |
| COQL (`POST /coql`) | **No disponible**: `HTTP 401 OAUTH_SCOPE_MISMATCH` | `[Sin acceso]` |
| Paginación con `page` y `page_token` | Soportada; usada por la herramienta | `[Confirmado]` |
| Selección de campos (`fields`) | Soportada (máx. 50 por request en la práctica) | `[Confirmado]` |
| Subformularios | Se obtienen al pedir el registro por `id` con el campo subform | `[Confirmado]` |
| Registros eliminados | Endpoint disponible; 0 en la ventana consultada | `[Confirmado]` |

---

## 10. Permisos disponibles y faltantes

| Permiso | Estado |
|---|---|
| Lectura de módulos (`settings/modules`) | Disponible. `[Confirmado]` |
| Lectura de campos/picklists (`settings/fields`) | Disponible. `[Confirmado]` |
| Lectura de registros (`GET /{module}`, Search API) | Disponible. `[Confirmado]` |
| Lectura de subformularios por registro | Disponible. `[Confirmado]` |
| COQL | **Faltante** (`OAUTH_SCOPE_MISMATCH`). `[Sin acceso]` |
| API de eliminados | Disponible (respuesta vacía). `[Confirmado]` |
| Escritura | **No se usó ni se solicita.** |

**Permisos faltantes para ampliar:** scope de COQL si se desea consultar por lotes con SQL-like. No es imprescindible: Search API cubre la búsqueda por documento.

---

## 11. ¿Podemos conocer los activos actuales? (A–H)

**A. ¿Existe un módulo que permita identificar directamente los activos asignados a un empleado?**
**Sí.** `Sin_t_tulo3` (KARDEX DE ACTIVOS TECN), con `DETALLE_DE_EQUIPOS` y `ESTATUS_DE_ACTIVO_TECNOLOGICO`. `[Confirmado]`

**B. ¿Cada solicitud contiene equipos individualizados?**
**No directamente.** `SOLICITUD_FINANZAS` solo tiene `EQUIPO_A_ENTREGAR_O_RECOGER` (texto). El detalle individual está en el Kardex. `[Confirmado]`

**C. ¿Los equipos tienen serial, código patrimonial u otro identificador único?**
**Sí.** `IDENTIFICADOR_O_SERIE_DE_ACT` (ej. `AF-...`, `AR-...`) y `LinkingModule30_Serial_Number`. `[Confirmado]` (que existe); si ese identificador es el “código patrimonial” oficial `[Pendiente de validación empresarial]`.

**D. ¿Podemos distinguir equipos entregados de retirados dentro de una solicitud de cambio?**
**Parcialmente.** En el Kardex sí: cada ítem tiene `ESTATUS_DE_ACTIVO_TECNOLOGICO` y fechas de asignación/desasignación. En la solicitud de cambio **no** hay detalle individual; solo el texto de `EQUIPO_A_ENTREGAR_O_RECOGER`. `[Confirmado]` / `[Hipótesis]` para cambios específicos.

**E. ¿Podemos identificar si un equipo fue efectivamente devuelto?**
**Sí, con evidencia del Kardex:** `ESTATUS_DE_ACTIVO_TECNOLOGICO=DESASIGNADO` + `FECHA_DESASIGNACION`. Complementariamente `ESTATUS_DE_ATENCION` (`LIBERADO`, `CARGO REGISTRADO`) y `VALIDACION_FINANZAS` (`LIBERADO`). `[Confirmado]` campos; interpretación de negocio `[Pendiente de validación empresarial]`.

**F. ¿Podemos determinar si Administración liberó al empleado?**
**Candidatos:** `VALIDACION_FINANZAS` (`PENDIENTE LIBERACION`/`LIBERADO`), `ESTATUS_DE_ATENCION` (`LIBERADO`/`PROCEDER LIBERACION`), `FECHA_DE_LIBERACI_N_DE_LIQUI`, `FECHA_DE_RECEPCI_N_DE_DOCUMENTO`. En la muestra: `ESTATUS_DE_ATENCION=CARGO REGISTRADO`, `ESTADO_DE_TI=CONFORME`; no se capturó `VALIDACION_FINANZAS`. `[Hipótesis]` / `[Pendiente de validación empresarial]`

**G. ¿Existe otro módulo/campo que permita saberlo sin reconstruir solicitudes?**
**Sí:** el propio Kardex; además `PERSONAL_CESADO_SIN_EQUIP` (control de cesados), `CONFIRMACION_INVENTARIO` (confirmación de inventario), `Historial_de_ESTADO_GENERAL` (histórico de estados) y `GESTION_DE_DEVOLUCION_GM`. `[Confirmado]` existencia; utilidad exacta `[Pendiente de validación empresarial]`.

**H. Limitaciones reales**
- No todos los empleados tienen registro en Kardex (se verificó un DNI sin Kardex). `[Confirmado]`
- El Kardex puede tener el subformulario vacío o incompleto. `[Hipótesis]`
- `ESTADO_GENERAL` de la solicitud no garantiza devolución efectiva. `[Pendiente de validación empresarial]`
- `SIN CONTABILIZAR` no es un picklist del módulo. `[Confirmado]`
- La ausencia de solicitudes **no** equivale a ausencia de activos. `[Confirmado]`
- `Modified_Time` no está disponible en la lista/búsqueda de los módulos principales. `[Confirmado]`

---

## 12. Sincronización incremental

| Aspecto | Hallazgo | Clasificación |
|---|---|---|
| `Modified_Time` en `SOLICITUD_FINANZAS` | **No aparece** en metadata ni en muestra; la sonda `fields=Modified_Time` no lo devolvió | `[Confirmado]` (no visible) |
| `Modified_Time` en `Sin_t_tulo3` | **No aparece** en cabecera; **sí** en los ítems del subformulario `DETALLE_DE_EQUIPOS` | `[Confirmado]` |
| `Modified_Time` en otros módulos | Presente en `EQUIPOS_ASIGNADOS`, `DETALLE_DE_EQUIPOS`, `PERSONAL_CESADO_SIN_EQUIP`, `RETIROS` | `[Confirmado]` |
| `Last_Activity_Time` | Presente en los módulos principales, pero **no es** fecha de modificación | `[Confirmado]` |
| `If-Modified-Since` | Zoho CRM lo soporta; **no probado en esta cuenta** | `[Hipótesis]` |
| Paginación | `page` + `page_token`; `info.more_records` | `[Confirmado]` |
| Filtros por documento/estado/fecha | Documento confirmado; estado/fecha por validar con `criteria` | `[Confirmado]` / `[Hipótesis]` |
| Registros eliminados | Endpoint disponible | `[Confirmado]` |
| Webhooks | Zoho CRM puede notificar; la infraestructura actual **no tiene endpoint entrante** ni configuración | `[Hipótesis]` |

**Recomendación:** sincronizar **solo empleados con expediente de cese activo** (unos pocos cientos como máximo), consultando por documento. Evita descargar los 24,509 registros y los 4,335 kardex. Para incremental, primero validar `If-Modified-Since` o usar un campo de fecha propio (`Last_Activity_Time`/fechas de atención) con ventana de solape; no confiar en `Modified_Time` mientras no se demuestre.

---

## 13. Recomendación de arquitectura basada en evidencia

### 13.1 Fuentes y responsabilidades

| Dato | Fuente autoritativa | Modo |
|---|---|---|
| Situación laboral | **BUK** | Solo lectura + actualización local vía sync |
| Solicitudes de traslado | **Zoho `SOLICITUD_FINANZAS`** | Solo lectura, búsqueda por `Name` (DNI) |
| Inventario/asignación actual | **Zoho `Sin_t_tulo3` + `DETALLE_DE_EQUIPOS`** | Solo lectura, por `Name` (DNI) |
| Control de cesados | `PERSONAL_CESADO_SIN_EQUIP` | Solo lectura (apoyo) |
| Confirmación de inventario | `CONFIRMACION_INVENTARIO` | Solo lectura (apoyo) |
| Liquidación/pago | Remuneraciones / Finanzas | Dueño del dato |

### 13.2 Estados de verificación de activos (propuestos)

`Sin verificar` → `Con activos` / `Sin activos confirmados` / `Sin evidencia` / `Discrepancia` / `En devolución` → `Liberado`.

Reglas:
- `Sin evidencia` cuando no hay Kardex ni solicitudes. **Nunca** “Sin activos” por defecto.
- `Con activos` cuando el Kardex tiene ítems con `ESTATUS_DE_ACTIVO_TECNOLOGICO=ASIGNADO`.
- `En devolución` cuando hay solicitud de desasignación/cambio activa.
- `Liberado` cuando el Kardex está totalmente `DESASIGNADO` **y** Administración/Finanzas confirma liberación (`VALIDACION_FINANZAS=LIBERADO` o equivalente validado).
- `Discrepancia` cuando la declaración `TieneActivoEmpresa`, las solicitudes y el Kardex no coinciden.
- No condicionar automáticamente el pago de la liquidación a la devolución de activos: es una decisión de negocio. `[Pendiente de validación empresarial]`

### 13.3 Componentes TO BE (sin implementar)

```
Ibr.Application/Ceses/
  ICesadoService, IActivoVerificacionService, IZohoTrasladoReader, IExpedienteQueryService
Ibr.Infrastructure/Ceses/
  CesadoService, ActivoVerificacionService,
  ZohoCrmClient (Search API por Name + lectura de subform),
  ZohoTrasladoSyncService (solo lectura, por documento)
Ibr.Domain/Entities/
  CesadoProceso, TrasladoActivos, TrasladoActivosHistorial, Zoho* (hoy solo SQL)
Ibr.Web/Components/Portals/CesesLiquidaciones/
  Pages + Components
```

### 13.4 Estrategia de integración recomendada

1. **Búsqueda por DNI** (`Name`) en `SOLICITUD_FINANZAS` y `Sin_t_tulo3`.
2. Leer el **Kardex por `id`** para obtener `DETALLE_DE_EQUIPOS` (subformulario).
3. Normalizar cada ítem: `TipoActivo`, `Identificador`, `EstadoActivo`, `FechaAsignacion`, `FechaDesasignacion`, `AsignacionEn`.
4. Persistir en `TrasladoActivos`/`TrasladoActivosHistorial` **solo** para expedientes activos; guardar `ZohoRecordId`, `ZohoModifiedTime` (del ítem/subform) y evidencia.
5. Reintentos y rate limit; nunca escritura.
6. Job programado por cron (motor de integraciones) para expedientes activos; sin webhooks en esta fase.
7. Si se requiere volumen, solicitar scope COQL; mientras tanto, Search API es suficiente.

---

## 14. Clasificación consolidada de hallazgos

### Confirmado
- Zoho CRM v8, `.com`, OAuth refresh funcionando.
- 431 módulos; `SOLICITUD_FINANZAS` = SOLICITUD DE TRASLADO.
- `Sin_t_tulo3` = KARDEX DE ACTIVOS TECN con `DETALLE_DE_EQUIPOS`.
- Campos/picklists reales de solicitud, Kardex y detalle de equipos.
- Búsqueda server-side por `Name` (DNI) y por `word`.
- 24,509 solicitudes y 4,335 kardex.
- COQL no disponible por scope.
- `Modified_Time` no visible en lista/búsqueda principal.
- BUK: solo `GET`; actualización local vía sync; reingresos vía `EmpleadoPeriodos` (parcial).

### Hipótesis
- `SIN CONTABILIZAR` proviene de un proceso administrativo/Excel, no del picklist del módulo.
- Filtros por estado/fecha funcionan con `criteria`.
- `If-Modified-Since` sirve para incremental.
- `GESTION_DE_DEVOLUCION_GM`, `CONTROLES_DE_ACTIV_ADM`, `KARDEX_CICLICO` son fuentes complementarias.
- Webhooks viables con un endpoint entrante nuevo.

### Sin acceso
- COQL (`OAUTH_SCOPE_MISMATCH`).
- Confirmación de que el identificador (`IDENTIFICADOR_O_SERIE_DE_ACT`) sea el código patrimonial oficial.
- Cobertura completa del Kardex para todos los cesados.

### Pendiente de validación empresarial
- Significado exacto de `SIN CONTABILIZAR`.
- Qué campo representa formalmente “liberación de Administración” (`VALIDACION_FINANZAS` vs `ESTATUS_DE_ATENCION`).
- Si la devolución de activos condiciona el pago de la liquidación.
- Autorización formal del empleado de prueba usado (dato tomado del Excel operativo).
- Regla de negocio para `Sin evidencia` vs `Sin activos confirmados`.

---

## Anexo A — Módulos con más señales para activos (para siguiente iteración)

`Sin_t_tulo3` (Kardex), `SOLICITUD_FINANZAS`, `DETALLE_DE_EQUIPOS`, `EQUIPOS_ASIGNADOS`, `CONFIRMACION_INVENTARIO`, `PERSONAL_CESADO_SIN_EQUIP`, `NUMERO_DE_SOLICITUD`, `GESTION_DE_DEVOLUCION_GM`, `CONTROLES_DE_ACTIV_ADM`, `KARDEX_CICLICO`, `Historial_de_ESTADO_GENERAL`, `Products`, `Price_Books`.

## Anexo B — Consultas de reproducción (sin datos personales)

```powershell
# Kardex de un documento (cabecera + subformulario de equipos)
dotnet run --project tools/Ibr.ZohoDiscovery -- --modules "Sin_t_tulo3" --samples 0 --max-scan 0 --document "<DNI>"

# Solicitudes de un documento
dotnet run --project tools/Ibr.ZohoDiscovery -- --modules "SOLICITUD_FINANZAS" --samples 0 --max-scan 0 --document "<DNI>"

# Metadata y picklists del Kardex
dotnet run --project tools/Ibr.ZohoDiscovery -- --module Sin_t_tulo3 --fields-only
```

> No ejecutar con `--max-scan` alto ni sin `--document`: el modo por defecto puede recorrer hasta 30,000 registros.

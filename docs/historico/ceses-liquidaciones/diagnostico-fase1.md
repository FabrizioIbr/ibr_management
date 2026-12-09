# Diagnóstico Fase 1 — Gestión Integral de Ceses y Liquidaciones

> **Alcance de este documento.** Investigación, descubrimiento y diagnóstico técnico. **No** se implementó funcionalidad, **no** se ejecutaron migraciones, **no** se hicieron escrituras en BUK/Zoho, **no** se hizo commit ni despliegue.
>
> **Fecha:** 2026-11-30 · **Rama de trabajo:** estado actual del repositorio (`ibr_management`).
>
> **Clasificación de hallazgos:** `[Confirmado]` verificado en código/esquema · `[Hipótesis]` inferido, requiere prueba · `[Sin acceso]` requiere credenciales/permisos que no están en el repo · `[Pendiente de validación empresarial]` depende de una decisión de negocio.

---

## 0. Resumen ejecutivo

1. **Existe un desfase entre esquema y código.** Las migraciones `56`–`60` ya crean `CesadoProceso`, `TrasladoActivos`, `TrasladoActivosHistorial`, `ZohoSyncEstado`, `ZohoSyncLog`, `PortalExternoAcceso` y `PortalExternoConsultaLog`, **pero no hay entidades EF, servicios, controladores ni componentes Razor que las usen**. `[Confirmado]`
2. **BUK ya está integrado de forma madura y es la fuente real de situación laboral**: sincronización de activos, historial bajo demanda por documento, detección de bajas con umbral + circuit breaker, reingresos vía `EmpleadoPeriodos`, y verificación individual de cese. `[Confirmado]`
3. **No existe una sincronización productiva de Zoho.** Solo hay un cliente OAuth de Zoho CRM y una **herramienta de consola de descubrimiento** (`tools/Ibr.ZohoDiscovery`) de solo lectura. Zoho **no** está registrado en el motor genérico de integraciones (`IntegrationProvider` no incluye `Zoho`). `[Confirmado]`
4. **La fuente de activos candidata es el módulo CRM `SOLICITUD_FINANZAS`** (mapeado lógicamente a `TrasladoActivos`). No hay módulo de inventario configurado. La existencia de un inventario oficial está `[Sin acceso]` hasta ejecutar el descubrimiento con credenciales autorizadas.
5. **El portal externo de seguimiento no existe en código**; solo existe el esquema de acceso (token hash + OTP + expiración + bitácora). El portal interno actual usa Microsoft Entra ID (empleados activos), no es reutilizable tal cual para extrabajadores. `[Confirmado]`
6. **`CesadoProceso` actual no modela relación laboral**: solo `EmployeeID` + `Periodo` (texto). Permite múltiples ceses por empleado desde la migración `59`, pero no preserva `FechaIngreso`, `CompanyID`, `MotivoCese`, identificador de relación laboral ni estado de verificación de activos. `[Confirmado]`
7. **`data_cese.xlsx` es exactamente el Excel operativo actual** y sus columnas coinciden 1:1 con `CesadoProceso`. `[Confirmado]`
8. **Riesgo principal del proyecto:** tratar “no hay solicitudes en Zoho” como “no hay activos”. El propio negocio ya advierte que una solicitud cerrada no garantiza devolución efectiva. La arquitectura debe separar *declaración*, *evidencia* y *verificación*. `[Pendiente de validación empresarial]`

---

## 1. Arquitectura actual encontrada

### 1.1 Capas y host

| Capa | Rol | Evidencia |
|---|---|---|
| `Ibr.Domain` | Entidades POCO | `src/Ibr.Domain/Entities` |
| `Ibr.Application` | Contratos y DTOs por módulo | `src/Ibr.Application/{Auth,Buk,Integrations,Portals,Remuneraciones,Zoho,...}` |
| `Ibr.Infrastructure` | EF Core 10, servicios, integraciones | `src/Ibr.Infrastructure` |
| `Ibr.Api` | Controladores HTTP | `src/Ibr.Api/Controllers` |
| `Ibr.Web` | Host Blazor Server + scheduler + auth | `src/Ibr.Web` |

Host único: UI, API, scheduler y limpieza comparten proceso (`docs/arquitectura/README.md`). El scheduler es `IntegrationSchedulerService` (`src/Ibr.Web/Services/IntegrationSchedulerService.cs`), registrado como hosted service en `src/Ibr.Web/Program.cs`.

### 1.2 Motor de integraciones (genérico)

- `IntegrationConnection`: proveedor, URL base, tipo de auth y **nombre** de la clave del secreto (nunca el valor). `[Confirmado]`
- `IntegrationEndpoint`: `Code` (enlaza con el job en C#), `Path`, `CronExpression`, `TimeZoneId`, `SettingsJson`. `[Confirmado]`
- `IntegrationRun`: bitácora de ejecuciones. `[Confirmado]`
- `IntegrationRunner`: resuelve el job por `Provider` + `Code` y registra la corrida. `[Confirmado]`
- `IntegrationClientFactory`: crea un `HttpClient` por conexión, aplica autenticador y header sensible. `[Confirmado]`
- `IntegrationSchedulerService`: revisa cada minuto los endpoints con cron y los ejecuta en la zona de la fila. `[Confirmado]`

**Proveedores registrados:** `Buk`, `GoogleDrive`, `Gmail`, `Internal`. **`Zoho` no está en `IntegrationProvider`.** `[Confirmado]`

### 1.3 Estado del módulo de ceses

Solo existen scripts SQL. No hay `DbSet<>`, configuración EF, entidad, servicio, endpoint ni página para ceses/traslados. `[Confirmado]`

---

## 2. Archivos y servicios involucrados

### 2.1 Ceses / activos / portal externo (solo esquema)

| Artefacto | Estado |
|---|---|
| `db/migrations/56_2026-11-27_cesados_traslados_portal_externo.sql` | Crea tablas. `[Confirmado]` |
| `db/migrations/57_2026-11-27_cesado_origen_y_desactivacion.sql` | Agrega `Origen`, `SeguimientoActivo`, desactivación. `[Confirmado]` |
| `db/migrations/58_2026-11-27_traslado_ultima_consulta_zoho.sql` | `UltimaConsultaZohoEl`, `UltimaConsultaOk`. `[Confirmado]` |
| `db/migrations/59_2026-11-27_cesado_permite_duplicados.sql` | Quita unicidad de `EmployeeID`. `[Confirmado]` |
| `db/migrations/60_2026-11-27_cesado_liquidacion_1_0.sql` | `Liquidacion` 1/0 y limpia comentarios. `[Confirmado]` |
| `data_cese.xlsx` (raíz) | Excel operativo real. `[Confirmado]` |

### 2.2 BUK (implementado)

`src/Ibr.Infrastructure/Buk/`: `BukApiClient.cs`, `BukDtos.cs`, `BukJobs.cs`, `BukOptions.cs`, `BukSyncService.cs`, `CompanySyncService.cs`, `VacationSyncService.cs`. Contratos en `src/Ibr.Application/Buk/`.

### 2.3 Zoho (solo lectura / descubrimiento)

`src/Ibr.Application/Zoho/ZohoOptions.cs`, `IZohoAuthService.cs`; `src/Ibr.Infrastructure/Zoho/ZohoAuthService.cs`, `ZohoServiceCollectionExtensions.cs`; `tools/Ibr.ZohoDiscovery/Program.cs`. `[Confirmado]`

### 2.4 Portal / auth / correo

`src/Ibr.Application/Portals/*`, `src/Ibr.Infrastructure/Portals/*`, `src/Ibr.Web/Auth/*`, `src/Ibr.Web/Program.cs`; correo en `src/Ibr.Infrastructure/Mail/GraphMailService.cs`. `[Confirmado]`

### 2.5 Remuneraciones (existente, sin ceses)

`src/Ibr.Api/Controllers/RemuneracionesController.cs`, `src/Ibr.Infrastructure/Remuneraciones/*`. No hay conceptos de liquidación de cese. `[Confirmado]`

---

## 3. Capacidades reales de la integración BUK

### 3.1 Cómo se sincronizan hoy los empleados

- Job `employees` (`BukJobs.cs`) llama `IBukSyncService.SyncAsync` → `GET employees/active`. `[Confirmado]`
- Upsert por `EmployeeID` de Buk, filtrado a `Buk:CompanyId` (IBR Perú = 2). No borra: inserta/actualiza. `[Confirmado]`
- Crea `AppUser` solo para activos. `[Confirmado]`
- Job `employees-history`: **exige documentos** y usa `GET employees?document_number=...`; máximo 500 documentos por corrida. `[Confirmado]`

### 3.2 Preguntas concretas

| Pregunta | Respuesta | Clasificación |
|---|---|---|
| ¿El endpoint actual permite buscar inactivos? | `employees/active` no. `GET employees` (historial) sí incluye cesados. | `[Confirmado]` (código); validar volumen real en API `[Hipótesis]` |
| ¿Permite buscar por `EmployeeID`? | Sí: `GET employees/{id}` (`GetEmployeeAsync`). | `[Confirmado]` |
| ¿Permite buscar por DNI? | Sí: `GET employees?document_number=...` (`GetEmployeesByDocumentAsync`). | `[Confirmado]` |
| ¿Permite consultar empleados históricos? | Sí, vía `GET employees` (ruta configurable). | `[Confirmado]` |
| ¿Se puede actualizar individualmente un empleado sin sync general? | **No.** El cliente BUK solo expone `GET`; no hay `PUT/PATCH`. | `[Confirmado]` |
| ¿Cómo se detectan empleados que desaparecen? | `ApplyMissingAsync`: ausentes de `employees/active` → verificación individual `GET employees/{id}`; si BUK confirma cese se aplica; si no, se incrementa `MissingSyncs`. | `[Confirmado]` |
| ¿Qué significa `MissingSyncs`? | Ausencias consecutivas en `employees/active` estando activo localmente. Al llegar a `Buk:MissingSyncsBeforeInactive` (3) se inactiva. | `[Confirmado]` |
| ¿Cómo se actualizan `Status`, `HireDate`, `FechaCese`? | `Status`/`HireDate` en el upsert; `FechaCese`/`MotivoCese` en el backfill de detalle y en `ApplyCeseAsync`. | `[Confirmado]` |
| ¿Cómo se gestionan reingresos? | Si estaba inactivo y llega activo con nueva `HireDate`, se archiva `EmpleadoPeriodos` y se limpia cese. | `[Confirmado]` |
| ¿Impacto de modificar `Status` manualmente? | **No es durable**: el sync lo sobrescribe desde BUK. Un manual “activo” con BUK inactivo será cesado; un manual “inactivo” con BUK activo será reactivado. | `[Confirmado]` |
| ¿Hay historial de relaciones laborales? | Parcial: `EmpleadoPeriodos` solo guarda `HireDateAnterior` y `FechaCese`; no `CompanyID`, motivo ni ID de relación. | `[Confirmado]` |

### 3.3 Salvaguardas existentes

- Circuit breaker: si faltan > `MaxMissingRatio` (5 %) de activos, no aplica bajas no confirmadas. `[Confirmado]`
- Si BUK devuelve 0 activos, omite bajas. `[Confirmado]`
- Reconciliación de vínculos re-creados por persona/documento. `[Confirmado]`

### 3.4 Estrategia recomendada (sin implementar)

- **No** importar todo el histórico masivo. Reutilizar el patrón ya existente: búsqueda bajo demanda por DNI (`employees?document_number`) y, si se requiere historial completo de una persona, `GET employees` filtrado por documento.
- Mantener BUK como **fuente oficial** de situación laboral; el expediente de cese **no** debe alterar `Status` sin confirmación de BUK. Esto ya es coherente con el diseño actual: separar la creación del expediente (Remuneraciones) de la aplicación del cese (sync BUK).

---

## 4. Capacidades reales de la integración Zoho

### 4.1 Producto, versión y data center

| Dato | Valor | Clasificación |
|---|---|---|
| Producto | **Zoho CRM** (no Creator): base `…/crm/{version}`, endpoints `/settings/modules`, `/settings/fields` | `[Confirmado]` |
| Versión API | `v8` | `[Confirmado]` (`ZohoOptions.ApiVersion`) |
| Data center | `.com` (`accounts.zoho.com`, `www.zohoapis.com`) → US | `[Confirmado]` |
| Auth | OAuth 2.0 `refresh_token` → access token en `Authorization: Zoho-oauthtoken` | `[Confirmado]` |
| Renovación | Token en memoria, margen 5 min, candado para no exceder 10 tokens/10 min | `[Confirmado]` |
| Módulo configurado | `TrasladoActivos` → **`SOLICITUD_FINANZAS`** | `[Confirmado]` |

### 4.2 Lo que existe y lo que no

- **Existe:** cliente de autenticación, opciones, y herramienta de consola `Ibr.ZohoDiscovery` que lista módulos, campos, conteo, 5 muestras enmascaradas, valores distintos de estado/tipo de documento y prueba la API de eliminados. `[Confirmado]`
- **No existe:** job/servicio de sincronización de Zoho, entidad `TrasladoActivos`, escritura local, endpoint API, UI. `[Confirmado]`
- **No está integrado al motor genérico:** `IntegrationProvider` no tiene `Zoho`; por tanto hoy no se puede programar por cron como BUK. `[Confirmado]`

### 4.3 Scopes / permisos

- Los scopes **no** están declarados en configuración; el discovery imprime `token.Scope` (lo que Zoho concedió). `[Confirmado]`
- Permisos mínimos necesarios para descubrir: lectura de módulos/campos/registros (`ZohoCRM.settings.modules.READ`, `ZohoCRM.settings.fields.READ`, `ZohoCRM.modules.*.READ`). `[Hipótesis]` basada en la API usada.
- API de eliminados (`/deleted`) puede fallar por scope; el tool lo reporta sin romper. `[Confirmado]` (manejo); resultado real `[Sin acceso]`.

### 4.4 Límites y paginación

- El tool pagina con `page` hasta ~2,000 registros y luego con `page_token` (`next_page_token`). `[Confirmado]`
- Tope de escaneo de la herramienta: 30,000 registros, páginas de 200. `[Confirmado]`
- Zoho CRM limita `fields` (máx. 50 por request en la muestra del tool) y aplica rate limits por minuto/día según licencia. `[Hipótesis]` (documentación Zoho), validar con API real.
- Filtros del lado del servidor: la API CRM soporta `criteria`/`search`; **el tool actual no los usa**, descarga y filtra en cliente para valores distintos. `[Confirmado]` (tool); capacidad real de `criteria` por campo `[Pendiente de validación]`.

### 4.5 Cómo cerrar el descubrimiento Zoho (cuando haya credenciales autorizadas)

```powershell
dotnet run --project tools/Ibr.ZohoDiscovery
```

Con `Zoho:ClientId`, `Zoho:ClientSecret` y `Zoho:RefreshToken` en User Secrets del tool. Salida esperada: módulos, campos, picklists, estados/tipos reales, conteo y muestra enmascarada. **No ejecutado en esta fase** (`[Sin acceso]`).

---

## 5. Aplicaciones, módulos, formularios y reportes accesibles

| Fuente | Accesible por API | Estado |
|---|---|---|
| Zoho CRM módulo `SOLICITUD_FINANZAS` | Sí, con scope de lectura | `[Confirmado]` configuración; contenido `[Sin acceso]` |
| Resto de módulos CRM (inventario, activos, equipos) | Desconocido hasta ejecutar `/settings/modules` | `[Sin acceso]` |
| Reportes CRM | Posible vía API de reportes, no implementado | `[Hipótesis]` |
| Inventario oficial | No configurado | `[Sin acceso]` |

**Campos ya evidenciados en el código de descubrimiento:** `TIPO_DE_DOCUMENTO` y `ESTADO_TI` (nombres API usados para no enmascarar y para detectar estado/tipo de documento). `[Confirmado]` su existencia esperada; valores reales `[Sin acceso]`.

---

## 6. Scopes disponibles y permisos faltantes

| Necesidad | Scope probable | Estado |
|---|---|---|
| Listar módulos/campos | `ZohoCRM.settings.modules.READ`, `ZohoCRM.settings.fields.READ` | `[Hipótesis]` / `[Sin acceso]` |
| Leer registros del módulo | `ZohoCRM.modules.SOLICITUD_FINANZAS.READ` (o `ZohoCRM.modules.*.READ`) | `[Hipótesis]` / `[Sin acceso]` |
| Leer inventario/otros módulos | scopes de cada módulo | `[Sin acceso]` |
| Leer eliminados | scope adicional de reciclaje | `[Hipótesis]` |

**Permisos faltantes:** no verificables sin ejecutar el descubrimiento. No se debe solicitar escritura: el alcance funcional es solo lectura.

---

## 7. Fuentes potenciales de inventario y activos

| Fuente potencial | Evidencia | Estado |
|---|---|---|
| Módulo `SOLICITUD_FINANZAS` | Configurado como `TrasladoActivos` | `[Confirmado]` |
| Subformularios/detalles de equipos dentro de la solicitud | El tool contempla tipo `subform`, pero no hay salida | `[Hipótesis]` |
| Módulo de inventario separado | No configurado | `[Sin acceso]` |
| Reporte de asignaciones vigentes | No configurado | `[Sin acceso]` |

**Recomendación:** antes de reconstruir el historial de movimientos, ejecutar el descubrimiento y priorizar una **fuente oficial de inventario** (“qué tiene asignado hoy este empleado”). Si no existe, la única vía es derivarlo del historial de solicitudes, con las salvedades de la sección 9.

---

## 8. Campos disponibles en cada fuente

### 8.1 `CesadoProceso` (esquema actual, migraciones 56–60)

`CesadoProcesoID`, `EmployeeID` (FK), `Periodo`, `Liquidacion` (1/0), `NetoLbs`, `ComentariosRemuneraciones`, `FechaEnvioListaFinanzas`, `AdministracionPunto`, `FechaLiberacionAdmin`, `MacrosEnviadasFinanzas`, `FechaPago`, `EnviadoPorPlataforma`, `TieneActivoEmpresa`, `TieneDescuentoEquipo`, `ActualizadoEl`, `ActualizadoPor`, `Origen` (`Auto`/`Excel`), `SeguimientoActivo`, `DesactivadoPor`, `DesactivadoEl`, `MotivoDesactivacion`. `[Confirmado]`

### 8.2 `TrasladoActivos` (esquema actual)

`TrasladoID`, `ZohoRecordId` (único), `Ticket`, `NroSolicitud`, `Correlativo`, `TipoSolicitud`, `DetalleSolicitud`, `FechaHoraSolicitud`, `FechaEstimadaAtencion`, datos del solicitante (`SolicitanteNombre`, `SolicitanteCorreo`), documento (`TipoDocumento`, `NumeroDocumento`), `NombreCompleto`, `Campania`, `UnidadNegocio`, `Telefono`, `ContactoEmergencia`, `Distrito`, `Direccion`, `Referencias`, `EstadoGeneral`, `EstadoFecha`, `ZohoModifiedTime`, `CesadoID` (FK a `CesadoProcesoID`), `CreadoEl`, `ActualizadoEl`, `UltimaConsultaZohoEl`, `UltimaConsultaOk`. `[Confirmado]`

> No hay campos de detalle de equipos ni identificadores individuales de activos en el esquema actual. Si Zoho los tiene en subformularios, habría que modelarlos (no en esta fase).

### 8.3 `TrasladoActivosHistorial`

`HistorialID`, `TrasladoID` (FK), `Estado`, `FechaEstado`, `OrigenFecha`, `MensajePublico`, `EsPublico`, `MensajeEditado`, `DetectadoEl`. `[Confirmado]` (esquema). Esto ya contempla la separación interno/público solicitada.

### 8.4 `data_cese.xlsx` (operación actual)

Columnas: `EMPRESA`, `N DOC`, `TIPO DOC`, `TRABAJADOR`, `TIPO PLLA`, `DEPARTAMENTO`, `FECHA DE INGRESO`, `FECHA_CESE`, `PERIODO`, `LIQUIDACIÓN`, `DIRECCION`, `DISTRITO`, `CELULAR`, `COMENTARIOS DE REMUNERACIONES`, `ENVÍO LISTA DE CESADOS A FINANZAS`, `Administración`, `FECHA LIBERACION ADMINISTRACIÓN`, `MACROS ENVIADAS A FINANZAS`, `FECHA DE PAGO`, `ENVIADO POR LA PLATAFORMA`, `NETO LBS`, `TIENE ACTIVO DE LA EMPRESA`, `TIENE DESCUENTO POR EQUIPO`. `[Confirmado]`

---

## 9. Estados reales de las solicitudes

- **Tipos de solicitud** (8) y el valor `SIN CONTABILIZAR` provienen del negocio, no del repositorio. `[Pendiente de validación empresarial]`
- **Estados reales, estados terminales, fechas, entrega/recepción y detalle de equipos:** solo se conocen ejecutando el descubrimiento. `[Sin acceso]`
- **`SIN CONTABILIZAR`:** hipótesis = solicitud registrada pero aún no contabilizada/afectada en el proceso administrativo. `[Hipótesis]` — confirmar con Administración.
- **Advertencia de negocio:** una solicitud “completada” **no** implica devolución efectiva de todos los equipos. La arquitectura no debe inferir liberación total desde el estado de la solicitud. `[Pendiente de validación empresarial]`

---

## 10. ¿Se puede determinar qué activos tiene hoy un empleado?

- **Con la integración actual:** no de forma demostrada. Falta ejecutar el descubrimiento y saber si existe un reporte/módulo de asignaciones vigentes. `[Hipótesis]` / `[Sin acceso]`
- **Si solo existen solicitudes:** se puede reconstruir un “haber” y “deber” de equipos por movimientos, pero con riesgo de: solicitudes incompletas, cambios que entregan y retiran equipos mezclados, y estados no terminales. No debe tratarse como inventario oficial. `[Hipótesis]`
- **Regla propuesta:** distinguir cuatro evidencias: (a) declaración `TieneActivoEmpresa`, (b) solicitudes Zoho, (c) confirmación de Administración, (d) verificación efectiva. La ausencia de solicitudes = **“sin evidencia”**, no “sin activos”. `[Pendiente de validación empresarial]`

---

## 11. Estrategia de asociación con empleados y relaciones laborales

- **Clave de persona:** `DocumentType + DocumentNumber` normalizados (BUK y Zoho comparten DNI). `PersonID` de BUK ayuda, pero Zoho probablemente solo tiene documento. `[Hipótesis]`
- **Clave de vínculo laboral:** `EmployeeID` de BUK es el identificador de relación. BUK puede re-crear vínculos en reingresos; el sistema ya reconcilia por persona/documento y archiva `EmpleadoPeriodos`. `[Confirmado]`
- **Asociación solicitud → expediente:** `TrasladoActivos.CesadoID` ya apunta a `CesadoProcesoID`; permite **varias solicitudes por expediente**. `[Confirmado]` (esquema)
- **Brecha:** `CesadoProceso` no guarda `FechaIngreso`, `CompanyID`, `MotivoCese` ni ID de relación. Para preservar expedientes entre reingresos hay dos opciones:
  - **A (recomendada):** conservar la fotografía laboral en `CesadoProceso` (campos nuevos) y enlazar opcionalmente a `EmpleadoPeriodos`.
  - **B:** ampliar `EmpleadoPeriodos` con `CompanyID`, motivo y clave de relación.
  
  No modificar esquema en esta fase. `[Pendiente de validación empresarial]`

---

## 12. Evaluación del modelo `CesadoProceso`

| Aspecto | Estado actual | Observación |
|---|---|---|
| Múltiples ceses por empleado | Sí (mig. 59) | Correcto para reingresos. |
| Fotografía laboral | No | Solo `Periodo` texto; no `FechaIngreso`/`CompanyID`/`MotivoCese`. |
| Identificador de relación | No | Depende de `EmployeeID` mutable/re-creado. |
| Verificación BUK | No | No hay estado de verificación ni huella de la respuesta. |
| Estado de verificación de activos | No | No existe; `TieneActivoEmpresa` es declarativo. |
| Auditoría | Parcial | `ActualizadoEl/Por`, `Origen`, desactivación. Falta historial de cambios. |
| Prevención de duplicados | Parcial | Índice no único por `EmployeeID`; sin llave por relación+fecha. |
| Relación con Zoho | Sí (esquema) | `TrasladoActivos.CesadoID` → `CesadoProcesoID`; 1:N. |
| Evidencia histórica entre reingresos | Débil | No hay snapshot del vínculo al momento del cese. |

**Conclusión:** `CesadoProceso` sirve como expediente administrativo, pero **no** como registro histórico de relación laboral. Se recomienda una fotografía inmutable por expediente. `[Pendiente de validación empresarial]`

---

## 13. Riesgos y limitaciones

1. **Falso “sin activos”** por ausencia de solicitudes. `[Riesgo alto]`
2. **Modificar `Status` manualmente** se revierte en el siguiente sync; no usar como fuente de cese. `[Confirmado]`
3. **Importar histórico masivo de BUK** (miles de cesados) degrada rendimiento y mezcla vínculos; usar bajo demanda. `[Confirmado]` (diseño actual ya lo evita)
4. **Zoho sin contrato de datos estable**: campos/estados pueden cambiar; requiere metadata y validación. `[Hipótesis]`
5. **Una solicitud “completada” no equivale a devolución**; no bloquear pago de liquidación automáticamente. `[Pendiente de validación empresarial]`
6. **Portal externo**: no exponer por DNI ni ID secuencial; el esquema ya prevé token hash + OTP, pero **no hay código ni revocación explícita**. `[Confirmado]`
7. **Scheduler de una sola instancia** (documentado): escalar exige lock o job externo. `[Confirmado]`
8. **Datos personales** en Excel y raíz del repo (`data_cese.xlsx`, `employees.json`): riesgo de exposición; no versionar. `[Confirmado]`

---

## 14. Propuesta de arquitectura TO BE

### 14.1 Principios

- **BUK** = fuente oficial de situación laboral (solo lectura para este módulo).
- **Zoho / Administración** = fuente de activos y movimientos (solo lectura).
- **Remuneraciones** = dueño del expediente y datos de liquidación.
- **Finanzas** = registra/confirma pago.
- **Plataforma** = seguimiento, evidencia y auditoría.
- La **ausencia de evidencia** es un estado propio; nunca “sin activos” por defecto.

### 14.2 Componentes propuestos

```
Portals/CesesLiquidaciones/
  Pages: CesesDashboard, CesadoExpediente, VerificacionActivos, Liquidaciones, PortalExternoAdmin
  Components: ExpedienteHeader, ActivosTimeline, EvidenciaActivos, MensajePublicoEditor
Application/Ceses/
  ICesadoService, IActivoVerificacionService, IExpedienteQueryService, IPortalExternoService
Infrastructure/Ceses/
  CesadoService, ActivoVerificacionService, ZohoTrasladoSyncService, PortalExternoService
Domain/Entities: CesadoProceso, TrasladoActivos, TrasladoActivosHistorial, Zoho* (hoy solo SQL)
Integration: ZohoTrasladosJob (Provider=Zoho, Code=traslados) + conexión/endpoint Zoho
```

### 14.3 Estados de verificación de activos

`Sin verificar` → `Con activos` / `Sin activos confirmados` / `Sin evidencia` / `Discrepancia` / `En devolución` → `Liberado`. La transición exige evidencia (solicitud + confirmación/administración), no solo estado de Zoho. `[Pendiente de validación empresarial]`

### 14.4 Portal externo

- Reutilizar el **esquema** `PortalExternoAcceso` (token hash, OTP con salt, expiración, intentos, correo enmascarado, IP) y `PortalExternoConsultaLog`.
- Construir servicio nuevo (no reutilizar Entra ID, que es para empleados activos).
- Agregar revocación explícita y rotación de token; el esquema actual no tiene `RevocadoEl`.
- Separar vista pública (solo `EsPublico=1` de `TrasladoActivosHistorial` + `MensajePublico`) de la vista interna.

### 14.5 Separación de responsabilidades (RACI técnico)

| Dato | Fuente autoritativa | Quién escribe |
|---|---|---|
| Situación laboral (`Status`, `HireDate`, `FechaCese`) | BUK | Solo sync BUK |
| Expediente de cese y liquidación | Remuneraciones | Servicio con `EnsureCanWriteAsync` |
| Activos y movimientos | Zoho / Administración | Sync de solo lectura; verificación manual |
| Pago | Finanzas | Registro/confirmación con auditoría |
| Evidencia pública | Plataforma | Servicio con reglas de exposición |

---

## 15. Roadmap por fases

| Fase | Objetivo | Entregables | Bloqueadores |
|---|---|---|---|
| **0. Descubrimiento** | Cerrar incógnitas Zoho | Ejecutar `Ibr.ZohoDiscovery`; informe de módulos/campos/estados; validar tipos de solicitud y `SIN CONTABILIZAR` | Credenciales y permisos `[Sin acceso]` |
| **1. Expediente interno** | Digitalizar el Excel | Entidades/config EF de `CesadoProceso`; importación/validación; búsqueda por DNI; vínculo con BUK bajo demanda | Validación de reglas de negocio |
| **2. Verificación de activos** | Evidencia Zoho | Sync de solo lectura `SOLICITUD_FINANZAS`; historial público/interno; estados de verificación | Resultado de Fase 0 |
| **3. Portal externo** | Autoservicio del extrabajador | Token + OTP + auditoría; vista pública filtrada | Definición de identidad y correo personal |
| **4. Liquidación y finanzas** | Seguimiento de pago | Estados de liquidación, confirmación de Finanzas, indicadores | Reglas legales/empresariales |

**No implementar** hasta cerrar Fase 0 y validar las reglas de negocio de las secciones 9, 10, 12 y 13.

---

## Anexo A — Evidencia de brecha esquema/código

- `IbrDbContext` no declara `CesadoProceso`, `TrasladoActivos`, `TrasladoActivosHistorial`, `ZohoSyncEstado`, `ZohoSyncLog`, `PortalExternoAcceso` ni `PortalExternoConsultaLog`. `[Confirmado]`
- Búsqueda en `src/` de `Cesado|Traslado|ZohoSync|PortalExterno` solo devuelve la clave `Zoho:Modules:TrasladoActivos` y mensajes de log de BUK. `[Confirmado]`
- `IntegrationProvider` no contiene `Zoho`. `[Confirmado]`

## Anexo B — Consultas de prueba individual (procedimiento, no ejecutado)

1. Normalizar DNI (solo dígitos, sin ceros a la izquierda adicionales salvo que el documento los tenga).
2. BUK: `GET employees?document_number={dni}` para obtener el/los vínculos.
3. Zoho: `GET /crm/v8/SOLICITUD_FINANZAS?criteria=(TIPO_DE_DOCUMENTO:equals:DNI)and(NumeroDocumento:equals:{dni})` — **validar nombres reales de campos** con metadata antes de usar `criteria`.
4. Verificar paginación (`page`→`page_token`) y que no se omitan registros.
5. Contrastar con una fuente de inventario si existe.
6. Registrar el resultado con datos anonimizados.

> No ejecutado: requiere credenciales autorizadas y un empleado de prueba aprobado. `[Sin acceso]`

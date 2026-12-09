# Modelo de datos definitivo — Gestión Integral de Ceses y Liquidaciones

> **Estado:** propuesta para aprobación. **No ejecutado.** Los scripts están en `db/migrations/70–74` y el backfill opcional en `db/operaciones/ceses_backfill_expediente_clave.sql`. No se implementaron interfaces ni servicios productivos. No se hizo commit ni despliegue.
>
> **Fuentes:** `docs/historico/ceses-liquidaciones/diagnostico-fase1.md` y `docs/historico/ceses-liquidaciones/descubrimiento-zoho.md`. Los API Names son los reales devueltos por Zoho CRM v8.
>
> **Reglas aplicadas:** BD intacta (nombres reales en español), fechas de negocio `DATE`, auditoría `DATETIME2` en UTC, escrituras con guard, suplantación solo lectura, sin exponer expedientes por DNI/ID secuencial.

---

## 1. Modelo entidad-relación definitivo

```mermaid
erDiagram
    Empleados ||--o{ EmpleadoPeriodos : "historial de vínculos"
    Empleados ||--o{ CesadoProceso : "expedientes"
    Empleados ||--o{ ZohoKardex : "resuelve (nullable)"

    CesadoProceso ||--o{ TrasladoActivos : "solicitudes"
    CesadoProceso ||--o{ CesadoProcesoActivos : "evidencia de activos"
    CesadoProceso ||--o{ CesadoProcesoHistorial : "bitácora"
    CesadoProceso ||--o{ PortalExternoAcceso : "accesos externos"
    CesadoProceso ||--o{ PortalExternoConsultaLog : "auditoría"
    CesadoProceso ||--o| EmpleadoPeriodos : "cierra periodo"

    ZohoKardex ||--o{ ZohoKardexDetalle : "equipos"
    ZohoKardex ||--o{ ZohoKardexHistorial : "eventos"
    ZohoKardexDetalle ||--o{ ZohoKardexHistorial : "eventos del ítem"
    ZohoKardex ||--o{ TrasladoActivos : "referencia"

    ZohoKardexDetalle ||--o{ CesadoProcesoActivos : "evidencia"
    TrasladoActivos ||--o{ CesadoProcesoActivos : "evidencia"

    PortalExternoAcceso ||--o{ PortalExternoConsultaLog : "consultas"
```

### 1.1 Relaciones y cardinalidad

| Relación | Cardinalidad | Regla |
|---|---|---|
| `Empleados` → `EmpleadoPeriodos` | 1:N | Un empleado puede tener varios periodos cerrados por reingresos. |
| `Empleados` → `CesadoProceso` | 1:N | Varios expedientes históricos por reingreso. |
| `EmpleadoPeriodos` → `CesadoProceso` | 1:0..1 | Un periodo cerrado puede enlazar a su expediente. `UNIQUE` filtrado. |
| `CesadoProceso` → `TrasladoActivos` | 1:N | Varias solicitudes Zoho por expediente (`TrasladoActivos.CesadoID`). |
| `ZohoKardex` → `ZohoKardexDetalle` | 1:N | Varios equipos por Kardex. |
| `ZohoKardex` → `ZohoKardexHistorial` | 1:N | Eventos de cabecera y de ítems. |
| `ZohoKardexDetalle` → `ZohoKardexHistorial` | 1:N | Eventos por equipo (reasignación, devolución). |
| `ZohoKardex` → `TrasladoActivos` | 1:N | Una solicitud puede referenciar un Kardex (`ID_KARDEX`). |
| `CesadoProceso` → `CesadoProcesoActivos` | 1:N | Evidencia de cada activo del expediente (snapshot). |
| `CesadoProceso` → `CesadoProcesoHistorial` | 1:N | Bitácora inmutable del expediente. |
| `PortalExternoAcceso` → `PortalExternoConsultaLog` | 1:N | Cada consulta externa queda auditada. |

> **Múltiples Kardex por documento:** `ZohoKardex.DocumentNumber` **no** es único. La unicidad es `ZohoRecordId`. Un mismo DNI puede tener varios registros Kardex a lo largo del tiempo.
>
> **Múltiples equipos por Kardex:** `ZohoKardexDetalle` se identifica por `(ZohoKardexID, ZohoDetalleRecordId)`, nunca por serial ni por DNI.
>
> **Múltiples solicitudes por expediente:** `TrasladoActivos.CesadoID` ya lo permite; no se crea una tabla puente innecesaria.

---

## 2. Diccionario completo de datos

### 2.1 `CesadoProceso` (existente + columnas nuevas)

Se conservan todas las columnas actuales (`CesadoProcesoID`, `EmployeeID`, `Periodo`, `Liquidacion`, `NetoLbs`, `ComentariosRemuneraciones`, `FechaEnvioListaFinanzas`, `AdministracionPunto`, `FechaLiberacionAdmin`, `MacrosEnviadasFinanzas`, `FechaPago`, `EnviadoPorPlataforma`, `TieneActivoEmpresa`, `TieneDescuentoEquipo`, `ActualizadoEl`, `ActualizadoPor`, `Origen`, `SeguimientoActivo`, `DesactivadoPor`, `DesactivadoEl`, `MotivoDesactivacion`).

| Columna nueva | Tipo | Nulo | Restricción | Origen / significado |
|---|---|:--:|---|---|
| `FechaIngreso` | `DATE` | Sí | — | BUK `active_since` / Excel “FECHA DE INGRESO”. Fotografía del vínculo. |
| `FechaCese` | `DATE` | Sí | — | BUK `active_until` / Excel “FECHA_CESE”. Fotografía del vínculo. |
| `CompanyID` | `INT` | Sí | FK `Companies` | BUK `current_job.company_id` / Excel “EMPRESA”. Empresa del vínculo. |
| `VinculoLaboralId` | `NVARCHAR(80)` | Sí | índice | Clave legible del vínculo: `BUK:{EmployeeID}:{FechaIngreso}`. Evita depender solo de `EmployeeID`. |
| `MotivoCese` | `NVARCHAR(100)` | Sí | — | BUK `termination_reason` / Excel. |
| `ExpedienteClave` | `CHAR(64)` | Sí | único filtrado | SHA-256 de `EmployeeID|FechaIngreso|FechaCese|CompanyID`. |
| `DatosOrigenJson` | `NVARCHAR(MAX)` | Sí | — | Fila original del Excel/JSON importado (evidencia). |
| `HashOrigen` | `CHAR(64)` | Sí | — | Hash del origen para idempotencia. |
| `EstadoGeneral` | `NVARCHAR(30)` | No | CHECK | `Abierto`, `EnVerificacion`, `Verificado`, `Observado`, `Cerrado`, `Anulado`. |
| `EstadoVerificacionBUK` | `NVARCHAR(30)` | No | CHECK | `Sin verificar`, `Confirmado`, `Discrepancia`, `No encontrado`. |
| `EstadoVerificacionActivos` | `NVARCHAR(30)` | No | CHECK | `Sin verificar`, `Con activos`, `Sin activos confirmados`, `Sin evidencia`, `En devolucion`, `Discrepancia`, `Liberado`. |
| `TieneActivoVerificado` | `BIT` | Sí | — | Resultado de la verificación efectiva (distinto de `TieneActivoEmpresa`, que es declarativo). |
| `FechaVerificacionBUK` | `DATETIME2` | Sí | — | Última verificación BUK. |
| `FechaVerificacionActivos` | `DATETIME2` | Sí | — | Última verificación de activos. |
| `VerificadoBUKPor` | `NVARCHAR(150)` | Sí | — | Usuario/proceso que verificó BUK. |
| `VerificadoActivosPor` | `NVARCHAR(150)` | Sí | — | Usuario/proceso que verificó activos. |
| `ObservacionVerificacion` | `NVARCHAR(1000)` | Sí | — | Nota interna de la verificación. |
| `CreadoEl` | `DATETIME2` | No | DEFAULT `SYSUTCDATETIME()` | Auditoría UTC. |
| `CreadoPor` | `NVARCHAR(150)` | Sí | — | Actor que creó el expediente. |
| `RowVersion` | `ROWVERSION` | No | — | Concurrencia optimista. |

### 2.2 `EmpleadoPeriodos` (existente + columnas nuevas)

Se conservan `PeriodoID`, `EmployeeID`, `HireDateAnterior`, `FechaCese`.

| Columna nueva | Tipo | Nulo | Restricción | Significado |
|---|---|:--:|---|---|
| `CompanyID` | `INT` | Sí | FK `Companies` | Empresa del periodo cerrado. |
| `CesadoProcesoID` | `INT` | Sí | FK + único filtrado | Expediente que cierra el periodo. |
| `VinculoLaboralId` | `NVARCHAR(80)` | Sí | — | Misma clave de vínculo que `CesadoProceso`. |
| `MotivoCese` | `NVARCHAR(100)` | Sí | — | Motivo del cierre del periodo. |
| `CreadoEl` | `DATETIME2` | No | DEFAULT | Auditoría UTC. |

### 2.3 `TrasladoActivos` (existente + columnas nuevas)

Se conservan todas las columnas actuales. Las ya existentes se mapean a Zoho así:

| Columna existente | API Name Zoho |
|---|---|
| `Ticket` | `TICKET` / `TICKET_DE_SOLICITUD` |
| `NroSolicitud` | `NRO_SOLICITUD` |
| `Correlativo` | `CORRELATIVO` |
| `TipoSolicitud` | `TIPO_DE_SOLICITUD` |
| `DetalleSolicitud` | `DETALLE_DE_SOLICITUD` |
| `FechaHoraSolicitud` | `FECHA_Y_HORA_DE_SOLICITUD` |
| `FechaEstimadaAtencion` | `FECHA_ESTIMADA_DE_ATENCION` |
| `SolicitanteNombre` | `NOMBRE_Y_APELLIDO_DEL_SOLICITANTE` |
| `SolicitanteCorreo` | `Email` (Zoho) |
| `TipoDocumento` | `TIPO_DE_DOCUMENTO` |
| `NumeroDocumento` | `Name` (NRO DOCUMENTO DE IDENTIDAD) |
| `NombreCompleto` | `NOMBRE` |
| `Campania` | `CAMPA_A` |
| `UnidadNegocio` | `UNIDAD_DE_NEGOCIO` |
| `Telefono` | `NUMERO_DE_CONTACTO1` |
| `ContactoEmergencia` | `NUMERO_DE_CONTACTO_EMERGENCIA` |
| `Distrito` | `DISTRITO2` |
| `Direccion` | `DIRECCION` |
| `Referencias` | `REFERENCIAS` |
| `EstadoGeneral` | `ESTADO_GENERAL` |
| `ZohoModifiedTime` | `Modified_Time` (no devuelto actualmente) |
| `CesadoID` | Enlace local a `CesadoProceso`. |

| Columna nueva | Tipo | Nulo | Origen (API Name) |
|---|---|:--:|---|
| `SubtipoSolicitud` | `NVARCHAR(30)` | Sí | `SUBTIPO_DE_SOLICITUD` |
| `TipoSolicitudSede` | `NVARCHAR(80)` | Sí | `TIPO_DE_SOLICITUD_EN_SEDE` |
| `EstadoRevision` | `NVARCHAR(40)` | Sí | `ESTADO_DE_REVISION` |
| `EstadoTI` | `NVARCHAR(40)` | Sí | `ESTADO_TI` |
| `ConfirmacionTI` | `NVARCHAR(10)` | Sí | `CONFIRMACION_DE_TI` |
| `CasoResuelto` | `NVARCHAR(10)` | Sí | `CASO_RESUELTO` |
| `MotivoCambio` | `NVARCHAR(150)` | Sí | `MOTIVO_DE_CAMBIO` |
| `MotivoDesestimiento` | `NVARCHAR(300)` | Sí | `MOTIVO_DE_DESESTIMIENTO` |
| `SedeAsignacion` | `NVARCHAR(50)` | Sí | `SEDE_DE_ASIGNACION` |
| `ParaSerAsignadoEn` | `NVARCHAR(20)` | Sí | `PARA_SER_ASIGNADO_EN` |
| `CondicionActivo` | `NVARCHAR(20)` | Sí | `CONDICION_DE_ACTIVO` |
| `EquipoAEntregarORecoger` | `NVARCHAR(500)` | Sí | `EQUIPO_A_ENTREGAR_O_RECOGER` (texto, no detalle) |
| `OrigenTraslado` | `NVARCHAR(150)` | Sí | `ORIGEN_DE_TRASLADO` |
| `DestinoTraslado` | `NVARCHAR(150)` | Sí | `DESTINO_DE_TRASLADO` |
| `BienATrasladar` | `NVARCHAR(150)` | Sí | `BIEN_A_TRASLADAR` |
| `Cantidad` | `INT` | Sí | `CANTIDAD` |
| `ZohoKardexRecordId` | `NVARCHAR(40)` | Sí | `ID_KARDEX` (lookup) |
| `ZohoKardexID` | `INT` | Sí | FK local a `ZohoKardex` (resuelto) |
| `ZohoNumeroSolicitudRecordId` | `NVARCHAR(40)` | Sí | `TICKET_DE_SOLICITUD` (lookup) |
| `ZohoControlActivoRecordId` | `NVARCHAR(40)` | Sí | `TICKET_DE_CONTROL_DE_ACT` |
| `FechaHoraAtencion` | `DATETIME2` | Sí | `FECHA_Y_HORA_DE_ATENCION` |
| `FechaHoraDesestimiento` | `DATETIME2` | Sí | `FECHA_Y_HORA_DE_DESESTIMIENTO` |
| `FechaRechazo` | `DATETIME2` | Sí | `FECHA_DE_RECHAZO` |
| `FechaCargosATI` | `DATETIME2` | Sí | `FECHA_CARGOS_ATENDIDOS_ENTREGADOS_A_TI` |
| `FechaCargosAFinanzas` | `DATETIME2` | Sí | `FECHA_CARGOS_ATENDIDOS_ENTREGADOS_FINANZAS` |
| `FechaLiberacionFinanzas` | `DATE` | Sí | `FECHA_DE_LIBERACION_FINANZAS` |
| `FechaCese` | `DATE` | Sí | `FECHA_DE_CESE` |
| `FechaIngreso` | `DATE` | Sí | `FECHA_DE_INGRESO` |
| `FechaReporteRemuneraciones` | `DATE` | Sí | `FECHA_REPORTE_DE_REMUNERACIONES` |
| `FechaEnvioMacroRemuneraciones` | `DATE` | Sí | `FECHA_DE_ENVIO_DE_MACRO_REMUNERACIONES` |
| `FechaPagoLiquidacion` | `DATE` | Sí | `FECHA_DE_PAGO_DE_LIQUIDACION` |
| `FechaVerificacionInventario` | `DATETIME2` | Sí | `FECHA_VERIFICACION_INVENTARIO` |
| `FechaInicialVerificacionKardex` | `DATETIME2` | Sí | `FECHA_INICIAL_DE_VERIFICACION_KARDEX` |
| `VerificacionInicialKardex` | `BIT` | Sí | `VERIFICACION_INICIAL_DE_KARDEX_DE_TRASLADO` |
| `VerificacionInventario` | `BIT` | Sí | `VERIFICACION_DEL_INVENTARIO` |
| `CoordinacionColaborador` | `BIT` | Sí | `COORDINACION_CON_COLABORADOR_EL_TRASLADO` |
| `ZohoLastActivityTime` | `DATETIME2` | Sí | `Last_Activity_Time` (cursor alternativo) |
| `HashOrigen` | `CHAR(64)` | Sí | Hash de idempotencia. |

### 2.4 `ZohoKardex` (nueva)

| Columna | Tipo | Nulo | Restricción | Origen (API Name) |
|---|---|:--:|---|---|
| `ZohoKardexID` | `INT IDENTITY` | No | PK | Surrogate local. |
| `ZohoRecordId` | `NVARCHAR(40)` | No | Único | `id` del Kardex. |
| `DocumentType` | `NVARCHAR(10)` | Sí | — | `TIPO_DE_DOCUMENTO` (si viniera; el Kardex usa `Name`). |
| `DocumentNumber` | `NVARCHAR(20)` | No | Índice | `Name` (“NRO DOCUMENTO DE IDENTIDAD”). |
| `EmployeeID` | `INT` | Sí | FK `Empleados` | Vínculo local resuelto (best-effort). |
| `NombreCompleto` | `NVARCHAR(200)` | Sí | — | `NOMBRE_COMPLETO`. |
| `EstatusTrabajador` | `NVARCHAR(40)` | Sí | — | `ESTATUS_DE_TRABAJADOR`. |
| `EstatusAtencion` | `NVARCHAR(40)` | Sí | — | `ESTATUS_DE_ATENCION`. |
| `EstatusGeneralTrabajador` | `NVARCHAR(20)` | Sí | CHECK | `ESTATUS_DE_GENERAL_DE_TRABAJADOR`. |
| `ValidacionFinanzas` | `NVARCHAR(30)` | Sí | CHECK | `VALIDACION_FINANZAS`. |
| `AsignadoEn` | `NVARCHAR(30)` | Sí | — | `ASIGNADO_EN`. |
| `AsignadoEnSede` | `BIT` | Sí | — | `ASIGNADO_EN_SEDE`. |
| `AsignadoEnDomicilio` | `BIT` | Sí | — | `ASIGNADO_EN_DOMICILIO`. |
| `Sede` | `NVARCHAR(50)` | Sí | — | `SEDE`. |
| `Linea` | `NVARCHAR(50)` | Sí | — | `LINEA`. |
| `Departamento` | `NVARCHAR(100)` | Sí | — | `DEPARTAMENTO`. |
| `DetalleSolicitud` | `NVARCHAR(80)` | Sí | — | `DETALLE_DE_SOLICITUD`. |
| `EstadoTI` | `NVARCHAR(40)` | Sí | — | `ESTADO_DE_TI`. |
| `FechaIngreso` | `DATE` | Sí | — | `FECHA_DE_INGRESO`. |
| `FechaCese` | `DATE` | Sí | — | `FECHA_DE_CESE`. |
| `FechaLiberacionLiquidacion` | `DATE` | Sí | — | `FECHA_DE_LIBERACI_N_DE_LIQUI`. |
| `FechaRecepcionDocumento` | `DATETIME2` | Sí | — | `FECHA_DE_RECEPCI_N_DE_DOCUMENTO`. |
| `FechaRegistro` | `DATETIME2` | Sí | — | `FECHA_Y_HORA_DE_REGISTRO`. |
| `FechaNuevaSolicitud` | `DATETIME2` | Sí | — | `FECHA_Y_HORA_NUEVA_SOLICITUD`. |
| `Correlativo` | `NVARCHAR(50)` | Sí | — | `CORRELATIVO_NUEVA_SOLICITUD`. |
| `SolicitudReferencia` | `NVARCHAR(50)` | Sí | — | `SOLICITUD_A_FINANZAS`. |
| `ValorActivoSoles` | `DECIMAL(18,2)` | Sí | — | `VALOR_DE_ACTIVO_EN_SOLES`. |
| `ZohoLastActivityTime` | `DATETIME2` | Sí | — | `Last_Activity_Time`. |
| `UltimaConsultaZohoEl` | `DATETIME2` | Sí | — | Control de sync. |
| `UltimaConsultaOk` | `BIT` | Sí | — | Control de sync. |
| `HashOrigen` | `CHAR(64)` | Sí | — | Idempotencia. |
| `CreadoEl` | `DATETIME2` | No | DEFAULT | Auditoría UTC. |
| `ActualizadoEl` | `DATETIME2` | Sí | — | Auditoría UTC. |

### 2.5 `ZohoKardexDetalle` (nueva)

| Columna | Tipo | Nulo | Restricción | Origen (API Name) |
|---|---|:--:|---|---|
| `ZohoKardexDetalleID` | `BIGINT IDENTITY` | No | PK | Surrogate local. |
| `ZohoKardexID` | `INT` | No | FK | Cabecera. |
| `ZohoDetalleRecordId` | `NVARCHAR(40)` | No | Único por Kardex | `id` del ítem de subformulario. |
| `TipoActivo` | `NVARCHAR(40)` | No | — | `ACTIVO_TECNOLOGICO`. |
| `IdentificadorActivo` | `NVARCHAR(100)` | Sí | Índice | `IDENTIFICADOR_O_SERIE_DE_ACT`. |
| `NumeroSerie` | `NVARCHAR(50)` | Sí | — | `LinkingModule30_Serial_Number`. |
| `EstatusActivo` | `NVARCHAR(30)` | No | CHECK | `ESTATUS_DE_ACTIVO_TECNOLOGICO`. |
| `FechaAsignacion` | `DATE` | Sí | — | `FECHA_DE_ASIGNACION`. |
| `FechaDesasignacion` | `DATE` | Sí | — | `FECHA_DESASIGNACION`. |
| `AsignacionEn` | `NVARCHAR(30)` | Sí | — | `ASIGNACION_EN`. |
| `Observaciones` | `NVARCHAR(500)` | Sí | — | `OBSERVACIONES`. |
| `CreatedTime` | `DATETIME2` | Sí | — | `Created_Time` del ítem. |
| `ModifiedTime` | `DATETIME2` | Sí | — | `Modified_Time` del ítem. |
| `HashOrigen` | `CHAR(64)` | Sí | — | Idempotencia. |
| `CreadoEl` | `DATETIME2` | No | DEFAULT | Auditoría UTC. |
| `ActualizadoEl` | `DATETIME2` | Sí | — | Auditoría UTC. |

### 2.6 `ZohoKardexHistorial` (nueva)

| Columna | Tipo | Nulo | Restricción | Significado |
|---|---|:--:|---|---|
| `ZohoKardexHistorialID` | `BIGINT IDENTITY` | No | PK | Surrogate local. |
| `ZohoKardexID` | `INT` | No | FK | Kardex afectado. |
| `ZohoKardexDetalleID` | `BIGINT` | Sí | FK | Ítem afectado (null = cabecera). |
| `EventoClave` | `CHAR(64)` | No | Único | Hash determinista del evento. |
| `TipoEvento` | `NVARCHAR(30)` | No | — | `Alta`, `CambioEstado`, `Reasignacion`, `Devolucion`, `Liberacion`, `Baja`, `Actualizacion`. |
| `Campo` | `NVARCHAR(80)` | Sí | — | Campo que cambió. |
| `ValorAnterior` | `NVARCHAR(400)` | Sí | — | Valor previo. |
| `ValorNuevo` | `NVARCHAR(400)` | Sí | — | Valor nuevo. |
| `FechaEvento` | `DATETIME2` | No | — | Fecha del evento. |
| `OrigenFecha` | `NVARCHAR(15)` | No | — | `Zoho` o `Local`. |
| `MensajePublico` | `NVARCHAR(400)` | Sí | — | Texto apto para el portal externo. |
| `EsPublico` | `BIT` | No | DEFAULT 0 | Autoriza mostrar el evento al extrabajador. |
| `MensajeEditado` | `BIT` | No | DEFAULT 0 | El mensaje público fue ajustado manualmente. |
| `DetectadoEl` | `DATETIME2` | No | DEFAULT | Cuándo lo detectó la plataforma. |

### 2.7 `CesadoProcesoActivos` (nueva)

| Columna | Tipo | Nulo | Restricción | Significado |
|---|---|:--:|---|---|
| `CesadoProcesoActivoID` | `BIGINT IDENTITY` | No | PK | Surrogate local. **No se usa DNI/serial/EmployeeID como clave.** |
| `CesadoProcesoID` | `INT` | No | FK | Expediente. |
| `ZohoKardexID` | `INT` | Sí | FK | Kardex de origen. |
| `ZohoKardexDetalleID` | `BIGINT` | Sí | FK + único filtrado | Ítem de equipo de origen. |
| `TrasladoID` | `INT` | Sí | FK | Solicitud relacionada. |
| `EvidenciaClave` | `CHAR(64)` | No | Único | Hash determinista de la evidencia. |
| `TipoActivo` | `NVARCHAR(40)` | No | — | **Snapshot** del tipo de activo. |
| `IdentificadorActivo` | `NVARCHAR(100)` | Sí | Índice | **Snapshot** del identificador/serie. |
| `NumeroSerie` | `NVARCHAR(50)` | Sí | — | **Snapshot** del Nro. de serie. |
| `EstadoActivo` | `NVARCHAR(30)` | No | CHECK | **Snapshot** del estado al vincular. |
| `FechaAsignacion` | `DATE` | Sí | — | **Snapshot** de la fecha de asignación. |
| `FechaDesasignacion` | `DATE` | Sí | — | **Snapshot** de la fecha de desasignación. |
| `OrigenEvidencia` | `NVARCHAR(20)` | No | CHECK | `Kardex`, `Solicitud`, `Manual`, `Excel`. |
| `EstadoVerificacion` | `NVARCHAR(30)` | No | CHECK | Estado de verificación del activo en el expediente. |
| `RequiereDevolucion` | `BIT` | Sí | — | Decisión de negocio. |
| `ObservacionInterna` | `NVARCHAR(500)` | Sí | — | Nota interna. |
| `MensajePublico` | `NVARCHAR(400)` | Sí | — | Texto público. |
| `EsPublico` | `BIT` | No | DEFAULT 0 | Autoriza mostrar al extrabajador. |
| `CreadoEl` | `DATETIME2` | No | DEFAULT | Auditoría UTC. |
| `CreadoPor` | `NVARCHAR(150)` | Sí | — | Actor. |
| `ActualizadoEl` | `DATETIME2` | Sí | — | Auditoría UTC. |
| `ActualizadoPor` | `NVARCHAR(150)` | Sí | — | Actor. |

> **Evaluación solicitada:** **sí** conviene almacenar la fotografía (`TipoActivo`, `IdentificadorActivo`, `NumeroSerie`, `EstadoActivo`, fechas). Si Zoho corrige/reasigna el ítem, el expediente histórico conserva la evidencia con la que se tomó la decisión. No se duplica el Kardex completo: solo el snapshot mínimo del activo vinculado.

### 2.8 `CesadoProcesoHistorial` (nueva)

| Columna | Tipo | Nulo | Restricción | Significado |
|---|---|:--:|---|---|
| `CesadoProcesoHistorialID` | `BIGINT IDENTITY` | No | PK | Surrogate local. |
| `CesadoProcesoID` | `INT` | No | FK | Expediente. |
| `EventoClave` | `CHAR(64)` | No | Único | Hash determinista. |
| `TipoEvento` | `NVARCHAR(30)` | No | — | `Creacion`, `Actualizacion`, `CambioEstado`, `VerificacionBUK`, `VerificacionActivos`, `Reasignacion`, `Devolucion`, `Liberacion`, `Reingreso`, `Pago`, `Desactivacion`, `Importacion`. |
| `Campo` | `NVARCHAR(80)` | Sí | — | Campo afectado. |
| `ValorAnterior` | `NVARCHAR(1000)` | Sí | — | Valor previo. |
| `ValorNuevo` | `NVARCHAR(1000)` | Sí | — | Valor nuevo. |
| `EstadoAnterior` | `NVARCHAR(30)` | Sí | — | Estado previo. |
| `EstadoNuevo` | `NVARCHAR(30)` | Sí | — | Estado nuevo. |
| `Motivo` | `NVARCHAR(300)` | Sí | — | Motivo del cambio. |
| `Origen` | `NVARCHAR(20)` | No | CHECK | `Manual`, `BUK`, `Zoho`, `Sistema`, `Excel`. |
| `Usuario` | `NVARCHAR(150)` | Sí | — | Actor. |
| `FechaEvento` | `DATETIME2` | No | DEFAULT | Fecha del evento. |
| `MensajePublico` | `NVARCHAR(400)` | Sí | — | Texto público. |
| `EsPublico` | `BIT` | No | DEFAULT 0 | Autoriza mostrar al extrabajador. |

### 2.9 `ZohoSyncEstado` / `ZohoSyncLog` (existentes + columnas nuevas)

| Tabla | Columna nueva | Tipo | Nulo | Significado |
|---|---|---|:--:|---|
| `ZohoSyncEstado` | `CursorCampo` | `NVARCHAR(40)` | Sí | Campo usado como cursor (`If-Modified-Since`, `Last_Activity_Time`, etc.). |
| `ZohoSyncEstado` | `CursorValor` | `DATETIME2` | Sí | Valor del cursor. |
| `ZohoSyncEstado` | `UltimoError` | `NVARCHAR(1000)` | Sí | Último error de sync. |
| `ZohoSyncLog` | `Documento` | `NVARCHAR(20)` | Sí | Documento sincronizado (sync por expediente). |
| `ZohoSyncLog` | `CursorCampo` | `NVARCHAR(40)` | Sí | Campo de cursor usado. |

### 2.10 `PortalExternoAcceso` / `PortalExternoConsultaLog` (existentes + columnas nuevas)

| Tabla | Columna nueva | Tipo | Nulo | Significado |
|---|---|---|:--:|---|
| `PortalExternoAcceso` | `CesadoProcesoID` | `INT` | Sí | Expediente al que da acceso (FK). |
| `PortalExternoAcceso` | `Estado` | `NVARCHAR(20)` | No | `Pendiente`, `Verificado`, `Expirado`, `Revocado`, `Consumido`. |
| `PortalExternoAcceso` | `RevocadoEl` | `DATETIME2` | Sí | Fecha de revocación. |
| `PortalExternoAcceso` | `RevocadoPor` | `NVARCHAR(150)` | Sí | Actor. |
| `PortalExternoAcceso` | `MotivoRevocacion` | `NVARCHAR(300)` | Sí | Motivo. |
| `PortalExternoAcceso` | `UltimoAccesoEl` | `DATETIME2` | Sí | Último uso del token. |
| `PortalExternoAcceso` | `ConsumidoEl` | `DATETIME2` | Sí | Token de un solo uso consumido. |
| `PortalExternoConsultaLog` | `AccesoID` | `BIGINT` | Sí | Acceso usado (FK). |
| `PortalExternoConsultaLog` | `CesadoProcesoID` | `INT` | Sí | Expediente consultado (FK). |
| `PortalExternoConsultaLog` | `Ruta` | `NVARCHAR(200)` | Sí | Página/endpoint consultado. |

---

## 3. Claves primarias y foráneas

### 3.1 Primarias

| Tabla | PK | Tipo |
|---|---|---|
| `Empleados` | `EmployeeID` | `INT` |
| `EmpleadoPeriodos` | `PeriodoID` | `INT` |
| `CesadoProceso` | `CesadoProcesoID` | `INT` |
| `TrasladoActivos` | `TrasladoID` | `INT` |
| `TrasladoActivosHistorial` | `HistorialID` | `BIGINT` |
| `ZohoSyncEstado` | `Modulo` | `NVARCHAR(80)` |
| `ZohoSyncLog` | `SyncID` | `BIGINT` |
| `PortalExternoAcceso` | `AccesoID` | `BIGINT` |
| `PortalExternoConsultaLog` | `ConsultaID` | `BIGINT` |
| `ZohoKardex` | `ZohoKardexID` | `INT` |
| `ZohoKardexDetalle` | `ZohoKardexDetalleID` | `BIGINT` |
| `ZohoKardexHistorial` | `ZohoKardexHistorialID` | `BIGINT` |
| `CesadoProcesoActivos` | `CesadoProcesoActivoID` | `BIGINT` |
| `CesadoProcesoHistorial` | `CesadoProcesoHistorialID` | `BIGINT` |

### 3.2 Foráneas nuevas

| FK | Origen | Destino | Acción |
|---|---|---|---|
| `FK_CesadoProceso_Company` | `CesadoProceso.CompanyID` | `Companies.CompanyID` | NO ACTION |
| `FK_EmpleadoPeriodos_CesadoProceso` | `EmpleadoPeriodos.CesadoProcesoID` | `CesadoProceso.CesadoProcesoID` | NO ACTION |
| `FK_ZohoKardex_Empleado` | `ZohoKardex.EmployeeID` | `Empleados.EmployeeID` | NO ACTION |
| `FK_ZohoKardexDetalle_Kardex` | `ZohoKardexDetalle.ZohoKardexID` | `ZohoKardex.ZohoKardexID` | NO ACTION |
| `FK_ZohoKardexHistorial_Kardex` | `ZohoKardexHistorial.ZohoKardexID` | `ZohoKardex.ZohoKardexID` | NO ACTION |
| `FK_ZohoKardexHistorial_Detalle` | `ZohoKardexHistorial.ZohoKardexDetalleID` | `ZohoKardexDetalle.ZohoKardexDetalleID` | NO ACTION |
| `FK_TrasladoActivos_ZohoKardex` | `TrasladoActivos.ZohoKardexID` | `ZohoKardex.ZohoKardexID` | NO ACTION |
| `FK_CesadoProcesoActivos_Cesado` | `CesadoProcesoActivos.CesadoProcesoID` | `CesadoProceso.CesadoProcesoID` | NO ACTION |
| `FK_CesadoProcesoActivos_Kardex` | `CesadoProcesoActivos.ZohoKardexID` | `ZohoKardex.ZohoKardexID` | NO ACTION |
| `FK_CesadoProcesoActivos_KardexDetalle` | `CesadoProcesoActivos.ZohoKardexDetalleID` | `ZohoKardexDetalle.ZohoKardexDetalleID` | NO ACTION |
| `FK_CesadoProcesoActivos_Traslado` | `CesadoProcesoActivos.TrasladoID` | `TrasladoActivos.TrasladoID` | NO ACTION |
| `FK_CesadoProcesoHistorial_Cesado` | `CesadoProcesoHistorial.CesadoProcesoID` | `CesadoProceso.CesadoProcesoID` | NO ACTION |
| `FK_PortalExternoAcceso_CesadoProceso` | `PortalExternoAcceso.CesadoProcesoID` | `CesadoProceso.CesadoProcesoID` | NO ACTION |
| `FK_PortalExternoConsultaLog_Acceso` | `PortalExternoConsultaLog.AccesoID` | `PortalExternoAcceso.AccesoID` | NO ACTION |
| `FK_PortalExternoConsultaLog_Cesado` | `PortalExternoConsultaLog.CesadoProcesoID` | `CesadoProceso.CesadoProcesoID` | NO ACTION |

> **Sin cascadas:** se preserva el histórico. Las eliminaciones físicas se evitan; se usa desactivación/estado. La app controla la integridad lógica.
>
> **FK a `Companies`:** el script 70 crea `FK_CesadoProceso_Company` **solo si** `dbo.Companies` existe en el entorno destino. Si no existe, la columna queda sin FK y el script imprime el aviso; no falla.

---

## 4. Restricciones únicas

| Índice único | Tabla | Columnas | Filtro |
|---|---|---|---|
| `UX_CesadoProceso_Expediente` | `CesadoProceso` | `ExpedienteClave` | `WHERE ExpedienteClave IS NOT NULL` |
| `UX_EmpleadoPeriodos_CesadoProceso` | `EmpleadoPeriodos` | `CesadoProcesoID` | `WHERE CesadoProcesoID IS NOT NULL` |
| `UX_ZohoKardex_Record` | `ZohoKardex` | `ZohoRecordId` | — |
| `UX_ZohoKardexDetalle_Record` | `ZohoKardexDetalle` | `ZohoKardexID, ZohoDetalleRecordId` | — |
| `UX_ZohoKardexHistorial_Evento` | `ZohoKardexHistorial` | `EventoClave` | — |
| `UX_CesadoProcesoActivos_Evidencia` | `CesadoProcesoActivos` | `EvidenciaClave` | — |
| `UX_CesadoProcesoActivos_Detalle` | `CesadoProcesoActivos` | `CesadoProcesoID, ZohoKardexDetalleID` | `WHERE ZohoKardexDetalleID IS NOT NULL` |
| `UX_CesadoProcesoHistorial_Evento` | `CesadoProcesoHistorial` | `EventoClave` | — |

**Existentes que se conservan:** `UX_TrasladoActivos_Zoho` (`ZohoRecordId`), `UX_TrasladoHist` (`TrasladoID, Estado, FechaEstado`), `UX_PortalAcceso_Token` (`TokenHash`).

---

## 5. Índices

### 5.1 Nuevos

| Índice | Tabla | Columnas |
|---|---|---|
| `IX_CesadoProceso_Empleado_Fechas` | `CesadoProceso` | `EmployeeID, FechaIngreso, FechaCese` |
| `IX_CesadoProceso_Estado` | `CesadoProceso` | `EstadoGeneral, EstadoVerificacionActivos, SeguimientoActivo` |
| `IX_CesadoProceso_Vinculo` | `CesadoProceso` | `VinculoLaboralId` |
| `IX_CesadoProceso_Company` | `CesadoProceso` | `CompanyID` |
| `IX_EmpleadoPeriodos_Empleado_Fechas` | `EmpleadoPeriodos` | `EmployeeID, FechaCese` |
| `IX_ZohoKardex_Documento` | `ZohoKardex` | `DocumentType, DocumentNumber` |
| `IX_ZohoKardex_Empleado` | `ZohoKardex` | `EmployeeID` |
| `IX_ZohoKardex_Fechas` | `ZohoKardex` | `FechaCese, FechaIngreso` |
| `IX_ZohoKardexDetalle_Identificador` | `ZohoKardexDetalle` | `IdentificadorActivo` |
| `IX_ZohoKardexDetalle_Estado` | `ZohoKardexDetalle` | `EstatusActivo, FechaDesasignacion` |
| `IX_ZohoKardexDetalle_Fechas` | `ZohoKardexDetalle` | `FechaAsignacion, FechaDesasignacion` |
| `IX_ZohoKardexHistorial_Kardex_Fecha` | `ZohoKardexHistorial` | `ZohoKardexID, FechaEvento DESC` |
| `IX_ZohoKardexHistorial_Detalle` | `ZohoKardexHistorial` | `ZohoKardexDetalleID` |
| `IX_ZohoKardexHistorial_Publico` | `ZohoKardexHistorial` | `EsPublico, FechaEvento DESC` |
| `IX_CesadoProcesoActivos_Cesado_Estado` | `CesadoProcesoActivos` | `CesadoProcesoID, EstadoVerificacion` |
| `IX_CesadoProcesoActivos_Identificador` | `CesadoProcesoActivos` | `IdentificadorActivo` |
| `IX_CesadoProcesoActivos_Traslado` | `CesadoProcesoActivos` | `TrasladoID` |
| `IX_CesadoProcesoHistorial_Cesado_Fecha` | `CesadoProcesoHistorial` | `CesadoProcesoID, FechaEvento DESC` |
| `IX_CesadoProcesoHistorial_Publico` | `CesadoProcesoHistorial` | `EsPublico, FechaEvento DESC` |
| `IX_TrasladoActivos_Cesado` | `TrasladoActivos` | `CesadoID` |
| `IX_TrasladoActivos_Solicitud` | `TrasladoActivos` | `FechaHoraSolicitud DESC` |
| `IX_TrasladoActivos_Estado` | `TrasladoActivos` | `EstadoGeneral, EstadoFecha DESC` |
| `IX_TrasladoActivos_Kardex` | `TrasladoActivos` | `ZohoKardexID` |
| `IX_PortalExternoAcceso_Empleado` | `PortalExternoAcceso` | `EmployeeID, Portal, Estado` |
| `IX_PortalExternoAcceso_Cesado` | `PortalExternoAcceso` | `CesadoProcesoID` |
| `IX_PortalExternoAcceso_Expira` | `PortalExternoAcceso` | `Estado, ExpiraEl` |
| `IX_PortalExternoConsultaLog_Acceso` | `PortalExternoConsultaLog` | `AccesoID, FechaHora DESC` |
| `IX_PortalExternoConsultaLog_Cesado` | `PortalExternoConsultaLog` | `CesadoProcesoID, FechaHora DESC` |
| `IX_ZohoSyncLog_Modulo_Documento` | `ZohoSyncLog` | `Modulo, Documento, IniciadoEl DESC` |

### 5.2 Criterio

- Búsquedas por expediente y documento: `CesadoProceso(EmployeeID, fechas)`, `ZohoKardex(DocumentType, DocumentNumber)`, `TrasladoActivos(TipoDocumento, NumeroDocumento)` (ya existente).
- Verificación de activos: `ZohoKardexDetalle(IdentificadorActivo)` y `CesadoProcesoActivos(IdentificadorActivo)`.
- Portal: `PortalExternoAcceso(Estado, ExpiraEl)` y bitácoras por acceso/expediente.
- No se indexan columnas de texto libre de baja selectividad.

---

## 6. Estados y catálogos

| Catálogo | Valores | Dónde |
|---|---|---|
| Estado del expediente | `Abierto`, `EnVerificacion`, `Verificado`, `Observado`, `Cerrado`, `Anulado` | `CesadoProceso.EstadoGeneral` (CHECK) |
| Verificación BUK | `Sin verificar`, `Confirmado`, `Discrepancia`, `No encontrado` | `CesadoProceso.EstadoVerificacionBUK` (CHECK) |
| Verificación de activos | `Sin verificar`, `Con activos`, `Sin activos confirmados`, `Sin evidencia`, `En devolucion`, `Discrepancia`, `Liberado` | `CesadoProceso.EstadoVerificacionActivos` y `CesadoProcesoActivos.EstadoVerificacion` (CHECK) |
| Estado del activo | `ASIGNADO`, `DESASIGNADO`, `ASIGNADO TEMPORAL`, `DESASIGNADO TEMPORAL`, `BAJA`, `CAMBIO`, `DESCONOCIDO` | `ZohoKardexDetalle.EstatusActivo` y `CesadoProcesoActivos.EstadoActivo` (CHECK) |
| Origen de evidencia | `Kardex`, `Solicitud`, `Manual`, `Excel` | `CesadoProcesoActivos.OrigenEvidencia` (CHECK) |
| Origen del evento | `Manual`, `BUK`, `Zoho`, `Sistema`, `Excel` | `CesadoProcesoHistorial.Origen` (CHECK) |
| Origen de fecha | `Zoho`, `Local` | `ZohoKardexHistorial.OrigenFecha` |
| Estado del acceso externo | `Pendiente`, `Verificado`, `Expirado`, `Revocado`, `Consumido` | `PortalExternoAcceso.Estado` (CHECK) |
| Estatus general Kardex | `ACTIVO`, `INACTIVO` | `ZohoKardex.EstatusGeneralTrabajador` (CHECK) |
| Validación Finanzas | `PENDIENTE LIBERACION`, `LIBERADO` | `ZohoKardex.ValidacionFinanzas` (CHECK) |
| Tipos de activo (Zoho) | `HEADSET`, `CPU`, `MONITOR`, `MOUSE`, `TECLADO`, `LAPTOP`, `MODEM`, `IMPRESORA`, `CAMARA`, `ADAPTADOR`, `OTROS`, `SOAT`, `FOTOCHECK`, `EQUIPO MOVIL`, `CHIP` | `ZohoKardexDetalle.TipoActivo` (catálogo documentado; no CHECK para no bloquear nuevos valores) |
| Tipo de evento Kardex | `Alta`, `CambioEstado`, `Reasignacion`, `Devolucion`, `Liberacion`, `Baja`, `Actualizacion` | `ZohoKardexHistorial.TipoEvento` (documentado) |
| Tipo de evento expediente | `Creacion`, `Actualizacion`, `CambioEstado`, `VerificacionBUK`, `VerificacionActivos`, `Reasignacion`, `Devolucion`, `Liberacion`, `Reingreso`, `Pago`, `Desactivacion`, `Importacion` | `CesadoProcesoHistorial.TipoEvento` (documentado) |
| Módulos de sync | `Kardex`, `Solicitudes`, `PortalExterno` | `ZohoSyncEstado.Modulo` |
| Modos de sync | `Documento`, `Incremental`, `Completo` | `ZohoSyncLog.Modo` |

> No se crean tablas catálogo: el proyecto usa CHECK + constantes para estados cerrados. Los catálogos abiertos (tipo de activo, tipo de evento) se documentan y se validan en aplicación para no bloquear valores nuevos de Zoho.

---

## 7. Scripts SQL incrementales

| Orden | Script | Contenido |
|---|---|---|
| 70 | `db/migrations/70_2026-11-30_cesado_proceso_expediente.sql` | Columnas de expediente/fotografía laboral/verificación/auditoría en `CesadoProceso`; enlace de `EmpleadoPeriodos`; índices y CHECK. |
| 71 | `db/migrations/71_2026-11-30_zoho_kardex.sql` | `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial`; cursor en `ZohoSyncEstado`/`ZohoSyncLog`; índices y CHECK. |
| 72 | `db/migrations/72_2026-11-30_traslado_activos_zoho.sql` | Campos Zoho en `TrasladoActivos`; FK a `ZohoKardex`; índices. |
| 73 | `db/migrations/73_2026-11-30_cesado_proceso_activos_historial.sql` | `CesadoProcesoActivos` (snapshot de evidencia) y `CesadoProcesoHistorial`. |
| 74 | `db/migrations/74_2026-11-30_portal_externo_seguridad.sql` | Estado/revocación/consumo en `PortalExternoAcceso`; auditoría por acceso/expediente en `PortalExternoConsultaLog`. |
| — | `db/operaciones/ceses_backfill_expediente_clave.sql` | Diagnóstico y backfill **opcional** de `ExpedienteClave`/`VinculoLaboralId` y detección de duplicados. **No es migración.** |

Todos son idempotentes (`COL_LENGTH`, `OBJECT_ID`, `sys.indexes`, `sys.foreign_keys`, `sys.check_constraints`), transaccionales y no renombran ni eliminan columnas existentes.

---

## 8. Estrategia de preservación de registros históricos importados desde Excel

1. **No borrar ni sobrescribir.** El Excel se importa como `Origen='Excel'`. La fila cruda se guarda en `CesadoProceso.DatosOrigenJson` y su hash en `HashOrigen`.
2. **Upsert por `ExpedienteClave`** (SHA-256 de `EmployeeID|FechaIngreso|FechaCese|CompanyID`), nunca por DNI. Si no hay fotografía laboral suficiente, el expediente queda con `ExpedienteClave=NULL` y se reporta para completar.
3. **No pisa verificación manual:** una importación Excel no actualiza `EstadoVerificacionBUK`, `EstadoVerificacionActivos`, `TieneActivoVerificado`, `ObservacionVerificacion` ni los actores de verificación.
4. **Duplicados:** no se eliminan. Se detectan con `db/operaciones/ceses_backfill_expediente_clave.sql`; el negocio decide cuál es el vigente. El resto se marca `EstadoGeneral='Anulado'`, `SeguimientoActivo=0` y se registra en `CesadoProcesoHistorial` con `Origen='Excel'` y motivo.
5. **Reingresos:** dos filas del Excel con el mismo DNI pero distinta `FECHA DE INGRESO`/`FECHA_CESE` generan **dos expedientes** distintos (clave distinta). No se colapsan.
6. **Mapeo Excel → modelo:**
   - `EMPRESA` → `CompanyID` (resolver por nombre/RUC contra `Companies`; si no, guardar en `DatosOrigenJson`).
   - `N DOC` + `TIPO DOC` → documento del empleado (para resolver `EmployeeID`, no como clave del expediente).
   - `TRABAJADOR` → `DatosOrigenJson` (y validar contra `Empleados.FullName`).
   - `FECHA DE INGRESO` → `FechaIngreso`; `FECHA_CESE` → `FechaCese`.
   - `PERIODO` → `Periodo`; `LIQUIDACIÓN` → `Liquidacion` 1/0.
   - `COMENTARIOS DE REMUNERACIONES` → `ComentariosRemuneraciones`.
   - `ENVÍO LISTA DE CESADOS A FINANZAS` → `FechaEnvioListaFinanzas`.
   - `Administración` → `AdministracionPunto`; `FECHA LIBERACION ADMINISTRACIÓN` → `FechaLiberacionAdmin`.
   - `MACROS ENVIADAS A FINANZAS` → `MacrosEnviadasFinanzas`.
   - `FECHA DE PAGO` → `FechaPago`; `ENVIADO POR LA PLATAFORMA` → `EnviadoPorPlataforma`.
   - `NETO LBS` → `NetoLbs`; `TIENE ACTIVO DE LA EMPRESA` → `TieneActivoEmpresa`; `TIENE DESCUENTO POR EQUIPO` → `TieneDescuentoEquipo`.
   - `TIPO PLLA`, `DIRECCION`, `DISTRITO`, `CELULAR` → `DatosOrigenJson` (no hay columna canónica hoy).
7. **Compatibilidad con el script 60:** `Liquidacion` sigue siendo 1/0; no se reintroduce el texto en `ComentariosRemuneraciones`.
8. **Trazabilidad:** `CreadoPor='Importacion Excel'`, `CreadoEl`, `HashOrigen`; cada importación deja su corrida en `ZohoSyncLog`/`IntegrationRuns` si se hace por job.

---

## 9. Impacto sobre las tablas actuales

| Tabla | Cambio | Riesgo | Mitigación |
|---|---|---|---|
| `Empleados` | **Sin cambios.** | Ninguno. | Se usa como fuente de `EmployeeID`, `CompanyID`, `HireDate`, `FechaCese`. |
| `EmpleadoPeriodos` | +5 columnas, FK y único filtrado. | Bajo: columnas nuevas nullable + default. | No se borra nada; filas existentes quedan con `CesadoProcesoID=NULL`. |
| `CesadoProceso` | +20 columnas, CHECK, índices, unique filtrado. | Bajo/medio: `EstadoGeneral` NOT NULL con default; `RowVersion`. | Defaults llenan filas existentes; `ExpedienteClave` nullable evita conflictos. |
| `TrasladoActivos` | +38 columnas, FK, índices. | Bajo: todas nullable; único existente intacto. | No se tocan `ZohoRecordId` ni `CesadoID`. |
| `TrasladoActivosHistorial` | **Sin cambios.** | Ninguno. | El unique existente (`TrasladoID, Estado, FechaEstado`) ya evita duplicados. |
| `ZohoSyncLog` | +2 columnas nullable, índice. | Bajo. | No afecta corridas históricas. |
| `ZohoSyncEstado` | +3 columnas nullable. | Bajo. | PK `Modulo` intacta. |
| `PortalExternoAcceso` | +7 columnas, CHECK, FK, índices; update de `Estado`. | Bajo/medio. | `Estado` con default; update solo filas `Pendiente`; no toca tokens. |
| `PortalExternoConsultaLog` | +3 columnas, FKs, índices. | Bajo. | Histórico previo queda con `AccesoID=NULL`. |
| Migraciones 01–69 | No se modifican. | Ninguno. | Los scripts 70–74 son aditivos. |
| EF Core / app | Sin entidades nuevas todavía. | Ninguno en esta fase. | Ejecutar scripts antes del build que mapee las entidades. |

**No se renombra ninguna tabla ni columna real.** El puente será la configuración EF cuando se implemente.

---

## 10. Justificación de cada tabla y columna nueva

### 10.1 Tablas nuevas

| Tabla | Por qué existe | Por qué no reutilizar |
|---|---|---|
| `ZohoKardex` | Es la fuente oficial descubierta para “qué activos tiene/tuvo un empleado” (`Sin_t_tulo3`). Permite múltiples Kardex por documento y conserva cabecera y estado de liberación. | `TrasladoActivos` es la solicitud; no contiene el detalle de equipos ni el estado del Kardex. |
| `ZohoKardexDetalle` | Individualiza cada equipo del Kardex con tipo, identificador/serie, estado y fechas. Permite reasignaciones y devoluciones. | No se puede modelar en un campo de texto (`EQUIPO_A_ENTREGAR_O_RECOGER` es solo un resumen). |
| `ZohoKardexHistorial` | Conserva la evolución (alta, cambio de estado, reasignación, devolución) y separa lo público de lo interno. | El Kardex actual solo guarda el estado vigente; sin historial se pierde la evidencia. |
| `CesadoProcesoActivos` | Es la **evidencia** del expediente: qué activo, con qué identificador, en qué estado y con qué origen se vinculó. Permite discrepancias y liberación. | El Kardex cambia; el expediente debe conservar la fotografía con la que se decidió. Un simple FK no preserva la evidencia histórica. |
| `CesadoProcesoHistorial` | Bitácora inmutable del expediente (estados, verificaciones, reingresos, pagos, anulaciones). | `ActualizadoEl/ActualizadoPor` solo guarda el último cambio. |

### 10.2 Columnas clave y su justificación

| Columna | Justificación |
|---|---|
| `CesadoProceso.FechaIngreso/FechaCese/CompanyID/VinculoLaboralId` | Preservan la fotografía del vínculo entre reingresos; `EmployeeID` solo no basta porque Buk puede re-crear el vínculo. |
| `CesadoProceso.ExpedienteClave` | Deduplicación determinista sin usar DNI ni ID secuencial. |
| `CesadoProceso.EstadoVerificacionBUK/Activos` | Separan la verificación oficial (BUK) de la verificación de activos (Zoho/Administración). |
| `CesadoProceso.TieneActivoVerificado` | Distingue la declaración `TieneActivoEmpresa` de la verificación efectiva. |
| `CesadoProceso.DatosOrigenJson/HashOrigen` | Preservan la fila Excel original y permiten idempotencia sin sobrescribir. |
| `CesadoProceso.RowVersion` | Concurrencia optimista al editar el expediente desde varios usuarios. |
| `TrasladoActivos.ZohoKardexID/ZohoKardexRecordId` | Enlazan la solicitud con el Kardex (`ID_KARDEX`), evitando reconstruir la relación por DNI. |
| `TrasladoActivos.EquipoAEntregarORecoger` | Es el único resumen de equipos que trae la solicitud; se conserva como evidencia textual. |
| `TrasladoActivos.FechaHoraAtencion/FechaCargos.../FechaLiberacion...` | Permiten medir el ciclo y separar atención de TI, Finanzas y liberación. |
| `ZohoKardex.DocumentNumber` (no único) | Permite múltiples Kardex por documento; la unicidad es `ZohoRecordId`. |
| `ZohoKardexDetalle.IdentificadorActivo` | Evidencia el serial/código; se indexa para rastrear reasignaciones. |
| `ZohoKardexDetalle.EstatusActivo` + fechas | Responden “asignado/desasignado” y “cuándo”. |
| `ZohoKardexHistorial.EventoClave` | Idempotencia: re-sincronizar no duplica eventos. |
| `CesadoProcesoActivos.EvidenciaClave` | Idempotencia y unicidad lógica de la evidencia sin depender de serial/DNI. |
| `CesadoProcesoActivos` snapshot (`TipoActivo`, `IdentificadorActivo`, `NumeroSerie`, `EstadoActivo`, fechas) | Preserva la evidencia aunque Zoho cambie el ítem. |
| `CesadoProcesoActivos.EsPublico/MensajePublico` | Separa información interna de la visible en el portal externo. |
| `CesadoProcesoHistorial.EventoClave` | Idempotencia de la bitácora. |
| `ZohoSyncEstado.CursorCampo/CursorValor` | El descubrimiento mostró que `Modified_Time` no está disponible; el cursor debe ser configurable (`If-Modified-Since`, `Last_Activity_Time`, etc.). |
| `ZohoSyncLog.Documento` | La sincronización recomendada es por documento/expediente, no masiva. |
| `PortalExternoAcceso.Estado/RevocadoEl/RevocadoPor/MotivoRevocacion/ConsumidoEl` | Tokens seguros, expiración, revocación y un solo uso; auditoría de seguridad. |
| `PortalExternoAcceso.CesadoProcesoID` | El acceso se otorga a un expediente concreto, no a un DNI ni a un ID secuencial. |
| `PortalExternoConsultaLog.AccesoID/CesadoProcesoID/Ruta` | Auditoría completa de qué se consultó, con qué acceso y sobre qué expediente. |

---

## 11. Decisiones de diseño y pendientes de negocio

### Decisiones tomadas
- **Surrogate PK + clave determinista** en toda tabla de evidencia/historial. Ninguna asignación histórica se identifica solo por DNI, serial o `EmployeeID`.
- **Sin cascadas de borrado** para preservar historia.
- **Snapshot en `CesadoProcesoActivos`** (aprobado por diseño) para no depender del estado cambiante del Kardex.
- **Un único mapeo por concepto**: estados Zoho se guardan tal cual en las tablas espejo; la traducción a estados internos vive en la capa de aplicación.
- **Separación interno/público** por columnas `EsPublico`/`MensajePublico` en ambos historiales; el portal externo solo lee lo público de su expediente.

### Pendiente de validación empresarial
- Significado formal de `SIN CONTABILIZAR` (no es picklist de `SOLICITUD_FINANZAS`).
- Campo que representa la liberación de Administración (`VALIDACION_FINANZAS` vs `ESTATUS_DE_ATENCION`).
- Si la devolución de activos condiciona el pago de la liquidación.
- Catálogo definitivo de `TipoEvento` y `OrigenEvidencia`.
- Política de retención/anonimización de datos personales en el portal externo.

---

## Anexo A — Columnas existentes reutilizadas (sin cambios de nombre)

| Tabla | Columnas actuales que se conservan |
|---|---|
| `Empleados` | `EmployeeID` (PK), `PersonID`, `CompanyID`, `CodeSheet`, `TipoDocumento`, `NumeroDocumento`, `FirstName`, `Surname`, `SecondSurname`, `FullName`, `Email`, `HireDate`, `Status`, `MissingSyncs`, `AreaID`, `CargoID`, `BossID`, `BossIDMap`, `Departamento`, `LastSyncAt`, `FechaCese`, `MotivoCese`, `TipoContrato`, `RegimenLaboral`, `JornadaHorasSemana`, `DiasLaboralesSemana`, `DiasLaboralesDetalle`, `DiasVacacionesAnuales`, `VacacionesProgresivasDesde`, `SaldoActualBuk`, `SaldoLegalesBuk`, `SaldoLegalesVencidasBuk`. |
| `EmpleadoPeriodos` | `PeriodoID` (PK), `EmployeeID` (FK), `HireDateAnterior`, `FechaCese`. |
| `CesadoProceso` | `CesadoProcesoID` (PK), `EmployeeID` (FK), `Periodo`, `Liquidacion`, `NetoLbs`, `ComentariosRemuneraciones`, `FechaEnvioListaFinanzas`, `AdministracionPunto`, `FechaLiberacionAdmin`, `MacrosEnviadasFinanzas`, `FechaPago`, `EnviadoPorPlataforma`, `TieneActivoEmpresa`, `TieneDescuentoEquipo`, `ActualizadoEl`, `ActualizadoPor`, `Origen`, `SeguimientoActivo`, `DesactivadoPor`, `DesactivadoEl`, `MotivoDesactivacion`. |
| `TrasladoActivos` | `TrasladoID` (PK), `ZohoRecordId` (único), `Ticket`, `NroSolicitud`, `Correlativo`, `TipoSolicitud`, `DetalleSolicitud`, `FechaHoraSolicitud`, `FechaEstimadaAtencion`, `SolicitanteNombre`, `SolicitanteCorreo`, `TipoDocumento`, `NumeroDocumento`, `NombreCompleto`, `Campania`, `UnidadNegocio`, `Telefono`, `ContactoEmergencia`, `Distrito`, `Direccion`, `Referencias`, `EstadoGeneral`, `EstadoFecha`, `ZohoModifiedTime`, `CesadoID` (FK), `CreadoEl`, `ActualizadoEl`, `UltimaConsultaZohoEl`, `UltimaConsultaOk`. |
| `TrasladoActivosHistorial` | `HistorialID` (PK), `TrasladoID` (FK), `Estado`, `FechaEstado`, `OrigenFecha`, `MensajePublico`, `EsPublico`, `MensajeEditado`, `DetectadoEl`. **Sin cambios.** |
| `ZohoSyncEstado` | `Modulo` (PK), `UltimoModifiedTime`, `UltimaCorridaOkEl`, `SyncCompletoEl`. |
| `ZohoSyncLog` | `SyncID` (PK), `IntegrationRunID`, `Modulo`, `Modo`, `IniciadoEl`, `FinalizadoEl`, `DesdeModifiedTime`, `HastaModifiedTime`, `Leidos`, `Insertados`, `Actualizados`, `Omitidos`, `Exito`, `Error`, `Detalle`. |
| `PortalExternoAcceso` | `AccesoID` (PK), `Portal`, `EmployeeID` (FK), `TokenHash` (único), `CodigoHash`, `CodigoSalt`, `CorreoEnmascarado`, `ExpiraEl`, `Intentos`, `VerificadoEl`, `CreadoEl`, `IpSolicitud`. |
| `PortalExternoConsultaLog` | `ConsultaID` (PK), `FechaHora`, `Portal`, `Ip`, `DocumentoHash`, `Resultado`, `UserAgent`. |

---

## 12. Orden de aplicación recomendado (cuando se apruebe)

1. Backup de la base.
2. Ejecutar `70`, `71`, `72`, `73`, `74` en orden.
3. Ejecutar (opcional y revisado) `db/operaciones/ceses_backfill_expediente_clave.sql`.
4. Revisar duplicados de `ExpedienteClave` con el negocio antes de crear la única indexación lógica.
5. Recién entonces implementar entidades EF, servicios y UI.


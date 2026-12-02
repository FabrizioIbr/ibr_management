# Implementación Fase 4.1 — Vista Expedientes y detalle

Fecha: 2026-11-30
Alcance: bandeja de expedientes y detalle contextual. Sin construir las otras siete vistas.

> No se recreó el portal, no se insertaron secciones, no se modificó el administrador dinámico, no se crearon tablas, no se ejecutaron migraciones, no se consultó BUK/Zoho desde la bandeja, no se escribió en integraciones y no se hizo commit ni despliegue.

## 1. Rutas implementadas

| Ruta | Tipo | Estado |
|---|---|---|
| `/ceses/expedientes` | Sección existente del menú dinámico | Operativa |
| `/ceses/expedientes/{id:int}` | Ruta contextual de detalle, fuera del menú | Operativa |

La navegación lateral sigue saliendo de `Portals`/`PortalSections`. No se creó un menú paralelo.

## 2. Archivos creados

- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/Expedientes.razor`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/Expedientes.razor.css`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/ExpedienteDetalle.razor`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/ExpedienteDetalle.razor.css`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesBadge.razor`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesBadge.razor.css`
- `src/Ibr.Web/Components/Portals/CesesLiquidaciones/CesesUi.cs`
- `tests/Ibr.Tests/CesesUiTests.cs`

## 3. Archivos modificados

- `src/Ibr.Application/Ceses/CesesDtos.cs`
  - Resumen: `Periodo`, `AdministracionPunto`, `FechaLiberacionAdmin`, `FechaPago`, `EmpleadoStatusActual`, `ObservacionVerificacion`.
  - Detalle: información actual del empleado (`EmpleadoStatusActual`, `EmpleadoHireDateActual`, `EmpleadoFechaCeseActual`).
  - Nuevos contratos: `CesadoExpedienteQuery`, `CesadoExpedientePageDto`, `CesadoIndicadoresDto`.
- `src/Ibr.Application/Ceses/ICesesServices.cs`: `SearchAsync`.
- `src/Ibr.Infrastructure/Ceses/CesadoService.cs`: búsqueda paginada y filtrada del lado servidor; proyección sin N+1.
- `tests/Ibr.Tests/CesesFase3Tests.cs`: pruebas de paginación, filtros de liquidación nullable e indicador de activos verificados.

No se modificaron `Portals`, `PortalSections`, `CesesController`, vacaciones, MPAV, remapeo ni migraciones.

## 4. Backend reutilizado

- `ICesadoService.SearchAsync` para la bandeja: paginación, ordenamiento, búsqueda y filtros en SQL Server.
- `ICesadoService.GetAsync` para el detalle.
- `ILiberacionService.EvaluateAsync` para el resumen consolidado; internamente usa `CesesEvaluador`.
- `CesesEvaluador` para estados de activos y liberación; las reglas no se reconstruyeron en Razor.
- `ICesadoService` ya existente; no se creó un servicio duplicado.

La bandeja no llama a `IActivoVerificacionService`, `IZohoKardexSyncService`, `IZohoTrasladoSyncService` ni a BUK/Zoho. `Actualizar listado` solo recarga la consulta local.

## 5. Bandeja de expedientes

### Encabezado

- Título: “Expedientes de cese”.
- Subtítulo: gestión y supervisión de la desvinculación laboral.
- Acción “Registrar cese”: navega a `/ceses/registrar` (implementado en Fase 4.2).
- Acción “Actualizar listado”: recarga local, sin sincronización externa.

### Indicadores

Cuatro tarjetas clicables:

1. Total de expedientes con seguimiento activo.
2. Pendientes de verificación de activos.
3. Con activos pendientes **verificados**; no cuenta `TieneActivoEmpresa`.
4. Con pago registrado.

Cada tarjeta aplica su filtro correspondiente. Los valores se calculan en la consulta del servidor, no como constantes de UI.

### Búsqueda y filtros

- Búsqueda por nombre, documento, `EmployeeID` o `CesadoProcesoID`.
- Filtros principales: periodo, estado, verificación BUK, verificación de activos.
- Filtros secundarios en panel desplegable: liberación, liquidación, pago, origen y seguimiento.
- Acción “Limpiar filtros”.
- La consulta usa `CompanyID = 2` (IBR) y `SeguimientoActivo = true` por defecto.

### Tabla

Columnas implementadas:

1. Colaborador (nombre, documento y `EmployeeID`).
2. Fecha de cese (con periodo).
3. Situación BUK (estado local persistido y verificación).
4. Activos (declarado vs. verificado, pendiente, devuelto, sin evidencia, discrepancia o error).
5. Administración (pendiente, histórica declarada, propuesta, confirmada o revisión).
6. Liquidación (Sí, No o Pendiente de evaluación; `NULL` no se convierte en `No`).
7. Pago (registrado o sin pago; no se usa “No aplica” sin regla confirmada).
8. Estado del expediente y origen.
9. Acción “Ver”.

La grilla usa `RadzenDataGrid` con `LoadData`, `Count`, paginación y ordenamiento del lado servidor. No carga historiales, Kardex ni solicitudes para armar la bandeja.

### Rendimiento y estados

- Proyección directa a `CesadoExpedienteResumenDto` con conteos correlacionados; sin N+1.
- Cancelación de consultas anteriores al buscar/filtrar.
- Debounce de 250 ms en la búsqueda.
- `IsLoading` en la grilla, alerta de error con reintento y estado vacío con limpieza de filtros.
- Consulta de humo contra SQL Server: 325 expedientes, 325 pendientes de verificación, 0 activos pendientes verificados y 186 pagos registrados al momento de la prueba.

## 6. Detalle del expediente

### Encabezado y metadatos

Nombre, expediente, empresa, documento, `EmployeeID`, fechas del expediente, estado general, origen, última actualización y seguimiento. Incluye retorno a `/ceses/expedientes`.

### Pestañas

Implementadas:

1. Resumen.
2. Información laboral.

Preparadas y deshabilitadas: Activos tecnológicos, Solicitudes Zoho, Liberación administrativa, Liquidación y pago, Historial.

### Resumen

- Situación laboral y verificación BUK.
- Verificación de activos: declarado, verificado, registrados y pendientes.
- Liberación administrativa: distingue histórica declarada, propuesta y confirmada.
- Liquidación nullable y pago.
- Observaciones, pendientes y discrepancias.
- Últimas verificaciones BUK y de activos.

La evaluación consolidada proviene de `ILiberacionService`/`CesesEvaluador`; la vista no recalcula reglas.

### Información laboral

- Fotografía del expediente: empresa, periodo, ingreso, cese, motivo, vínculo y clave.
- Información actual del empleado: estado, ingreso y cese actuales.
- Aviso explícito de que, ante un reingreso, el `HireDate` actual puede pertenecer a otro vínculo.
- Verificación BUK: estado, fecha y usuario.

## 7. Decisiones UX/UI

- Acento institucional `#0F766E` aplicado solo en la vista y componentes del portal.
- Badges semánticos reutilizables para estados; sin colores fuera de la paleta.
- Tarjetas KPI solo donde aportan decisión; el resto en una grilla compacta.
- Filtros secundarios plegados para no saturar la bandeja.
- Distinción visual entre dato declarado y verificado.
- Liberación histórica del Excel nunca se muestra como liberación confirmada.
- `Liquidacion = NULL` se presenta como “Pendiente de evaluación”.
- Sin “No aplica” en pago hasta que exista una regla de negocio confirmada.
- CSS con aislamiento por componente; no se modificaron estilos globales.
- Responsive: KPIs en 2 columnas y filtros en una columna en anchos menores; grilla con desplazamiento controlado.

## 8. Seguridad

- Bandeja y detalle usan `[Authorize(Policy = PortalPolicies.RemuneracionesRead)]`.
- El acceso directo por URL pasa por la misma política y por `PortalLayout`.
- La consulta y el detalle filtran `CompanyID = 2`; un expediente de otra empresa se trata como no encontrado.
- No hay acciones de escritura, destructivas ni masivas en esta fase.
- La suplantación no habilita escrituras porque la vista no las ofrece.

## 9. Pruebas

- Suite completa: **574 pruebas superadas, 0 fallidas, 0 omitidas**.
- Subconjunto Ceses: **29 pruebas superadas**.
- Nuevas pruebas de UI: **4 pruebas** (`CesesUiTests`) sobre liquidación nullable, liberación histórica/confirmada/pendiente, activos declarados vs. verificados y pago.
- Pruebas de paginación/filtros: `Busqueda_paginada_filtra_liquidacion_nullable_sin_convertirla_en_false`.
- Prueba de indicador: `Indicador_de_activos_pendientes_no_cuenta_la_declaracion_del_excel`.
- Arquitectura de portales y guard de escritura: 2 pruebas superadas.
- Consulta de humo real contra SQL Server para el listado paginado y los indicadores.

## 10. Compilación

- `Ibr.Infrastructure`: correcta, 0 errores, 0 advertencias.
- `Ibr.Api`: correcta, 0 errores, 0 advertencias.
- `Ibr.Web`: correcta, 0 errores, 0 advertencias; compilada a directorio temporal por el proceso `Ibr.Web` en ejecución.
- `Ibr.Tests`: correcta.

## 11. Limitaciones

- “Registrar cese” está disponible desde Fase 4.2.
- Las pestañas 3 a 7 están preparadas pero deshabilitadas.
- La bandeja muestra la situación BUK local persistida; no consulta BUK en vivo.
- No hay acciones de verificación, sincronización ni liberación desde esta vista.
- El detalle no muestra aún equipos, solicitudes ni historial completos; esas pestañas quedan para fases siguientes.
- No se implementó el portal externo.

## 12. Pendientes para la siguiente fase

1. Implementar `/ceses/registrar`.
2. Pestaña de activos tecnológicos con evidencia Kardex y verificación.
3. Pestaña de solicitudes Zoho y timeline.
4. Pestaña de liberación administrativa con evaluación y confirmación.
5. Pestaña de liquidación y pago.
6. Pestaña de historial.
7. Acciones de actualización de expediente con guard de escritura.
8. Dashboard, conciliación, control de activos, liquidaciones, auditoría y configuración.

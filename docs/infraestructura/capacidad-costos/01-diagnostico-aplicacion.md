# 01 · Diagnóstico de la aplicación (capacidad y crecimiento)

> **Alcance:** Ibr.Management. Auditoría técnica basada **exclusivamente** en código fuente, entidades,
> migraciones, configuraciones y documentación del repositorio. **No** se accedió a producción ni a
> Azure Portal. No se modificó código, esquema, datos ni infraestructura.
>
> **Fecha de corte del repositorio:** migraciones hasta `92_2026-12-07`; documentación hasta 2026-12.
>
> **Leyenda de evidencia**
> - **[CÓDIGO]** comprobado en el repositorio (archivo:línea).
> - **[ESTIMADO]** estimación teórica razonada a partir de estructura y patrones de escritura.
> - **[PENDIENTE]** requiere métrica real de producción (ver `05-metricas-azure-requeridas.md`).

---

## 1. Resumen ejecutivo

Ibr.Management es **una sola aplicación .NET 10 / Blazor Server** (`src/Ibr.Web`) que hospeda UI, API y
trabajos en segundo plano; `src/Ibr.Api` es una biblioteca de controladores, no un servicio aparte
**[CÓDIGO]** (`README.md:8`, `docs/operaciones/despliegue.md:9-17`). Persiste en **Azure SQL Database**
mediante EF Core 10; autentica con **Microsoft Entra ID**; los secretos viven en **Azure Key Vault** y se
despliega en **Azure App Service** (producción declarada como **una sola instancia B1**,
`docs/modulos/administracion/optimizacion-planificador-serverless.md:96`).

Hechos clave para la proyección de capacidad y costo:

1. **No hay almacenamiento de archivos binarios en la base.** No existen columnas `varbinary(max)` de
   archivos/imágenes. Los Excel se leen del sistema de archivos y solo se guarda el **nombre** del archivo
   **[CÓDIGO]** (`ReporteExcelImportService.cs:191`; `Vacaciones_ReporteExcel.NombreArchivo`).
2. **Los mayores consumidores de bytes son texto y JSON**, no archivos: cuerpos HTML de correo
   (`Planificacion_Envios.CuerpoHtml`, `Vacaciones_Notificaciones.CuerpoHtml`) y evidencias/snapshots JSON
   `nvarchar(max)` **[CÓDIGO]** (`PlanificacionEnvioConfiguration.cs:21-22`,
   `VacationAlertNotificationConfiguration.cs:19-21`, `VacationConsolidationEvidence.cs:28`).
3. **El crecimiento dominante no es el padrón** (catálogo de empleados, pequeño y estable) **sino los
   históricos append-only**: libro de movimientos, evidencias de consolidación, snapshots mensuales,
   alertas/correos, bitácoras de integración e historiales temporales **[CÓDIGO/ESTIMADO]**.
4. **El cómputo, no el almacenamiento, es el principal riesgo de costo**: sincronización Buk 3×/día,
   snapshot de indicadores diario con 5 pasadas mensuales y el pool con `MinPoolSize=5`
   **[CÓDIGO]** (`db/migrations/68_*.sql:26`, `db/migrations/12_*.sql:27`,
   `appsettings.json:105-110`).
5. **Hay deuda de esquema** (entidades EF sobre tablas eliminadas, tablas staging/backup protegidas,
   bitácoras sin retención) que infla el inventario pero **no necesariamente los datos**; su volumen real
   está **[PENDIENTE]**.

---

## 2. Arquitectura de ejecución y entorno

| Componente | Hecho | Evidencia |
|---|---|---|
| Host | Un único proceso ASP.NET Core (`Ibr.Web`) con Blazor Server + controladores + hosted services | `README.md:8,85`; `docs/operaciones/despliegue.md:9-17` |
| UI | Blazor Server + Radzen | `README.md:3` |
| Persistencia | EF Core 10 → SQL Server / Azure SQL | `README.md:3`; `Ibr.Infrastructure/Persistence` |
| Autenticación | OIDC Entra ID, cookie `__Host-ibr.auth` | `README.md:123-153` |
| Secretos | Azure Key Vault + Managed Identity | `docs/operaciones/despliegue.md:56-101` |
| Cómputo Azure | App Service; producción declarada **instancia única B1** | `docs/modulos/administracion/optimizacion-planificador-serverless.md:96` |
| Pool BD | `MaxPoolSize=200`, **`MinPoolSize=5`**, MARS, timeout 60 s | `appsettings.json:105-110` |
| Escalado | "escalar la app escala todo junto"; sin workers separados | `docs/operaciones/despliegue.md:17` |
| Esquema | **No** se migra solo; scripts manuales idempotentes | `README.md:9,71`; `docs/operaciones/despliegue.md:5` |

**Implicación de capacidad:** el proceso web compite por CPU/RAM con la sincronización y los jobs
(`docs/modulos/administracion/optimizacion-planificador-serverless.md:83-97`; `README.md:343`). En una
sola instancia B1, los picos de las 03:00/05:00 afectan la latencia de la UI **[CÓDIGO]**.

> **Dato de infraestructura [PENDIENTE]:** SKU/tamaño exacto de Azure SQL (Serverless vs provisionado,
> vCores, auto-pause delay, región), plan de App Service real (B1 asumido por documentación), réplicas,
> backup LTR y zona de disponibilidad. Ver `05-metricas-azure-requeridas.md`.

---

## 3. Portales y módulos

Los portales se definen en `PortalPolicies.cs:5-10,44-56` y sus filas/secciones viven en BD
(`Portals`, `PortalSections`, `UserPortals`) **[CÓDIGO]**.

| Portal / área | Código | Módulos / páginas principales | Evidencia |
|---|---|---|---|
| Control de Vacaciones | `control-vacaciones` | Dashboard, Planificación (saldos), Planificación por colaborador, Alertas, Indicadores, Excepciones, Configuración | `src/Ibr.Web/Components/Portals/ControlVacaciones/*` |
| Remuneraciones | `remuneraciones` | Saldos/workbench, Convenios y compras, Indicadores, Conciliaciones | `.../Portals/Remuneraciones/*` |
| Ceses y Liquidaciones | (políticas de Remuneraciones) | Dashboard, Liquidaciones, Activos, Auditoría, Conciliación, Configuración, Expedientes | `.../Portals/CesesLiquidaciones/*`; `Ibr.Api/Controllers/CesesController.cs` |
| Gestión Maestros | `gestion-maestros` | Maestros (13 catálogos), Base Maestra, Secciones, Conexiones, Endpoints/Automatización, Configuración de portales | `.../Portals/GestionMaestros/*`; `MaestrosCatalogRegistry.cs` |
| Portal externo de Ceses | (anónimo con token+OTP) | Acceso, verificación, seguimiento | `src/Ibr.Web/External/Ceses/*`; `Program.cs:160-173` |
| Shell / Hub | — | Dashboard, login, selector de portal, demo | `src/Ibr.Web/Components` |

**Catálogos maestros (13)** **[CÓDIGO]** (`MaestrosCatalogRegistry.cs`): usuarios, roles, permisos,
empresas, empleados, usuarios-app, areas, cargos, posiciones, portales, secciones, conexiones, endpoints.

**Integraciones externas [CÓDIGO]:** Buk (empleados, vacaciones, empresas, definiciones, consolidación),
Zoho (kardex y traslados de activos), Microsoft Graph (correo), Google OAuth (configurable), Entra ID.

---

## 4. Inventario de entidades y tablas

El repositorio documenta **76 tablas + 1 vista** en la auditoría base y luego amplía el inventario a
**89** al incorporar ceses/Zoho (`docs/database/01-inventario-tablas.md:3,235`). El modelo EF tiene
`DbSet` para todas las entidades concretas **[CÓDIGO]** (`IbrDbContext.cs:9-78`). Se clasifican así:

| Clasificación | Qué incluye | Conteo aprox. |
|---|---|---:|
| **Maestras / catálogo** | Areas, Cargos, Cargos_Areas, Companies, Empleados, Usuarios, Usuarios_Roles, Roles, Permissions, Portals, PortalSections, UserPortals, Vacaciones_Definitions, MPAV_Config, Indicadores_PoliticaVencidos, IntegrationConnections/Endpoints/Flows/Steps | ~25 |
| **Transaccionales** | Solicitudes_Vacaciones, Planificacion_Vacaciones, Vacaciones_Movimientos, Solicitud_Asignaciones, Vacaciones_Cierres, Convenios_Acumulacion, Acuerdos_Compra, Vacaciones_LedgerFinal, MPAV_Periodos/Bloques, CesadoProceso, CesadoProcesoActivos, TrasladoActivos, ZohoKardex/Detalle, PortalExternoAcceso | ~25 |
| **Históricas / snapshots** | Indicadores_Snapshot_Mensual, Vacaciones_LedgerFinal_Historico, Vacaciones_Apertura_Reemplazos_Historico, tablas temporales `_Historial` | ~6 |
| **Auditoría / logs** | Log_Impersonation, IntegrationRuns, IntegrationFlowRuns/Steps, SyncBukLog, ZohoSyncLog, Planificacion_Conciliacion_Log, Remuneraciones_Historico_Auditoria, Vacaciones_Alertas*, Vacaciones_Notificaciones, CesadoProcesoHistorial, ZohoKardexHistorial, TrasladoActivosHistorial, PortalExternoConsultaLog, MPAV_Auditoria, Vacaciones_Consolidacion_Evidencia | ~20 |
| **Staging / borradores** | Remapeo_Lotes, *_Temp (5), Vacaciones_Stg* (3), Vacaciones_AsignacionBorrador, Vacaciones_EstadoEmpleado | ~11 |
| **Respaldos** | Vacaciones_Periodos_Bak_20261114, Empleados_Historico_Backup_20261127 | 2 |
| **Obsoletas / mapeos zombi** | Vacaciones_Periodos, Vacaciones_MasterSnapshot, Vacaciones_MasterState, Auditoria_Discrepancias (eliminadas por script 19) | 4 |

### 4.1 Tablas por módulo (nombres reales)

| Módulo | Tablas |
|---|---|
| Identidad/seguridad | `Areas`, `Cargos`, `Cargos_Areas`, `Companies`, `Empleados`, `Usuarios`, `Usuarios_Roles`, `Roles`, `Permissions`, `Portals`, `PortalSections`, `UserPortals`, `Log_Impersonation`, `Users`, `UserRoles`, `Positions` |
| Integraciones | `IntegrationConnections`, `IntegrationEndpoints`, `IntegrationRuns`, `IntegrationSchedulerHeartbeat`, `IntegrationFlows`, `IntegrationFlowSteps`, `IntegrationFlowRuns`, `IntegrationFlowRunSteps`, `SyncBukLog`, `ZohoSyncEstado`, `ZohoSyncLog` |
| Organización laboral | `EmpleadoPeriodos`, `Vacaciones_Definitions` |
| Solicitudes y planificación | `Solicitudes_Vacaciones`, `Planificacion_Vacaciones`, `Planificacion_Envios`, `Planificacion_Envios_Detalle`, `Planificacion_Conciliacion_Log` |
| Libro vacacional v2 | `Vacaciones_Movimientos`, `Solicitud_Asignaciones`, `Vacaciones_AsignacionBorrador`, `Vacaciones_Cierres`, `Vacaciones_Movimientos_Auditoria` |
| Cadena Excel C1–C4 / remuneraciones | `Vacaciones_ReporteExcel`, `Vacaciones_ApiBuk`, `Vacaciones_LedgerFinal`, `Vacaciones_Conciliacion`, `Convenios_Acumulacion`, `Acuerdos_Compra`, `Remuneraciones_Historico_Auditoria` |
| Alertas e indicadores | `Vacaciones_Alertas`, `Vacaciones_Alertas_Detalle`, `Vacaciones_Notificaciones`, `Indicadores_Snapshot_Mensual`, `Indicadores_PoliticaVencidos` |
| MPAV | `MPAV_Periodos`, `MPAV_Bloques`, `MPAV_Config`, `MPAV_Auditoria` |
| Ceses / Zoho / portal externo | `CesadoProceso`, `CesadoProcesoActivos`, `CesadoProcesoHistorial`, `TrasladoActivos`, `TrasladoActivosHistorial`, `PortalExternoAcceso`, `PortalExternoConsultaLog`, `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial` |
| Consolidación / fraccionamiento | `Vacaciones_Consolidacion_Seguimiento`, `Vacaciones_Consolidacion_Evidencia`, `Vacaciones_Fraccionamiento_Politica`, `Vacaciones_Fraccionamiento_Politica_Historial`, `Vacaciones_Fraccionamiento_Atribucion`, `Vacaciones_Fraccionamiento_Atribucion_Historial` |
| Archivo / apertura | `Vacaciones_Apertura_Reemplazos`, `Vacaciones_LedgerFinal_Historico`, `Vacaciones_Apertura_Reemplazos_Historico` |
| Staging / remapeo | `Remapeo_Lotes`, `Vacaciones_Movimientos_Temp`, `Solicitud_Asignaciones_Temp`, `Convenios_Acumulacion_Temp`, `Acuerdos_Compra_Temp`, `Vacaciones_LedgerFinal_Temp`, `Vacaciones_StgLote`, `Vacaciones_StgReporteExcel`, `Vacaciones_StgMapeoSolicitudes`, `Vacaciones_EstadoEmpleado` |
| Respaldos | `Vacaciones_Periodos_Bak_20261114`, `Empleados_Historico_Backup_20261127` |
| Externas / preparadas | `Portal_Notificaciones`, `Notificaciones_Log` (0 filas verificadas, `docs/database/01-inventario-tablas.md:170-195`), vista `vw_Solicitudes_Vacaciones_Limpio` |
| Obsoletas (mapeos zombi) | `Vacaciones_Periodos`, `Vacaciones_MasterSnapshot`, `Vacaciones_MasterState`, `Auditoria_Discrepancias` |

> **Advertencia [CÓDIGO]:** las 4 obsoletas siguen mapeadas pero **no existen** (script 19 las eliminó,
> `19_*.sql:35-44`). No consumen espacio, pero sí riesgo operativo. Ver
> `docs/database/06-riesgos.md:27-50` (R1).

---

## 5. Almacenamiento de JSON, documentos, imágenes y archivos

### 5.1 Regla general **[CÓDIGO]**

- **La base no guarda binarios de archivos.** No hay `varbinary(max)` de documentos/imágenes.
- **Sí guarda**: HTML de correo, JSON de snapshots/evidencias, y **rutas/nombres** de archivos.
- Los binarios viven en el **sistema de archivos** de la instancia (`App_Data`, rutas de Excel) y no se
  replican a la BD (`ReporteExcelImportService.cs:191`; `VacationHistoricalSourceReader.cs:97`;
  `Program.cs:327`). **Riesgo de instancia única:** `App_Data/vacaciones-config.json` es local a la
  instancia (`docs/operaciones/despliegue.md:193-195`).

### 5.2 Columnas de mayor peso variable **[CÓDIGO]**

| Tabla | Columna | Tipo | Uso | Peso típico estimado |
|---|---|---|---|---|
| `Planificacion_Envios` | `CuerpoHtml` | `nvarchar(max)` | HTML de correo | 3–15 KB |
| `Planificacion_Envios` | `SnapshotJson` | `nvarchar(max)` | snapshot del envío | 1–10 KB |
| `Planificacion_Envios_Detalle` | `SnapshotJson` | `nvarchar(max)` | snapshot por plan (duplicado) | 0,5–3 KB |
| `Vacaciones_Notificaciones` | `CuerpoHtml` | `nvarchar(max)` | HTML de alerta | 3–20 KB |
| `Vacaciones_Consolidacion_Evidencia` | `EvidenciaNormalizadaJson` | `nvarchar(max)` | evidencia de consulta Buk | 1–8 KB |
| `MPAV_Auditoria` | `BeforeJSON`/`AfterJSON` | `nvarchar(max)` | auditoría de cambios | 2–10 KB c/u |
| `Vacaciones_Conciliacion` | `EvidenciaJSON` | `nvarchar(max)` | evidencia C1/C2/C3 | 1–5 KB |
| `Vacaciones_Fraccionamiento_Atribucion` | `EvidenciaJson` | `nvarchar(max)` | evidencia de atribución | 1–4 KB |
| `Planificacion_Conciliacion_Log` | `AntesJson`/`DespuesJson` | `nvarchar(max)` | auditoría de conciliación | 1–5 KB c/u |
| `CesadoProceso` | `DatosOrigenJson` | `nvarchar(max)` | payload de origen | 2–10 KB |
| `IntegrationEndpoints` | `SettingsJson` | `nvarchar(max)` | configuración (pocas filas) | variable |
| `SyncBukLog` / `ZohoSyncLog` | `Detail` / `Detalle` | `nvarchar(max)` | detalle de corrida | 0,5–5 KB |
| `TrasladoActivos` | `DetalleSolicitud` | `nvarchar(max)` | payload Zoho | 1–8 KB |
| `PortalExternoAcceso` | `TokenHash`, `CodigoHash`, `CodigoSalt` | `varbinary(max)` | hashes de seguridad | <1 KB c/u |
| `Vacaciones_Fraccionamiento_*_Historial` | columnas versionadas + `SysStartTime/EndTime` | temporal | historial SQL Server | igual a fila origen |

**Conclusión de almacenamiento:** el costo de almacenamiento lo determinan **correos HTML + JSON de
evidencia + historiales temporales**, no imágenes ni documentos. El detalle real por tabla está
**[PENDIENTE]** y se obtiene con `03-auditoria-produccion.sql`.

---

## 6. Tamaño teórico de registro (metodología y resultados)

**Metodología [ESTIMADO]**  
1. Tipos fijos según `Ibr.Infrastructure/Persistence/Configurations/*` (longitudes, decimales, `rowversion`).
2. `nvarchar` ≈ 2 bytes/carácter; `varchar` ≈ 1 byte; `decimal` de 9 bytes si precisión 10–19 (todos los
   `decimal(10,2)/(12,4)/(18,2)` del modelo).
3. `nvarchar(max)`/JSON/HTML se estiman por contenido típico (ver §5).
4. Se reporta **fila promedio de datos**; el tamaño físico real (índices, páginas, fragmentación) se mide
   en producción. Regla empírica: el total con índices suele ser **1,5×–3×** el dato útil.

### 6.1 Tablas con mayor peso por fila **[CÓDIGO + ESTIMADO]**

| Tabla | Driver de tamaño | Bytes/fila datos (aprox.) | Bytes/fila con índices (aprox.) |
|---|---|---:|---:|
| `TrasladoActivos` | ~60 columnas + `DetalleSolicitud` | 1,5–3 KB (+JSON) | 3–9 KB |
| `CesadoProceso` | muchos campos + `DatosOrigenJson` | 1–2 KB (+JSON) | 3–7 KB |
| `Empleados` | `Departamento nvarchar(500)`, nombres, saldos | ~800 B | 1,5–3 KB |
| `Planificacion_Envios` | `CuerpoHtml` + `SnapshotJson` | 4–10 KB | 8–20 KB |
| `Vacaciones_Notificaciones` | `CuerpoHtml` | 5–20 KB | 10–40 KB |
| `Vacaciones_Consolidacion_Evidencia` | JSON normalizado | 2–4 KB | 4–8 KB |
| `MPAV_Auditoria` | 2× JSON | 3–10 KB | 6–20 KB |
| `Vacaciones_Movimientos` | 27 columnas, texto de motivo/keys | ~300 B | 0,6–1,2 KB |
| `Vacaciones_LedgerFinal` | 8 decimales + metadatos | ~200 B | 0,4–0,8 KB |
| `Indicadores_Snapshot_Mensual` | 16 decimales | ~200 B | 0,4–0,7 KB |
| `Vacaciones_ApiBuk` | compacta | ~40 B | ~90 B |
| `Solicitudes_Vacaciones` | compacta | ~120 B | ~250 B |

### 6.2 Filas "anchas" de catálogo **[CÓDIGO]**

`Cargos.Description/Requirements`, `Company.BusinessActivity/Address`, `Portals.Icon`,
`PortalSections.Icon`, `Portals.RoleID nvarchar(450)` tienen `nvarchar(max)` o longitudes altas, pero
**son pocas filas** (catálogo); no son driver de crecimiento.

### 6.3 Datos declarados en el repositorio (no medidos aquí)

- **4.271 filas** en `Vacaciones_ReporteExcel` (declarado en `db/migrations/40_*.sql:5`; citado en
  `docs/database/02-diccionario-datos.md:390`).
- Padrón de **~3.000 empleados** como supuesto de dimensionamiento (`docs/database/09-indices-y-mantenimiento.md:194`).
- `Portal_Notificaciones` y `Notificaciones_Log`: **0 filas** verificadas (`docs/database/01-inventario-tablas.md:178-185`).

---

## 7. Qué está comprobado, qué es estimación y qué falta medir

| Afirmación | Estado | Fuente |
|---|---|---|
| Un solo proceso host (UI+API+jobs) | **Comprobado** | `README.md:8`; `despliegue.md:9-17` |
| Sin binarios de archivos en BD | **Comprobado** | Configuraciones EF; `ReporteExcelImportService.cs:191` |
| JSON/HTML son `nvarchar(max)` | **Comprobado** | Configuraciones citadas en §5.2 |
| 89 tablas/vista en inventario | **Comprobado (documental)** | `docs/database/01-inventario-tablas.md:235` |
| 4 tablas obsoletas no existen | **Comprobado (documental)** | `19_*.sql:35-44`; `06-riesgos.md:27-50` |
| Crecimiento append-only de históricos | **Comprobado (código)** | Ver `02-matriz-crecimiento-por-modulo.md` |
| Bytes/fila y MB/tabla | **Estimado** | §6 |
| Conteo real, tamaño, índices, crecimiento mensual | **Pendiente producción** | `03-auditoria-produccion.sql` |
| SKU/región/auto-pause de Azure SQL y plan App Service real | **Pendiente producción** | `05-metricas-azure-requeridas.md` |

---

## 8. Referencias principales

- `README.md` (arquitectura, datos, seguridad, despliegue).
- `docs/operaciones/despliegue.md` (App Service, Key Vault, configuración).
- `docs/database/01-inventario-tablas.md` y `05-ciclo-vida.md` (inventario y clasificación).
- `docs/database/06-riesgos.md`, `09-indices-y-mantenimiento.md`, `10-plan-limpieza-progresivo.md`.
- `docs/modulos/administracion/optimizacion-planificador-serverless.md` (pausa y scheduler).
- `src/Ibr.Infrastructure/Persistence/IbrDbContext.cs` y `Configurations/*` (modelo real).
- `db/migrations/01..92` (DDL, seeds de cron, tablas temporales y de archivo).

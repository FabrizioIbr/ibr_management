# Implementación Fase 3 — Backend de Ceses y Liquidaciones

> Validación funcional y contratos para el portal: ver [`validacion-fase3-1.md`](validacion-fase3-1.md).

> **Estado:** backend funcional implementado y probado. No se implementó portal interno/externo, OTP, correos ni cron productivo. No se ejecutaron migraciones (los scripts 70–74 ya estaban aplicados; se verificó el esquema). No se hizo commit ni despliegue.
>
> **Fecha:** 2026-11-30 · **Suite:** 568 pruebas verdes (`dotnet test`).

---

## 1. Archivos nuevos y modificados

### 1.1 Dominio

| Archivo | Contenido |
|---|---|
| `src/Ibr.Domain/Entities/CesadoProceso.cs` | Expediente con fotografía laboral, verificación y auditoría. |
| `src/Ibr.Domain/Entities/CesadoProcesoActivo.cs` | Evidencia/snapshot de activo por expediente. |
| `src/Ibr.Domain/Entities/CesadoProcesoHistorial.cs` | Bitácora del expediente. |
| `src/Ibr.Domain/Entities/CesadoProcesoEstado.cs` | Catálogo cerrado de estados. |
| `src/Ibr.Domain/Entities/ZohoKardex.cs` | `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial` y estados de activo. |
| `src/Ibr.Domain/Entities/TrasladoActivos.cs` | `TrasladoActivos` y `TrasladoActivosHistorial`. |
| `src/Ibr.Domain/Entities/ZohoSyncEntities.cs` | `ZohoSyncEstado`, `ZohoSyncLog` y modos/módulos. |
| `src/Ibr.Domain/Entities/PortalExternoEntities.cs` | `PortalExternoAcceso`, `PortalExternoConsultaLog` y estados. |
| `src/Ibr.Domain/Entities/EmployeePeriod.cs` | + `CompanyID`, `CesadoProcesoID`, `VinculoLaboralId`, `MotivoCese`, `CreadoEl`. |

### 1.2 Persistencia EF Core

| Archivo | Contenido |
|---|---|
| `Persistence/Configurations/CesadoProcesoConfigurations.cs` | `CesadoProceso`, `CesadoProcesoActivos`, `CesadoProcesoHistorial` (tablas, columnas, CHECK, índices, RowVersion, FKs NO ACTION). |
| `Persistence/Configurations/ZohoKardexConfigurations.cs` | Kardex, detalle e historial. |
| `Persistence/Configurations/TrasladoActivosConfigurations.cs` | Solicitudes e historial. |
| `Persistence/Configurations/ZohoSyncConfigurations.cs` | Estado/cursor y bitácora de sync. |
| `Persistence/Configurations/PortalExternoConfigurations.cs` | Acceso y consulta externa. |
| `Persistence/Configurations/EmployeePeriodConfiguration.cs` | Enlace al expediente y empresa. |
| `Persistence/IbrDbContext.cs` | `DbSet` de las 12 entidades del módulo. |

### 1.3 Aplicación

| Archivo | Contenido |
|---|---|
| `Application/Ceses/Catalogos.cs` | `SolicitudEstadoCatalogo` (mensajes públicos y estados excepcionales), `TipoEventoCatalogo`, `OrigenEvidenciaCatalogo`. |
| `Application/Ceses/CesesClaves.cs` | SHA-256 determinista para `ExpedienteClave`, `EvidenciaClave`, `EventoClave` y `VinculoLaboralId`. |
| `Application/Ceses/CesesDtos.cs` | DTOs y requests del módulo. |
| `Application/Ceses/ICesesServices.cs` | Contratos `ICesadoService`, `IBukEmployeeIndividualService`, `IZohoKardexReader`, `IZohoKardexSyncService`, `IZohoTrasladoSyncService`, `IActivoVerificacionService`, `ILiberacionService`. |
| `Application/Buk/IBukSyncService.cs` | + `FindLinksByDocumentAsync` y `RefreshEmployeeAsync`. |

### 1.4 Infraestructura

| Archivo | Contenido |
|---|---|
| `Infrastructure/Zoho/ZohoKardexReader.cs` | Cliente de solo lectura de Zoho CRM v8 (Search API por `Name`, detalle por id, paginación, reintentos 429/5xx). No usa COQL. |
| `Infrastructure/Ceses/ZohoKardexSyncService.cs` | Upsert idempotente de Kardex + detalle + historial. |
| `Infrastructure/Ceses/ZohoTrasladoSyncService.cs` | Upsert idempotente de solicitudes, historial y asociación a expediente. |
| `Infrastructure/Ceses/ActivoVerificacionService.cs` | Verificación de activos, snapshot en `CesadoProcesoActivos` y estado del expediente. |
| `Infrastructure/Ceses/LiberacionService.cs` | Evaluación de liberación administrativa. |
| `Infrastructure/Ceses/CesadoService.cs` | CRUD de expedientes, diagnóstico, confirmación de liberación y auditoría. |
| `Infrastructure/Ceses/BukEmployeeIndividualService.cs` | Búsqueda local y refresco individual desde BUK. |
| `Infrastructure/Ceses/CesesHistorialWriter.cs` | Escritura idempotente de eventos del expediente. |
| `Infrastructure/Buk/BukSyncService.cs` | + búsqueda por documento y refresco individual reutilizando reglas existentes. |
| `Infrastructure/DependencyInjection.cs` | Registro de todos los servicios del módulo. |

### 1.5 API y pruebas

| Archivo | Contenido |
|---|---|
| `src/Ibr.Api/Controllers/CesesController.cs` | Endpoints internos autorizados. |
| `tests/Ibr.Tests/CesesFase3Tests.cs` | 20 pruebas del módulo (SQLite en memoria + Zoho simulado). |
| `tests/Ibr.Tests/BukSyncServiceTests.cs` | +2 pruebas: vínculos por documento y refresco individual con cese/reingreso. |

---

## 2. Arquitectura implementada

```
CesesController
  ├─ ICesadoService ── CesadoService ── CesesHistorialWriter
  │      └─ ILiberacionService ── LiberacionService
  ├─ IActivoVerificacionService ── ActivoVerificacionService
  │      ├─ IZohoKardexSyncService ── ZohoKardexSyncService ── IZohoKardexReader
  │      └─ IZohoTrasladoSyncService ── ZohoTrasladoSyncService ── IZohoKardexReader
  └─ IBukEmployeeIndividualService ── BukEmployeeIndividualService ── IBukSyncService
```

- Se reutilizan `IZohoAuthService`, `IHttpClientFactory`, `TimeProvider`, `IImpersonationWriteGuard`, las políticas de Remuneraciones y el modelo EF existente.
- No se creó ninguna tabla nueva.
- No se tocó el módulo de vacaciones, MPAV ni el script 40.

---

## 3. Reglas de negocio implementadas

### 3.1 Expedientes
- Un expediente exige `EmployeeID`, `FechaIngreso` y `FechaCese`.
- No se permite crear un expediente oficial sobre un vínculo activo sin cese confirmado (`Employee.Status == activo` y sin `FechaCese`).
- `ExpedienteClave` = SHA-256 de `EmployeeID|FechaIngreso|FechaCese|CompanyID`; índice único filtrado.
- Un empleado con reingreso puede tener varios expedientes (claves distintas).
- La fotografía laboral queda congelada en el expediente; no se recalcula desde `Empleados.HireDate`.
- La creación y actualización registran eventos en `CesadoProcesoHistorial`.
- La desactivación es lógica: `SeguimientoActivo=0`, `EstadoGeneral=Anulado` (si no estaba cerrado) y motivo auditado.

### 3.2 BUK individual
- Se agregó `FindLinksByDocumentAsync` y `RefreshEmployeeAsync` a `IBukSyncService`.
- `RefreshEmployeeAsync`:
  - Consulta `GET employees/{id}` (solo lectura).
  - Actualiza solo ese vínculo local reutilizando `UpsertEmployeesAsync`.
  - Si BUK confirma cese, aplica `ApplyCeseAsync` (mismas reglas de acceso, portales y alertas).
  - No incrementa `MissingSyncs`.
  - No dispara sincronizaciones generales ni importa históricos masivos.
  - Si el vínculo es de otra empresa, no lo importa.
- Reingreso: `UpsertEmployeesAsync` archiva `EmpleadoPeriodos` y limpia el cese.

### 3.3 Zoho
- `ZohoKardexReader` usa Search API `criteria=(Name:equals:DOCUMENTO)`.
- Valida coincidencia exacta del documento en cliente.
- Consulta todos los Kardex coincidentes y luego el detalle por `id` para obtener `DETALLE_DE_EQUIPOS`.
- Paginación por `page_token` hasta 20 páginas; reintentos controlados en 429/5xx.
- No usa COQL, no descarga los 24,509 registros y no escribe en Zoho.

### 3.4 Persistencia del Kardex
- Upsert por `ZohoRecordId`; detalle por `(ZohoKardexID, ZohoDetalleRecordId)`.
- `HashOrigen` evita reescribir si nada cambió.
- Los cambios de estado generan `ZohoKardexHistorial` con `EventoClave` determinista.
- Una reasignación posterior (DESASIGNADO → ASIGNADO) genera un evento nuevo porque la clave incluye fecha y valores.
- Si Zoho falla, no se elimina ni sobrescribe la evidencia previa.

### 3.5 Verificación de activos
- `ASIGNADO` / `ASIGNADO TEMPORAL` → evidencia pendiente (`Con activos` o `En devolucion`).
- `DESASIGNADO` → desasignación registrada (`Sin activos confirmados`).
- `DESASIGNADO TEMPORAL` / desconocido → `Discrepancia`.
- Kardex inexistente o vacío → `Sin evidencia` (nunca “sin activos”).
- Error de Zoho → no degrada el estado previo.
- `TieneActivoEmpresa` (declaración) no se modifica; `TieneActivoVerificado` refleja la verificación efectiva.
- Se guarda snapshot en `CesadoProcesoActivos` (tipo, identificador, serie, estado, fechas).

### 3.6 Asociación solicitud → expediente
- Coincidencia exacta de `FechaCese` si la solicitud la informa.
- Si no, ventana configurable: 4 días antes de `FechaIngreso` y 120 días después de `FechaCese`.
- Si hay más de un expediente candidato, `CesadoID` queda `NULL` (ambigüedad) y no se fuerza la asociación.
- `SIN CONTABILIZAR` es huérfana/no relevante para el flujo automático y no bloquea la liberación.
- Las solicitudes históricas de otro vínculo no se asocian por DNI sin coincidencia de fechas.

### 3.7 Liberación
- Evalúa el expediente completo (activos + solicitudes relevantes), no solo la última solicitud.
- No propone liberación si hay activos `ASIGNADO/TEMPORAL`, temporales, desconocidos, discrepancias o solicitudes relevantes abiertas.
- `CARGO REGISTRADO` es cierre final, pero una solicitud finalizada no libera por sí sola.
- `RECHAZADO`/`DESISTIDO` se consideran excepciones resueltas.
- Ruta alternativa sin activos confirmados: `TieneActivoEmpresa=false` + Kardex desasignado + sin solicitudes abiertas.
- No infiere liberación desde `VALIDACION_FINANZAS` ni `ESTATUS_DE_ATENCION`.
- La confirmación exige fecha oficial explícita; no se inventa `FechaLiberacionAdmin`.

### 3.8 Liquidación y descuentos
- Se conservan `Liquidacion`, `NetoLbs`, `TieneActivoEmpresa`, `TieneDescuentoEquipo`, comentarios y fechas administrativas.
- Las actualizaciones solo escriben campos enviados (no sobrescriben decisiones manuales con `null`).
- No se modifica `NetoLbs` automáticamente ni se infiere descuento desde Zoho.
- El envío de macros no se trata como pago.

### 3.9 Auditoría
- `CesadoProcesoHistorial`: creación, actualización, verificación, liberación, desactivación.
- `ZohoKardexHistorial` y `TrasladoActivosHistorial`: cambios de estado de equipos/solicitudes.
- `CesadoProcesoActivos`: snapshot de evidencia.
- `EventoClave` evita duplicados por reintento.
- `EsPublico`/`MensajePublico` separan lo interno de lo publicable.

---

## 4. Endpoints internos

| Método | Ruta | Política | Uso |
|---|---|---|---|
| GET | `/api/ceses/expedientes` | `RemuneracionesRead` | Listado con filtros (texto, estado, inactivos). |
| GET | `/api/ceses/expedientes/diagnostico` | `RemuneracionesRead` | Diagnóstico de los 325 expedientes. |
| GET | `/api/ceses/expedientes/{id}` | `RemuneracionesRead` | Detalle completo. |
| POST | `/api/ceses/expedientes` | `RemuneracionesWrite` | Crear expediente. |
| PUT | `/api/ceses/expedientes/{id}` | `RemuneracionesWrite` | Actualizar datos administrativos. |
| POST | `/api/ceses/expedientes/{id}/desactivar` | `RemuneracionesWrite` | Desactivación lógica. |
| POST | `/api/ceses/expedientes/{id}/verificar-activos` | `RemuneracionesWrite` | Sincroniza y verifica activos. |
| POST | `/api/ceses/expedientes/{id}/evaluar-liberacion` | `RemuneracionesRead` | Propuesta de liberación. |
| POST | `/api/ceses/expedientes/{id}/confirmar-liberacion` | `RemuneracionesWrite` | Confirmación con fecha oficial. |
| POST | `/api/ceses/expedientes/{id}/sincronizar-zoho` | `RemuneracionesWrite` | Sync Kardex + solicitudes. |
| GET | `/api/ceses/empleados?term=` | `RemuneracionesRead` | Búsqueda local de empleados. |
| GET | `/api/ceses/buk/vinculos?connectionId=&documento=` | `RemuneracionesRead` | Vínculos históricos de BUK. |
| POST | `/api/ceses/buk/refrescar` | `RemuneracionesWrite` | Refresco individual de un vínculo. |

> Todos los GET/POST pasan por las políticas existentes de Remuneraciones. Las escrituras llaman a `IImpersonationWriteGuard`; bajo suplantación se deniegan.

---

## 5. Pruebas

- **Nuevas:** 20 en `CesesFase3Tests` + 2 en `BukSyncServiceTests`.
- **Cobertura nueva:** empleado activo/inactivo, cese individual, reingreso, duplicidad, Kardex inexistente/vacío/múltiple, asignado/temporal/desasignado, idempotencia, reasignación, error de Zoho, asociación inequívoca/ambigua, solicitud abierta, `SIN CONTABILIZAR`, rutas de liberación, auditoría, catálogo y claves deterministas.
- **Resultado:** `dotnet test` → **568 superadas, 0 fallidas, 0 omitidas**.
- Subconjunto Ceses + BUK: **49 superadas**.
- No se usaron datos reales de los 325 expedientes; se usó SQLite en memoria y Zoho simulado.

---

## 6. Compatibilidad SQL Server

- Se verificó la base real `ibr_management`: las 14 tablas existen, las columnas/FKs/índices/CHECK de 70–74 están aplicadas (incluido el script 72, ya con 67 columnas en `TrasladoActivos`).
- Los mapeos EF respetan nombres, longitudes, precisión, nulabilidad, `RowVersion`, índices filtrados, CHECK y `NO ACTION`.
- No se ejecutó ninguna migración en esta fase.
- `dotnet build` de `Ibr.Infrastructure`, `Ibr.Api` y `Ibr.Web` (a directorio temporal por el proceso `Ibr.Web` en ejecución) terminó sin errores ni advertencias.

---

## 7. Limitaciones y pendientes

1. **Portal interno definitivo** y **portal externo del extrabajador**: no implementados.
2. **OTP, correos reales y enlaces públicos**: no implementados.
3. **Cron productivo**: no activado. Los servicios están listos para un `IIntegrationJob` futuro.
4. **Backfill de los 325 expedientes**: no ejecutado. `DiagnoseAsync` reporta faltantes y duplicados; no se completan fechas con `HireDate` sin verificación.
5. **Zoho `Modified_Time`**: no confirmado para cabeceras. La sync actual es bajo demanda por documento; el incremental queda para cuando se valide `If-Modified-Since`.
6. **COQL**: no disponible por scope (`OAUTH_SCOPE_MISMATCH`). No se usa.
7. **Catálogo de estados excepcionales**: el mensaje público es neutro hasta que el negocio valide motivos.
8. **`SIN CONTABILIZAR`**: tratado como huérfano provisional; no se elimina de Zoho ni de la evidencia local.
9. **`PERSONAL_CESADO_SIN_EQUIP` y `CONFIRMACION_INVENTARIO`**: no se usan aún; quedan como fuentes complementarias.
10. **Script 40**: no se ejecutó ni se tocó.
11. **Integridad pendiente:** durante la implementación se detectó que `EmpleadoPeriodos.CompanyID` no tenía FK física. Se preparó `db/migrations/75_2026-11-30_empleado_periodos_company_fk.sql` (idempotente, no ejecutado). La aplicación funciona sin ella; se recomienda aplicarla con aprobación.

---

## 8. Preparación para el portal interno

El backend ya expone:
- Listado y detalle de expedientes con estados de verificación y liberación.
- Evidencia de activos y solicitudes.
- Diagnóstico de expedientes históricos.
- Auditoría separada interno/público.

Para el portal interno falta:
- Páginas Blazor en `Components/Portals/CesesLiquidaciones`.
- Registro de portal/secciones en `Portals`/`PortalSections`.
- Componentes `SchemaDataGrid`/`SchemaForm` y permisos por sección.
- UI de verificación/liberación y visor de evidencia.

Para el portal externo falta:
- Servicio de tokens + OTP (el esquema `PortalExternoAcceso` ya existe).
- Endpoint público con token hash, expiración, revocación y auditoría.
- Vista pública que solo lea `EsPublico=1` y `MensajePublico`.
- Correo real y plantillas.

---

## 9. Inventario y diccionario actualizados

Se añadieron las secciones de Ceses y Liquidaciones a:
- `docs/database/01-inventario-tablas.md`
- `docs/database/02-diccionario-datos.md`

Las tablas nuevas son: `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial`, `CesadoProcesoActivos`, `CesadoProcesoHistorial`. Las tablas ampliadas son: `CesadoProceso`, `EmpleadoPeriodos`, `TrasladoActivos`, `ZohoSyncEstado`, `ZohoSyncLog`, `PortalExternoAcceso`, `PortalExternoConsultaLog`.

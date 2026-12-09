> **Nota de vigencia (2026-12-09):** se actualiza la cuenta a los scripts **existentes** (92 migraciones y 22 consultas en `db/queries`). El **estado de aplicaci�n** por entorno no se verific� en esta fase; no se afirma que est�n aplicadas.

# Auditoría integral de la base de datos `ibr_management`

> **Estado: auditoría cerrada (2026-11-30).** Ver [14-cierre-auditoria.md](14-cierre-auditoria.md).
>
> **Diagnóstico de solo lectura en su mayor parte.** Durante la auditoría no se ejecutó `DROP`, `DELETE`,
> `TRUNCATE`, `ALTER`, ni migraciones; no se renombró ninguna tabla. En el **cierre** se aplicaron solo dos
> correcciones comprometidas: la neutralización del riesgo de `Positions` en `/api/users` (3 archivos de
> código) y la protección del script `40` (aborto con `THROW` + `RETIRADOS.md`). No hubo commit ni
> despliegue, y este paquete documental **no autoriza** ningún borrado: toda eliminación requiere
> aprobación posterior (§ [10-plan-limpieza-progresivo.md](10-plan-limpieza-progresivo.md)).

## 1. Alcance y método

| Aspecto | Detalle |
|---|---|
| Base auditada | `ibr_management` (SQL Server / Azure SQL Database) |
| Repositorio | `Ibr.Management` — Blazor Server + API + EF Core 10 |
| Objetos inventariados | **76 tablas + 1 vista** (`dbo.vw_Solicitudes_Vacaciones_Limpio`) |
| Tablas mapeadas por EF Core | **50** = 46 `DbSet` + 4 puentes `UsingEntity` (46 configuraciones en 43 archivos) |
| Tablas sin mapeo EF | **26** (12 de portal externo/Zoho, 9 de staging/remapeo, 2 respaldos, 1 legacy nunca usada, 2 del Centro de Notificaciones) |
| Scripts revisados | 92 migraciones (`db/migrations/01..92`) + 22 consultas (`db/queries`) + baseline (`db/baseline`, vacío) |

### 1.1 Limitación material de esta auditoría

**No hubo acceso a la instancia de SQL Server durante la auditoría.** El ejecutor de comandos del
entorno falla al inicializar el proceso (`0xC0000142`, DLL init failure) en todo intento, por lo que no
fue posible conectarse con `sqlcmd`, `sqlpackage` ni EF. En consecuencia:

- Lo que se afirma sobre **tablas, columnas, claves, FK, índices y cronología** proviene del **DDL
  versionado** (`db/migrations/*.sql`), de las **configuraciones EF** (`src/Ibr.Infrastructure/Persistence/Configurations/*.cs`),
  de los **comentarios de código** y de los **registros de catálogo** (`MaestrosCatalogRegistry`). Es
  evidencia verificable y trazable, no una suposición.
- Lo que **solo puede responderse consultando la BD** —filas reales, tamaño en páginas, fragmentación,
  estadísticas de uso (`sys.dm_db_index_usage_stats`), existencia efectiva de cada objeto, triggers/SP
  creados por fuera del repositorio— queda marcado como **`Sin verificar`** y se resuelve ejecutando
  [`verificacion/`](verificacion/) antes de cualquier decisión destructiva.

Esta separación es deliberada: es la diferencia entre «lo dice el repositorio» y «lo dice el servidor».
Ninguna recomendación de eliminación se apoya en un dato `Sin verificar`.

### 1.2 Fuentes de evidencia usadas

| Evidencia | Uso en esta auditoría |
|---|---|
| `db/migrations/01..92` | DDL real: creación, alteración, borrado, FK, índices, CHECK, datos semilla |
| `src/Ibr.Infrastructure/Persistence/IbrDbContext.cs` | 46 `DbSet` (49 tablas contando puentes) |
| `…/Configurations/*.cs` (43 archivos) | `ToTable`/`HasColumnName`: el nombre SQL real |
| `…/Maestros/MaestrosCatalogRegistry.cs` | **acceso dinámico por reflexión**: 15 catálogos que consultan y escriben tablas sin un `db.X` explícito |
| `…/Vacations/VacationLedgerConsolidatorService.cs` | SQL crudo sobre `vw_Solicitudes_Vacaciones_Limpio` |
| Comentarios de código (`VacationAdminService`, `VacationMasterCutoff`) | **prueba de qué scripts destructivos se aplicaron** |
| `db/LEEME.md`, `db/ANALISIS-ESQUEMA.md`, `docs/historico/diccionario-datos.md` | documentación previa, contrastada y corregida aquí |
| `docs/operaciones/deuda.md`, `docs/decisiones/*` | deuda declarada y reglas innegociables |

## 2. Resumen ejecutivo

**Estado general: esquema sano en el núcleo, con cuatro focos de riesgo reales y una deuda
documental severa.**

1. **El modelo EF está desalineado con el esquema vivo en 4 entidades.** Los scripts `19` y `40`
   borraron tablas que siguen mapeadas en `IbrDbContext`: `Vacaciones_Periodos`,
   `Vacaciones_MasterSnapshot`, `Vacaciones_MasterState`, `Auditoria_Discrepancias` (script 19) y,
   si se aplicara, `Vacaciones_ReporteExcel`/`Vacaciones_Cierres`/`Vacaciones_AsignacionBorrador`/
   `Vacaciones_Movimientos_Auditoria` (script 40). El código lo confirma literalmente:
   `VacationAdminService.cs:128` («ya no existen»), `VacationMasterCutoff.cs:6` y
   `VacationAdminService.cs:311` («fue eliminada»). Hoy no fallan porque **nadie consulta esos `DbSet`**;
   es deuda latente, no error activo. Ver [06-riesgos.md](06-riesgos.md#r1).
2. **El script `40_…_drop_tablas_simplificacion.sql` es hoy peligroso y está obsoleto.** Declara
   eliminar tablas que el código **volvió a adoptar** (`Vacaciones_ReporteExcel` alimenta la Capa 1 y
   `Vacaciones_AsignacionBorrador` sostiene los borradores). Ejecutarlo rompería importación de Base
   Maestra, consolidación C4 y borradores. Debe marcarse como **no aplicable / supersedido**.
3. **Conviven dos modelos de saldos de vacaciones.** El «libro de movimientos» (`Vacaciones_Movimientos`
   + `Solicitud_Asignaciones`, migración 36) y la cadena Excel `C1→C4` (`Vacaciones_ReporteExcel` →
   `Vacaciones_LedgerFinal`, migración 19) calculan el mismo dominio en paralelo; `Vacaciones_LedgerFinal`
   es hoy la fuente más leída del portal. Es **duplicidad funcional con evidencia**, no sospecha.
4. **Hay tablas de otro consumidor dentro de esta base.** `CesadoProceso`, `TrasladoActivos*`,
   `ZohoKardex*`, `ZohoSync*`, `PortalExterno*` (12 tablas, scripts 56 y 70–73) **no tienen ninguna
   referencia** en este repositorio: pertenecen al portal externo / ceses-liquidaciones. **No son
   obsoletas** y **no deben tocarse desde este proyecto**.
5. **El staging de remapeo está intacto y en espera** (`Remapeo_Lotes` + 5 tablas `*_Temp`), tal como
   exige la consideración especial del encargo. Se documenta, se protege y **no se propone su borrado**.
6. **No existe baseline del esquema vivo.** `db/baseline/` solo contiene `.gitkeep`; `db/LEEME.md:26`
   asume un `00_baseline.sql` que no está en el repositorio. El esquema de referencia es, hoy, la suma
   de los scripts existentes aplicados manualmente y de forma selectiva. Esto es la causa raíz de todo el *drift*.
7. **La documentación de datos estaba desactualizada.** `docs/historico/diccionario-datos.md` describe columnas que
   ya no existen (`Empleados.BukEmployeeID`, `SourceHash`, `LastChangedAt`; `Usuarios.Email`, `AppRole`,
   `PasswordHash`) y omite otras vigentes (`Empleados.TipoDocumento`, `NumeroDocumento`, `Departamento`,
   `MissingSyncs`, `BossIDMap`; `Portals.Code`), y no cubre 53 de las 74 tablas. Este paquete lo sustituye
   (§ [02-diccionario-datos.md](02-diccionario-datos.md)).
8. **El modelo EF declara 4 CHECK constraints; el servidor tiene ~25.** Las demás restricciones viven solo
   en SQL Server (migraciones), por lo que la suite de pruebas sobre SQLite valida un esquema **más laxo**
   que producción ([R7](06-riesgos.md#r7)).

## 3. Cómo leer este paquete

| Documento | Para qué sirve |
|---|---|
| [01-inventario-tablas.md](01-inventario-tablas.md) | Las 74 tablas + 1 vista, con clasificación y evidencia |
| [02-diccionario-datos.md](02-diccionario-datos.md) | Columnas, tipos, PK, FK, índices, defaults por tabla |
| [03-dominios-y-er.md](03-dominios-y-er.md) | Agrupación por dominio y diagramas ER Mermaid por módulo |
| [04-matriz-codigo-tablas.md](04-matriz-codigo-tablas.md) | Qué servicio/componente toca cada tabla, y el acceso dinámico |
| [05-ciclo-vida.md](05-ciclo-vida.md) | Clasificación de ciclo de vida con criterio y condición de salida |
| [06-riesgos.md](06-riesgos.md) | Riesgos técnicos priorizados (R1…R12) con impacto y mitigación |
| [07-consolidacion.md](07-consolidacion.md) | Duplicidades funcionales justificadas y candidatos a consolidar |
| [08-candidatos-eliminacion.md](08-candidatos-eliminacion.md) | Candidatos a eliminación **futura**, con precondiciones |
| [09-indices-y-mantenimiento.md](09-indices-y-mantenimiento.md) | Índices faltantes/sobrantes y rutina de mantenimiento |
| [10-plan-limpieza-progresivo.md](10-plan-limpieza-progresivo.md) | Plan por fases, reversible y con puertas de aprobación |
| [11-hallazgos-verificados.md](11-hallazgos-verificados.md) | Plantilla que cierra los `Sin verificar` al ejecutar el SQL contra la BD |
| [12-auditoria-utilizacion-efectiva.md](12-auditoria-utilizacion-efectiva.md) | **Fase 2**: qué tablas se usan de verdad, con matriz de productor/consumidor y código desconectado |
| [13-decisiones-arquitectonicas.md](13-decisiones-arquitectonicas.md) | **Fase 3 y cierre**: decisión sobre MPAV, alertas, entidades huérfanas, `Positions`, script 40 y tablas desconocidas |
| [verificacion/](verificacion/) | SQL **de solo lectura** para cerrar todo lo `Sin verificar` |

## 4. Las siete categorías de clasificación

Se aplican literalmente, con una regla anti-falso-positivo tomada del encargo: **la ausencia de entidad
EF o un contador de lecturas bajo NO convierten una tabla en obsoleta.**

| Categoría | Criterio de asignación |
|---|---|
| **Activa** | Escrita o leída por código en producción (EF, SQL crudo o catálogo dinámico) o por un job programado |
| **Preparada para implementación** | Creada por script, sin consumidor todavía, con propósito declarado y fecha futura |
| **Staging o remapeo** | Almacén intermedio de un proceso de reconstrucción/remapeo en curso |
| **Histórica** | Contiene o contendrá hechos pasados; se conserva por trazabilidad, no se escribe más |
| **Respaldo** | Copia física de otra tabla, con fecha en el nombre |
| **Obsoleta** | Sin consumidor y sin propósito futuro declarado; su retiro es posible tras validación |
| **Sin verificar** | La evidencia estática no alcanza; requiere consulta a la BD o al dueño del proceso |

## 5. Reglas que este paquete respeta

1. **No se renombra nada.** Los nombres reales en español son el contrato; el puente es la configuración EF (`AGENTS.md` §7).
2. **`Log_Impersonation` no se toca** salvo su ciclo de vida (`AGENTS.md` §4); aquí solo se documenta.
3. **Temp/Tempo de vacaciones quedan protegidas** hasta que el remapeo cierre con validación de consistencia y reversión.
4. **Ninguna eliminación se propone sin precondición verificable** ni sin dueño que apruebe.
5. **Toda afirmación lleva evidencia** (`archivo:línea` o script + línea).

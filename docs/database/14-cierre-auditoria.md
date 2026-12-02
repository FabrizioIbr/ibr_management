# 14 · Cierre formal de la auditoría de base de datos

**Fecha de cierre:** 2026-11-30 · **Base:** `ibr_management` · **Alcance:** inventario, uso efectivo y
decisiones arquitectónicas.

> **Estado: AUDITORÍA CERRADA.** Se completaron las tres fases (inventario y clasificación → utilización
> efectiva → decisiones) y las dos correcciones críticas comprometidas (`Positions` y script 40).
> Queda un conjunto acotado de **verificaciones pendientes que no bloquean** el avance, salvo dos
> excepciones marcadas en §5.

## 1. Qué se auditó y con qué evidencia

| Fase | Documento | Resultado |
|---|---|---|
| 1 · Inventario, dominios, riesgos | [README](README.md), [01](01-inventario-tablas.md)–[11](11-hallazgos-verificados.md) | 76 tablas + 1 vista inventariadas, 12 riesgos, plan de limpieza por fases |
| 2 · Utilización efectiva | [12](12-auditoria-utilizacion-efectiva.md) | Matriz productor/consumidor; detección de código desconectado |
| 3 · Decisiones | [13](13-decisiones-arquitectonicas.md) | MPAV reservado para V2; alertas a completar por fases; retiro de entidades huérfanas |
| Cierre | este documento | Hechos verificados en SQL Server, correcciones aplicadas y handoff |

**Corrección de método registrada:** la Fase 2 afirmó por error que `PlanningCenterPresenter` no se
inyectaba (grep limitado a `*.cs`). La Fase 3 lo corrigió y el documento 12 lleva la nota. Se deja
constancia porque la conclusión cambió: MPAV **no** está muerto, está **a medio conectar**.

## 2. Hechos verificados en SQL Server (cierre)

| # | Hecho | Consecuencia |
|---|---|---|
| 1 | `Portal_Notificaciones` **existe**, 0 registros | Infraestructura lista, nunca usada |
| 2 | `Notificaciones_Log` **existe**, 0 registros | Ídem |
| 3 | FK `Notificaciones_Log.PortalNotificacionId → Portal_Notificaciones.Id` | Par normalizado cabecera/detalle (1:N) |
| 4 | **No** hay dependencias SQL declaradas adicionales | Ningún SP, vista, función ni trigger las consume |
| 5 | **No** existe FK `Portal_Notificaciones.PortalId → Portals` | Destino de `PortalId` sin definir |

### 2.1 Clasificación

Ambas tablas: **`Preparada para funcionalidad futura` → futuro Centro de Notificaciones Empresariales.**

- **Conservar.** No eliminar, no renombrar, no migrar, no añadir FK sin aprobación.
- **No implementar todavía** el centro de notificaciones.
- **Regla de arquitectura registrada:** no se creará otro subsistema de notificaciones sin evaluar antes
  este par junto con `GraphMailService`, `IntegrationSchedulerService`, `Vacaciones_Notificaciones` y
  `Planificacion_Envios`.

**Reutilización evaluada** ([13 §6.3](13-decisiones-arquitectonicas.md#63-evaluación-de-reutilización-obligatoria-antes-de-crear-nada-nuevo)):
el par **complementa** los outbox existentes con la dimensión «portal». La tubería objetivo a futuro es
`dominio → Portal_Notificaciones → Notificaciones_Log → job de despacho → GraphMailService`, reutilizando
`IIntegrationJob` y el cron en `IntegrationEndpoints`.

**Decisiones bloqueantes antes de usarlas** ([13 §6.4](13-decisiones-arquitectonicas.md#64-decisiones-pendientes-antes-de-implementar-no-en-esta-fase)):
destino de `PortalId`, columnas exactas, alcance (correo vs in-app), retención del log, clave de
idempotencia y propietario funcional.

## 3. Correcciones aplicadas en el cierre

### 3.1 `Positions` — riesgo de error 500 eliminado

**Problema:** `GET /api/users` proyectaba `user.Position.PositionName`, lo que obligaba a un `JOIN` con el
catálogo legacy `Positions`. Si esa tabla no existe (el propio catálogo la declara «no publicada»), el
endpoint fallaba con *Invalid object name*.

**Solución aplicada (código, no esquema):**

| Archivo | Cambio |
|---|---|
| `src/Ibr.Infrastructure/Users/UserService.cs` | Sonda de existencia del catálogo; si existe, se mantiene el comportamiento actual (incluye `PositionName`); si no, se consulta sin la navegación y se devuelve `null` |
| `src/Ibr.Application/Users/UserDto.cs` | `PositionName` pasa a `string?` |
| `src/Ibr.Application/Users/UserSummaryDto.cs` | `PositionName` pasa a `string?` |

**Por qué así:** **no** se recrea `Positions` (prohibido por el encargo), **no** se rompe el contrato de
`/api/users` (sigue siendo una lista de `UserSummaryDto`) y **no** se altera la salida cuando la tabla
existe — por eso los tests existentes que siembran `Positions` y esperan `"Developer"` siguen siendo
válidos.

**Deuda residual:** el catálogo `posiciones` de Maestros sigue registrado y `MaestrosServiceTests` lo
ejercita. Si la tabla no existe, abrir `/admin/posiciones` fallaría. Es una ruta **no publicada** (sin
entrada de menú), por lo que se acepta como riesgo residual documentado; retirar el catálogo exige
actualizar sus tests y se hará junto con la convergencia de identidad (C4).

> **Verificación pendiente:** no fue posible ejecutar `dotnet build` / `dotnet test` en este entorno
> (el ejecutor de comandos falla con `0xC0000142`). El cambio es de superficie mínima y no altera firmas
> usadas por otros consumidores, pero **debe compilarse y probarse antes de desplegar**.

### 3.2 Script 40 — retirado y protegido

**Problema:** `40_2026-11-24_drop_tablas_simplificacion.sql` eliminaría 8 tablas, de las cuales **dos
están en uso** (`Vacaciones_ReporteExcel` de la Capa 1 con 4.271 filas y `Vacaciones_AsignacionBorrador`).

**Solución aplicada:**

| Acción | Archivo |
|---|---|
| Aborto inmediato `;THROW 51140, …` antes de abrir transacción, con el motivo | `db/migrations/40_2026-11-24_drop_tablas_simplificacion.sql` |
| Registro formal de retiro (motivo, evidencia, reemplazo, procedimiento futuro) | `db/migrations/RETIRADOS.md` |
| Lista roja actualizada y scripts 70–74 documentados | `db/migrations/LEEME.md` |

**Qué se preservó:** el contenido histórico del script queda intacto (solo se antepone el aborto), no se
renombró ni se borró, y no se tocó ninguna migración **aplicada**. El script 40 nunca se aplicó, por lo
que modificar su cabecera no reescribe historia ejecutada.

**Efecto:** cualquier ejecución manual o automatizada termina con error controlado **antes** de cualquier
`DROP`.

## 4. Documentos actualizados en este cierre

| Documento | Cambio |
|---|---|
| [01-inventario-tablas.md](01-inventario-tablas.md) | 74 → **76 tablas**; nueva §13 con T75/T76 y los cinco hechos verificados; secciones renumeradas |
| [02-diccionario-datos.md](02-diccionario-datos.md) | Nueva §13 con el par de notificaciones (columnas conocidas y las pendientes); correcciones pasan a §14 |
| [03-dominios-y-er.md](03-dominios-y-er.md) | Nuevo dominio **D13** con diagrama ER y nota de la FK ausente hacia `Portals` |
| [13-decisiones-arquitectonicas.md](13-decisiones-arquitectonicas.md) | §6 reescrita con hechos verificados y evaluación de reutilización; matriz, §8.3/§8.4/§8.6 y §9–§10 actualizadas |
| [verificacion/08_centro_notificaciones.sql](verificacion/08_centro_notificaciones.sql) | Consultas para completar columnas, índices y dependencias del par |
| `db/migrations/` | `RETIRADOS.md` nuevo; script 40 protegido; `LEEME.md` con lista roja y 70–74 |

## 5. Pendientes que no bloquean (y las dos excepciones)

| # | Pendiente | Bloquea |
|---|---|---|
| 1 | Columnas exactas de `Portal_Notificaciones` / `Notificaciones_Log` | No (solo para implementarlas) |
| 2 | ¿Existe `Positions`? | No (la corrección ya es defensiva) |
| 3 | ¿Las 4 tablas MPAV tienen datos? | No |
| 4 | ¿Se generó alguna alerta? | No |
| 5 | Sección de menú de `/control-vacaciones/alertas` | No |
| 6 | Triggers/SP/jobs no declarados | No |
| **7** | **¿Existen `Vacaciones_Conciliacion` y `Planificacion_Conciliacion_Log`?** | **Sí**: si falta la segunda, conciliar un plan lanza excepción; si falta la primera, el panel de conciliaciones y la consolidación fallan |
| **8** | **¿Se aplicó el script 40?** | **Sí** (para saber si C1 existe): si se aplicó, la importación de Base Maestra ya está rota y hay que restaurar |

Ambas excepciones se resuelven con [`verificacion/07_utilizacion_efectiva.sql`](verificacion/07_utilizacion_efectiva.sql)
§8.6 (segundos, solo lectura).

## 6. Handoff · Gestión Integral de Ceses y Liquidaciones

El repositorio queda preparado para la siguiente iniciativa:

| Requisito de la iniciativa | Estado |
|---|---|
| Esquema del dominio (ceses / Zoho / portal externo) | **Ya existe**: `CesadoProceso`, `TrasladoActivos*`, `ZohoSync*`, `PortalExterno*` (scripts 56–59) y `ZohoKardex*`, `CesadoProcesoActivos/Historial` (71–73, marcados «NO ejecutar todavía») |
| Aislamiento del dominio | **Confirmado**: 0 referencias en este repositorio; no interfiere con vacaciones |
| Tablas protegidas | **Sí**: incluidas en las exclusiones de [08](08-candidatos-eliminacion.md) y [12](12-auditoria-utilizacion-efectiva.md) |
| Base de datos saneada | **Sí** en lo que respecta a riesgos de ejecución: `Positions` neutralizado y script 40 abortado |
| Notificaciones | **Preparado y sin usar**: `Portal_Notificaciones` + `Notificaciones_Log` es la base natural del centro empresarial que Ceses necesitará para avisos |
| Correo y programación | **Listos para reutilizar**: `GraphMailService` + `IntegrationSchedulerService` (cron en BD, bitácora en `IntegrationRuns`) |

**Recomendación para arrancar Ceses:** los avisos de cese y liquidación son el primer caso de uso real del
Centro de Notificaciones. Antes de escribir código, resolver las seis decisiones de
[13 §6.4](13-decisiones-arquitectonicas.md#64-decisiones-pendientes-antes-de-implementar-no-en-esta-fase) —
empezando por el destino de `PortalId`, que hoy no tiene FK.

## 7. Declaración de cumplimiento

Durante toda la auditoría y su cierre:

- **No** se eliminó ninguna tabla ni se ejecutó `DROP`, `DELETE`, `TRUNCATE` ni `ALTER`.
- **No** se ejecutó ninguna migración ni se activó ningún scheduler.
- **No** se tocó `Zoho`, `CesadoProceso` ni los portales externos.
- **No** se tocaron las tablas de remapeo histórico ni los respaldos.
- **No** se implementó el Centro de Notificaciones.
- Los únicos cambios de código fueron los tres archivos de §3.1; los de `db/migrations` fueron el aborto
  del script 40 y documentación.
- **No** hubo commit ni despliegue.

**Firma técnica:** auditoría cerrada a falta de (a) ejecutar `dotnet build` / `dotnet test` sobre el cambio
de `Positions` y (b) resolver las dos excepciones de §5.

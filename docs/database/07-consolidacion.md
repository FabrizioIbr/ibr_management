# 07 · Candidatos a consolidación

Solo se listan **duplicidades funcionales con evidencia**. Cada candidato indica qué se solapa, por qué
importa, y qué decisión hace falta. **Ningún candidato autoriza un `DROP`**: consolidar es un trabajo de
producto + migración planificada, no una limpieza.

---

<a id="c1"></a><a id="c2"></a><a id="c3"></a><a id="c4"></a><a id="c5"></a><a id="c6"></a><a id="c7"></a>

## C1 · Dos modelos de saldo de vacaciones conviviendo

**Qué se solapa**

| Modelo | Tablas | Cómo calcula | Quién lo usa |
|---|---|---|---|
| **D5 · Libro de movimientos** (script 36) | `Vacaciones_Movimientos`, `Solicitud_Asignaciones` | Suma de asientos con signo; anulación lógica; idempotencia por referencia | `VacationMovementService`, `VacationActionService`, `VacationQueueService`, `VacationPeriodRollover` |
| **D6 · Cadena Excel C1–C4** (scripts 18–19) | `Vacaciones_ReporteExcel` → `Convenios_Acumulacion`/`Acuerdos_Compra` → `Vacaciones_ApiBuk` → `Vacaciones_LedgerFinal` | Copia del Excel, ajustes locales, devengos de Buk y consolidación | `VacationLedgerConsolidatorService`, `VacationTeamService`, `IndicatorSnapshotService`, `RemuneracionesWorkbenchService` |

**Evidencia**
- Ambos modelos producen «saldo por empleado y periodo» y ambos están vivos:
  `Vacaciones_LedgerFinal` es la tabla **más leída** del portal (39 referencias en 14 archivos) y
  `Vacaciones_Movimientos` la **más escrita** por las acciones (29 referencias).
- El script `36:5-6` declara el modelo nuevo como el definitivo: «Saldos = CALCULADOS desde
  Vacaciones_Movimientos» y «El Excel viejo (ReporteExcel/LedgerFinal/ApiBuk/Stg) queda solo como
  referencia».
- **Pero** `VacationLedgerConsolidatorService.cs:692-894` sigue consolidando el Excel en
  `Vacaciones_LedgerFinal` y `VacationTeamService.ComputeBalanceFromLedger` (`:284`) sigue leyendo C4
  para el saldo visible. La cadena **no quedó como referencia: sigue siendo la fuente de pantalla**.
- El único punto de contacto entre ambos es **lógico**: `Convenios_Acumulacion.MovimientoID` y
  `Acuerdos_Compra.MovimientoID` (script 38) apuntan a movimientos, y
  `Vacaciones_ReporteExcel.LoteID`/`LedgerFinal.LoteOrigen` no son FK.

**Riesgo si no se decide:** doble fuente de verdad. Un cambio en el motor de movimientos no se refleja
en C4 hasta que corra la consolidación, y viceversa. El propio repo conserva dos políticas
contradictorias sobre `Truncas` (`db/migrations/39` crea movimientos; `db/operaciones/historico/eliminar_movimientos_truncas.sql`
los borra) — síntoma de la ambigüedad.

**Recomendación:** **no fusionar tablas**. Definir por escrito cuál es la fuente de verdad del saldo
mostrado, y convertir la otra en derivada explícita (vista o proceso) con una fecha de corte. Después de
eso, la tabla que quede como derivada podrá evaluarse para retiro. Ver [08](08-candidatos-eliminacion.md#excluidas).
**Dueño requerido:** Producto RRHH + Arquitectura.

---

## C2 · Dos bitácoras de integración con el mismo grano

**Qué se solapa:** `IntegrationRuns` (genérica: endpoint, trigger, status, contadores) y `SyncBukLog`
(específica de Buk: contadores por entidad + `Detail`).

**Evidencia**
- `IntegrationRuns` registra la corrida (`IntegrationRunner.cs:64,107`).
- `SyncBukLog` registra el **mismo** evento con otro detalle (`BukSyncService.cs:182,202,227`).
- **No hay FK entre ellas**: `SyncBukLog` no tiene `RunID`; `ZohoSyncLog` sí tiene
  `IntegrationRunID` (script 56:164). Es decir, el patrón correcto ya existe en el dominio de Zoho y no
  se aplicó a Buk.

**Recomendación:** añadir `SyncBukLog.RunID` (o `IntegrationRunID`, como en Zoho) y dejar `SyncBukLog`
como **detalle** de la corrida, no como bitácora paralela. Es un `ALTER TABLE ADD COLUMN` nullable, de
bajo riesgo, y no requiere retirar nada. **No** consolidar las dos tablas en una: el grano es distinto
(corrida vs entidad sincronizada).

---

## C3 · `Permissions` existe pero no participa de la autorización

**Qué se solapa:** hay una tabla de permisos y **tres** mecanismos de autorización que no la usan:
roles (`Roles` + `Usuarios_Roles`), portales (`Portals` + `UserPortals`) y políticas de código
(`PortalPolicies`).

**Evidencia**
- `Permissions` se crea/edita en el catálogo `permisos` (`MaestrosCatalogRegistry.cs:43`).
- **No existe** ninguna tabla puente `RolePermissions` (0 coincidencias en el repo).
- Ningún `[Authorize(Policy=…)]` ni `PortalAccessService` consulta `Permission`; la autorización real es
  rol + portal (`PortalAccessRequirement`).
- `AGENTS.md` §1 exige política explícita por endpoint: eso vive en código, no en la tabla.

**Recomendación:** **no eliminar** (es un catálogo activo y puede ser el embrión de RBAC fino). Decidir
entre: (a) declararla catálogo informativo en la documentación y en la UI; o (b) conectarla de verdad
con `Roles` mediante una tabla puente nueva. Ambas opciones son trabajo de producto. Mientras no se
decida, dejarla como está y **no** usarla como fuente de autorización.
**Dueño requerido:** Seguridad + Arquitectura.

---

## C4 · Dos modelos de identidad

**Qué se solapa**

| | Moderno | Legacy |
|---|---|---|
| Persona | `Usuarios` (`AppUser`) | `Users` (`User`) |
| Roles | `Usuarios_Roles` | `UserRoles` |
| Cargo | `Empleados.CargoID` → `Cargos` | `Users.PositionID` → `Positions` |
| Autenticación | Entra ID (`ExternalProvider`/`ExternalSubject`) | `PasswordHash` (inerte) |

**Evidencia**
- `Usuarios` autentica: `AuthService`, `UserSessionValidator`, `AppUserDirectory`.
- `Users` **no** autentica: `IUserSessionValidator.cs:9` lo dice («datos legacy. Ya no autentica») pero
  **sí** se lee y escribe: `GET /api/users` (`UserService.cs:13`) y el catálogo `usuarios`
  (`MaestrosCatalogRegistry.cs:19-30`, incluye `.Many(nameof(User.Roles))` → escribe `UserRoles`).
- **Colisión real:** `IntegrationRuns.TriggeredByUserID` tiene FK a **`Users`** (script 03:64 y EF)
  mientras el resto del sistema identifica al usuario con `Usuarios`. Una traza de integración apunta al
  modelo retirado.
- `Portals.RoleID` es `nvarchar(450)` guardando un `int` de `Roles` — cicatriz del mismo legado.

**Recomendación:** converger en `Usuarios`. Orden seguro:
1. Cambiar `IntegrationRuns.TriggeredByUserID` para apuntar a `Usuarios` (requiere migrar datos y es
   cambio de esquema → aprobación).
2. Migrar la UI del catálogo `usuarios` a `usuarios-app`.
3. Solo entonces, `Users`/`UserRoles`/`Positions` pasan a Obsoleta.
**No** hacer (1) y (2) en el mismo cambio. **Dueño requerido:** Seguridad.

---

## C5 · Cierre de saldo: tabla propia vs movimiento de cierre

**Qué se solapa:** `Vacaciones_Cierres` (tabla dedicada con 4 contadores y `SaldoCierre`) y el movimiento
`TipoMovimiento='Cierre'` de `Vacaciones_Movimientos`.

**Evidencia**
- `VacationPeriodRollover.cs:104` escribe un movimiento con `ReferenceType = VacationMovementReference.Cierre`.
- `VacationClosure` **no tiene una sola consulta** en `src/` (0 referencias). Sus 3 FK y 2 índices existen
  pero nadie los usa.
- `VacationSyncService.cs:407-408` **lee** movimientos de cierre para decidir si el periodo ya se cerró:
  el cierre efectivo vive en el libro.

**Recomendación:** el cierre **ya está consolidado** en el libro de movimientos. `Vacaciones_Cierres` es
la representación redundante. Candidata a retiro **después** de confirmar que está vacía o que su
contenido es reconstruible desde movimientos. Ver [08 §2](08-candidatos-eliminacion.md#2-históricas-con-consumidor-nulo).

---

## C6 · Tres patrones de auditoría distintos

**Qué se solapa:** la necesidad transversal «quién hizo qué y cuándo».

| Patrón | Tabla | Forma | Evidencia |
|---|---|---|---|
| Auditoría de suplantación | `Log_Impersonation` | tabla dedicada con ciclo de vida start/renovar/cerrar | `ImpersonationService.cs` |
| Auditoría de movimientos | `Vacaciones_Movimientos_Auditoria` | tabla dedicada por acción sobre un asiento | **sin escritor** (solo tests) |
| Auditoría MPAV | `MPAV_Auditoria` | `BeforeJSON`/`AfterJSON` + `Actor` | `MpavService.cs:483,615` |
| Auditoría de conciliación | `Planificacion_Conciliacion_Log` | columnas sueltas + `AntesJson`/`DespuesJson` | `VacationConciliationService.cs:195` |
| Auditoría de portal externo | `CesadoProcesoHistorial`, `ZohoKardexHistorial` | `EventoClave` + valores anterior/nuevo | scripts 71, 73 |

**Evidencia de no reutilización:** cinco formas distintas de guardar «antes/después»:
`BeforeJSON`/`AfterJSON` (MPAV), `AntesJson`/`DespuesJson` (conciliación), `ValorAnterior`/`ValorNuevo`
bit (movimientos), `ValorAnterior`/`ValorNuevo` nvarchar (historial de cese), y `EvidenciaJSON`
(conciliación C1/C3/C2). Cada módulo reinventó el patrón.

**Recomendación:** definir **un** patrón de auditoría transversal para el próximo módulo
(`Entidad`, `EntidadID`, `Accion`, `Actor`, `AntesJson`, `DespuesJson`, `Fecha`, `Origen`) y reutilizarlo.
No se propone migrar las tablas existentes: el coste/beneficio no lo justifica, y cada una tiene
consultas propias. Es una recomendación **hacia adelante**, no una limpieza.

---

## C7 · Dos colas de notificación con la misma forma

**Qué se solapa:** `Planificacion_Envios` y `Vacaciones_Notificaciones` son **outbox de correo** con
columnas casi idénticas.

| Columna | `Planificacion_Envios` | `Vacaciones_Notificaciones` |
|---|---|---|
| Destinatario | `Destinatario` | `Destinatario` |
| Copia | `CC` | `CC` |
| Asunto / cuerpo | `Asunto`, `CuerpoHtml` | `Asunto`, `CuerpoHtml` |
| Estado | `Resultado` | `Estado` |
| Intentos | `Intentos` | `Intentos` |
| Error | `Error` | `Error` |
| Idempotencia | `ClaveIdempotencia` **UQ** | `ClaveIdempotencia` **UQ** |
| Programación | `FechaEnvio` | `ProgramadaEl` / `ProximoIntentoEl` |
| Snapshot | `SnapshotJson` | — |

**Evidencia:** ambos usan exclusivamente `GraphMailService` (`sendMail`); no hay SMTP. Los dos tienen
índice único sobre `ClaveIdempotencia` y ninguno comparte tabla de estado.

**Recomendación:** **no** fusionar ahora (los ciclos son distintos: envío de planificación bajo demanda
vs. alertas recurrentes). Pero extraer un **contrato común de outbox** en la capa de aplicación y, si se
crea una tercera cola, unificar en una tabla `Notificaciones` con `Tipo` y `ReferenciaTipo/ID`. Registrar
la decisión en `docs/decisiones/`.

---

## Reutilización de infraestructura transversal entre portales

Evaluación pedida por el encargo, dominio por dominio:

| Capacidad transversal | ¿Reutilizada entre portales? | Evidencia | Veredicto |
|---|---|---|---|
| **Seguridad** | Sí | `Usuarios` + `Roles` + `Portals`/`UserPortals` + `PortalAccessRequirement` sirven a los 3 portales (`control-vacaciones`, `remuneraciones`, `gestion-maestros`) | **Bien resuelta.** Único lastre: el modelo legacy en paralelo ([C4](#c4--dos-modelos-de-identidad)) y `Portals.RoleID` como texto |
| **Auditoría** | No | 5 patrones distintos ([C6](#c6--tres-patrones-de-auditoría-distintos)) | **Oportunidad perdida.** Definir patrón único a futuro |
| **Notificaciones** | Parcial | 2 outbox con la misma forma ([C7](#c7--dos-colas-de-notificación-con-la-misma-forma)); un solo transporte (`GraphMailService`) | **Transporte reutilizado, cola duplicada** |
| **Integraciones** | Sí, y es el mejor ejemplo | Motor genérico: `IntegrationConnections` + `IntegrationEndpoints` + `IntegrationRunner` + `IIntegrationJob` por `Provider`+`Code`; el mismo motor sirve Buk, indicadores y (a futuro) Zoho | **Excelente.** Añadir un proveedor = una clase, sin tocar scheduler ni runner |
| **Accesos externos** | No | `PortalExternoAcceso`/`PortalExternoConsultaLog` existen pero **no** los usa ningún portal interno; tienen su propio esquema de token/hash/estado | **Aislado.** Si otro portal necesita acceso externo, debería reutilizar este par en lugar de crear otro |
| **Maestros / catálogos** | Sí | Un registro (`MaestrosCatalogRegistry`) sirve 13 catálogos a cualquier portal vía `SchemaDataGrid`/`SchemaForm` | **Bien resuelta**; el riesgo es el acceso dinámico (difícil de auditar) |
| **Archivos / Excel** | Parcial | Import C1 (`ReporteExcelImportService`) y export de planificación (`ClosedXML`) son piezas separadas | **Sin capa común**, aceptable por ahora |

**Conclusión transversal:** la infraestructura de **seguridad, integraciones y maestros** ya es
transversal y reutilizable. Las capacidades de **auditoría, notificaciones y accesos externos** están
resueltas por duplicado o aisladas; son los tres candidatos naturales a una capa común cuando aparezca el
próximo portal.

---

## Priorización

| Orden | Acción | Esfuerzo | Riesgo | Dueño |
|---|---|---|---|---|
| 1 | Decidir la fuente de verdad del saldo ([C1](#c1--dos-modelos-de-saldo-de-vacaciones-conviviendo)) | Alto (producto) | Alto si se ignora | Producto RRHH |
| 2 | `SyncBukLog.RunID` ([C2](#c2--dos-bitácoras-de-integración-con-el-mismo-grano)) | Bajo | Bajo | Arquitectura |
| 3 | Documentar `Permissions` como catálogo ([C3](#c3--permissions-existe-pero-no-participa-de-la-autorización)) | Muy bajo | Nulo | Seguridad |
| 4 | Converger identidad ([C4](#c4--dos-modelos-de-identidad)) | Alto | Medio | Seguridad |
| 5 | Retirar `Vacaciones_Cierres` ([C5](#c5--cierre-de-saldo-tabla-propia-vs-movimiento-de-cierre)) | Bajo | Bajo tras verificar vacío | RRHH + DBA |
| 6 | Patrón de auditoría único ([C6](#c6--tres-patrones-de-auditoría-distintos)) | Medio | Nulo (solo a futuro) | Arquitectura |
| 7 | Contrato de outbox ([C7](#c7--dos-colas-de-notificación-con-la-misma-forma)) | Medio | Bajo | Arquitectura |

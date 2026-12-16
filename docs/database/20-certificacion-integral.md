# 20 - Certificacion integral de la arquitectura de base de datos (Fase 4)

> **Actualizacion Fase 5:** la auditoria independiente endurecio adopcion, 101, incremental, diagnostico e inicializacion. Donde Fase 4 decia que `02` no tenia lock o que el historico 101 se ejecutaba directo, prevalece `22-auditoria-independiente-y-hardening.md` y `docs/database/LEEME.md`: adopcion con lock/fingerprint, 101 protegida separada del historico, checksum externo obligatorio y diagnostico READ COMMITTED.

## 1. Resumen ejecutivo

La arquitectura de base de datos queda certificada localmente:

- **Pruebas SQL**: 56/56 pruebas originalmente omitidas aprobadas en ejecucion controlada sobre bases locales aisladas; 0 fallidas; 0 omitidas en la ejecucion con conexion local. La suite estandar previa (1455 superadas / 56 omitidas / 0 errores) no se repitio innecesariamente.
- **Integridad historica**: 101 migraciones historicas presentes, hashes SHA-256 coinciden con `inventario.csv`; `001-100` identicas a Git HEAD; `101` conserva hash `48aaeff91084539c67e8e6c9a39032c53ac2d678b0c1ff0cd14e1f3299c5a4e5`.
- **Mecanismo de versiones**: `SchemaMigrations` con PK por `Version`, CHECK de `Version > 0` y `Kind` valido; rechazo de duplicados y valores invalidos; incremental concurrente serializado (uno aplica, otro no-op); adopcion concurrente segura; secuencialidad estricta verificada; idempotencia y rollback verificados.
- **Recuperacion**: fallo simulado durante 101 y durante incremental revierte por completo; interrupcion abrupta antes de registrar version no deja DDL ni fila de version; adopcion sobre esquema incompatible rechaza sin escribir; restauracion desde respaldo revierte un cambio ya confirmado.
- **Datos de referencia**: 12 tablas / 69 filas, idempotentes, sin secretos, sin referencias invalidas, codificacion correcta. Se detecto y corrigio un correo corporativo personal en `Companies.Email` (saneado a `contacto@ibr.com.pe`); la correccion se revalido con equivalencia estructural 0 diferencias.
- **Conciliacion Vacacional**: sin cambios nuestros sobre el rediseño; no se encontraron dependencias de esquema nuevas ni conflictos con el baseline 101; usa columnas preservadas (`EarningPeriodId`, `OpeningRunId`, `Vencidas`, `EsVigente`).
- **Control de cambios**: worktree mixto con Fase 2, Fase 3/4, rediseño de Conciliacion y otros frentes; se propone estrategia de commits aislados por pathspecs/hunks sin `git add .` ni commits realizados.
- **Restricciones respetadas**: cero escrituras/DDL en produccion; no se ejecuto 101 en produccion; no se cambio Azure; no se alteraron reglas de negocio ni migraciones historicas; no se modifico el rediseño de Conciliacion.

## 2. Certificacion de pruebas SQL

Detalle completo por clase, duraciones, incidentes y evaluacion de benchmarks en [`matriz-pruebas-sql.md`](matriz-pruebas-sql.md).

| Grupo | Total | Aprobadas | Fallidas | Omitidas | Duracion representativa |
|---|---:|---:|---:|---:|---|
| Migraciones / integracion (incluye 3 ejecutadas en Fase 3) | 42 | 42 | 0 | 0 | 7.9 s - 49.9 s por clase |
| Concurrencia | 2 | 2 | 0 | 0 | 17.9 s |
| Integracion Ceses / planificacion / Truncas / gestion | 9 | 9 | 0 | 0 | 7.9 s - 22.6 s |
| Benchmarks / rendimiento | 3 | 3 | 0 | 0 | 1.7 min / 24.0 min / 2.4 min |
| **Total** | **56** | **56** | **0** | **0** |  |

- Las 5 pruebas ya ejecutadas en Fase 3: 2 de `VacationDecimalPrecisionSqlServerTests`, 1 de `VacationConsolidationSqlServerTests` y 2 de `IndicatorSnapshotRetryStrategySqlServerTests` (migraciones 96/99). Las dos ultimas son `[Fact]` de la suite estandar; las tres primeras cubren 3 de las 56 omitidas. En Fase 4 se ejecutaron las 53 omitidas restantes.
- Causa del cierre de nodos MSBuild en Fase 3: `dotnet test` con la suite completa y variable SQL activa termino con `MSB4166` y timeout; no fue fallo de prueba/BD. Mitigacion: ejecutar el DLL compilado con `dotnet vstest` por grupos pequenos de una o dos clases, con configuracion xUnit temporal serializada en la salida de compilacion. No se modificaron tests ni expectativas.
- Incidente ambiental resuelto: primer intento de `VacationLedgerV2SqlServerTests` fallo 17/17 por acceso denegado al copiar `msal_token_cache.bin` en su inicializador estatico; se definio `AZURE_CONFIG_DIR` aislado y el reintento paso 17/17. No fue defecto funcional.
- Benchmarks: aprobados por sus afirmaciones funcionales; sin SLA ni umbrales de latencia. Tiempos locales solo referenciales (lectura ~24 min por volumen y oleadas de concurrencia).

## 3. Auditoria del mecanismo de migraciones

### 3.1 Referencias a rutas anteriores

- `scripts/deploy.ps1` y `scripts/publish.ps1` listan solo `db\migrations\*.sql` de la raiz (no recursivo): compatibles; no ejecutan SQL automaticamente. Con la raiz sin incrementales actualmente informan 0 scripts; tras commit del movimiento de historicas no habra falsos cambios locales.
- Pruebas actualizadas usan `db/migrations/historical/`; `SqlCheckConstraintTests` busca recursivamente y ya cubre la nueva ubicacion.
- Documentacion operativa actualizada: `README.md`, `docs/operaciones/despliegue.md`, `scripts/README.md`, `db/LEEME.md`, `db/migrations/LEEME.md`, cabeceras de `db/operaciones/preflight_*.sql` y `postcheck_*.sql` apuntan a `db/migrations/historical/` o a la guia baseline.
- Se corrigieron tambien los 3 mensajes de ayuda de UI que citaban rutas antiguas (`PlanificacionColaborador.razor` y `BaseMaestra.razor`) y se recompilo Release sin errores. Quedan referencias en documentacion historica/de auditoria (`docs/historico/**`, `docs/modulos/**`, etc.), que no participan en automatizacion de despliegue. Ver riesgos residuales.

### 3.2 Integridad de hashes 001-101

- Inventario: 101 scripts, 934,544 bytes, hashes SHA-256 en `db/migrations/historical/inventario.csv`. Verificacion archivo por archivo: 101/101 coinciden en hash y tamano.
- `001-100`: hash de blob Git actual identico a `HEAD:db/migrations/<archivo>` (0 discrepancias).
- `101`: hash `48aaeff...c5a4e5` coincide con el registrado en Fase 2/3 y en `traceability.csv`.
- No se modifico contenido de ninguna migracion historica; las ediciones de Fase 4 fueron solo en baseline `01_datos_referencia.sql`, plantilla futura y documentacion/operaciones.

### 3.3 Registro y rechazo de versiones

| Prueba | Resultado |
|---|---|
| `SchemaMigrations` DDL | `PK_SchemaMigrations` por `Version`; `CK_SchemaMigrations_Version (Version > 0)`; `CK_SchemaMigrations_Kind (BASELINE/ADOPTION/INCREMENTAL)` |
| Duplicado manual `Version=101` | Rechazado por PK |
| `Kind` invalido | Rechazado por CHECK |
| `Version=0` | Rechazado por CHECK |
| Ruta A | Registro `101, BASELINE` |
| Ruta B | Registro `101, ADOPTION`; reejecucion no-op |
| Incremental secuencial | `102`, `103`, `104` registrados como `INCREMENTAL` en orden |
| Version fuera de secuencia `104` con maximo `102` | Rechazada con `Msg 51401` |
| Base sin `SchemaMigrations` | Rechazada con `Msg 51400` |

### 3.4 Concurrencia e idempotencia

- **Incremental concurrente**: dos sesiones aplicaron la misma version 102 (script de prueba con lock de transaccion y espera simulada). Resultado: una aplico y la otra espero y respondio `La version 102 ya esta registrada; no se reaplica`; una sola fila `Version=102`.
- **Idempotencia**: reejecucion de 102 no-op; reejecucion de 103/104 tras version posterior no-op si ya existen; `01_datos_referencia.sql` reejecutado mantuvo exactamente 69 filas; `02` reejecutado no-op.
- **Adopcion concurrente**: dos sesiones simultaneas de `02_registrar_version_101_existente.sql` sobre base normalizada sin registro; una registro `ADOPTION`, la otra respondio que ya estaba registrada; una sola fila y 71 tablas.
- **Defecto de plantilla corregido**: la plantilla anterior solo verificaba existencia de 101 y hacia el chequeo de duplicado fuera de la transaccion, permitiendo saltos (p. ej. 103 tras 101) y carreras sin serializacion. Se actualizo `db/migrations/_PLANTILLA.sql.template` para tomar `sp_getapplock` exclusivo de transaccion, revalidar duplicado bajo lock y exigir que `MAX(Version)` sea exactamente la version anterior. No existe aun migracion 102 real; la correccion aplica al mecanismo futuro.

### 3.5 Ejecucion accidental de historicas sobre Baseline

- Las historicas estan aisladas en subcarpeta; los scripts de despliegue/publicacion solo escanean la raiz; no existe runner automatico de historicas; la guia y el inventario prohiben reejecutarlas sobre Baseline.
- Pruebas de muestra sobre base creada por baseline: historico `101` en `APLICAR` responde que la limpieza ya fue aplicada y no modifica (71 tablas, 101 BASELINE); `19` aborta por falta de respaldo obligatorio; `40` aborta por retirado (`51140`); `44` es no-op porque `TIPO` ya no existe. No se altero el esquema.
- Riesgo residual: una ejecucion manual deliberada de un historico no protegido por sus propias guardas no puede bloquearse sin modificar archivos historicos (prohibido) o agregar triggers invasivos (fuera de alcance). El control es operativo: solo ejecutar scripts indicados por `00_version_y_estado.sql` / guia.

## 4. Pruebas de recuperacion

Detalle y procedimiento en [`21-recuperacion-y-contingencia.md`](21-recuperacion-y-contingencia.md).

| Escenario | Simulacion | Resultado |
|---|---|---|
| Fallo durante script 101 | Copia temporal con `THROW 51998` antes del `COMMIT`, sobre copia local pre-101 | Rollback total: 101 tablas intactas, 31 residuales presentes, `LoteOrigen` presente, sin `SchemaMigrations`; reintento con 101 real luego aplico 70 tablas y adopcion OK |
| Fallo durante incremental | Version 102 de prueba: DDL + `THROW` antes de registrar version | Tabla de prueba ausente; version maxima sigue 101; sin fila falsa |
| Interrupcion antes de registrar version | Version 102 con `WAITFOR` tras DDL; `KILL` de la sesion desde master | Tabla de prueba ausente; version maxima 101; sin fila de version |
| Adopcion sobre esquema incompatible | Tabla extra (rechazo `51322`); `LoteOrigen` presente (rechazo `51325`); luego esquema corregido | Rechazos sin cambios; adopcion posterior OK |
| Restauracion por respaldo | Backup tras 102 confirmado; aplicar 103; restaurar backup con `REPLACE` | Version vuelve a 102; cambio de 103 ausente; demuestra restauracion distinta de rollback transaccional |

## 5. Auditoria de datos de referencia

- 12 tablas, 69 filas: `Roles` 3, `Companies` 3, `Portals` 4, `PortalSections` 31, `Vacaciones_Definitions` 7, `MPAV_Config` 1, `Indicadores_PoliticaVencidos` 1, `Indicadores_Objetivos` 1, `IntegrationConnections` 2, `IntegrationEndpoints` 13, `IntegrationFlows` 1, `IntegrationFlowSteps` 2.
- **Suficiencia**: cubre catalogos base de acceso/portales/menus, definiciones de vacaciones, configuracion MPAV, politicas/objetivos de indicadores y configuracion de integraciones/procesos. No incluye `AppUsers`/`Employees` (identidad/PII/sync) ni secretos; para operar requiere aprovisionar usuarios Entra, sincronizar empleados y configurar token Buk en Key Vault. Es una inicializacion funcional condicionada, documentada en checklist.
- **PII/secretos**: se detecto correo personal corporativo repetido en `Companies.Email` (`denisse...`); **corregido** a `contacto@ibr.com.pe` en `01_datos_referencia.sql` (columnas y filas conservadas). No hay otros correos personales, documentos de identidad, telefono ni credenciales. `IntegrationConnections.SecretKey` contiene solo el nombre de la clave (`Integrations:Buk:Main:Token`), no el valor; `SettingsJson` es NULL. `RUC`, direccion y actividad son datos empresariales de catalogo.
- **Identificadores productivos**: se conservan IDs de catalogo (empresas 2/3/4, portales 2/4/5/6, roles 1-3, etc.) y claves foraneas coherentes para que las referencias internas iniciales funcionen; no hay dependencia de tablas transaccionales ni de empleados. Quedan timestamps operativos de integraciones del corte 101; son metadatos de configuracion, no secretos. Anotado como riesgo bajo en inventario.
- **Duplicados / integridad**: reejecucion de `01` mantiene 69 filas; `DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS` sin errores; postvalidaciones del script exigen minimos exactos; claves primarias y FK validas.
- **Codificacion**: caracteres especiales correctos (`Portals.Name` "Gestion" con `ó` = U+00F3/243, longitud 16); busqueda de patrones mojibake (`Ã`, `Â`) en tablas de referencia sin hallazgos relevantes; scripts guardados UTF-8 con BOM.
- **Trazabilidad**: hashes de `manifest.json`, `README.md` y `traceability.csv` actualizados tras el saneamiento; `01_datos_referencia.sql` nuevo SHA-256 `78a7d59aa08cc09a9ba8ad0a1dd72dfc834349f51f430f5e7b2904ad03510494` (48,883 bytes). Ruta A recreada y comparada contra base normalizada 101: `ESTRUCTURA EQUIVALENTE` (0 diferencias, 1,885 lineas).

## 6. Compatibilidad con Conciliacion Vacacional

Auditoria solo de dependencias; no se modifico ningun archivo del rediseño.

- **Entidades EF Core**: no hay nuevas entidades/configuraciones/DbSets del rediseño que referencien tablas retiradas; los cambios de `DbSet`/configuraciones en worktree corresponden al retiro Fase 2 (`Vacaciones_Conciliacion`, borradores, snapshots, etc.). El rediseño usa entidades existentes y columnas preservadas `EarningPeriodId`, `OpeningRunId`, `Vencidas`, `EsVigente`.
- **Tablas/columnas**: `VacationManagementService` y lectores oficiales referencian tablas operativas del baseline 101 y columnas conservadas; no Consultan `Vacaciones_Periodos`, `Vacaciones_Conciliacion`, `LoteOrigen` ni las 31 tablas retiradas (comentarios lo confirman).
- **Migraciones futuras**: el rediseño no incorpora scripts SQL ni requiere cambios de esquema en este commit; no hay colision de numeracion (raiz sin 102). Cualquier futura migracion del rediseño debera crearse en `db/migrations/102+` usando la plantilla con lock/secuencia y coordinarse con el calendario de despliegue.
- **Servicios compartidos**: archivos compartidos modificados por el rediseño (`VacationManagementService.cs`, `VacationManagementDtos.cs`, `OfficialV2PlanningLedgerReader.cs`, `PlanningLedgerReader.cs`, `VacacionesConveniosPanel.razor`, `VacacionesLedgerPanel.razor`, `RemuneracionesConvenios.razor`, `VacationUi.cs`, nuevos componentes UI y tests) siguen intactos por nuestra parte; build Release y suite estandar los validan.
- **Reglas funcionales**: no se cambiaron reglas; el retiro de `Vacaciones_Conciliacion`/servicio C1 corresponde a Fase 2 y la funcionalidad vigente queda en `IVacationManagementService`, sin conflicto detectado.
- **Riesgo de integracion**: mezcla actual en el mismo worktree; resolver por commits separados (seccion 7) y rebase/merge coordinado antes de desplegar.

## 7. Clasificacion del worktree y estrategia de commits

Worktree actual: ~275 entradas, mezcla de frentes. **No se ejecuto `git add`, commit ni push.**

| Grupo | Contenido representativo | Destino de commit |
|---|---|---|
| A. DB / Fase 2-4 (nuestro) | `db/migrations/historical/` (001-101), `db/baseline/v2.0/`, `db/verification/`, `db/LEEME.md`, `db/migrations/LEEME.md`, `_PLANTILLA.sql.template`, `docs/database/15..21`, `docs/database/LEEME.md`, `docs/database/matriz-pruebas-sql.md`, checklist/riesgos, `docs/database/verificacion/09_...`, `docs/operaciones/despliegue.md`, `README.md`, `scripts/README.md`, cabeceras `db/operaciones/preflight/postcheck` | Commits DB separados (abajo) |
| B. Codigo Fase 2 (retiro legado/EF) | Eliminaciones y ajustes de entidades/configs/DbSets/servicios/controladores/DI/UI retirada, `tools/historico/Ibr.OpeningSimulation/Legacy/`, tests retirados/actualizados, `VacationDraftSuggestionDto.cs` | Commit(s) de codigo Fase 2 |
| C. Rediseño Conciliacion Vacacional (otro frente) | `VacationManagementService(.cs/Dtos)`, `OfficialV2PlanningLedgerReader.cs`, `PlanningLedgerReader.cs`, `RemuneracionesConvenios.razor`, `VacacionesConveniosPanel.razor`, `VacacionesLedgerPanel.razor`, `VacationUi.cs`, `AcuerdoCompraDialog`, `ConvenioAcumulacionDialog`, `SolicitudesEmpleadoDialog`, nuevos componentes `VacationEmployeeSearch`, `VacationFunctionalPeriods`, `VacationMovementHistory`, `OperationalIssueList`, `vacationDraft...`, `docs/modulos/remuneraciones/**`, tests asociados | Commit del frente Conciliacion; no incluir en commits DB |
| D. Archivos compartidos Fase 2 / Conciliacion | `RemuneracionesController.cs`, `IRemuneracionesWorkbenchService.cs`, `RemuneracionesWorkbenchDtos.cs`, `RemuneracionesService.cs`, `RemuneracionesWorkbenchService.cs`, `VacationManagementService.cs`, `VacationManagementTests`, `RemuneracionesWorkbenchServiceTests`, `RemuneracionesUIShared` y `VacationUi.cs` | Separar por hunks (`git add -p`) o coordinar con responsable de Conciliacion; no stage masivo |
| E. Otros frentes / herramientas | `.agents/`, `.codex/`, `PRODUCT.md`, `skills-lock.json`, `docs/modulos/vacaciones/certificacion-endpoints-y-sincronizacion.md`, componentes `Components/Shared/Ekos*.razor`, cambios de `wwwroot/css/ibr-theme.css`, `Ibr.Web.csproj`/`Program.cs` segun autoria (revisar si alguno es Fase2) | Excluir de commits DB; commit aparte del frente correspondiente |

### Estrategia propuesta (sin ejecutar)

1. **Commit 1 - DB historico Fase 2**: mover 001-101 a `db/migrations/historical/` + agregar `101_..._normalizacion_definitiva_fase2.sql` + `inventario.csv/README/LEEME` historico + `docs/database/15,16,17` + `docs/database/verificacion/09...`. Stage explicito: `git add -A -- db/migrations/historical db/migrations/README...` y `git add -u -- db/migrations` (revisar `git status` que detecte renames; nunca `git add .`).
2. **Commit 2 - Baseline v2.0 y verificacion**: `db/baseline/v2.0/**`, `db/verification/**`, `db/LEEME.md`, `db/migrations/LEEME.md`, `_PLANTILLA.sql.template`, `docs/database/18,19,LEEME.md`, `scripts/README.md`, `README.md`, `docs/operaciones/despliegue.md`, cabeceras `db/operaciones/*`, y actualizacion de rutas en tests solo si son cambios de paths de migraciones (revisar hunks). Incluye baseline `01` saneado y candado de plantilla.
3. **Commit 3 - Certificacion Fase 4**: `docs/database/20...`, `21...`, `matriz-pruebas-sql.md`, `checklist-autorizacion-despliegue.md`, `riesgos-residuales.md`, actualizacion de `docs/database/LEEME.md` y `base v2.0/README/manifest/traceability` finales.
4. **Commit 4 - Recomendado para Fase 2 runtime**: cambios de codigo/eliminaciones/pruebas exclusivamente Fase 2 (excluyendo grupo D/E). Si un archivo del grupo D contiene hunks de Fase 2 y Conciliacion, separar con `git add -p` o dejar para integracion coordinada.
5. **Commit 5 - Frente Conciliacion**: todos los archivos del rediseño y afines, en su propia rama/commit; no debe arrastrar `db/` ni docs de certificacion.
6. **Excluir/commit aparte**: grupos E (agentes, skills, PRODUCT, Ekos/UI no relacionado).

Verificacion previa a cada commit: `git diff --cached --name-status`, revisar que no haya `db/migrations` historicas modificadas (solo renames), no incluir secretos, y compilar/pruebas del alcance.

## 8. Riesgos residuales y dictamen

Inventario detallado: [`riesgos-residuales.md`](riesgos-residuales.md). Checklist: [`checklist-autorizacion-despliegue.md`](checklist-autorizacion-despliegue.md).

**Dictamen: APTO CONDICIONADO** para preparar el despliegue productivo.

Condiciones para pasar a ejecucion productiva:

1. Aprobar y ejecutar el checklist de autorizacion (respaldo + restauracion verificada, ventana, sync Buk pausado, aprobacion DBA/negocio).
2. Separar commits por frente y no mezclar Conciliacion/otros cambios con la certificacion DB; revisar archivos compartidos del grupo D.
3. Provisionar secretos (Buk) y usuarios/empleados; el baseline no es autosuficiente para operar sin identidad y sincronizacion.
4. Confirmar colacion/compatibilidad de la base Azure destino y ejecutar diagnostico `00_version_y_estado.sql` antes de cualquier accion.
5. No ejecutar historicas sobre base Baseline; solo rutas documentadas (`docs/database/LEEME.md`).

Sin estas condiciones no debe ejecutarse el script 101 ni ninguna migracion en produccion.

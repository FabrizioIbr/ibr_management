# 23 - Integracion y preparacion del Release de base de datos v2.0

## 1. Resumen ejecutivo

El paquete **Database v2.0 / Baseline 101** queda preparado, trazado y verificable localmente, pero **NO es GO para ejecucion productiva todavia**. El release integrado esta bloqueado por condiciones reales de congelamiento y certificacion (worktree multifrente, una prueba fallida de otro agente y validaciones productivas pendientes). No se ejecutaron conexiones, escrituras ni DDL en produccion, no se modifico Azure y no se hizo `git add`/commit/push/revert.

Artefactos principales:

- Manifiesto de release: `db/release/v2.0/release-manifest.json`
- Verificador de hashes: `db/release/v2.0/verify-release-hashes.ps1` (resultado actual: `RELEASE HASHES: OK`, 12 archivos verificados)
- Diagnostico productivo solo lectura: `db/verification/03_diagnostico_productivo.sql`
- Matriz completa de worktree: `docs/database/matriz-commits-aislados-db-v2.0.csv` y resumen `matriz-commits-aislados-db-v2.0.md`
- Checklist GO/NO-GO: `docs/database/checklist-go-no-go-release-db-v2.0.md`
- Matriz de pruebas SQL vigente: `docs/database/matriz-pruebas-sql.md`
- Hardening y decisiones previas: `docs/database/22-auditoria-independiente-y-hardening.md`

## 2. Control del worktree

Auditoria al HEAD `83a57244fe6d43c971424096b6a696c57bf84011`, rama `release/gerencial-vacaciones-20261210`, describe `v2026.12.10-gerencial-r2-5-g83a5724-dirty`. El worktree tiene 298 entradas en `git status` (incluyendo directorios no rastreados); clasificacion completa en el CSV:

| Clasificacion | Entradas | Destino |
|---|---:|---|
| `EXCLUSIVO_DB_F2_5` | 136 | Commit DB release v2.0 |
| `EXCLUSIVO_F2_RUNTIME` | 76 | Commit Fase 2 runtime/EF |
| `CONCILIACION_VACACIONAL` | 23 | Commit del frente Conciliacion |
| `EXCLUSIVO_F2_RUNTIME_TEST` | 20 | Commit Fase 2 runtime/tests |
| `AJENO_UI` | 15 | Excluir / commit de otro frente |
| `EXCLUSIVO_DB_F2_3_TEST` | 8 | Commit DB o Fase 2 tests |
| `COMPARTIDO_F2_CONCILIACION` | 8 | Separar por hunks / coordinar |
| `AJENO_OTRO_AGENTE_VACACIONES` | 6 | Excluir del commit DB |
| `AJENO` | 4 | Excluir (agentes/tooling) |
| `EXCLUSIVO_F2_LEGACY` | 2 | Commit Fase 2 runtime |

Archivos compartidos que requieren `git add -p` o coordinacion (no stage completo): `RemuneracionesController.cs`, `IRemuneracionesWorkbenchService.cs`, `RemuneracionesWorkbenchDtos.cs`, `RemuneracionesService.cs`, `RemuneracionesWorkbenchService.cs`, `RemuneracionesWorkbenchServiceTests.cs`, `VacationManagementServiceTests.cs`, `VacationDraftSuggestionDto.cs`.

Estrategia de commits aislados (sin ejecutar) y pathspecs explicitos: ver `docs/database/matriz-commits-aislados-db-v2.0.md`. Resumen:

1. `chore(db): archivar historicas 001-101 y agregar baseline v2.0 hardening` (db + docs/operaciones DB + manifest/release).
2. `docs(ui): actualizar referencias a migraciones historicas` (`PlanificacionColaborador.razor`, `BaseMaestra.razor`).
3. `test(db): actualizar rutas de migraciones historicas y soporte Fase 2-3` (8 archivos).
4. `refactor(vacaciones): retiro legado y ajuste EF/DI Fase 2` (76 runtime + 20 tests + 2 legacy, excluyendo compartidos).
5. `feat(conciliacion): rediseno vacacional` (23 + hunks de Conciliacion de compartidos, por su responsable).
6. `fix(vacaciones): sincronizacion Buk y certificacion local` (6 archivos de otro agente; debe resolver el test fallido).
7. Excluir `.agents/`, `.codex/`, `PRODUCT.md`, `skills-lock.json` y Ekos/UI ajenos.

**Verificacion de integracion actual:**

- `dotnet build -c Release --no-restore`: **0 errores** (persiste advertencia preexistente `CS9124` en `VacationAlertOrchestratorServiceTests.cs`).
- `dotnet test -c Release --no-build` (suite estandar, repetida porque otro agente modifico runtime despues de Fase 4): **1455 superadas, 1 fallida, 57 omitidas, 1513 total**.
- Falla real: `BukVacationsJobMetricsTests.RunAsync_counts_a_collaborator_once_when_both_stages_fail`; `BukJobs.cs` modificado por otro agente elimino la nota `Fallidos earned_vacations: 1` que la prueba espera. No se corrigio porque pertenece a otro frente y no es cambio DB; **bloquea el release integrado**.
- Nueva prueba de otro agente `VacationPhase3LocalCopyCertificationTests` queda omitida sin `IBR_VACATION_CERT_CONNECTION` (suma 1 a las 57 omitidas).

## 3. Integracion funcional con Conciliacion Vacacional

- Estado revisado en worktree actual: 23 archivos propios de Conciliacion (`VacationManagementService/Dtos`, lectores de ledger/planificacion, UI de convenios/ledger/paneles y componentes nuevos) + 8 archivos compartidos con Fase 2.
- **No se identificaron cambios estructurales posteriores al corte 101**: no hay nuevas entidades/configuraciones EF, `DbSet`, `ToTable`/`HasColumnName`, tablas o columnas nuevas, ni migraciones SQL en esos archivos. Usan tablas normalizadas y columnas conservadas (`EarningPeriodId`, `OpeningRunId`, `Vencidas`, `EsVigente`); no consultan `Vacaciones_Conciliacion`, `Vacaciones_Periodos`, staging/backups ni `LoteOrigen`.
- Por tanto, **no se reserva ni requiere migracion 102+ para Conciliacion en este release**. Si posteriormente aparece un cambio estructural, debe crearse `db/migrations/102_YYYY-MM-DD_tema.sql` (o siguiente) con la plantilla endurecida Fase 5, checksum externo `-v ChecksumSha256`, lock/secuencia y registro `INCREMENTAL`; **nunca** incorporarlo al Baseline 101.
- Otro agente incorporo cambios de runtime/sincronizacion Buk (`VacationSyncResult`, `BukJobs`, `VacationSyncService`, `VacationSyncServiceTests`, nueva prueba local de certificacion) y `docs/modulos/vacaciones/certificacion-endpoints-y-sincronizacion.md`. Ese documento dictamina **NO APTO** para certificar producción de endpoints vacacionales en su iteración (autenticación SELECT a producción no disponible y corridas controladas pendientes). No es un cambio de esquema, pero debe considerarse bloqueo del release integrado de aplicación.
- El baseline 101 no se modifica para absorber cambios funcionales posteriores.

## 4. Manifiesto de release

`db/release/v2.0/release-manifest.json` contiene:

- **Aplicación compatible**: `Ibr.Management`, `net10.0`, rama `release/gerencial-vacaciones-20261210`, HEAD actual `83a57244fe6d43c971424096b6a696c57bf84011` (`v2026.12.10-gerencial-r2-5-g83a5724-dirty`). El manifiesto exige que el build de release se identifique por **commit aislado** (no desplegar worktree sucio) y que EF Core corresponda al esquema normalizado 101 (70 tablas de negocio + `SchemaMigrations` de 10 columnas). Version exacta del build se fijara al crear los commits aislados.
- **Baseline 101** (`db/baseline/v2.0/`): `00` SHA-256 `7ffb07e6...ac87fd` (192,766 bytes), `01` `6d48e795...b4730f3c` (56,527 bytes), `02` `09acc697...a7e4fd` (33,911 bytes); fingerprint canónico `c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7`; 70 tablas de negocio, 1 vista, 94 CHECK, 10 columnas en `SchemaMigrations`.
- **Histórico 101**: `db/migrations/historical/101_2026-12-14_normalizacion_definitiva_fase2.sql`, SHA-256 `48aaeff91084539c67e8e6c9a39032c53ac2d678b0c1ff0cd14e1f3299c5a4e5`, estado `HISTORICAL_PRESERVED_IMMUTABLE`, no usar para ejecutar en producción.
- **Ejecutor protegido 101**: `db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql` (hash en manifiesto; `61b30d01...86abeb8c`), companion `db/operaciones/101_huella_datos_candidatos.sql`.
- **Scripts operativos**: `00_version_y_estado.sql`, `01_estructura_canonica.sql`, `compare-structure.ps1`, `03_diagnostico_productivo.sql`, `_PLANTILLA.sql.template`, `verify-release-hashes.ps1`; hashes y tamano verificados por el script local.
- **Dependencias**: SQL Server 2017+/Azure SQL Database (certificado local SQL Server 17.0.1000.7), compatibility >= 140, colación esperada `SQL_Latin1_General_CP1_CI_AS`, `.NET 10`, `sqlcmd -b -f 65001` con `-v`, permisos DDL y `EXECUTE sp_getapplock`, secreto Key Vault `Integrations:Buk:Main:Token` (solo nombre), identidad Entra/AppUsers y empleados fuera del baseline, Buk/Zoho/notificaciones no certificados en release DB.
- **Orden de ejecución**, condiciones de autorización, estrategia de recuperación y bloqueadores conocidos: secciones 5-7 y manifiesto.

`verify-release-hashes.ps1` se ejecuto con resultado `RELEASE HASHES: OK (12 archivos verificados)`. No contiene credenciales ni conexiones a BD.

## 5. Secuencia definitiva de despliegue (DB + aplicación coordinados)

> Regla de oro: durante la normalización 101 no puede existir ninguna instancia de aplicación con un modelo EF incompatible escribiendo o accediendo a la base. El esquema cambia de 101 tablas a 70 tablas + `SchemaMigrations`; la aplicación previa a Fase 2 no es compatible. La aplicación nueva solo debe conectarse cuando el esquema y la versión 101 estén verificados.

| Fase | Acción | Responsable | Gate / evidencia |
|---|---|---|---|
| 0 | Verificar hashes del release (`verify-release-hashes.ps1`) y que el paquete sea de commit aislado, no worktree sucio | Release/DevOps | `RELEASE HASHES: OK`; commit congelado |
| 1 | Aprobar checklist GO/NO-GO y ventana; designar DBA, aplicación y negocio | DBA/Negocio | Checklist firmado |
| 2 | Diagnóstico productivo **solo lectura** (`03_diagnostico_productivo.sql` y `00_version_y_estado.sql`) con autorización explícita | DBA | Salida archivada; estado, colación, compatibilidad, dependencias y automatizaciones conocidos |
| 3 | Respaldo productivo completo + copia externa + prueba de restauración en base aislada; hash SHA-256 del respaldo | DBA | Restauración validada y hash de 64 hex |
| 4 | Huella de datos candidatos (`101_huella_datos_candidatos.sql`) sobre respaldo restaurado y base origen; comparar | DBA | Huellas coincidentes; 31 candidatas/conteos esperados |
| 5 | Iniciar ventana: pausar sync Buk/automatizaciones; retirar tráfico o detener/aislar aplicaciones incompatibles; verificar que no queden conexiones de escritura/apps viejas | DevOps/DBA | Sin escrituras relevantes; app incompatible sin acceso |
| 6 | Ruta B: ejecutar 101 protegida en `APLICAR` con confirmación, ruta/hash de respaldo, huella; si diagnóstico indica ruta A, no ejecutar 101 y crear base nueva desde baseline | DBA | `APLICAR OK`: 70 tablas, 0 residuales, `LoteOrigen` retirado, conteos protegidos intactos |
| 7 | Ruta B: adoptar con `02` (`-v AdoptionChecksumSha256`); Ruta A: ejecutar `00` (`-v BaselineChecksumSha256`) y `01` | DBA | `ADOPCION 101 OK` o `BASELINE 101 OK` + `DATOS DE REFERENCIA 101 OK`; `SchemaMigrations` coherente y referencia inicializada |
| 8 | Si existen incrementales 102+ autorizadas, ejecutar en orden con `-v ChecksumSha256` (no hay 102 requerida por el release actual) | DBA | Versión incremental registrada sin saltos; postvalidación OK |
| 9 | Desplegar build de aplicación congelado compatible con el esquema 101 (+ incrementales) y conectar solo tras verificar versión; ejecutar smoke tests | DevOps/App | Login, portales, vacaciones, remuneraciones/conciliación, ceses, indicadores, integraciones |
| 10 | Reanudar automatizaciones/conexiones solo tras aprovisionamiento explícito (Buk/Key Vault/usuarios/empleados) y validar sync controlada | Operación/DBA | Bitácora cerrada; monitoreo estable |

### Recuperación: diferenciación obligatoria

- **Fallo antes del COMMIT (rollback transaccional)**: los scripts 101 protegida, `02`, `00` y template usan transacción + `TRY/CATCH`/`XACT_ABORT` + rollback; SQL Server también revierte al matar sesión. No debe quedar versión registrada ni cambio parcial. Verificar `00_version_y_estado.sql` y reintentar tras corregir causa.
- **Fallo posterior al COMMIT**: el retiro de las 31 tablas y `LoteOrigen` es irreversible en línea. Recuperación = restaurar respaldo verificado, validar la base restaurada y recién entonces reanudar/reconectar. El rollback documentado de incrementales solo aplica a la versión máxima y con guarda de versiones posteriores.
- **Azure SQL Database**: **no asumir que `RESTORE WITH REPLACE` de SQL Server local funciona igual en Azure SQL Database**. El procedimiento debe ser: restaurar/recuperar a una **base nueva** en Azure SQL (restauración a punto en el tiempo / crear copia o importar BACPAC a una base nueva), validar allí esquema/versión/datos/hashes, y luego **reconectar controladamente** la aplicación (actualizar connection string/Key Vault y reiniciar/redirigir tráfico) manteniendo aislada la base anterior. La prueba de restauración a base nueva es condición previa de autorización; no ejecutada en Fase 6.

## 6. Diagnóstico productivo preparado (solo lectura)

`db/verification/03_diagnostico_productivo.sql` no se ejecuto contra producción ni se conecto a ningún servidor. Consultas incluidas (todas `SELECT`/lectura en `READ COMMITTED`, sin DDL/DML):

1. Contexto: base, servidor, versión, engine, `SYSUTCDATETIME()`, colación actual vs esperada, compatibility level >= 140, snapshot isolation flags.
2. Inventario de las 31 tablas candidatas: existencia, filas reales vs esperadas (`@Candidatas`), conteos coincidentes/mismatch.
3. `SchemaMigrations`: existencia, columnas completas, filas, versión mínima/máxima, 101 (Kind/checksum/coherencia), inicialización de referencia, versiones inválidas, checksums inválidos, saltos de secuencia.
4. Dependencias SQL: FK desde operativas a candidatas, módulos SQL que referencian candidatas, dependencias de `LoteOrigen` (índices/defaults/checks/FK/computed/módulos).
5. Integraciones/automatizaciones: `IntegrationConnections`, `IntegrationEndpoints`, `IntegrationFlows` (estado, AutoRunEnabled, LastFiredAt, cron, sin secretos) y `IntegrationSchedulerHeartbeat`.
6. Diferencias frente al corte certificado: tablas/vista/LoteOrigen, candidatas presentes/faltantes, versión/inicialización y huella estructural canónica actual vs `c2d60ff...`.

Uso (cuando exista autorización explícita; ejemplo de solo lectura):

```powershell
sqlcmd -S <servidor> -d <base> -G -C -b -f 65001 -W -i db\verification\03_diagnostico_productivo.sql -o diagnostico.txt
sqlcmd -S <servidor> -d <base> -G -C -b -f 65001 -W -i db\verification\00_version_y_estado.sql -o version.txt
```

Fue probado localmente sobre `ibr_p6_norm` (base normalizada+inicializada: 71 tablas totales, 70 de negocio, 0 candidatas presentes, 31 candidatas faltantes, conteos sin mismatch, huella coincide con `c2d60ff...`) y sobre una base con registro antiguo (detecta columnas incompletas/checksum no coherente y `CoincideEstructuraCertificada=0`). No se debe ejecutar contra producción sin autorización.

## 7. Bloqueadores reales y dictamen de preparación productiva

### Preparación del release de base de datos: APTA (con condiciones)

- Baseline/histórico/ejecutor/hashes/trazabilidad verificados y empaquetados; manifiesto reproducible y verificador local OK.
- Equivalencia estructural ruta A/B y pruebas de hardening Fase 5 aprobadas localmente; 56/56 pruebas SQL certificadas en Fase 4.
- Diagnóstico productivo y secuencia DB-aplicación documentados; sin ejecución productiva.

### Despliegue productivo integrado: NO-GO actual

Bloqueadores reales:

1. **Worktree multifrente sucio**: no existe commit/rama de release congelado; 293 entradas mezclan DB, Fase 2, Conciliación, otros agentes y UI/Ekos; 8 archivos compartidos requieren separación por hunks. No desplegar worktree sucio.
2. **Prueba fallida de otro agente**: suite estándar actual `1455 superadas, 1 fallida, 57 omitidas`; falla `BukVacationsJobMetricsTests.RunAsync_counts_a_collaborator_once_when_both_stages_fail` por cambio en `BukJobs.cs` (nota `Fallidos earned_vacations` eliminada). Debe corregirse/coordinarse antes de GO; no se tocó por no ser frente DB.
3. **Certificación de endpoints vacacionales del otro frente**: documento `docs/modulos/vacaciones/certificacion-endpoints-y-sincronizacion.md` dictamina NO APTO para certificar producción en esa iteración; el release integrado de aplicación debe cerrar ese gate o aceptarlo formalmente.
4. **Validaciones productivas pendientes**: diagnóstico productivo, colación/compatibilidad/permisos, respaldo/restauracion Azure SQL a base nueva, hash/huella de respaldo y ventana sin escrituras no ejecutados (requieren autorización explícita).
5. **Aprobación formal pendiente** para retiro irreversible de 31 tablas/`LoteOrigen`, pausa de Buk y reconexión controlada.
6. **Aprovisionamiento operativo**: usuarios/empleados/secretos Buk y automatizaciones/conexión externa deshabilitadas por defecto en base nueva; habilitar solo tras revisión de ambiente y credenciales.

**Dictamen final Fase 6:** preparación del paquete Database v2.0 **APTA**; **NO-GO** para ejecución del despliegue productivo integrado hasta cerrar los bloqueadores anteriores y obtener firmas del checklist GO/NO-GO (`docs/database/checklist-go-no-go-release-db-v2.0.md`).

## Preparación final Database v2.0 — actualización 14/12/2026 (evidencia SQL del 15/12 UTC)

### Endpoints congelados e integración

La certificación employees → vacations tiene dictamen GO y los cambios se congelaron en el commit aislado `6643e90a2b42c71a7ef3d13ea5a52f4308911190` (`fix(vacations): freeze certified Buk sync flow`). El commit contiene los tres archivos de runtime vacacional, sus pruebas focalizadas y la evidencia del replay; no contiene UI, correo ni cambios de esquema. Desarrollo de endpoints cerrado. No se repetirán certificaciones en esta fase.

El HEAD quedó en ese commit, pero permanecen **296 entradas dirty/no rastreadas** de los frentes DB/Fase 2, UI/UX y otros. No existe todavía un commit limpio del release integrado. `collaboration.list_agents` no mostró sesiones de agentes activas; los cambios de correo/UI deben confirmarse y aislarse con sus responsables antes de crear el paquete final. No se incluyeron ni modificaron esos cambios.

### Runtime y dependencias del esquema

`dotnet build src/Ibr.Web/Ibr.Web.csproj -c Release --no-restore`: aprobado, 0 errores y 0 advertencias. `BukVacationsJobMetricsTests`: 5/5 aprobadas; el proyecto de pruebas mantiene la advertencia preexistente CS9124. No se repitió la suite integral. El build corresponde al worktree de preparación, no a un commit final limpio.

Búsqueda de código limitada a `src` y extensiones `.cs`, `.razor`, `.cshtml`, `.sql`, excluyendo `bin`, `obj`, bibliotecas y artefactos: **0 referencias** a las 31 tablas candidatas y `LoteOrigen`. El diagnóstico SQL productivo reporta 0 FK desde tablas operativas y 0 módulos SQL que dependan de las candidatas; índices/defaults/checks/FK/computadas/dependencias SQL de `LoteOrigen`: 0. Esto respalda compatibilidad estática del runtime con el esquema 101; el smoke final del release limpio sigue pendiente.

### Diagnóstico productivo, solo lectura

Ejecutado el 14/12/2026 23:40 hora de Lima (15/12/2026 04:40 UTC) sobre `sql-ibrmanagement-prod/sqldb-ibrmanagement` usando token Entra y las consultas `03_diagnostico_productivo.sql`, `00_version_y_estado.sql` y `101_huella_datos_candidatos.sql`. No hubo DDL ni DML persistente. Evidencia guardada en `db/verification/diagnostico_productivo_20261215.txt` y `db/verification/huella_candidatas_productiva_20261215.txt`.

- Estado: `EXISTENTE_NO_NORMALIZADA_REVISAR`; 101 tablas de usuario/negocio, vista existente, `SchemaMigrations` ausente, las 31 candidatas presentes con conteos idénticos a los esperados y `LoteOrigen` presente.
- Compatibilidad SQL 170 (requisito ≥140), collation `SQL_Latin1_General_CP1_CI_AS` (coincide), RCSI activo, snapshot isolation apagado.
- Huella estructural actual `80c316b979d2274cac050b1fbf1541f7e9d2d49b14b36390e0e36eff43707ec9`; huella Baseline 101 `c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7`; no coinciden, como se espera antes de normalizar.
- Huella SHA-256 de datos de las candidatas en producción: `a769cac73b0e449f80e326eb01361ad27532b495c37981984cdc4f9d7637eebf`. Falta obtener y comparar la misma huella desde la copia restaurada del respaldo externo.
- El flujo integral Buk está habilitado con ejecución automática diaria a las 03:00 America/Lima; `vacations` permite ejecución manual y participa por el flujo. La pausa del scheduler y de escritores es gate operativo obligatorio y aún no se ejecutó.

### Respaldo y recuperación

Azure reporta PITR con retención de 7 días, restore continuo disponible desde `2026-12-08T04:38:30Z`, redundancia de almacenamiento `Local` y LTR semanal/mensual/anual en cero. Esto confirma recuperación PITR dentro de ventana, pero **no** acredita copia externa completa, hash de respaldo ni restauración de ensayo. No se creó una base de ensayo en Azure porque sería una escritura/recurso nuevo; la prueba de restauración a una base nueva sigue bloqueando autorización de ejecución.

### Secuencia exacta preparada para la base actual (ruta in-place)

1. En ventana aprobada, tomar respaldo completo/copia externa recuperable; verificarlo y registrar su SHA-256 de 64 hex. Restaurarlo a una base Azure SQL nueva/aislada; verificar `RESTORE`/importación, ejecutar `101_huella_datos_candidatos.sql` en la restaurada y confirmar igualdad con la huella productiva `a769cac…7637eebf`.
2. Guardar comparación firmada; ejecutar el diagnóstico de versión/estructura y confirmar todavía el estado pre-101. Pausar flujos y jobs automáticos, retirar tráfico y aislar cualquier runtime incompatible. Confirmar ausencia de escrituras relevantes.
3. Sobre producción, usar exclusivamente `db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql`. Revisar hash del script con el manifiesto. Cambiar explícitamente `@Modo='APLICAR'`, `@Confirmacion=N'DEPURACION_NORMALIZACION_FASE2_20261214'`, `@RespaldoExternoVerificado=1`, `@RutaRespaldoExterno` al artefacto restaurable, `@HashRespaldoExterno` al SHA-256 real y `@HuellaDatosCandidatos` a la huella común comparada. Ejecutar solo con aprobación DBA/Negocio; exigir `APLICAR OK`, 70 tablas y 0 candidatas/residuales. Ante cualquier desvío, abortar y no improvisar.
4. Después del COMMIT, verificar huella estructural baseline, 70 tablas de negocio, vista, ausencia de `LoteOrigen`/candidatas y conservación de datos esperados.
5. Ejecutar `db/baseline/v2.0/02_registrar_version_101_existente.sql` con `sqlcmd -G -C -b -f 65001 -v AdoptionChecksumSha256=<SHA-256 real del archivo>`; exigir `ADOPCION 101 OK` y referencia inicializada.
6. Ejecutar `00_version_y_estado.sql` y `03_diagnostico_productivo.sql`; exigir esquema canónico, versión 101 coherente, cero residuales y referencia inicializada. Solo entonces desplegar el artefacto integrado limpio, ejecutar smoke tests y reanudar automatizaciones según el plan aprobado.

### Bloqueadores para autorizar ejecución

**NO-GO operativo para ejecutar la normalización hoy.** Faltan: commit limpio integrado de DB/Fase 2; coordinación/aislamiento de correo y UI/UX; restauración probada a base Azure nueva; respaldo externo con hash; comparación de huella con el respaldo; ventana sin escrituras y pausa de scheduler aprobadas; smoke tests del commit limpio; aprobación formal del retiro irreversible. El diagnóstico no detectó diferencias en conteos esperados de las candidatas ni dependencias SQL bloqueantes, pero la base sigue en estado pre-101.



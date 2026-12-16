# Checklist de autorizacion del despliegue productivo

Estado: **pendiente** (Fases 4/5 no ejecutaron cambios ni DDL en produccion). Marcar cada item con evidencia antes de autorizar.

## A0. Controles obligatorios Fase 5 (hardening)

- [ ] Para ruta B/101 usar el ejecutor protegido `db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql`, NO el historico original `db/migrations/historical/101_...`.
- [ ] Ejecutar `db/operaciones/101_huella_datos_candidatos.sql` sobre el respaldo restaurado y sobre la base origen; confirmar que las huellas coinciden (`@HuellaDatosCandidatos`, 64 hex) y que `@HashRespaldoExterno` es SHA-256 hexadecimal exactamente de 64 caracteres.
- [ ] Confirmar ventana SIN escrituras relevantes: `sp_getapplock` `IBR.SchemaMigrations` solo coordina scripts que lo respetan, no bloquea escritores de la aplicacion.
- [ ] Confirmar que `SchemaMigrations` en destino no existe (pre-101) o es compatible; si existe con version/checksum/Kind o estructura distinta (o checksum nulo antiguo), detenerse y revisar manualmente (`ESTADO_INCONSISTENTE_REVISION_MANUAL`).
- [ ] Calcular checksums externos finales: `00` con `-v BaselineChecksumSha256`, `02` con `-v AdoptionChecksumSha256`, incrementales con `-v ChecksumSha256`; hash de 64 hex del archivo definitivo.
- [ ] En base nueva, verificar que `01_datos_referencia.sql` dejo `LastFiredAt`/`LastSyncAt` NULL, `AutoRunEnabled=0` y conexion externa Buk `IsEnabled=0`; revisar BaseUrl/credenciales y habilitar solo con aprovisionamiento explicito.
- [ ] Verificar `InicializacionReferenciaCompleta=1` antes de cualquier incremental (`51403` si falta); no ejecutar incrementales con `Estado=ESTADO_INCONSISTENTE_REVISION_MANUAL`.
- [ ] Revisar que la migracion incremental tenga `@CambioImplementado=1`, `@PostvalidacionImplementada=1`, checksum externo real y rollback que bloquee versiones intermedias con posteriores.
- [ ] Evidencia Fase 5: `docs/database/22-auditoria-independiente-y-hardening.md`.

## A. Alcance y control de cambios

- [ ] Ticket/cambio productivo aprobado con ventana, responsable DBA, responsable aplicacion y canal de comunicacion.
- [ ] Commits revisados y separados por frente; el commit de base de datos no mezcla rediseño de Conciliacion ni otros cambios funcionales (ver `docs/database/20-certificacion-integral.md` seccion 7).
- [ ] Revision de hunks compartidos (`RemuneracionesController`, `RemuneracionesWorkbench*`, `VacationManagement*`, `VacationUi`) con el responsable de Conciliacion.
- [ ] No se incluyen `.agents/`, `.codex/`, `PRODUCT.md`, `skills-lock.json` ni artefactos temporales en el cambio productivo.
- [ ] Rama/commit productivo identificado con hash; sin cambios locales sin revisar.

## B. Respaldo y recuperacion

- [ ] Respaldo completo de produccion (PITR/BACPAC) reciente y verificado.
- [ ] Copia externa recuperable de las 31 tablas candidatas del corte 100 y de `Vacaciones_LedgerFinal` con esquema, datos, restricciones e indices (si aplica ruta B/101).
- [ ] Prueba de restauracion del respaldo en base aislada realizada y documentada (RPO/RTO aceptados).
- [ ] Hash SHA-256 del respaldo/ruta externa calculado y registrado para `@RutaRespaldoExterno`/`@HashRespaldoExterno` del script 101.
- [ ] Procedimiento de contingencia revisado con `docs/database/21-recuperacion-y-contingencia.md`.

## C. Diagnostico previo de la base destino

- [ ] Ejecutado `db/verification/00_version_y_estado.sql` (solo lectura) contra la base destino y archivo de salida conservado.
- [ ] Version/estado confirmado: `EXISTENTE_NO_NORMALIZADA_REVISAR` (aplicar 101 + adopcion) o `INCREMENTALES_102+` (solo incrementales); nunca ejecutar baseline sobre base existente.
- [ ] Colacion de la base destino confirmada (`SQL_Latin1_General_CP1_CI_AS` esperada por pruebas locales) y compatibilidad SQL Server/Azure SQL verificada.
- [ ] Conteos de tablas/objetos y linea base de datos protegidos registrados (si ruta B).
- [ ] Sincronizacion Buk y automatizaciones que escriban pausadas durante la ventana.

## D. Autorizacion del script 101 (solo ruta B si corresponde)

- [ ] Ejecutado primero en modo `DIAGNOSTICO` y salida revisada; sin diferencias inesperadas.
- [ ] Variables editadas conscientemente: `@Modo='APLICAR'`, confirmacion `DEPURACION_NORMALIZACION_FASE2_20261214`, respaldo verificado, ruta y hash.
- [ ] Hash del archivo `101_2026-12-14_normalizacion_definitiva_fase2.sql` coincide con `48aaeff91084539c67e8e6c9a39032c53ac2d678b0c1ff0cd14e1f3299c5a4e5`.
- [ ] Aprobacion explicita de negocio/DBA para retiro definitivo de 31 tablas y `LoteOrigen` (irreversible tras COMMIT; recuperacion solo por respaldo).
- [ ] Postvalidacion: 70 tablas de usuario, 0 residuales/backup, `LoteOrigen` ausente, conteos de Ledger/Movimientos intactos segun linea base.

## E. Adopcion e incrementales

- [ ] Si ruta B: ejecutado `db/baseline/v2.0/02_registrar_version_101_existente.sql` tras verificar 70 tablas; resultado `ADOPCION 101 OK` y `SchemaMigrations(101, ADOPTION)`.
- [ ] Si ruta A (entorno nuevo): ejecutados `00_baseline_schema_101.sql` y `01_datos_referencia.sql` en base vacia; resultado `BASELINE 101 OK` y `DATOS DE REFERENCIA 101 OK`.
- [ ] Incrementales `102+` pendientes (si existen) revisados: usan plantilla con `sp_getapplock`, secuencia estricta, transaccion, postvalidacion y registro `INCREMENTAL`; hashes registrados.
- [ ] No se ejecuta ninguna migracion historica `001-101` sobre base creada por Baseline.
- [ ] Verificacion final: `00_version_y_estado.sql` con `RutaRecomendada = INCREMENTALES_102+` y sin `SchemaMigrations` con versiones inesperadas.

## F. Datos de referencia, secretos y operacion

- [ ] Revisado que `01_datos_referencia.sql` conserva 12 tablas / 69 filas y no contiene PII ni secretos (correo empresarial generico `contacto@ibr.com.pe`).
- [ ] Token Buk cargado en Key Vault con nombre `Integrations--Buk--Main--Token` (no en scripts/repositorio); configuracion de conexion y Key Vault de la app verificada sin cambiar Azure en esta fase.
- [ ] Usuarios Entra/AppUsers aprovisionados y empleados sincronizados/importados; el baseline no incluye usuarios ni empleados.
- [ ] Verificado que `IntegrationConnections`/`IntegrationEndpoints`/`IntegrationFlows` apuntan a configuracion valida y que no se requiere sincronizacion masiva durante la migracion.
- [ ] Plan de validacion funcional post-despliegue: login, portales, vacaciones/ledger, remuneraciones/conciliacion, ceses, indicadores y estado de integraciones.

## G. Codigo, pruebas y publicacion

- [ ] `dotnet build -c Release --no-restore` sin errores/advertencias nuevas.
- [ ] Suite estandar: 1455 superadas / 56 omitidas / 0 errores (o evidencia actualizada equivalente).
- [ ] Pruebas SQL: 56/56 aprobadas en bases locales aisladas segun `docs/database/matriz-pruebas-sql.md`; benchmarks evaluados como referencias sin SLA.
- [ ] `scripts/publish.ps1`/`deploy.ps1` ejecutados en modo verificacion; advertencias SQL revisadas (no aplican migraciones automaticamente).
- [ ] Paquete de despliegue generado con hash y respaldado; version de rollback de aplicacion disponible y compatible con el esquema resultante.

## H. Aprobacion y cierre

- [ ] Aprobacion final DBA: ____________________  Fecha/hora UTC: __________
- [ ] Aprobacion final negocio/tecnologia: ____________________  Fecha/hora UTC: __________
- [ ] Bitacora de ejecucion completada (scripts, horas, salidas, incidencias, version final).
- [ ] Verificacion post-despliegue y reanudacion de sync Buk documentadas.

**Criterio de NO-GO**: cualquier hash de migracion historica alterado, respaldo sin prueba de restauracion, mezcla de commits de Conciliacion en el cambio DB, ausencia de aprobacion para el retiro del corte 100, o intento de ejecutar historicas sobre Baseline.

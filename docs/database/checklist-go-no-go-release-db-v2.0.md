# Checklist GO / NO-GO - Release Database v2.0 (baseline 101)

Estado actual de la preparacion: **NO-GO para ejecucion productiva**. El paquete DB v2.0 esta preparado y verificado localmente, pero el release integrado no cumple aun los gates de congelamiento, prueba verde y autorizacion productiva. Marcar cada item con evidencia antes de cambiar a GO.

## 1. Release congelado y control de cambios

- [ ] Existe commit/rama de release congelado con los commits aislados de DB/Fase 2 y sin worktree sucio para el alcance desplegable.
- [ ] `db/release/v2.0/verify-release-hashes.ps1` devuelve `RELEASE HASHES: OK`.
- [ ] El historico 101 conserva hash `48aaeff91084539c67e8e6c9a39032c53ac2d678b0c1ff0cd14e1f3299c5a4e5`.
- [ ] El ejecutor protegido y la huella tienen los hashes del manifiesto de release; no se usa el historico original en produccion.
- [ ] Los cambios de Conciliacion Vacacional y de otros agentes fueron aislados en sus propios commits; no estan en el commit DB.
- [ ] `dirty worktree` excluido del paquete de despliegue.

## 2. Compilacion, pruebas e integracion runtime/EF

- [ ] `dotnet build -c Release --no-restore`: 0 errores.
- [ ] Suite estandar: 0 fallidas. Estado verificado Fase 6: **1455 superadas, 1 fallida, 57 omitidas (1513 total)**; la falla `BukVacationsJobMetricsTests.RunAsync_counts_a_collaborator_once_when_both_stages_fail` pertenece a cambios de otro agente en `BukJobs.cs` y debe corregirse o excluirse del release antes de GO.
- [ ] Revision de Conciliacion: sin cambios estructurales posteriores a 101; no requiere migracion 102; si aparecen, usan plantilla/version 102+ con checksum externo y no modifican Baseline 101.
- [ ] Pruebas SQL 56/56 de Fase 4 vigentes; si cambios de runtime/EF invalidan alguna, se ejecuta solo el subconjunto afectado.

## 3. Diagnostico productivo (solo lectura, con autorizacion)

- [ ] Ejecutado `db/verification/03_diagnostico_productivo.sql` contra destino por responsable autorizado; salida archivada.
- [ ] Ejecutado `db/verification/00_version_y_estado.sql`; sin `ESTADO_INCONSISTENTE_REVISION_MANUAL` ni `INICIALIZACION_REFERENCIA_PENDIENTE` no resueltos.
- [ ] Colacion esperada `SQL_Latin1_General_CP1_CI_AS` y compatibilidad >= 140 confirmadas (o aprobadas formalmente excepciones).
- [ ] 31 tablas candidatas, conteos esperados, dependencias SQL y estado de automatizaciones revisados; sin dependencias bloqueantes.
- [ ] Si `SchemaMigrations` existe, es compatible (Version/Kind/ScriptName/Checksum/referencia); si no existe, base pre-101 normalizable o vacia segun corresponda.
- [ ] Ninguna consulta productiva de diagnostico modifico datos (solo lectura).

## 4. Respaldo y recuperacion

- [ ] Respaldo productivo completo (PITR/BACPAC) reciente y copia externa verificada.
- [ ] Prueba de restauracion en base aislada Azure SQL a **base nueva** realizada (no asumir `RESTORE WITH REPLACE` local en Azure SQL Database).
- [ ] Plan de reconexion controlada documentado: base restaurada nueva -> validar -> cambiar connection string/Key Vault -> reiniciar/redirigir app -> aislar base antigua.
- [ ] `101_huella_datos_candidatos.sql` ejecutado sobre respaldo restaurado y origen; huellas coincidentes; hash de respaldo SHA-256 exactamente 64 hex.
- [ ] Aprobacion explicita para el retiro irreversible de 31 tablas y `LoteOrigen` tras el COMMIT.

## 5. Coordinacion aplicacion-base de datos

- [ ] Ventana de mantenimiento aprobada con sync Buk y automatizaciones pausadas; sin escrituras relevantes (recordar: `sp_getapplock` no bloquea escritores de aplicacion).
- [ ] Aplicacion incompatible sin acceso durante la normalizacion (mantenimiento/stop/swap o redireccion controlada); ninguna instancia con EF previo al corte 101 escribiendo durante/despues de 101.
- [ ] Build de aplicacion congelado compatible con esquema normalizado 101 y con `SchemaMigrations` de 10 columnas; no se despliega worktree sucio.
- [ ] Orden: preflight/hashes -> diagnostico -> respaldo/restauracion -> pausa -> 101 protegida -> adopcion 02 -> incrementales 102+ si existen -> despliegue app compatible -> smoke tests -> reanudar sync solo tras aprovisionamiento.
- [ ] Plan de rollback transaccional (fallo pre-COMMIT) y de restauracion post-COMMIT diferenciados y comunicados.

## 6. Datos, secretos y operacion

- [ ] Secretos Buk en Key Vault (`Integrations:Buk:Main:Token` valor no expuesto); conexion externa y automatizaciones revisadas y habilitadas solo con aprobacion expresa.
- [ ] Usuarios Entra/AppUsers y empleados aprovisionados/sincronizados; baseline no incluye identidades ni empleados.
- [ ] Certificacion de endpoints vacacionales/Conciliacion revisada y aceptada por negocio; el documento actual de ese frente indica NO APTO y debe resolverse o aceptarse formalmente antes del release integrado.
- [ ] Plan de smoke tests post-despliegue: login, portales, vacaciones, remuneraciones/conciliacion, ceses, indicadores e integraciones.
- [ ] Bitacora de ejecucion y responsables DBA/aplicacion/negocio asignados.

## Criterios automaticos de NO-GO

- Cualquier hash de baseline/historico 101/ejecutor/plantilla/helper no coincide con el manifiesto.
- Suite de pruebas con fallos no corregidos (actualmente 1 fallo de otro frente).
- Worktree sin commits aislados o con cambios de Conciliacion/otros agentes mezclados en el commit DB.
- Respaldo no restaurado/probado en Azure SQL a base nueva o hash/huella no coincidentes.
- `SchemaMigrations` o estructura destino incompatible/parcial; colacion/compatibilidad/permisos no confirmados.
- Aplicacion incompatible con acceso durante la normalizacion o ventana sin control de escrituras.
- Falta de aprobacion para retiro del corte 100 o de responsables DBA/negocio.

## Aprobaciones

- DBA: ____________________  Fecha/hora UTC: __________
- Aplicacion/Tecnologia: ____________________  Fecha/hora UTC: __________
- Negocio: ____________________  Fecha/hora UTC: __________

## Estado actualizado al 14/12/2026 (evidencia SQL del 15/12 UTC)

- **Endpoints vacacionales:** GO, cambios congelados en `6643e90a2b42c71a7ef3d13ea5a52f4308911190`; ya no bloquean la aplicación. No repetir certificación.
- **Runtime actual:** build Release de `Ibr.Web` OK (0/0); prueba focal de métricas 5/5. La suite integral y el smoke del commit final no se repitieron.
- **Código/esquema:** 0 referencias runtime encontradas a las 31 tablas candidatas o `LoteOrigen`; diagnóstico SQL confirma 0 dependencias de FK/módulos y ninguna dependencia SQL a `LoteOrigen`.
- **Producción:** diagnóstico de solo lectura concluye `EXISTENTE_NO_NORMALIZADA_REVISAR`: 101 tablas, 31 candidatas con conteos esperados, sin `SchemaMigrations`, `LoteOrigen` presente. Ver evidencias con fecha 15/12 en `db/verification/diagnostico_productivo_20261215.txt` y `huella_candidatas_productiva_20261215.txt`.
- **Recuperación:** PITR 7 días y redundancia local; LTR apagado; no hay prueba de restore a nueva base. Esta sigue siendo condición obligatoria.
- **Freeze integrado:** existe commit aislado de endpoints, pero el árbol completo conserva 296 entradas mezcladas; correos/UI/UX no fueron incluidos. No desplegar ni ejecutar DDL hasta integrar esos frentes y generar el commit final limpio.

La decisión de autorización de ejecución permanece **NO-GO** hasta cumplir todas las condiciones operativas; no se realizaron escrituras ni DDL en producción.



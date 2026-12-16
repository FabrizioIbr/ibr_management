# 21 - Recuperacion y contingencia de migraciones

> **Actualizacion Fase 5:** el historico 101 original permanece inmutable; para produccion rige `db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql`: toma el lock comun `IBR.SchemaMigrations` dentro de la transaccion, revalida todos los conteos/precondiciones bajo lock, exige `@HashRespaldoExterno` SHA-256 de 64 hex y `@HuellaDatosCandidatos` obtenida con `101_huella_datos_candidatos.sql` sobre el respaldo restaurado (comparar tambien con la base origen), y no declara "ya aplicado" solo por ausencia de candidatas (`51206` revision manual). `sp_getapplock` no bloquea escritores de aplicacion: la ventana sin escrituras relevantes es obligatoria. La inicializacion `01` tambien es atomica con lock/marcador; su interrupcion revierte seed y marcador. Detalle: `22-auditoria-independiente-y-hardening.md`.

## 1. Principios

- La aplicacion no migra el esquema; toda ejecucion es manual y requiere respaldo previo.
- Las migraciones historicas `001-101` estan en `db/migrations/historical/` y no se reejecutan sobre una base creada por Baseline.
- Una migracion transaccional (101 o incremental 102+) hace `ROLLBACK` completo ante error dentro de su transaccion (`SET XACT_ABORT ON` + `TRY/CATCH`).
- Un **rollback transaccional** solo cubre fallos ocurridos antes del `COMMIT`. Un **cambio confirmado** (posterior al `COMMIT`) no se revierte con un rollback; requiere **restauracion desde respaldo** o script inverso explicitamente disenado y aprobado.
- No se debe registrar una version en `SchemaMigrations` si el efecto no paso su postvalidacion; la insercion de version ocurre dentro de la misma transaccion que el cambio.

## 2. Fallo durante el script 101 (base existente pre-101)

### Prevencion

- Respaldo completo de la base (PITR/BACPAC) y copia externa recuperable de las 31 tablas candidatas + columna `LoteOrigen` antes de `APLICAR`.
- Prueba de restauracion en base aislada.
- Sync Buk pausado; ejecucion en ventana controlada; `@Modo='DIAGNOSTICO'` primero.
- `@Modo='APLICAR'` exige confirmacion, respaldo verificado, ruta y hash.

### Simulacion realizada (Fase 4)

Sobre base local desechable `ibr_routeB_fail101` importada de copia pre-limpieza 101 (101 tablas):

- Se uso una copia temporal del historico 101 con `THROW 51998` inyectado antes del `COMMIT` (sin modificar el archivo historico real).
- Resultado: `Msg 51998`; `TRY/CATCH` ejecuto `ROLLBACK` total.
- Estado posterior verificado: **101** tablas de usuario, **31** tablas residuales presentes, `LoteOrigen` presente, `SchemaMigrations` ausente. Sin estado parcial silencioso ni registro falso.
- Reintento con el historico 101 real y parametros locales: `APLICAR OK` (31 tablas eliminadas y `LoteOrigen` retirado, 70 tablas, Ledger 2290 filas/955 empleados/17120.3323, Movimientos 15380); luego `ADOPCION 101 OK`.

### Recuperacion si falla en produccion antes del COMMIT

- El rollback es automatico; no deberia quedar cambio parcial. Verificar estado con consultas de conteo de tablas/candidatas/columna y `00_version_y_estado.sql`.
- Mantener sync Buk pausado hasta confirmar el estado.
- Corregir la causa (respaldo/parametro/permiso) y reintentar el script en `APLICAR`, o restaurar el respaldo si se sospecha estado ambiguo.

### Recuperacion si falla despues del COMMIT

- El script 101 elimina tablas/columna de forma irreversible en linea; no existe rollback transaccional despues del commit.
- Restaurar la base desde el respaldo completo verificado en una instancia/BD aislada de recuperacion o, si el procedimiento aprobado lo permite, recuperar la base de produccion desde PITR al punto previo; validar conteos y luego reanudar sync.
- No reejecutar 101 sobre una base ya normalizada; es idempotente y responde que la limpieza ya fue aplicada.

## 3. Fallo durante una migracion incremental 102+

### Simulacion realizada

Con la plantilla corregida (lock `sp_getapplock` exclusivo de transaccion, revalidacion de version, secuencia estricta `MAX(Version) = version-1`, DDL y registro en una transaccion):

- Version de prueba 102 con creacion de tabla + `THROW 51998` antes del registro:
  - Resultado: error capturado; tabla de prueba **ausente**; `MAX(Version)` permanece **101**; `COUNT(*)` de versiones 1; sin fila falsa.
- Version de prueba 102 con DDL y `WAITFOR 30s` antes del registro; se ejecuto `KILL` de la sesion desde `master`:
  - Resultado: sesion terminada; SQL Server revirtio la transaccion; tabla de prueba **ausente**; `MAX(Version) = 101`; sin fila de version. La interrupcion abrupta no deja estado parcial silencioso.

### Recuperacion

- Si el script fallo dentro de su transaccion: corregir causa, verificar ausencia de DDL/version y reejecutar.
- Si la sesion se interrumpio: verificar con `00_version_y_estado.sql` que la version no quedo registrada y que no hay objetos parciales; reejecutar (la guarda de duplicado y la idempotencia DDL protegen).
- Si el cambio ya fue confirmado y se requiere revertir: usar el bloque de rollback documentado en la cabecera del script (si existe y fue aprobado) o restaurar desde respaldo. El rollback manual debe incluir `DELETE dbo.SchemaMigrations WHERE Version = NNN` dentro de la misma transaccion que revierte el DDL; si no existe script inverso aprobado, no improvisar sobre produccion.

## 4. Intento de adopcion sobre esquema incompatible

Simulacion local (`ibr_p4_adopt_bad`):

- Se elimino `SchemaMigrations` para simular base normalizada sin registro.
- Se agrego tabla extra -> `02` rechazo con `Msg 51322` ("no tiene exactamente 70 tablas..."), sin escribir.
- Se agrego `LoteOrigen` a `Vacaciones_LedgerFinal` -> rechazo con `Msg 51325`, sin escribir.
- Corregido el esquema (tabla extra retirada, `LoteOrigen` retirado), `02` registro `101, ADOPTION` correctamente.

Contingencia: no forzar la adopcion con reparaciones manuales de `SchemaMigrations`; corregir la causa (aplicar 101 donde corresponda, eliminar residuos del corte 100, restaurar vista) y repetir. Si el esquema es incompatible de forma no prevista, restaurar respaldo y escalar al responsable de BD.

## 5. Restauracion mediante respaldo tras cambio confirmado

Simulacion local (`ibr_p4_restore`, baseline 101):

1. Se aplico incremental de prueba 102 (tabla `__P4Test102`). Version 102 registrada.
2. `BACKUP DATABASE ... WITH COPY_ONLY, CHECKSUM` a archivo `.bak` local.
3. Se aplico incremental de prueba 103 (agrego columna `Extra`); estado observado: `MAX(Version)=103`, 3 filas, `Extra` presente.
4. Se restauro la base con `RESTORE DATABASE ... WITH REPLACE, RECOVERY, CHECKSUM` tras `SINGLE_USER`.
5. Estado tras restauracion: `MAX(Version)=102`, 2 filas, columna `Extra` ausente. El cambio confirmado de 103 desaparecio; no fue un rollback transaccional sino una restauracion fisica.

Buenas practicas:

- Respaldar antes de cada migracion; conservar copia externa/aislada y verificar restauracion.
- Probar restauracion en instancia distinta; documentar RPO/RTO y punto de recuperacion.
- Tras restaurar, revisar que `SchemaMigrations` y el esquema correspondan al punto restaurado; no mezclar objetos de la linea temporal descartada.

## 6. Diferencia operativa clave

| Situacion | Mecanismo | Resultado |
|---|---|---|
| Error antes del COMMIT en script transaccional | `ROLLBACK TRANSACTION` / `XACT_ABORT` / SQL Server al matar sesion | Base en estado previo a la migracion; sin version registrada |
| Proceso interrumpido antes del COMMIT | Rollback automatico de SQL Server al cerrar la transaccion | Sin DDL ni version; reintento seguro |
| Cambio confirmado (post-COMMIT) y se necesita volver atras | Script inverso aprobado o `RESTORE` desde respaldo | Se pierde/revierte todo cambio posterior al respaldo; requiere control de datos |
| Duplicado/concurrente | PK de `Version`, `sp_getapplock`, revalidacion bajo lock, guarda de duplicado | Una aplicacion; la otra no-op o rechazo; sin doble version |
| Version fuera de secuencia | `MAX(Version) = VersionAnterior` en plantilla | Rechazo `51401`; no se aplica hasta regularizar secuencia |

## 7. Procedimiento de contingencia recomendado

1. Detener sincronizaciones/automatizaciones que escriban durante la ventana (especialmente Buk).
2. Ante error: capturar salida completa, no reintentar a ciegas; ejecutar `00_version_y_estado.sql`.
3. Si el script fallo en transaccion: corregir y reintentar; validar postvalidaciones.
4. Si hay sospecha de cambio parcial: NO ejecutar DDL correctivo improvisado; restaurar respaldo en base aislada y comparar, luego decidir restauracion productiva con aprobacion.
5. Registrar incidente, hora UTC, sesion, version, salida y estado final.
6. Reanudar sync solo tras validar version/objetos/datos; documentar en bitacora.

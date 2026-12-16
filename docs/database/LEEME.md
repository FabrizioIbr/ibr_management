# Base de datos - guia operativa (baseline v2.0, corte 101, hardening Fase 5)

Guia de entrada para crear o actualizar el esquema de `ibr_management` sin ambiguedades. La aplicacion **no crea ni migra el esquema**; todo se ejecuta manualmente, con respaldo y validacion. Fase 5 endurece adopcion, ejecucion 101, incremental, diagnostico e inicializacion.

## 1. Que usar segun el caso

| Caso | Ruta | Scripts |
|---|---|---|
| Base nueva vacia | A - Baseline | `00_baseline_schema_101.sql` (con `-v BaselineChecksumSha256=<hash>`) -> `01_datos_referencia.sql` -> incrementales `102+` |
| Base existente en 101 sin normalizar | B - Existente | Respaldo + prueba de restauracion + huella -> `db/operaciones/101_..._protegida.sql` en `APLICAR` -> `02_registrar_version_101_existente.sql` (con `-v AdoptionChecksumSha256=<hash>`) -> incrementales |
| Base existente ya adoptada en 101 con referencia completa | Incremental | Solo incrementales `102+` pendientes |
| Base con 101 pero inicializacion incompleta | Inicializacion | Revisar `01_version`; en baseline nueva ejecutar `01_datos_referencia.sql`; no ejecutar incrementales (`51403`) |
| Base existente con version menor a 101 | Historico controlado | Aplicar historicas faltantes segun version real; luego 101 protegida/adopcion |
| Produccion | Solo con autorizacion | Nunca ejecutar baseline ni `01_datos_referencia.sql`; ver `checklist-autorizacion-despliegue.md` |

## 2. Estructura

```text
db/
  baseline/v2.0/           baseline vigente del corte 101 (manifest, trazabilidad, README)
  baseline/v1.0/           historico bloqueado; no usar
  migrations/
    _PLANTILLA.sql.template  plantilla 102+ con checksum externo, lock, secuencia e init
    LEEME.md
    RETIRADOS.md
    historical/            migraciones 001-101 preservadas + inventario.csv + README.md + LEEME.md historico
  operaciones/
    101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql  ejecutor protegido para produccion
    101_huella_datos_candidatos.sql                              huella SHA-256 de las 31 tablas candidatas
  verification/            diagnostico, huella canonica normalizada y comparador de estructura
```

El historico `db/migrations/historical/101_2026-12-14_normalizacion_definitiva_fase2.sql` se conserva **intacto** (SHA-256 `48aaeff91084539c67e8e6c9a39032c53ac2d678b0c1ff0cd14e1f3299c5a4e5`). No se usa para aplicar en produccion: para ello existe el ejecutor protegido en `db/operaciones/`.

## 3. Comandos de referencia local

Sustituir `<BD>` por la base local correspondiente. Ejecutar con `sqlcmd -S localhost -E -C -b`.

### 3.1 Diagnostico de estado (solo lectura, READ COMMITTED)

```powershell
sqlcmd -S localhost -E -C -d <BD> -b -i db/verification/00_version_y_estado.sql -W -f 65001
```

Columnas clave: `TablasNegocio`, `SchemaMigrationsExiste`, `SchemaMigrationsColumnasOk`, `VersionMaximaRegistrada`, `KindVersion101`, `Version101Coherente`, `InicializacionReferenciaCompleta`, `EstructuraBloque101Compatible`, `SaltosSecuencia`, `RegistroIncoherente`, `Estado`, `RutaRecomendada`. Valores de ruta: `A_NUEVA_BASELINE_101`, `EXISTENTE_ADOPCION_101`, `INICIALIZACION_REFERENCIA_PENDIENTE`, `INCREMENTALES_102+`, `INCREMENTALES_SIGUIENTE`, `ESTADO_INCONSISTENTE_REVISION_MANUAL`, `EXISTENTE_NO_NORMALIZADA_REVISAR`. Fecha UTC con `SYSUTCDATETIME()`.

### 3.2 Crear base nueva (Ruta A)

```powershell
$baseHash = (Get-FileHash .\db\baseline\v2.0\00_baseline_schema_101.sql -Algorithm SHA256).Hash.ToLower()
sqlcmd -S localhost -E -C -d master -Q "CREATE DATABASE [<BD>] COLLATE SQL_Latin1_General_CP1_CI_AS;"
sqlcmd -S localhost -E -C -d <BD> -b -v BaselineChecksumSha256=$baseHash -i db/baseline/v2.0/00_baseline_schema_101.sql
sqlcmd -S localhost -E -C -d <BD> -b -i db/baseline/v2.0/01_datos_referencia.sql
```

Resultado esperado: `BASELINE 101 OK` y `DATOS DE REFERENCIA 101 OK`. `01` valida identidades/natural keys, registra `ReferenceDataVersion=101` y deja `LastFiredAt`/`LastSyncAt` NULL, `AutoRunEnabled=0` y conexion externa Buk deshabilitada para aprovisionamiento explicito.

### 3.3 Normalizar base existente en 101 y adoptar (Ruta B)

1. Ejecutar `db/operaciones/101_huella_datos_candidatos.sql` sobre la copia restaurada del respaldo y sobre la base origen; confirmar que ambas huellas coinciden.
2. Editar una copia controlada del ejecutor protegido con `@Modo='APLICAR'`, confirmacion, `@RutaRespaldoExterno`, `@HashRespaldoExterno` (SHA-256 de 64 hex) y `@HuellaDatosCandidatos` (64 hex). Sync Buk pausado y ventana sin escrituras (ver advertencia de `sp_getapplock` en doc 22).
3. Ejecutar `db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql`; resultado `APLICAR OK` con 70 tablas de usuario.
4. Adoptar:

```powershell
$adoptHash = (Get-FileHash .\db\baseline\v2.0\02_registrar_version_101_existente.sql -Algorithm SHA256).Hash.ToLower()
sqlcmd -S localhost -E -C -d <BD> -b -v AdoptionChecksumSha256=$adoptHash -i db/baseline/v2.0/02_registrar_version_101_existente.sql
```

Resultado esperado: `ADOPCION 101 OK`. La adopcion toma el lock `IBR.SchemaMigrations`, revalida registro y huella estructural canonica (`c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7`), valida identidades de referencia y registra `101, ADOPTION`; es no-op solo si la version existente es compatible (mismo script/checksum y estructura equivalente).

### 3.4 Comparar estructura entre dos bases

```powershell
powershell -ExecutionPolicy Bypass -File db/verification/compare-structure.ps1 -SourceDatabase <BD_A> -TargetDatabase <BD_B>
```

Resultado esperado: `ESTRUCTURA EQUIVALENTE` y codigo de salida 0. `01_estructura_canonica.sql` normaliza espacios/saltos para que la huella SQL su `HASHBYTES` coincida con la comparacion.

## 4. Reglas de migraciones

- Historicas `001-101`: en `db/migrations/historical/`, **inmutables**; no editar, renombrar ni ejecutar sobre una base creada por baseline. Ver hashes en `inventario.csv`.
- El baseline consolida el estado final del corte 101; no reejecutar `001-101` en una base nueva.
- Nuevas migraciones: `db/migrations/102_YYYY-MM-DD_tema.sql` usando `db/migrations/_PLANTILLA.sql.template`. Deben declarar version/nombre, marcar `@CambioImplementado=1` y `@PostvalidacionImplementada=1`, calcular checksum externamente y ejecutar con `sqlcmd -b -v ChecksumSha256=<64 hex> -i <archivo>`.
- La plantilla toma `sp_getapplock` (`IBR.SchemaMigrations`), revalida bajo lock, exige `MAX(Version)=version anterior`, verifica `ScriptName`+`ChecksumSha256` antes de no-op, exige inicializacion de referencia 101 completa y rechaza dos scripts distintos con la misma version o saltos (`51401`/`51405`/`51403`).
- El rollback documentado solo se permite si no existen versiones posteriores; nunca revertir una version intermedia con otra posterior aplicada.
- La ausencia de version/registro no es no-op: el diagnostico devuelve `ESTADO_INCONSISTENTE_REVISION_MANUAL`.
- **Nunca** usar numeracion productiva para pruebas; usar versiones temporales en bases desechables.
- Codificacion: scripts nuevos con acentos en UTF-8 con BOM; usar `-f 65001` si hay dudas de codepage.
- `sp_getapplock` coordina scripts que respetan el lock, **no bloquea escritores de aplicacion**; exigir ventana sin escrituras durante 101/adopcion/incrementales.

## 5. Documentos relacionados

- `docs/database/23-release-integracion-y-preparacion.md`: integracion, manifiesto de release, secuencia de despliegue y bloqueadores Fase 6.
- `db/release/v2.0/release-manifest.json`, `db/release/v2.0/verify-release-hashes.ps1`, `db/verification/03_diagnostico_productivo.sql`: manifiesto reproducible, verificador de hashes y diagnostico productivo solo lectura.
- `docs/database/checklist-go-no-go-release-db-v2.0.md` y `docs/database/matriz-commits-aislados-db-v2.0.md/.csv`: autorizacion GO/NO-GO y clasificacion del worktree.
- `docs/database/22-auditoria-independiente-y-hardening.md`: hallazgos Fase 5 (confirmado/descartado/mitigado), correcciones y pruebas.
- `docs/database/21-recuperacion-y-contingencia.md`: fallos, interrupciones, adopcion incompatible, respaldo/restauracion, hash/huella.
- `docs/database/20-certificacion-integral.md`: certificacion Fase 4, auditoria de versiones, Conciliacion y estrategia de commits.
- `docs/database/18-baseline-arquitectura-y-consolidacion.md`, `19-baseline-validacion-equivalencia.md`: arquitectura y validacion base.
- `docs/database/matriz-pruebas-sql.md`: resultado de las 56 pruebas SQL y benchmarks (no repetidas en Fase 5).
- `docs/database/checklist-autorizacion-despliegue.md`, `riesgos-residuales.md`: autorizacion y riesgos.
- Datos de referencia: 12 tablas / 69 filas, sin PII ni secretos; estado operativo saneado en base nueva.
- `db/baseline/v2.0/README.md`, `manifest.json`, `traceability.csv`: paquete y hashes del baseline.
- `db/migrations/historical/README.md`, `inventario.csv`: inventario de las 101 migraciones historicas.

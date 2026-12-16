# db/migrations - reglas vigentes (post-baseline v2.0 / corte 101)

La aplicacion **no migra sola**. Los scripts se ejecutan a mano, en orden, con respaldo y validacion previa. Esta carpeta contiene solo el mecanismo vigente y las futuras migraciones incrementales.

## Estructura

```text
db/migrations/
  _PLANTILLA.sql.template   plantilla para incrementales 102+
  LEEME.md                  este archivo
  RETIRADOS.md              lista roja historica (script 40 retirado)
  historical/
    001..101_*.sql          migraciones historicas preservadas sin cambios de contenido
    inventario.csv          numero, archivo, bytes, SHA-256, tratamiento
    README.md               reglas e inventario de las 101 historicas
    LEEME.md                guia historica preservada (detalle de scripts 001-101)
```

## Historico vs futuro

- **Historico `001-101`**: solo referencia y trazabilidad. Estan en `db/migrations/historical/`. No se editan ni renombran. No se reejecutan en una base creada por el baseline 101.
- **Futuro `102+`**: archivos en la raiz de `db/migrations/` con nombre `NNN_YYYY-MM-DD_tema.sql`. Deben registrarse en `dbo.SchemaMigrations` con `Kind = 'INCREMENTAL'`, `ScriptName` y `ChecksumSha256` (SHA-256 externo de 64 hex).
- El historico `101` **no se ejecuta en produccion**: usar el ejecutor protegido `db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql` con huella de respaldo y lock comun; luego adopcion `02`.

## Reglas para una migracion incremental 102+

1. Partir de `db/migrations/_PLANTILLA.sql.template`.
2. Declarar objetivo, fecha, autor, version previa requerida y rollback documentado.
3. Calcular `SHA-256` externamente sobre el archivo definitivo y ejecutar con `sqlcmd -b -v ChecksumSha256=<64 hex> -i <archivo>`; el hash no se escribe dentro del propio archivo.
4. Guardas (bajo transaccion y lock):
   - `dbo.SchemaMigrations` debe existir; validar `101` BASELINE/ADOPTION e inicializacion de referencia completa (`51403` si falta).
   - Tomar `sp_getapplock` exclusivo (`@Resource = N'IBR.SchemaMigrations'`) y revalidar bajo lock.
   - Validar `Version`+`Kind`+`ScriptName`+`ChecksumSha256`: misma version con distinto script/checksum se rechaza (`51405`); coincidencia exacta es no-op.
   - Secuencialidad estricta: `MAX(Version)=version anterior`; rechazar saltos/desorden (`51401`).
5. Implementar cambio real y postvalidacion; marcar `@CambioImplementado=1` y `@PostvalidacionImplementada=1` (la plantilla sin implementar lanza `51407`).
6. Rollback documentado solo si no existen versiones posteriores; nunca revertir una version intermedia con otra ya aplicada.
7. No consumir numeracion productiva para pruebas; usar version temporal en base desechable.
8. Guardar UTF-8 con BOM; `sp_getapplock` no bloquea escritores de aplicacion: exigir ventana sin escrituras.

## Rutas de aplicacion

- Base nueva: `00_baseline_schema_101.sql` (con `-v BaselineChecksumSha256`) -> `01_datos_referencia.sql` -> incrementales `102+`.
- Base existente: diagnostico con `db/verification/00_version_y_estado.sql`; `db/operaciones/101_..._protegida.sql` en `APLICAR` con huella/hash; `02_registrar_version_101_existente.sql` (con `-v AdoptionChecksumSha256`); luego incrementales `102+`.

Ver guia completa: `docs/database/LEEME.md` y arquitectura: `docs/database/18-baseline-arquitectura-y-consolidacion.md`.


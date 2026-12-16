# db - estrategia de esquema, baseline y migraciones

La aplicacion **no crea ni migra el esquema**. Todo se ejecuta a mano, antes del build que lo necesita, con respaldo y validacion previa. La guia operativa vigente esta en [`docs/database/LEEME.md`](../docs/database/LEEME.md).

## Estructura vigente

```text
db/
  baseline/
    v2.0/                  baseline vigente del corte 101 (MANIFEST, README, trazabilidad)
    v1.0/                  historico bloqueado; no usar como baseline vigente
  migrations/
    _PLANTILLA.sql.template  plantilla para incrementales 102+
    LEEME.md                 reglas del mecanismo
    RETIRADOS.md             lista roja historica
    historical/              migraciones 001-101 preservadas + inventario.csv
  verification/            diagnostico, huella estructural canonica normalizada y comparador
  queries/                 consultas ad-hoc (no son migraciones)
  operaciones/             ejecutor protegido 101 + huella de datos candidatos (no son migraciones)
```

## Regla resumida

- **Base nueva (Ruta A)**: `00_baseline_schema_101.sql` (checksum externo) -> `01_datos_referencia.sql` -> incrementales `102+` (checksum externo).
- **Base existente (Ruta B)**: diagnostico `00_version_y_estado.sql` (READ COMMITTED, solo lectura); `db/operaciones/101_..._protegida.sql` con huella/hash y lock comun; `02_registrar_version_101_existente.sql` (checksum externo) con lock, fingerprint canonico y referencia validada; incrementales.
- **Nunca** ejecutar el baseline ni `01_datos_referencia.sql` sobre una base existente de produccion.
- Historicas `001-101` en `db/migrations/historical/`: inmutables, con hashes en `inventario.csv`; no reejecutar en base creada por baseline. El historico 101 original se conserva; produccion usa el ejecutor protegido.
- Futuras incrementales: plantilla con `sp_getapplock` `IBR.SchemaMigrations`, checksum externo obligatorio, validacion de version/nombre/checksum antes de no-op, secuencia estricta, inicializacion de referencia completa y banderas de implementacion/postvalidacion.
- Tabla tecnica `dbo.SchemaMigrations` extendida (10 columnas, CHECK de checksum y marcador de referencia) para control de versiones e inicializacion; sin nuevas tablas.
- `sp_getapplock` no bloquea escritores de aplicacion: exigir ventana sin escrituras.
- Scripts nuevos con acentos: UTF-8 con BOM; `sqlcmd -b`, variables `-v <Checksum>` y `-f 65001` cuando corresponda.
- Hallazgos y detalle Fase 5: `docs/database/22-auditoria-independiente-y-hardening.md`.
- Release Database v2.0 (Fase 6): `db/release/v2.0/release-manifest.json`, `db/release/v2.0/verify-release-hashes.ps1`, `db/verification/03_diagnostico_productivo.sql` (solo lectura); integracion y secuencia en `docs/database/23-release-integracion-y-preparacion.md`.

## Referencias

- Arquitectura: [`docs/database/18-baseline-arquitectura-y-consolidacion.md`](../docs/database/18-baseline-arquitectura-y-consolidacion.md)
- Validacion y equivalencia: [`docs/database/19-baseline-validacion-equivalencia.md`](../docs/database/19-baseline-validacion-equivalencia.md)
- Paquete baseline: [`db/baseline/v2.0/README.md`](baseline/v2.0/README.md)
- Inventario historico: [`db/migrations/historical/README.md`](migrations/historical/README.md)
- Documentacion de auditoria previa: [`docs/database/README.md`](../docs/database/README.md)

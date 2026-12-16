# 18 - Baseline v2.0: arquitectura y consolidacion del corte 101

> **Actualizacion Fase 5 (hardening):** ver `22-auditoria-independiente-y-hardening.md`. Cambios principales: `SchemaMigrations` extendido a 10 columnas (checksum NOT NULL con CHECK hex y marcador `ReferenceDataVersion/InitializedAt/By`); baseline/adopcion/incrementales usan lock comun `IBR.SchemaMigrations` y checksum SHA-256 externo por archivo; `02` valida huella estructural canonica e identidades de referencia; el historico 101 original queda inmutable y produccion usa `db/operaciones/101_..._protegida.sql` + huella de datos; `01` inicializa con lock/marcador y sin estado operativo productivo; la guia vigente es `docs/database/LEEME.md`.

## Objetivo

Definir una linea base reproducible del esquema `ibr_management` al corte de la migracion **101**, separar las migraciones historicas `001-101` de las futuras incrementales `102+`, y disponer de dos rutas controladas:

- **Ruta A**: creacion de una base nueva desde cero.
- **Ruta B**: actualizacion de una base existente sin reejecutar migraciones ya consolidadas.

La aplicacion **no migra ni crea esquema automaticamente**. Todo script se ejecuta de forma manual, con respaldo y validacion previa.

## Estado consolidado al corte 101

Tras la normalizacion definitiva de Fase 2 (script historico `101`), el corte queda compuesto por:

| Componente | Cantidad |
|---|---:|
| Tablas de negocio (operativas) | 70 |
| Tabla tecnica de control `dbo.SchemaMigrations` | 1 |
| Vistas | 1 (`dbo.vw_Solicitudes_Vacaciones_Limpio`) |
| Triggers | 0 |
| Primary Keys | 69 |
| Unique constraints | 4 |
| Foreign Keys | 92 |
| CHECK constraints | 92 |
| DEFAULT constraints | 257 |
| Indices | 219 |
| Periodos temporales | 2 |

La tabla `dbo.SchemaMigrations` es la unica tabla tecnica anadida por el baseline. Registra version, script, tipo (`BASELINE`, `ADOPTION`, `INCREMENTAL`), hash, fecha UTC, usuario y notas. No contiene datos de negocio y no reemplaza los respaldos ni la trazabilidad historica.

## Arquitectura anterior y nueva

### Anterior

- Migraciones `001-101` mezcladas en la raiz de `db/migrations/`, ejecutables manualmente en orden.
- Sin registro de version aplicada en la base.
- Sin distincion mecanica entre base nueva y base existente.
- `db/baseline/v1.0` quedo bloqueado/incompleto y no representaba el corte normalizado.

### Nueva

```text
db/
  baseline/
    v1.0/                         historico bloqueado; no usar como baseline vigente
    v2.0/
      00_baseline_schema_101.sql  DDL consolidado del corte 101 + SchemaMigrations
      01_datos_referencia.sql     datos maestros/configuracion idempotentes
      02_registrar_version_101_existente.sql  adopcion de base existente normalizada
      manifest.json               hashes, conteos y evidencia
      traceability.csv            trazabilidad origen -> destino
      README.md                   guia del paquete
  migrations/
    _PLANTILLA.sql.template       plantilla para incrementales 102+
    LEEME.md                      reglas del mecanismo
    RETIRADOS.md                  lista roja historica
    historical/
      001..101_*.sql              historicas preservadas sin cambios de contenido
      inventario.csv              hashes SHA-256 y tamano de las 101 migraciones
      README.md                   reglas e inventario
      LEEME.md                    guia historica preservada
  verification/
    00_version_y_estado.sql       diagnostico de version/estado/ruta
    01_estructura_canonica.sql    huella estructural normalizada
    compare-structure.ps1         comparacion reproducible entre dos bases
```

## Separacion historico / futuro

- `db/migrations/historical/001..101_*.sql`: **inmutables**. Se conservan integras, con hashes registrados. No se renombran ni se reescriben.
- `db/migrations/102+_*.sql`: futuras migraciones incrementales. Deben usar la plantilla, registrarse en `SchemaMigrations` y declarar la version previa requerida.
- El baseline consolida el **estado final** del corte 101; no requiere reejecutar `001-101` en una base nueva.

## Rutas de aplicacion

### Ruta A - Base nueva

1. Crear una base vacia con la colacion de produccion (`SQL_Latin1_General_CP1_CI_AS`).
2. Ejecutar `db/baseline/v2.0/00_baseline_schema_101.sql`. Verifica que no existan tablas de usuario; crea DDL, vista y `SchemaMigrations(101, BASELINE)`; postvalida 70 tablas + vista.
3. Ejecutar `db/baseline/v2.0/01_datos_referencia.sql`. Solo se permite con `Kind = BASELINE`; inserta datos maestros/configuracion de forma idempotente.
4. Aplicar incrementales `102+` pendientes, si existen.
5. Validar con `db/verification/00_version_y_estado.sql` (ruta esperada `INCREMENTALES_102+`).

### Ruta B - Base existente

1. Ejecutar `db/verification/00_version_y_estado.sql` en la base destino y determinar su version/estado real.
2. Si esta en `101` sin normalizar, respaldar fuera de la base y ejecutar el historico `101` con `@Modo='APLICAR'`, confirmacion, ruta y hash de respaldo verificados, con sync Buk pausado.
3. Ejecutar `db/baseline/v2.0/02_registrar_version_101_existente.sql`. Exige exactamente 70 tablas de negocio normalizadas, ausencia de `LoteOrigen` y residuales, y registra `101, ADOPTION`.
4. Aplicar incrementales `102+` pendientes.
5. Validar con `00_version_y_estado.sql` y comparar estructura contra una base creada por Ruta A.

**Nunca** ejecutar el baseline ni `01_datos_referencia.sql` sobre una base existente de produccion.

## Migraciones incrementales futuras (102+)

Reglas obligatorias:

- Archivo en `db/migrations/NNN_YYYY-MM-DD_tema.sql`, con numeracion siguiente al maximo registrado.
- Cabecera con objetivo, fecha, autor, rollback documentado y version previa requerida.
- Guardas: `SchemaMigrations` debe existir; `sp_getapplock` exclusivo de transaccion; bajo lock, la version no debe estar registrada con contrato distinto (mismo `ScriptName`+`ChecksumSha256` = no-op; distinto = rechazo), inicializacion de referencia 101 completa, `MAX(Version)` exactamente la version anterior y banderas de cambio/postvalidacion implementadas; checksum SHA-256 externo obligatorio. Plantilla endurecida en Fase 5.
- Transaccion unica con `SET XACT_ABORT ON` y rollback en error.
- Postvalidacion del efecto antes de insertar en `SchemaMigrations`.
- Insertar registro `Kind='INCREMENTAL'` con hash SHA-256 del archivo.
- No consumir numeracion productiva para pruebas; usar una version temporal aislada en una base desechable.

## Codificacion y ejecucion SQL

- Los scripts nuevos con caracteres acentuados se guardan como **UTF-8 con BOM**. `sqlcmd` reconoce el BOM y decodifica correctamente; sin BOM el resultado puede quedar mojibake (`PrÃ³ximamente`).
- Ademas, los comandos y scripts de verificacion usan `-f 65001` para forzar UTF-8.
- Ejecutar con `-b` para detener ante errores y revisar el codigo de salida.

## Que no cambia

- Las reglas de negocio, entidades, servicios y UI no se modificaron en esta fase.
- Las migraciones historicas no cambiaron de contenido.
- Los procesos de despliegue no se alteraron; el escaneo de `db/migrations/*.sql` sigue encontrando solo futuras incrementales porque `historical/` es subcarpeta.
- No se ejecuto DDL ni escritura alguna en produccion.
- El rediseño paralelo de Conciliacion Vacacional no fue interferido.

## Referencias

- Validacion y evidencia: `docs/database/19-baseline-validacion-equivalencia.md`.
- Guia operativa: `docs/database/LEEME.md`.
- Paquete baseline: `db/baseline/v2.0/README.md`, `manifest.json`, `traceability.csv`.
- Inventario historico: `db/migrations/historical/README.md`, `inventario.csv`.

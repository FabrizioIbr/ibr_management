# Baseline v2.0 - corte 101

Paquete reproducible del esquema normalizado `ibr_management` al corte de la migracion **101**. No contiene datos transaccionales ni PII; solo DDL consolidado y datos maestros/configuracion estables.

## Archivos

| Archivo | Proposito | Bytes | SHA-256 |
|---|---|---:|---|
| `00_baseline_schema_101.sql` | Crea el esquema 101 desde una base vacia: 70 tablas negocio + `SchemaMigrations(101, BASELINE)` + vista. Guarda contra base no vacia, lock comun, transaccion, checksum externo y postvalidacion. | 192766 | `7ffb07e6d8fd4b69203c421d8af1db16018abb511f92b4114aeca0b41fac87fd` |
| `01_datos_referencia.sql` | Inicializacion segura idempotente (12 tablas, 69 filas): exige `Kind = BASELINE`, lock, valida identidades/natural keys, marca referencia 101, sanea estado operativo (`LastFiredAt`/`LastSyncAt` NULL, automatizaciones y conexion externa deshabilitadas) y rechaza versiones >101. | 56527 | `6d48e7951a139b47462e748fde9f3330677a47deda35eb18c7d79de0b4730f3c` |
| `02_registrar_version_101_existente.sql` | Adopcion segura: lock `IBR.SchemaMigrations`, revalidacion bajo lock, huella estructural canonica frente al Baseline 101, identidades de referencia, rechazo de versiones incompatibles y registro `101, ADOPTION`. | 33911 | `09acc697150daac3541edc85f6181c8b46fbad1864db0639d35c39a560a7e4fd` |
| `manifest.json` | Manifiesto con conteos, hashes, datos de referencia y evidencia de validacion. | - | - |
| `traceability.csv` | Trazabilidad origen -> destino de los componentes del baseline. | - | - |

Los scripts SQL con acentos estan guardados en **UTF-8 con BOM** para que `sqlcmd` los decodifique correctamente. Ejecutar con `sqlcmd -b`; usar `-f 65001` en automatizaciones.

**Checksums externos (Fase 5):**

- `00` requiere `-v BaselineChecksumSha256=<SHA-256 de 64 hex del archivo>`.
- `02` requiere `-v AdoptionChecksumSha256=<SHA-256 de 64 hex del archivo>`.
- Las incrementales requieren `-v ChecksumSha256=<SHA-256 de 64 hex del archivo definitivo>`.
- El hash se calcula externamente sobre el archivo definitivo; no se escribe dentro del propio archivo (sin dependencia circular).

**Normalizacion protegida 101:** el historico original `db/migrations/historical/101_...` permanece inmutable (hash `48aaeff...`). Para produccion usar el ejecutor protegido `db/operaciones/101_2026-12-14_normalizacion_definitiva_fase2_protegida.sql` y la huella `db/operaciones/101_huella_datos_candidatos.sql` (ver `docs/database/22-auditoria-independiente-y-hardening.md`).

## Objetos creados por `00`

| Objeto | Cantidad |
|---|---:|
| Tablas de negocio | 70 |
| Tabla tecnica `dbo.SchemaMigrations` (10 columnas) | 1 |
| Vistas | 1 |
| Triggers | 0 |
| Primary Keys | 69 |
| Unique constraints | 4 |
| Foreign Keys | 92 |
| CHECK constraints | 94 |
| DEFAULT constraints | 257 |
| Indices | 219 |
| Periodos temporales | 2 |

## Datos de referencia (`01`)

`Roles` (3), `Companies` (3), `Portals` (4), `PortalSections` (31), `Vacaciones_Definitions` (7), `MPAV_Config` (1), `Indicadores_PoliticaVencidos` (1), `Indicadores_Objetivos` (1), `IntegrationConnections` (2), `IntegrationEndpoints` (13), `IntegrationFlows` (1), `IntegrationFlowSteps` (2). Total: 12 tablas, 69 filas.

Excluye: `AppUsers` (credenciales/identidades), empleados y datos personales (PII), tablas transaccionales de vacaciones/remuneraciones, tablas de otro consumidor (Ceses/Zoho/PortalExterno), configuracion de correo con secretos, `Log_Impersonation`, `AuditLogs`. En `Integration*` solo se conservan definiciones y referencias a nombres de clave de secreto; no valores secretos.

## Aplicacion

### Ruta A - base nueva

```powershell
$baseHash = (Get-FileHash .\db\baseline\v2.0\00_baseline_schema_101.sql -Algorithm SHA256).Hash.ToLower()
sqlcmd -S localhost -E -C -d master -Q "CREATE DATABASE [<BD>] COLLATE SQL_Latin1_General_CP1_CI_AS;"
sqlcmd -S localhost -E -C -d <BD> -b -v BaselineChecksumSha256=$baseHash -i db/baseline/v2.0/00_baseline_schema_101.sql
sqlcmd -S localhost -E -C -d <BD> -b -i db/baseline/v2.0/01_datos_referencia.sql
```

`01` deja las automatizaciones deshabilitadas (`AutoRunEnabled = 0`) y las conexiones externas deshabilitadas; habilitarlas es un aprovisionamiento explicito posterior.

### Ruta B - base existente normalizada en 101

```powershell
$adoptHash = (Get-FileHash .\db\baseline\v2.0\02_registrar_version_101_existente.sql -Algorithm SHA256).Hash.ToLower()
sqlcmd -S localhost -E -C -d <BD> -b -v AdoptionChecksumSha256=$adoptHash -i db/baseline/v2.0/02_registrar_version_101_existente.sql
```

Si la base esta en 101 sin normalizar, ejecutar el ejecutor protegido `db/operaciones/101_..._protegida.sql` en `APLICAR` (con huella de respaldo y hash SHA-256 64 hex; sync Buk pausado y ventana sin escrituras); luego aplicar `02`.

## Validacion local (resumen)

- Ruta A: `BASELINE 101 OK` + `DATOS DE REFERENCIA 101 OK`.
- Ruta B (copia local pre-limpieza 101 -> historico 101 -> adopcion): reproducible y equivalente.
- Comparacion estructural ruta A (baseline+01) vs ruta B (101 protegida+adopcion): `ESTRUCTURA EQUIVALENTE` (0 diferencias, 1890 lineas comparadas; huella canonica normalizada `c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7`).
- Guardas probadas: base no vacia (`Msg 51300`), datos de referencia fuera de `BASELINE` (`Msg 51311`), adopcion pre-101 (`Msg 51322`), base sin `SchemaMigrations` (`Msg 51900`), version ya registrada (no-op).
- Prueba incremental aislada version temporal `999999`: aplicada, postvalidada e idempotente; base descartable, sin impacto productivo.
- **Fase 4**: 56/56 pruebas SQL omitidas aprobadas en local; fallo simulado de 101 con rollback total y reintento exitoso; fallo/interrupcion incremental sin estado parcial ni version falsa; adopcion incompatible rechazada; restauracion por respaldo verificada. Datos de referencia saneados (contacto empresarial generico) y equivalencia estructural revalidada 0 diferencias. Ver `docs/database/20-certificacion-integral.md` y `21-recuperacion-y-contingencia.md`.
- **Fase 5**: adopcion segura con lock/revalidacion y huella estructural; 101 protegida separada del historico con huella de datos y hash 64 hex; plantilla con checksum externo, secuencia, inicializacion y lock; diagnostico sin READ UNCOMMITTED; pruebas focalizadas de columna/indice/FK faltante, adopcion concurrente, mismo numero, saltos, sin 101, inicializacion incompleta/interrumpida/concurrente y rutas A/B. Ver `docs/database/22-auditoria-independiente-y-hardening.md`.

## Trazabilidad

- Migraciones historicas `001-101`: `db/migrations/historical/` con `inventario.csv` (101 scripts, 934,544 bytes, hashes SHA-256).
- El baseline consolida el estado final normalizado al corte 101; no reejecuta migraciones historicas.
- No se modifico contenido de migraciones historicas ni reglas de negocio.
- No hubo escrituras ni DDL en produccion.

## Referencias

- Arquitectura: `docs/database/18-baseline-arquitectura-y-consolidacion.md`
- Validacion completa: `docs/database/19-baseline-validacion-equivalencia.md`
- Guia operativa: `docs/database/LEEME.md`

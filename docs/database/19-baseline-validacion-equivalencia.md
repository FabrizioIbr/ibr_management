# 19 - Baseline v2.0: validacion de equivalencia

> **Actualizacion Fase 5:** el baseline/adopcion incorporan `SchemaMigrations` extendido (10 columnas, 94 CHECK), checksum externo, lock comun y huella canonica normalizada `c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7`. La reconstruccion local ruta A (baseline+`01`) vs ruta B (pre-101 -> 101 protegida -> adopcion) volvio a dar `ESTRUCTURA EQUIVALENTE` con 1,890 lineas comparadas. Ver `22-auditoria-independiente-y-hardening.md`.

> **Actualizacion Fase 4:** `01_datos_referencia.sql` fue saneado (correo personal de `Companies.Email` reemplazado por `contacto@ibr.com.pe`) y su hash/tamano se actualizaron en `manifest.json`, `traceability.csv` y `README.md`. La ruta A se recreo y la comparacion estructural contra la base normalizada 101 volvio a dar 0 diferencias. Las 56 pruebas SQL omitidas quedaron aprobadas en Fase 4; ver `20-certificacion-integral.md` y `matriz-pruebas-sql.md`.

## Objetivo

Demostrar en entorno local, sin tocar produccion, que:

1. El baseline `v2.0` crea una base equivalente al corte normalizado 101.
2. Una base existente en 101 sigue la ruta B (historico 101 -> adopcion) y converge a la misma estructura que la ruta A.
3. Las guardas impiden usos peligrosos o fuera de orden.
4. Las migraciones historicas permanecen intactas y las futuras incrementales pueden registrarse de forma aislada.

## Entorno y artefactos

| Elemento | Valor |
|---|---|
| Instancia local | `localhost`, autenticacion Windows, SQL Server 17.0.1000.7 |
| Base ruta A | `ibr_baseline_routeA` (creada desde cero) |
| Base ruta B | `ibr_routeB_pre101` (importada desde copia local pre-limpieza de produccion) |
| Base normalizada de referencia | `ibr_management_fase2` (70 tablas + `SchemaMigrations(101, ADOPTION)`) |
| Copia pre-limpieza | `prod_copy.bacpac` local (101 tablas), solo lectura |
| Script de comparacion | `db/verification/compare-structure.ps1` con `01_estructura_canonica.sql` |
| Codificacion corregida | Scripts baseline/verificacion guardados UTF-8 con BOM; `sqlcmd` con `-f 65001` en comparacion |

## Resultados de ejecucion

### 1. Ruta A - base nueva

| Paso | Resultado |
|---|---|
| `00_baseline_schema_101.sql` sobre base vacia | `BASELINE 101 OK: 70 tablas de negocio + vista + SchemaMigrations(101).` |
| `01_datos_referencia.sql` | `DATOS DE REFERENCIA 101 OK.`; 12 tablas maestras/configuracion, 69 filas |
| Conteo de objetos | 70 tablas negocio + 1 tecnica, 1 vista, 0 triggers, 69 PK, 4 UQ, 92 FK, 92 CHECK, 257 DEFAULT, 219 indices, 2 periodos temporales |
| Guarda de BD no vacia | Falla con `Msg 51300` si la base contiene tablas de usuario |
| Guarda de duplicado | No reaplica si `Version = 101` ya esta registrada |
| Guarda de datos de referencia | Falla con `Msg 51311` si `Kind <> 'BASELINE'` |
| Estado final | `RutaRecomendada = INCREMENTALES_102+` |

Datos de referencia insertados: `Roles` 3, `Companies` 3, `Portals` 4, `PortalSections` 31, `Vacaciones_Definitions` 7, `MPAV_Config` 1, `Indicadores_PoliticaVencidos` 1, `Indicadores_Objetivos` 1, `IntegrationConnections` 2, `IntegrationEndpoints` 13, `IntegrationFlows` 1, `IntegrationFlowSteps` 2.

### 2. Equivalencia ruta A vs base normalizada de referencia

```text
ESTRUCTURA EQUIVALENTE: origen=localhost/ibr_baseline_routeA destino=localhost/ibr_management_fase2 (1885 lineas comparadas).
```

**0 diferencias estructurales.** La unica diferencia de datos esperada es el registro de version: `BASELINE` en ruta A y `ADOPTION` en la base normalizada; la comparacion estructural no compara filas de `SchemaMigrations`.

### 3. Ruta B - base existente pre-101

| Paso | Resultado |
|---|---|
| Importacion de `prod_copy.bacpac` a `ibr_routeB_pre101` | OK; 101 tablas de usuario, 101 de negocio, 31 residuales, `LoteOrigenPresente = 1` |
| Diagnostico previo | `RutaRecomendada = EXISTENTE_NO_NORMALIZADA_REVISAR` |
| Adopcion antes de normalizar | Falla correctamente con `Msg 51322` (no hay 70 tablas normalizadas) |
| Historico 101 en `APLICAR` con respaldo/confirmacion locales | `APLICAR OK`; 101 -> 70 tablas, `LoteOrigenPresente = 0`; Ledger 2290 filas/955 empleados/17120.3323; Movimientos 15380 |
| `02_registrar_version_101_existente.sql` | `ADOPCION 101 OK`; `SchemaMigrations(101, ADOPTION)` |
| Diagnostico posterior | 71 tablas usuario, 70 negocio, `VersionMaximaRegistrada = 101`, `KindVersion101 = ADOPTION`, `RutaRecomendada = INCREMENTALES_102+` |
| Reejecucion de `02` | No-op idempotente: `La version 101 ya esta registrada...` |

### 4. Equivalencia ruta A vs ruta B

```text
ESTRUCTURA EQUIVALENTE: origen=localhost/ibr_baseline_routeA destino=localhost/ibr_routeB_pre101 (1885 lineas comparadas).
```

**0 diferencias estructurales.** Ambas rutas convergen al mismo esquema normalizado 101.

### 5. Prueba aislada de migracion incremental futura

Se creo una base desechable `ibr_future_test` desde el baseline y se aplico un script temporal `999_TEST_ONLY_incremental.sql` (version temporal `999999`, no productiva) que:

- Exige `SchemaMigrations` existente y version previa `101`.
- Agrega una columna de prueba y registra `Kind = INCREMENTAL`.
- Postvalida el efecto antes del `COMMIT`.
- Es idempotente al reejecutarse (`La version 999999 ya esta registrada; no se reaplica`).

Resultados:

- Aplicacion: `INCREMENTAL DE PRUEBA 999999 APLICADO`; columna y registro verificados.
- Reejecucion: no-op correcto.
- Sobre base sin `SchemaMigrations`: falla con `Msg 51900`.

La base y el script temporales son descartables y no forman parte del baseline ni consumen numeracion productiva.

### 6. Pruebas automatizadas

| Prueba | Resultado |
|---|---|
| `dotnet build -c Release --no-restore` tras mover migraciones y actualizar rutas de tests | Sin errores |
| `dotnet test -c Release --no-build` (sin variable de integracion SQL) | **1455 superadas, 56 omitidas, 0 errores**, duracion 2m25s |
| Pruebas SQL focalizadas con `IBR_SQLSERVER_TEST_CONNECTION` local (`ibr_management_test`) | **5 superadas, 0 errores**: `VacationDecimalPrecisionSqlServerTests` (2), `VacationConsolidationSqlServerTests` (1), dos pruebas de `IndicatorSnapshotRetryStrategySqlServerTests` filtradas por `Migration_9` |

### 7. Revision de las 56 pruebas omitidas

Las 56 omitidas corresponden a `[SqlServerFact]` que se auto-omiten si `IBR_SQLSERVER_TEST_CONNECTION` no esta definida:

| Archivo | Cantidad | Clasificacion |
|---|---:|---|
| `VacationLedgerV2SqlServerTests.cs` | 17 | Integracion SQL / migraciones historicas 90, 96, 99 |
| `VacationConsolidationRetryStrategyTests.cs` | 14 | Integracion SQL / migracion 91 y persistencia |
| `VacationLedgerPhase6105SqlServerTests.cs` | 7 | Integracion SQL / precision y reglas de ledger |
| `CesesSqlServerIntegrationTests.cs` | 3 | Integracion SQL / atomicidad y reintentos Ceses |
| `CesesFlujoCompletoSqlServerTests.cs` | 3 | Integracion SQL / flujo completo Ceses |
| `VacationDecimalPrecisionSqlServerTests.cs` | 2 | Integracion SQL / migracion 90 |
| `VacationPlanningGateSqlServerTests.cs` | 2 | Integracion SQL / compuerta de planificacion |
| `VacationConsolidationSqlServerTests.cs` | 1 | Integracion SQL / migracion 91 |
| `VacationLedgerSqlServerConcurrencyTests.cs` | 1 | Concurrencia SQL |
| `VacationTeamConcurrencySqlServerTests.cs` | 1 | Concurrencia SQL |
| `VacationTruncasPostingPrecisionSqlServerTests.cs` | 1 | Integracion SQL / precision Truncas |
| `VacationManagementServiceTests.cs` | 1 | Integracion SQL / migracion |
| `VacationManagementPerformanceSqlServerTests.cs` | 1 | Rendimiento SQL (no certificacion funcional) |
| `VacationReadBenchmarkSqlServerTests.cs` | 1 | Benchmark SQL (no certificacion funcional) |
| `VacationWriteBenchmarkSqlServerTests.cs` | 1 | Benchmark SQL (no certificacion funcional) |
| **Total** | **56** | 51 integracion/migracion + 2 concurrencia + 3 rendimiento/benchmark |

Nota de limitacion: un intento de ejecutar conjuntamente todas las pruebas con `IBR_SQLSERVER_TEST_CONNECTION` no completo dentro de 15 minutos por cierre de nodos MSBuild; se ejecuto en cambio el subconjunto focalizado de 5 pruebas SQL indicado arriba, todas correctas. Las 51 restantes de integracion/concurrencia/rendimiento no se ejecutaron en esta validacion local; no son necesarias para la equivalencia estructural del baseline, pero quedan como riesgo residual para certificacion integral con SQL Server.

## Hallazgos y correcciones durante la validacion

- **Encoding**: los scripts UTF-8 sin BOM ejecutados por `sqlcmd` sin `-f 65001` guardaron `Próximamente` como `PrÃ³ximamente` y nombres de portales con mojibake. Se regrabaron `00`, `01`, `02`, scripts de verificacion y plantilla como UTF-8 con BOM; se agrego `-f 65001` en la comparacion. Tras recrear `ibr_baseline_routeA`, la comparacion contra `ibr_management_fase2` dio 0 diferencias.
- **Comparador**: se normalizaron nombres de constraints generados por el sistema y se corrigieron conflictos de opciones `sqlcmd` (`-W`/`-y 0`, `-h -1`/`-y 0`) y error de collation/`QUOTED_IDENTIFIER` en la consulta canonica.
- **Rutas de tests**: se actualizaron las referencias a migraciones historicas movidas a `db/migrations/historical/`; la suite estandar confirma 1455 superadas/56 omitidas/0 errores.

## Veredicto

- Ruta A: **validada**.
- Ruta B: **validada**.
- Equivalencia estructural ruta A vs ruta B vs base normalizada 101: **0 diferencias**.
- Guardas de seguridad de rutas: **validadas**.
- Incremental futura: **compatible y aislada**.
- Migraciones historicas: **101 preservadas con hashes**.
- Produccion: **sin escrituras, sin DDL, sin ejecucion de scripts**.
- Riesgo residual: pruebas SQL de integracion/concurrencia/benchmark no ejecutadas en su totalidad en esta pasada; no afectan la equivalencia estructural local.

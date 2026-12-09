# Herramientas (`tools/`)

Utilidades de operación, diagnóstico y campañas históricas. **No forman parte del runtime de la
aplicación** y no se ejecutan automáticamente.

> **Riesgo:** varias herramientas pueden leer o escribir la base de datos, llamar APIs externas o
> enviar correos. No ejecutarlas sin autorización, credenciales correctas y backup cuando aplique.

## Herramientas mantenidas

| Herramienta | Propósito | Acceso a datos | En solución | Compila | Riesgo de ejecución |
|---|---|---|---|---|---|
| `Ibr.MailTest` | Enviar un correo de prueba con Microsoft Graph. | No | Sí | Sí (2026-12-09) | Envía correo real. |
| `Ibr.ZohoDiscovery` | Descubrimiento de módulos/campos de Zoho CRM (solo lectura). | API externa Zoho | Sí | Sí (2026-12-09) | Llama API externa con OAuth. |
| `Ibr.SqlReadOnlyCheck` | Verificaciones SQL de solo lectura (tablas/columnas). | SQL Server (lectura) | Sí | Sí (2026-12-09) | Abre conexión a BD; no escribe. |
| `Ibr.VacationFractionationSimulation` | Simulación de fraccionamiento. | SQL Server (lectura) + archivos | No | No recompilada en esta fase | Lee BD y escribe CSV/JSON. |
| `Ibr.VacationFractionationAdoption` | Adopción de fraccionamiento (simulación por defecto; `--apply` escribe). | SQL Server (lectura/escritura con `--apply`) | No | No recompilada en esta fase | **Puede escribir** con `--apply`. |
| `Ibr.VacationRegularization` | Regularización controlada de Ledger V2 (dry-run por defecto; `--apply --confirm APPLY`). | SQL Server (lectura/escritura) | No | No recompilada en esta fase | **Puede escribir** con confirmación explícita. |

> Las tres últimas se mantienen fuera de `historico/` porque pueden reutilizarse bajo demanda o
> dependen de funcionalidades vigentes de Ledger V2/fraccionamiento. Su incorporación a la solución
> queda pendiente de decisión para no ralentizar el build ni mezclar con MPAV.

## Herramientas históricas (`tools/historico/`)

| Herramienta | Propósito | Acceso a datos | Estado |
|---|---|---|---|
| `Ibr.OpeningSimulation` | Dry-run de apertura histórica y promoción/rollback controlados. | SQL Server (lectura; staging/apply con parámetros) | Histórico reproducible |
| `Ibr.HistoricalIncorporationRunner` | Incorporación histórica (`simulate`/`apply`) con evidencia. | SQL Server (lectura/escritura con `--mode apply`) | Histórico reproducible |
| `Ibr.Reproject` | Reproyección focalizada de un empleado sobre Ledger. | SQL Server (escritura con guard) | Histórico reproducible |
| `reorganizar.ps1` | Reorganización puntual de assets/portales y limpieza de `.env`. | No | Obsoleto confirmado |

Estas herramientas **no** se incluyen en `Ibr.Management.slnx`. Su código se conserva y compila de
forma individual. Ver [`historico/README.md`](historico/README.md) para el procedimiento de recuperación.

## Scripts sueltos

| Script | Clasificación | Notas |
|---|---|---|
| `reparar-encoding.ps1` | Utilidad mantenida | Repara mojibake en archivos UTF-8. Uso manual. |
| `sqldiag-1433.ps1` | Utilidad bajo demanda | Diagnóstico de bloqueo de conexión SQL (pre-login). Uso manual. |

## Retirado

- `Ibr.RealDataDryRun/`: contenía únicamente `bin/obj` y resultados regenerables (131 archivos), sin
  código fuente ni configuración propia. Se retiró en la Fase 4.

## Compilación

```powershell
dotnet build tools/Ibr.SqlReadOnlyCheck/Ibr.SqlReadOnlyCheck.csproj
dotnet build tools/historico/Ibr.OpeningSimulation/Ibr.OpeningSimulation.csproj
```

No ejecutar los programas como parte de la compilación.

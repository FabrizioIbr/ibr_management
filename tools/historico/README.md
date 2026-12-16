# Herramientas históricas

Proyectos conservados para reproducir campañas de reconstrucción, apertura, incorporación y
reproyección ya ejecutadas. **No son parte del runtime ni de la solución**; no se ejecutan
automáticamente.

| Proyecto | Campaña | Acceso a datos | Nota |
|---|---|---|---|
| `Ibr.OpeningSimulation` | Apertura histórica / dry-run | SQL Server (lectura; staging/apply con parámetros) | Requiere datos de `db/db_queries/` para el escenario B. |
| `Ibr.HistoricalIncorporationRunner` | Incorporación histórica | SQL Server (lectura/escritura con `--mode apply`) | Requiere los Excel de reconstrucción y `db/db_queries/`. |
| `Ibr.Reproject` | Reproyección focalizada | SQL Server (escritura con guard) | Ejecutor temporal por empleado. |
| `reorganizar.ps1` | Reorganización del repositorio | No | Utilidad de una sola ejecución; no volver a ejecutar sin revisar su alcance. |

> **Nota Fase 2 (2026-12-14):** Ibr.OpeningSimulation conserva en Legacy/ las copias de los servicios de apertura, staging y promocion retirados del runtime. Esta herramienta es solo evidencia historica; no debe ejecutarse contra el esquema normalizado (las tablas Temp/Remapeo y LoteOrigen fueron retiradas).

## Recuperación de fuentes y datos

Las fuentes sensibles y evidencias no viven en el repositorio. Están en la custodia local provisional
descrita en `docs/auditoria/02-custodia-evidencias.md` (`../ibr_management_archive/`), con manifiesto
SHA-256 y procedimiento de recuperación.

Para ejecutar una herramienta histórica:

1. Restaurar a las rutas originales los archivos indicados en el manifiesto:
   - `docs/arquitectura/macro_indemnizable.xlsm`
   - `docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx`
   - `db/db_queries/` (6 CSV y escenario B)
2. Verificar los hashes contractuales contra `src/Ibr.Infrastructure/Vacations/VacationOpeningScenarioBImporter.cs`.
3. Compilar el proyecto (`dotnet build`).
4. Ejecutar solo con autorización, credenciales correctas y backup de la BD.
5. No modificar los hashes contractuales ni las rutas originales.

## Compilación

```powershell
dotnet build tools/historico/Ibr.OpeningSimulation/Ibr.OpeningSimulation.csproj
dotnet build tools/historico/Ibr.HistoricalIncorporationRunner/Ibr.HistoricalIncorporationRunner.csproj
dotnet build tools/historico/Ibr.Reproject/Ibr.Reproject.csproj
```

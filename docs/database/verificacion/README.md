# Verificación en la base — paquete de solo lectura

Estos scripts **no modifican nada**. No contienen `INSERT`, `UPDATE`, `DELETE`, `DROP`, `ALTER`,
`CREATE`, `TRUNCATE` ni `MERGE` sobre objetos de usuario (el único SQL dinámico genera `COUNT_BIG(*)`).
Se pueden ejecutar en producción sin ventana de mantenimiento.

## Por qué existe este paquete

La auditoría se hizo **sin acceso a la instancia** (el ejecutor de comandos del entorno falló al
inicializar el proceso). Todo lo que se afirma en `docs/database/` proviene de evidencia estática
verificable: DDL versionado, configuraciones EF, comentarios de código y registros de catálogo. Lo que
**solo el servidor puede responder** quedó marcado `Sin verificar` y se resuelve aquí.

## Orden de ejecución

| # | Archivo | Responde | Tiempo aprox. |
|---|---|---|---|
| 1 | [`00_verificacion_readonly.sql`](00_verificacion_readonly.sql) | Matriz de existencia de los 74 objetos, objetos no inventariados, definición de la vista crítica | < 5 s |
| 2 | [`01_conteo_y_tamano.sql`](01_conteo_y_tamano.sql) | Filas exactas, tamaño en MB, tablas vacías | 10 s – 2 min (según tamaño) |
| 3 | [`02_existencia_objetos.sql`](02_existencia_objetos.sql) | `Positions`, retiradas del script 19, re-adoptadas del 40, staging, respaldos | < 5 s |
| 4 | [`03_objetos_programables.sql`](03_objetos_programables.sql) | Vistas/SP/funciones/triggers externos y sus dependencias | < 5 s |
| 5 | [`04_integridad_referencial.sql`](04_integridad_referencial.sql) | FK deshabilitadas/no confiables, huérfanos, duplicados que los índices únicos deberían impedir | 10 s – 2 min |
| 6 | [`05_columnas_y_deriva.sql`](05_columnas_y_deriva.sql) | Columnas reales vs modelo EF, CHECK reales, defaults UTC vs locales | < 10 s |
| 7 | [`06_uso_indices_y_estadisticas.sql`](06_uso_indices_y_estadisticas.sql) | Uso real de índices, índices faltantes, fragmentación, estadísticas, último backup | 30 s – 3 min |
| 8 | [`07_utilizacion_efectiva.sql`](07_utilizacion_efectiva.sql) | **Fase 2**: MPAV con datos, alertas generadas, `Positions`, rutas de menú, reconciliación inventario↔BD | 10 s – 1 min |

Guardar cada salida en un archivo (`resultado_00.txt`, …) y adjuntarla al informe de la Fase 0.

## Qué consulta cada archivo, en una línea

- **00** — ¿existe cada tabla que el repositorio cree que existe? ¿sobra alguna que no debería estar?
- **01** — ¿cuántas filas tiene cada una? ¿alguna está vacía (requisito de la Fase 4)?
- **02** — ¿existe `Positions`? ¿se aplicó el script 19? ¿y el 40? ¿y el 66?
- **03** — ¿hay SP/vistas/triggers ocultos que dependan de las tablas candidatas a baja?
- **04** — ¿la integridad referencial real coincide con la declarada? ¿hay huérfanos?
- **05** — ¿la forma de `Vacaciones_LedgerFinal` es la variante A o la B? ¿qué columnas derivan?
- **06** — ¿qué índices no se usan, cuáles faltan, y hay backup reciente?

## Cómo leer los resultados

| Señal | Interpretación |
|---|---|
| `EstadoReal = AUSENTE` con `SegunAuditoria = Existe` | Bloqueante: la app fallará en ese punto. Revisar qué script no se aplicó |
| `EstadoReal = PRESENTE` con `SegunAuditoria = NO existe` | El script 19 no se aplicó (o se recreó fuera de la cadena) |
| `Descuadre = 1` en `04` §6 | Falta el índice único filtrado que garantiza la idempotencia |
| `VarianteLedgerFinal = VARIANTE B` en `05` §3 | Se aplicó la rama muerta de la migración 19: hay que reconciliar |
| Índice con `0 lecturas` y `uptime > 7 días` | Candidato real a retiro (nunca con uptime menor) |
| `Veredicto = *** BACKUP ANTIGUO ***` | No iniciar la Fase 4 del plan |

## Reglas de uso

1. **Ejecutar sobre una copia** si la base es grande: `04` y `06` escanean.
2. **No** guardar resultados con datos personales en el repositorio; solo agregados y conteos.
3. **No** convertir ninguna de estas consultas en un script de mantenimiento: son de diagnóstico.
4. Si un archivo devuelve un error de objeto inexistente, **ese error ya es un hallazgo**: anotarlo.

## Trazabilidad con el informe

Cada hallazgo de `docs/database/` cita la consulta que lo confirma:

| Afirmación del informe | Se confirma con |
|---|---|
| Existen 74 tablas + 1 vista | `00` §2, `00` §4 |
| Las 4 tablas del script 19 no existen | `00` §3, `02` §2 |
| El script 40 no se aplicó | `02` §3 |
| `Positions` es incierta (R6) | `02` §1 |
| La vista crítica no está versionada (R4) | `00` §5-6, `03` §5-7 |
| `EmpleadoPeriodos` sin FK y posibles huérfanos (R8) | `04` §3, §4 |
| CHECK declaradas por EF ≠ CHECK reales (R7) | `05` §4 |
| Índices candidatos / faltantes | `06` §1-4 |
| No hay SP ni triggers (o sí, y hay que versionarlos) | `03` §1, §3 |

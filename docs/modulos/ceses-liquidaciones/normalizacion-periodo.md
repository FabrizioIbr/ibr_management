# Normalización del campo Periodo en Ceses y Liquidaciones

## Situación actual

`CesadoProceso.Periodo` es `NVARCHAR(20)` y admite el nuevo formato `MMAAAA` sin cambio de esquema.

Los registros históricos guardan el nombre del mes en mayúsculas (`OCTUBRE`, `NOVIEMBRE`, etc.) porque provienen del Excel original. Ese valor no contiene año y no permite distinguir periodos de distintos años.

## Formato objetivo

- Almacenamiento: `MMAAAA` (seis caracteres, con ceros iniciales).
- Ejemplos: `092026`, `102026`, `012027`.
- Presentación: nombre del mes y año en español (`Septiembre 2026`, `Enero 2027`).
- Nunca se muestra `MMAAAA` al usuario.
- Los registros históricos se siguen leyendo y se presentan como `Mes (sin año)`.

## Regla empresarial

`Periodo` representa el periodo administrativo de gestión del expediente. No es necesariamente el mes de `FechaCese`. Por eso la normalización no debe inferir el año desde `FechaCese` sin evidencia documental o de auditoría.

## Propuesta de normalización (no ejecutar sin aprobación)

1. **Inventario**
   - Listar los valores históricos y su volumen.
   - Identificar los registros cuyo periodo administrativo pueda confirmarse por una fuente autorizada (Excel original, acta, correo o auditoría).

2. **Revisión**
   - Asignar manualmente el año a cada grupo aprobado.
   - Mantener sin cambios los registros sin evidencia de año.

3. **Actualización controlada**
   - Ejecutar por identificadores aprobados, nunca por `UPDATE` masivo basado solo en el nombre del mes.
   - Registrar el cambio en la auditoría funcional del expediente.

4. **Verificación**
   - Contrastar conteos antes y después.
   - Confirmar que filtros, bandejas y reportes muestran el mes y año correctos.

## Consultas de diagnóstico (solo lectura)

```sql
SELECT Periodo, COUNT(*) AS Total,
       MIN(FechaCese) AS PrimeraFechaCese,
       MAX(FechaCese) AS UltimaFechaCese
FROM dbo.CesadoProceso
GROUP BY Periodo
ORDER BY Periodo;
```

Plantilla de actualización controlada, a completar únicamente con los IDs aprobados:

```sql
-- NO EJECUTAR SIN APROBACIÓN
-- UPDATE dbo.CesadoProceso
-- SET Periodo = '102026'
-- WHERE CesadoProcesoID IN (/* IDs aprobados */);
```

## Compatibilidad temporal

- Los nuevos registros se guardan en `MMAAAA`.
- Los filtros por periodo buscan el valor `MMAAAA`; los históricos sin año siguen visibles con “Todos los periodos”.
- La lectura y presentación de valores históricos se mantiene mediante la etiqueta “(sin año)”.

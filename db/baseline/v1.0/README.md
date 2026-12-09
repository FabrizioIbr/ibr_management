# Baseline v1.0 — estado: BLOQUEADO

> **No hay baseline SQL generado todavía.** Este directorio contiene únicamente el instrumental de
> extracción de metadatos y la trazabilidad. No usar la base local desactualizada como fuente.
>
> El baseline se generará cuando se disponga de metadatos de **producción** (o del entorno autorizado
> que represente el corte productivo) y se valide en una base aislada en la Fase 5C.

## Fuente de verdad

- Esquema de **producción** (solo metadatos, acceso de solo lectura).
- Contraste con: 92 migraciones, modelo EF, SQL directo, scripts de despliegue y documentación.
- **No** se usa `ibr_management` local (intencionalmente desactualizada).

## Estructura prevista

```
db/baseline/v1.0/
├─ README.md
├─ manifest.json                 estado, corte, hashes e inventario
├─ traceability.csv              matriz migración → objeto → script → motivo
├─ metadata/
│  └─ extract_schema_metadata.sql
└─ sql/                          (pendiente: scripts consolidados por dominio)
   ├─ 10_core_catalogs.sql
   ├─ 20_identity_portals.sql
   ├─ 30_employees_sync.sql
   ├─ 40_vacations_ledger.sql
   ├─ 50_planning_mpav.sql
   ├─ 60_fractionation_consolidation.sql
   ├─ 70_integrations_automation.sql
   ├─ 80_indicators_alerts.sql
   ├─ 90_ceses_external_portal.sql
   └─ 95_views.sql
```

Los nombres de `sql/` son un **plan**, no archivos generados. La asignación definitiva depende de las
dependencias reales observadas en producción.

## Extracción de metadatos

1. Ejecutar `metadata/extract_schema_metadata.sql` contra producción con un login de solo lectura:
   ```powershell
   sqlcmd -S <servidor> -d <base> -E -C -b -i metadata\extract_schema_metadata.sql -o metadata_produccion.txt
   ```
2. Entregar `metadata_produccion.txt` al responsable técnico. **No** incluye datos de negocio.
3. No adjuntar credenciales ni cadenas de conexión.

## Criterios para generar el baseline (Fase 5C)

- Metadatos de producción disponibles y autorizados.
- Inventario de objetos contrastado con EF, SQL directo y documentos.
- Divergencias pendientes resueltas o registradas.
- Scripts por dominio generados en estado final (sin transformaciones intermedias).
- Validación de equivalencia en base aislada (esquema, tipos, nulabilidad, PK/FK/UQ, índices, CHECK,
  vistas, defaults).
- Aprobación explícita del corte productivo y del momento respecto a MPAV.

## Datos de referencia

`01_datos_referencia.sql` se redactará aparte, solo con catálogos estables y valores autorizados. No se
exportarán empleados, movimientos, credenciales ni configuración de producción.

## MPAV

No se incorporan al baseline cambios de MPAV que no formen parte del corte productivo. Se registran como
migraciones posteriores o pendientes.

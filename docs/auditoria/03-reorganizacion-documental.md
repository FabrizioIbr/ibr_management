# Fase 3 — Limpieza física y reorganización documental

> **Estado:** ejecutada. Solo documentación y archivos generados. No se modificó `src/`, MPAV,
> Ledger V2, migraciones, base de datos ni historial Git. No se hizo commit ni push. No se usó `git add`.
> Los cambios staged de la Fase 1B se conservan intactos.
>
> **Fecha:** 2026-12-09

---

## 1. Árbol anterior y resultante

### Antes (docs/)

```
docs/
├─ administracion/ (9)
├─ arquitectura/ (+ ledger-vacacional/ 5)
├─ auditoria/ (4 informes de fases)
├─ ceses-liquidaciones/ (17)
├─ database/ (14 + verificacion/ 9)
├─ decisiones/ (6)
├─ indicadores/ (2)
├─ presentacion/ (1)
├─ vacaciones/ (6)
└─ (raíz) auditoria-estructura.md, convenciones.md, despliegue.md, deuda.md,
          diccionario-datos.md, estructura.md, portales.md, ui-standards.md
```

### Después (docs/)

```
docs/
├─ README.md                     índice central y fuentes oficiales
├─ arquitectura/                 C4, especificación Ledger, presentacion/
├─ modulos/
│  ├─ vacaciones/                3
│  ├─ ceses-liquidaciones/       2
│  ├─ administracion/            6
│  └─ indicadores/               2
├─ integraciones/                3
├─ database/                     auditoría y diccionario oficial
├─ estandares/                   convenciones, ui-standards, estructura
├─ operaciones/                  despliegue, portales, deuda
├─ decisiones/                   6 ADR
├─ auditoria/                    auditorías de fases
├─ historico/                    auditoria-estructura, diccionario, ledger-vacacional,
│                                ceses-liquidaciones y vacaciones cerradas
└─ ui-standards.md               redirección (compatibilidad de referencia en código)
```

---

## 2. Archivos eliminados y justificación

| Grupo | Cantidad | Justificación |
|---|---:|---|
| Directorios `bin/` y `obj/` en `db/db_queries/` | 8 dirs / 140 archivos | Binarios regenerables por build; excluidos del archivo de Fase 2 |
| Logs temporales en `db/db_queries/` (`.runtime-tmp/`, `temp/`) | 33 archivos | Ruido de ejecución; no son evidencia única |
| **Total eliminado** | **173 archivos** | Reducción ≈40,57 MB |

**No se eliminaron** (condiciones no cumplidas):

- `artifacts/fraccionamiento/test.txt`: **no está vacío** (19 bytes) → se conserva.
- `tools/Ibr.RealDataDryRun/`: **no está vacío** (131 archivos generados, 41 dirs) y no tiene
  referencias, pero no cumple la condición de "continúa vacío" → se conserva y queda pendiente de validación.
- `artifacts/fraccionamiento` y `artifacts/fraccionamiento-v2`: la única copia es la custodia local
  provisional (sin respaldo independiente adicional) → se conservan; retiro pendiente.
- Fuentes originales, evidencias definitivas y archivos indeterminados: intactos.

---

## 3. Documentos reorganizados (48 movimientos)

| Destino | Documentos |
|---|---:|
| `docs/estandares/` | 3 |
| `docs/operaciones/` | 3 |
| `docs/historico/` (raíz + ledger + ceses + vacaciones) | 25 |
| `docs/modulos/vacaciones/` | 3 |
| `docs/modulos/ceses-liquidaciones/` | 2 |
| `docs/modulos/administracion/` | 6 |
| `docs/modulos/indicadores/` | 2 |
| `docs/integraciones/` | 3 |
| `docs/arquitectura/presentacion/` | 1 |

Los movimientos se hicieron con `Move-Item` (preserva bytes). Documentos con enlaces o notas
actualizadas: 21 por reemplazo de rutas y 4 por recálculo de enlaces relativos.
`docs/estandares/ui-standards.md` conserva exactamente el contenido previo (hash idéntico a `HEAD`).

Nuevos documentos de gobierno:

- `docs/README.md` (índice central).
- `docs/historico/README.md` (clasificación y regla de conservación).
- `docs/ui-standards.md` (redirección al documento oficial, por referencias en comentarios de código).

---

## 4. Referencias actualizadas

Se actualizaron rutas en: `AGENTS.md`, `CLAUDE.md`, `OPEN.md`, `README.md`,
`.github/copilot-instructions.md`, `docs/README.md` y documentos enlazados.

- Recalculadas las rutas relativas para no romper enlaces tras el cambio de profundidad.
- `OPEN.md` enlaza ahora al índice central.
- `README.md` actualiza el árbol de `docs/`, la tabla de documentación y la fuente oficial del diccionario.
- `docs/database/README.md`: cifras actualizadas a **92 migraciones existentes** y **22 consultas**,
  con nota explícita de que el **estado de aplicación no se verificó**.
- `docs/arquitectura/README.md` y `docs/estandares/estructura.md`: referencias a `sql/` corregidas a
  `db/migrations/`.
- Referencias a `sql/` restantes solo en auditorías históricas, que se conservan fieles a su fecha.

---

## 5. Documentos oficiales y supersedidos

| Tema | Fuente oficial | Supersedido / histórico |
|---|---|---|
| Arquitectura | `docs/arquitectura/README.md` | — |
| Diccionario de datos | `docs/database/02-diccionario-datos.md` | `docs/historico/diccionario-datos.md` |
| Convenciones | `docs/estandares/convenciones.md` | — |
| UI/UX | `docs/estandares/ui-standards.md` | redirección en `docs/ui-standards.md` |
| Estructura | `docs/estandares/estructura.md` | — |
| Portales | `docs/operaciones/portales.md` | — |
| Despliegue | `docs/operaciones/despliegue.md` | — |
| Base de datos | `docs/database/README.md` | — |
| Módulos | `docs/modulos/{vacaciones,ceses-liquidaciones,administracion,indicadores}/` | fases cerradas en `docs/historico/` |
| Integraciones | `docs/integraciones/` | — |
| Decisiones | `docs/decisiones/` | — |
| Auditoría | `docs/auditoria/` | — |
| Histórico | `docs/historico/` | — |

---

## 6. Validaciones realizadas

| Validación | Resultado |
|---|---|
| Enlaces Markdown locales (raíz + docs) | **0 roto** |
| Documento oficial UI idéntico al previo | **Sí** (hash igual a `HEAD`) |
| Hashes contractuales | **Sin cambios** (macro, acumuladas y CSV contractuales verificados) |
| Archivos sensibles físicos | Presentes (`data_cese.xlsx`, `data_master.xlsx`, macro, acumuladas) |
| Exclusión de sensibles | Correcta (`git check-ignore` resuelve las reglas) |
| Cambios staged de Fase 1B | Intactos (`D ` de `data_cese.xlsx` y `data_master.xlsx`) |
| Código fuente / MPAV / Ledger | **No modificados** por esta fase. Los documentos de vacaciones se movieron a `docs/modulos/vacaciones/` sin editar su contenido; no había documentos MPAV modificados en curso. |
| Migraciones / BD | **No modificadas / no ejecutadas** |
| Suite completa | **No ejecutada** (intervención documental y de generados) |

---

## 7. Bloqueos pendientes

1. `src/Ibr.Infrastructure/Maestros/MaestrosCatalogRegistry.cs` referencia `docs/ui-standards.md`.
   No se modificó código; se dejó una **redirección** en esa ruta para no romper la referencia.
2. `tools/historico/reorganizar.ps1` cita rutas antiguas (`docs/ui-standards.md`) y quedó obsoleto. No se
   modificó (fuera del alcance de código); se recomienda archivarlo o actualizarlo en una fase posterior.
3. El **estado real de aplicación** de las 92 migraciones por entorno no se verificó; no se afirma
   que estén aplicadas.
4. `tools/Ibr.RealDataDryRun/` no está vacío (solo generados) y no tiene referencias: requiere decisión
   para retiro.
5. `artifacts/fraccionamiento` (v1) y `-v2` solo tienen la copia local provisional: retiro pendiente de
   respaldo independiente y aprobación.

---

## 8. Métricas antes/después

| Métrica | Antes | Después |
|---|---:|---:|
| Documentos `.md` en `docs/` | 76 | 79 |
| Archivos totales en `docs/` | 93 | 96 |
| Archivos en `db/db_queries/` | 547 | 374 |
| Tamaño de `db/db_queries/` | ≈100,64 MB | ≈60,07 MB |
| Archivos en `artifacts/` | 25 | 25 (sin cambios) |
| Enlaces locales rotos | — | 0 |
| Directorios de primer nivel en `docs/` | 9 + archivos raíz | 9 (sin raíz suelta salvo `README.md` y redirección) |

Métricas de `.md` y totales incluyen los 3 documentos nuevos de gobierno; los movimientos no alteran
el conteo.

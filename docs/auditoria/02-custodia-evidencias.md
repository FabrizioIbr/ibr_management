# Fase 2 — Separación y custodia de evidencias históricas

> **Estado:** copia local realizada a una carpeta hermana con ACL restringida. No se eliminó ni movió
> ningún original del workspace. No se modificó código, MPAV, Ledger V2, migraciones ni historial Git.
> No se ejecutaron operaciones contra bases de datos. No se hizo commit ni push.
>
> **Fecha:** 2026-12-09
> **Base:** `docs/auditoria/inventario-estructural.md`, `01-gobernanza-datos.md`, `01b-desvinculacion-datos.md`.

---

## 1. Resumen ejecutivo

- Se creó el archivo local provisional **`../ibr_management_archive/`** con estructura por año, módulo
  y proceso, separando fuentes originales de evidencias generadas.
- El destino se verificó fuera de Git y de carpetas de sincronización. Su ACL se **endureció** a
  usuario propietario + `SYSTEM` + `Administradores`, deshabilitando herencia.
- Se archivaron **409 archivos (≈67,32 MB)**: fuentes originales, evidencias definitivas, simulaciones
  anteriores y el paquete completo de auditoría.
- Se excluyeron del archivo **173 archivos generados** (140 binarios `bin/obj` y 33 logs), listados
  aparte para trazabilidad. No se eliminó ningún original del workspace.
- Se generó manifiesto con metadatos y SHA-256: **0 discrepancias** en la verificación.
- Se verificaron los **8 hashes contractuales** existentes: todos coinciden. No se modificó ninguno.
- Se documentó el procedimiento de recuperación de rutas originales para ejecutar herramientas históricas.
- **No se inició otra fase.**

---

## 2. Inventario clasificado

### 2.1 Conjuntos y clasificación

| Conjunto | Archivos | Tamaño | Clasificación principal |
|---|---:|---:|---|
| `data_cese.xlsx` | 1 | 69,6 KB | Fuente original (PII) |
| `data_master.xlsx` | 1 | 440,5 KB | Fuente original con PII |
| `macro_indemnizable.xlsm` | 1 | ≈1,9 MB | Fuente original con hash contractual |
| `vacaciones_acumuladas_compensadas.xlsx` | 1 | ≈121 KB | Fuente original con hash contractual |
| 6 CSV contractuales de `db_queries` | 6 | ≈4,5 MB | Fuentes originales con hash contractual |
| `artifacts/` | 25 | ≈3,26 MB | Evidencia generada / simulaciones |
| `db/db_queries/` | 547 | ≈100,64 MB | Paquete de auditoría (mixto) |

> El detalle exacto por archivo, con rutas y hashes, vive **solo** en el manifiesto dentro del archivo
> seguro. Este informe no reproduce rutas con identificadores personales.

### 2.2 Clasificación del contenido archivado (409 archivos)

| Clase | Archivos | Tamaño aprox. |
|---|---:|---:|
| Fuente original | 2 | 0,49 MB |
| Fuente original con hash contractual | 14 | 5,01 MB |
| Evidencia definitiva | 20 | 2,70 MB |
| Simulación anterior | 4 | 0,56 MB |
| Código / script de auditoría | 16 | 0,23 MB |
| Documento de auditoría | 10 | 0,07 MB |
| Resultado / evidencia de auditoría | 342 | 58,26 MB |
| Temporal (`test.txt`) | 1 | 0 B |
| **Total archivado** | **409** | **≈67,32 MB** |

### 2.3 Contenido no archivado (173 archivos)

| Clase | Archivos | Tamaño aprox. | Motivo |
|---|---:|---:|---|
| Binarios generados (`bin/obj`) | 140 | 40,53 MB | Regenerables por build |
| Logs temporales | 33 | 0,04 MB | Ruido de ejecución |

Se registran en `_manifests/2026-12-09_excluded-generated.csv` para trazabilidad. **No** se eliminaron
del workspace.

### 2.4 Evidencias de fraccionamiento e incorporación

| Subconjunto | Archivos | Clasificación |
|---|---:|---|
| `fraccionamiento` (v1) | 3 (incluye `test.txt`) | Simulación anterior + temporal |
| `fraccionamiento-v2` | 2 | Simulación anterior |
| `fraccionamiento-v3` | 2 | Evidencia definitiva |
| `fraccionamiento-adopcion` | 5 | Evidencia definitiva (adopción) |
| `vacation-dry-run-6s7b-20261207` | 5 | Evidencia definitiva (dry-run) |
| `historico_incorporacion` | 8 | Evidencia definitiva (incorporación histórica) |

> Las versiones v1/v2 **no se descartaron**: se conservan archivadas por posible valor histórico. La
> propuesta de retiro del workspace se detalla en §7.

### 2.5 Paquete `db/db_queries`

- 547 archivos totales: 6 en la raíz y 541 anidados.
- 374 archivados: 342 resultados CSV/JSON, 16 archivos de código/script, 10 documentos, 6 fuentes
  contractuales.
- 173 no archivados: binarios de proyectos auxiliares y logs temporales.
- Incluye código y scripts necesarios para reproducir auditorías (`.ps1`, `.csproj`, `.cs`, `.cmd`).

---

## 3. Estructura de archivo creada

```
C:\Users\fabrizio.diaz\Desktop\proyectos\ibr_management_archive\
├─ README.md
├─ 2026\
│  ├─ fuentes-originales\
│  │  ├─ ceses\
│  │  ├─ base-maestra\
│  │  └─ ledger-historico\
│  │     └─ db_queries\        (6 CSV contractuales)
│  └─ evidencias-generadas\
│     ├─ fraccionamiento\
│     │  ├─ v1\  v2\  v3\  adopcion\  dry-run-6s7b-20261207\
│     ├─ incorporacion-historica\
│     └─ auditoria-reconstruccion\
│        └─ db_queries\        (paquete completo, sin binarios/logs)
├─ _manifests\
│  ├─ 2026-12-09_manifest.csv
│  ├─ 2026-12-09_manifest.sha256
│  ├─ 2026-12-09_excluded-generated.csv
│  └─ 2026-12-09_control.sha256
└─ _recovery\
   └─ README.md
```

Separación aplicada: las **fuentes originales** (Excel y 6 CSV) viven en `fuentes-originales/`; las
**evidencias y paquetes de auditoría** en `evidencias-generadas/`. Los 6 CSV se duplican
intencionalmente dentro del paquete de auditoría para que este sea autocontenido y reproducible.

---

## 4. Verificación de seguridad del destino

| Condición | Resultado |
|---|---|
| Fuera de repositorio Git | **Sí**. Ningún ancestro del destino contiene `.git`; `git rev-parse` falla. |
| Fuera de carpeta de sincronización | **Sí**. Sin coincidencia con OneDrive/Dropbox/Google Drive/SharePoint/iCloud/Box/Syncthing/Mega/pCloud/Nextcloud. |
| Ubicación | `C:\Users\fabrizio.diaz\Desktop\proyectos\ibr_management_archive` (hermana del repo). |
| ACL inicial | Heredaba lectura para un grupo de sandbox (`CodexSandboxUsers`). |
| Mitigación | Se creó la carpeta con **herencia deshabilitada** y ACL explícita: usuario propietario, `SYSTEM` y `Administradores` (FullControl). |
| Herencia en subcarpetas | Correcta: heredan la ACL restringida del destino. |
| Almacenamiento en nube/servicio externo | **No se usó**. |

> El destino cumple las condiciones mínimas de acceso restringido y ubicación. No obstante, no cuenta
> aún con cifrado dedicado ni respaldo externo (ver §8).

---

## 5. Resultado de integridad

| Verificación | Resultado |
|---|---|
| Archivos de payload archivados | **409** |
| Tamaño de payload | **≈67,32 MB** |
| Filas en manifiesto | **409** |
| SHA-256 recalculados vs manifiesto | **0 discrepancias** |
| Copias de binarios/logs en el archivo | **0** (excluidas y registradas aparte) |
| Archivos originales del workspace alterados | **0** |
| Hashes contractuales | **8/8 coinciden** |

Hashes contractuales verificados (sin modificarlos):

- `macro_indemnizable.xlsm` — `79A326B8…48C5E5F`
- `vacaciones_acumuladas_compensadas.xlsx` — `661A0202…5F889D`
- 6 CSV de `db/db_queries` — los seis valores fijados en
  `VacationOpeningScenarioBImporter.cs` coinciden.

Nota operativa: 9 archivos del paquete de auditoría superan la ruta máxima clásica (>260 caracteres).
Se copiaron y verificaron usando prefijo extendido `\\?\`; quedaron correctamente hasheados.

---

## 6. Archivos copiados

Se copiaron (sin mover ni eliminar originales):

- 4 Excel: ceses, Base Maestra, macro histórico y acumuladas/compensadas.
- 6 CSV contractuales de `db/db_queries`.
- 25 archivos de `artifacts/` (fraccionamiento v1/v2/v3, adopción, dry-run, incorporación histórica).
- 374 archivos de `db/db_queries/` (resultados, scripts y documentos de auditoría; sin binarios/logs).

Cada archivo quedó registrado en `_manifests/2026-12-09_manifest.csv` con:

`original_path`, `destination_path`, `size_bytes`, `sha256`, `classification`, `purpose`,
`dependencies`, `sensitivity`, `archived_at`, `recovery`.

Además se generó `_manifests/2026-12-09_manifest.sha256` y un manifiesto de control para los documentos
`README.md` y `_recovery/README.md`.

---

## 7. Candidatos a retiro del workspace (propuesta, no ejecutada)

> Ninguna acción de retiro se ejecuta en esta fase. Toda eliminación requiere aprobación y copia
> verificada (ya existe copia local).

| Candidato | Evidencia / justificación | Riesgo |
|---|---|---|
| `artifacts/fraccionamiento` (v1) | Simulación anterior; v3 es la vigente y está archivada | Bajo |
| `artifacts/fraccionamiento-v2` | Simulación anterior; v3 vigente | Bajo |
| `artifacts/fraccionamiento/test.txt` | Archivo vacío temporal (0 bytes) | Nulo |
| `db/db_queries/**/.runtime-tmp`, `temp/`, `*.log` | Logs de ejecución regenerables | Bajo |
| `db/db_queries/**/bin`, `obj` | Binarios de build regenerables (140 archivos) | Bajo |
| Versiones sucesivas de resultados de auditoría (`resultado_corte_*`, `reconstruccion_consolidada_*`, `resultado_actualizado`, `auditoria_reservas*`) | Duplicados/versiones superadas; **conservar en archivo** hasta validar cuál es la definitiva | Medio |
| `artifacts/fraccionamiento-adopcion`, `historico_incorporacion`, `vacation-dry-run-*` | Evidencia definitiva; **no retirar** sin cierre de retención | Alto |
| 4 Excel y 6 CSV fuente | Fuentes originales; **no retirar** hasta autorización formal de custodia | Alto |

**No se propone retirar** ninguna evidencia definitiva ni fuente original en esta fase.

---

## 8. Riesgos y bloqueos pendientes

| ID | Riesgo / bloqueo | Impacto | Mitigación pendiente |
|---|---|---|---|
| C1 | Archivo solo local, sin respaldo externo ni cifrado dedicado | Alto (pérdida/exposición) | Definir respaldo cifrado y ubicación definitiva |
| C2 | Custodio formal no asignado | Medio | Designar responsable y registrar accesos |
| C3 | Nombres de archivo con identificadores personales | Alto | Tratar manifiesto y árbol como sensibles; no compartir |
| C4 | PII permanece en el historial Git de los Excel retirados en Fase 1B | Alto | Decisión de negocio/Legal sobre reescritura |
| C5 | Retención legal sin plazo definido | Medio | Acordar plazos con RRHH/Legal |
| C6 | Versiones de auditoría duplicadas sin criterio de definitiva | Medio | Validar con negocio y documentar cuál es la vigente |
| C7 | Rutas >260 caracteres en herramientas | Bajo | Usar prefijo `\\?\` (documentado en recuperación) |
| C8 | Directorio hermana fuera del control de Git | Bajo | No incluir en repos; respaldar aparte |

---

## 9. Acciones que requieren aprobación

1. **Ubicación definitiva** y política de respaldo/cifrado del archivo.
2. **Custodio formal** y matriz de acceso.
3. **Plazos de retención** por conjunto (fuentes, evidencias, auditoría).
4. **Retiro del workspace** de los candidatos de §7 (especialmente v1/v2 y generados).
5. **Consolidación** de versiones sucesivas de auditoría (definir la definitiva).
6. **Decisión sobre historial Git** por PII de `data_cese.xlsx` y `data_master.xlsx`.
7. **Autorización** para cualquier operación sobre los originales.

---

## Anexo A — Ubicaciones y tamaños

| Ruta | Contenido | Archivos | Tamaño |
|---|---|---:|---:|
| `2026/fuentes-originales/` | 4 Excel + 6 CSV | 10 | ≈3,99 MB |
| `2026/evidencias-generadas/` | artifacts + paquete de auditoría | 399 | ≈63,33 MB |
| `_manifests/` | Manifiestos y control | 4 | ≈0,26 MB |
| `_recovery/` | Procedimiento | 1 | — |
| **Payload total** | | **409** | **≈67,32 MB** |

## Anexo B — Estado del repositorio

- No se ejecutaron comandos Git de escritura en esta fase.
- Se preservan los cambios preexistentes y el estado del índice de la Fase 1B.
- No se hizo commit ni push.
- El archivo vive fuera del repositorio; no aparece en `git status`.

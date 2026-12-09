# Fase 1B — Desvinculación de datos sensibles y pruebas reproducibles

> **Estado:** cambios limitados al alcance autorizado. No se reescribió historial Git. No se
> ejecutaron importaciones, reconstrucciones ni operaciones contra base de datos. No se modificó
> lógica de negocio, MPAV, Ledger V2, migraciones ni hashes contractuales. No se hizo commit ni push.
>
> **Fecha:** 2026-12-09
> **Base:** `docs/auditoria/inventario-estructural.md`, `docs/auditoria/01-gobernanza-datos.md`.

---

## 1. Resumen ejecutivo

- Se retiró **`data_cese.xlsx` del índice Git** con `git rm --cached`, preservando el archivo físico
  y su hash. La regla `/data_cese.xlsx` se mantiene en `.gitignore`. Las protecciones de
  `publish.ps1` y `deploy.ps1` no se tocaron.
- Se inspeccionó **`docs/arquitectura/data_master.xlsx`** sin imprimir registros: contiene datos de
  personal (4.271 filas con columnas de documento y nombre). No se expone ningún valor.
- Se sustituyó la prueba que dependía del Excel real por un **fixture completamente sintético generado
  por la propia prueba**, conservando escenarios, validaciones y volumen (>4.000 filas).
- Demostrada la independencia de la prueba, se añadió la ruta exacta a `.gitignore` y se retiró
  **`data_master.xlsx` del índice Git** preservando el archivo físico.
- Las pruebas focalizadas de `ReporteExcelImportServiceTests` pasan: **5/5**.
- Se revisó la publicación: `Ibr.Web.csproj` no incluye `docs/`; `publish.ps1` omite `docs/` y
  bloquea `data_master`/`data_cese`; `deploy.ps1` también los bloquea. No se requirió cambio.
- Se documenta el **plan de custodia externa** para las seis evidencias/datos históricos. No se movió
  ni copió nada.

---

## 2. Archivos modificados

| Archivo | Cambio |
|---|---|
| `.gitignore` | Añadida regla explícita `/docs/arquitectura/data_master.xlsx`. Se conservan las reglas de Fase 1. |
| `tests/Ibr.Tests/ReporteExcelImportServiceTests.cs` | Fixture sintético; prueba de volumen sin Excel real; datos del test saneados. |
| `data_cese.xlsx` | **Retirado del índice** (`git rm --cached`); archivo físico intacto. |
| `docs/arquitectura/data_master.xlsx` | **Retirado del índice** (`git rm --cached`); archivo físico intacto. |
| `docs/auditoria/01b-desvinculacion-datos.md` | Este informe. |

No se modificaron `scripts/publish.ps1`, `scripts/deploy.ps1`, `src/`, migraciones ni configuración.
Los cambios preexistentes del usuario (MPAV/planificación/fraccionamiento) se preservaron sin tocar.

---

## 3. `data_cese.xlsx` — retiro del índice

| Control | Resultado |
|---|---|
| Existencia local previa | Sí |
| Tamaño | 69.583 bytes |
| SHA-256 | `6C5F92A5C8BC9E2C17DDEB1C5CFA3D03C9D930ACDC1571CD1F11B6FFE5A42F74` |
| Acción | `git rm --cached data_cese.xlsx` |
| Archivo físico posterior | Presente, mismo tamaño y mismo hash |
| `.gitignore` | Regla explícita `/data_cese.xlsx` vigente |
| `publish.ps1` / `deploy.ps1` | Sin cambios; siguen bloqueando `data_cese` |
| Historial Git | **No reescrito** (sigue en commits anteriores) |

El archivo ya no forma parte del árbol versionado, pero permanece disponible localmente. Las reglas de
exclusión ahora son portables (`.gitignore`), no solo locales (`.git/info/exclude`).

---

## 4. `data_master.xlsx` — inspección y desvinculación de pruebas

### 4.1 Inspección estructural (sin exponer datos)

Se inspeccionó localmente la estructura del libro (hoja, cabeceras, dimensiones y patrones) **sin
imprimir registros ni valores identificables**:

| Métrica | Resultado |
|---|---|
| Hojas | 1 |
| Filas de datos | 4.271 |
| Columnas | 22 |
| Columnas de identificación | Documento y nombre presentes |
| Valores con patrón de documento (8 dígitos) | ≈4.067 |
| Tamaño | 440.461 bytes |
| SHA-256 | `B756AFCD3A9FB97FD5B4B2E1E3E847FCF542DB782566D662E4120A8AF1C45E5D` |
| Conclusión | **Contiene datos personales**. No debe tratarse como fixture de pruebas. |

### 4.2 Prueba afectada

`ReporteExcelImportServiceTests.Real_repository_workbook_loads_into_c1` resolvía el Excel real desde el
árbol del repositorio (subiendo niveles desde `AppContext.BaseDirectory`). Era la única dependencia
automatizada de `data_master.xlsx`.

### 4.3 Sustitución por fixture sintético

Se reemplazó por `Large_synthetic_workbook_loads_into_c1`, que **genera su propio libro** con ClosedXML
en un directorio temporal y configúrala ruta explícitamente:

- 4.200 filas sintéticas (documentos `70000001+`, nombres `Sintetico NNNNN`).
- Alternancia de bolsas `Legales` / `Legales vencidas` (conserva la validación de diversidad).
- Mismo nombre de archivo (`data_master.xlsx`) para preservar la validación de `result.Archivo`.
- Se mantiene la aserción de volumen (`4.200` filas) y de bolsas.
- No se lee ningún archivo del repositorio.

Además se **sanearon** los datos del fixture pequeño y del seed de la prueba: los nombres y documentos
plausibles se sustituyeron por valores claramente sintéticos, preservando el escenario de DNI con cero
a la izquierda y la normalización (`07000001` → `7000001`). No se repiten aquí los valores retirados.

### 4.4 Demostración de independencia

- La prueba ya no usa `AppContext.BaseDirectory` ni resuelve el Excel del repositorio.
- Solo referencia `data_master.xlsx` como **nombre** del archivo temporal.
- Pruebas focalizadas ejecutadas con el archivo real aún presente: **5/5 correctas**.
  La independencia es estructural (ruta temporal configurada), no dependiente de la presencia del real.
- `ImpersonationWriteFunctionalTests` también construye el servicio, pero su caso de denegación ejecuta
  el guard de escritura **antes** de resolver la ruta del Excel, por lo que tampoco depende del archivo real.

### 4.5 Publicación

| Referencia | Comportamiento | Acción |
|---|---|---|
| `src/Ibr.Web/Ibr.Web.csproj` | No incluye `docs/` | Sin cambio |
| `scripts/publish.ps1` | Omite `\docs\` y bloquea `data_master`/`data_cese` | Sin cambio |
| `scripts/deploy.ps1` | Bloquea `data_master`/`data_cese` en el ZIP | Sin cambio |

No se añadió ni se requiere inclusión del archivo real en la publicación.

### 4.6 Retiro del índice

| Control | Resultado |
|---|---|
| Precondición | Prueba independiente del archivo real demostrada |
| `.gitignore` | Regla explícita `/docs/arquitectura/data_master.xlsx` añadida |
| Acción | `git rm --cached docs/arquitectura/data_master.xlsx` |
| Archivo físico posterior | Presente, mismo tamaño y hash |
| Historial Git | **No reescrito** |

> Si en el futuro se rehabilita manualmente la importación C1, el Excel debe aprovisionarse desde
> custodia externa. El código no se modificó (`DefaultRelativePath` se conserva).

---

## 5. Evidencias históricas — plan de custodia externa

No se movió, copió ni eliminó ningún archivo. Se propone la siguiente estructura y procedimiento.

### 5.1 Inventario a custodiar

| Conjunto | Ruta | Tamaño | Sensibilidad | Hash contractual |
|---|---|---|---|---|
| Excel operativo de ceses | `data_cese.xlsx` | 69.583 B | Alta (PII) | `6C5F92A5…5A42F74` (calculado) |
| Excel maestro Base Maestra | `docs/arquitectura/data_master.xlsx` | 440.461 B | Alta (PII) | `B756AFCD…C45E5D` (calculado) |
| Macro histórico | `docs/arquitectura/macro_indemnizable.xlsm` | — | Alta (nómina) | `79A326B8…48C5E5F` (contractual, verificado) |
| Acumuladas/compensadas | `docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx` | — | Alta | `661A0202…5F889D` (contractual, verificado) |
| Paquete de auditoría | `db/db_queries/` | 547 archivos, ≈100,64 MB | Alta | 6 CSV contractuales verificados (§5.4) |
| Evidencia de herramientas | `artifacts/` | 25 archivos, ≈3,26 MB | Alta | Sin hash contractual; manifest a generar |

Los ocho hashes contractuales existentes fueron verificados y **coinciden** con los archivos locales
(macro, acumuladas y los seis CSV). No se modificó ningún hash.

### 5.2 Estructura externa propuesta

```
<almacen-seguro>/ibr-evidence/
  README.md                       # responsable, sensibilidad, retención, acceso
  <AAAA>/
    <campana-o-corte>/
      manifest.sha256             # hashes + rutas relativas + tamaños
      notas.md                    # propósito, origen, fecha, autor, condición de retiro
      <conjunto>/
        ...archivos originales sin renombrar...
```

Requisitos: almacenamiento cifrado, control de acceso por rol, registro de accesos, copia inmutable
(*write-once*) cuando el proveedor lo permita. **No** usar el repositorio Git como custodia.

### 5.3 Manifiesto SHA-256

- Generar en el origen un `manifest.sha256` ordenado con el formato:
  `<sha256>  <tamano>  <ruta-relativa>`.
- Incluir todos los archivos del conjunto, excluyendo logs temporales y cachés.
- Para `db/db_queries/`, registrar además los 6 hashes contractuales como referencia fija.
- Firmar el manifiesto (hash del manifiesto) y guardarlo junto al conjunto.
- Mantener los nombres originales; no renombrar archivos fuente.

### 5.4 Procedimiento de copia y verificación

1. Congelar el conjunto (ningún proceso debe escribir durante la copia).
2. Generar el manifiesto en origen.
3. Copiar a la custodia (herramienta de copia con verificación, p. ej. `robocopy`/`rsync`).
4. Regenerar el manifiesto en destino y **comparar** con el de origen.
5. Verificar explícitamente los hashes contractuales contra los valores fijados en código.
6. Registrar en `notas.md`: custodio, fecha, ubicación, resultado, incidentes.
7. Marcar la copia como verificada y aplicar inmutabilidad/retención.
8. Solo entonces evaluar el retiro local (con aprobación y respaldo verificado).

### 5.5 Condiciones de retiro por conjunto

| Conjunto | Condición de retiro del workspace |
|---|---|
| `data_cese.xlsx` | Sustitución formal del proceso + copia externa verificada + aprobación |
| `data_master.xlsx` | Confirmación de que la importación C1 no se rehabilita + copia verificada |
| `macro_indemnizable.xlsm`, `vacaciones_acumuladas_compensadas.xlsx` | Reconstrucción cerrada + retención de auditoría cumplida |
| `db/db_queries/` | Adopción definitiva de Ledger V2 + auditoría firmada + copia con manifiesto |
| `artifacts/` | Evidencia validada y archivada externamente |

---

## 6. Validación

| Verificación | Resultado | Evidencia |
|---|---|---|
| Diff limitado al alcance | **Sí** | Solo `.gitignore`, prueba, retiro de índice de 2 archivos y este informe |
| Cambios preexistentes preservados | **Sí** | Archivos de MPAV/planificación/fraccionamiento del usuario intactos |
| Archivos sensibles físicamente conservados | **Sí** | Tamaño y SHA-256 idénticos tras `git rm --cached` |
| Reglas de exclusión correctas | **Sí** | `git check-ignore --no-index` resuelve las 5 rutas |
| Pruebas focalizadas | **5/5 correctas** | `ReporteExcelImportServiceTests` |
| Sin nuevas dependencias de datos reales | **Sí** | La prueba usa fixture generado en directorio temporal |
| Sin cambios en MPAV / Ledger V2 | **Sí** | No se tocó su lógica ni archivos |
| Historial Git no reescrito | **Sí** | Solo índice (`--cached`); sin commit |
| Protecciones de publish/deploy | **Sí** | `git diff -- scripts` vacío |

### 6.1 Salida de pruebas

```
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj \
  --filter "FullyQualifiedName~ReporteExcelImportServiceTests" --no-restore

Correctas! - Con error: 0, Superado: 5, Omitido: 0, Total: 5
```

---

## 7. Estado del índice Git

- `git rm --cached` aplicado a `data_cese.xlsx` y `docs/arquitectura/data_master.xlsx`.
- Estado: **`D ` (staged deletion)** para ambos; el archivo físico permanece en el working tree y
  ahora está cubierto por `.gitignore`.
- **No** se hizo commit ni push.
- No se reescribió historial; las versiones anteriores siguen en los commits existentes.
- Los restantes cambios (`M`/`??`) corresponden a trabajo preexistente del usuario y a este informe.

---

## 8. Riesgos pendientes y recomendaciones

| ID | Riesgo | Estado | Recomendación |
|---|---|---|---|
| B1 | PII de `data_cese.xlsx` y `data_master.xlsx` sigue en el **historial** | Pendiente | Decidir con negocio/Legal si se requiere reescritura (fuera de alcance; no ejecutar sin autorización) |
| B2 | Evidencias históricas sin custodia externa verificada | Pendiente | Ejecutar §5 cuando se autorice la ubicación |
| B3 | `ReporteExcelImportService.DefaultRelativePath` aún nombra `data_master.xlsx` | Aceptado | No cambia lógica; documentar aprovisionamiento externo si se rehabilita |
| B4 | `db/db_queries/` (≈100 MB) solo local | Pendiente | Custodia externa + manifiesto |
| B5 | Evidencia en `artifacts/` ignorada por regla de build | Pendiente | Archivar externamente antes de limpiezas |
| B6 | Retención legal de PII sin plazo definido | Pendiente | Definir plazo y responsable con RRHH/Legal |

**No se inició la siguiente fase.**

---

## Anexo A — Hashes verificados

| Archivo | SHA-256 | Resultado |
|---|---|---|
| `macro_indemnizable.xlsm` | `79A326B8F08C92407329D603827EAE380325EF9895B4B801F2DAC5BF248C5E5F` | MATCH |
| `vacaciones_acumuladas_compensadas.xlsx` | `661A0202DA03BE68FD883788249CD7B8FCD796A5CF0355ABB72814148F5F889D` | MATCH |
| `empleados.csv` | `420B626414A2EDE34EF336448D9F2839DF37FD862CD114FC954DE347565974F5` | MATCH |
| `empleados_primer_periodo.csv` | `ED09945592A1BF53561831F4E66DC6E5C0FF82ADB5ADAD0F3B9700994144E056` | MATCH |
| `ledger_final_completo.csv` | `6A89D6AA5FB49641C6101666E31F352D307F02CEC0B0577E25F308847AA0EC5D` | MATCH |
| `reservas_aprobadas.csv` | `89158946A90F33DD343CC0FB61CEB2D1C0459E4D37BF5308FEAFEAF71175926A` | MATCH |
| `solicitudes.csv` | `E3CB81C3BC01DC4F6B88EB71E9A2444795C4761F9CA5BD6DFC0C2EF8C2517ADA` | MATCH |
| `truncas.csv` | `B13C1C9D9F0660BE18E7524D0FFC50B26CC16E4C24D50567142E2C002FED701A` | MATCH |

## Anexo B — Ajustes de saneamiento del fixture

- Nombres y documentos plausibles reemplazados por valores sintéticos (`Sintetico NNNNN`,
  documentos `07000001`/`07000002`/`07999999`).
- Se conserva el escenario de DNI con cero a la izquierda y la resolución al empleado activo.
- El fixture grande se genera en memoria/disco temporal; no se versiona ningún binario.

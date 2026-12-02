# Validación funcional Fase 3.1 — BUK, Zoho y Ceses

Fecha: 2026-11-30
Alcance: diagnóstico de solo lectura, verificación de idempotencia, revisión de migración 75 y contratos para el portal interno.
Estado: **validación real ejecutada sobre 5 documentos autorizados; pendiente confirmación administrativa de la ausencia o devolución física.**

> No se modificaron vacaciones, no se eliminaron expedientes, no se crearon tablas, no se escribió en BUK/Zoho, no se ejecutaron migraciones, no se activaron schedulers y no se hizo commit ni despliegue.

## 1. Procedimiento de validación

### 1.1 Precondiciones

- Documento o `CesadoProcesoID` autorizado explícitamente por el administrador.
- Conexión BUK habilitada en `IntegrationConnections` (`Provider = Buk`, `IsEnabled = 1`). Si hay una sola, no es necesario enviar `connectionId`.
- Credenciales Zoho CRM configuradas (OAuth refresh token). El lector usa Search API; no usa COQL.
- Ejecutar una sola consulta por documento. No recorrer listas de extintos ni hacer consultas masivas.

### 1.2 Endpoints de diagnóstico (solo lectura)

| Método | Ruta | Uso |
|---|---|---|
| GET | `/api/ceses/diagnostico/documento?documento={DNI}&connectionId={opcional}` | Diagnóstico por documento, incluso sin expediente local |
| GET | `/api/ceses/diagnostico/expediente/{cesadoProcesoId}?connectionId={opcional}` | Diagnóstico de un expediente concreto |

Ambos usan la política `PortalPolicies.RemuneracionesRead`. No llaman al guard de escritura, no ejecutan sincronizaciones y no hacen `SaveChanges`.

### 1.3 Secuencia recomendada

1. Consultar por `CesadoProcesoID` cuando el expediente ya existe. Si solo se conoce el DNI, usar el endpoint por documento.
2. Revisar `empleado`, `buk`, `kardexZoho`, `solicitudesZoho` y `expedientes[].relacionIdentificada`.
3. Revisar `expedientes[].verificacion` (estado live propuesto), `discrepancias`, `solicitudesDescartadas` y `asociacionesAmbiguas`.
4. Revisar `expedientes[].liberacion` y sus `pendientes`.
5. Contrastar `tieneActivoEmpresa` declarado contra la evidencia Zoho. Recordar: el Excel es declarativo, no verificable.
6. Registrar la respuesta como evidencia de la validación. No modificar el expediente desde este flujo.

### 1.4 Interpretación mínima

- Kardex inexistente, vacío o error de Zoho **no** equivale a ausencia de activos.
- `SIN CONTABILIZAR` se trata como huérfana provisional y no bloquea.
- Una solicitud finalizada no libera por sí sola si quedan activos o solicitudes abiertas.
- La liberación nunca se propone si hay activos asignados, temporales, desconocidos o discrepancias pendientes.
- La ausencia de solicitudes no demuestra ausencia de activos.

## 2. Resultados reales obtenidos

### 2.1 Base de datos (agregados, sin consultar empleados individuales)

| Indicador | Valor |
|---|---:|
| Expedientes en `CesadoProceso` | 325 |
| Con `SeguimientoActivo = 1` | 325 |
| Con `TieneActivoEmpresa = 1` (declarado) | 179 |
| Con `EstadoVerificacionActivos = 'Sin verificar'` | 325 |
| Registros en `EmpleadoPeriodos` | 0 |
| Huérfanos en `EmpleadoPeriodos.CompanyID` | 0 |

Conclusión: los 325 expedientes siguen siendo información declarada. Ninguno tiene verificación de activos persistida. No se actualizó ni eliminó ninguno.

### 2.2 Validación sintética en entorno aislado (SQLite en memoria)

Se ejecutaron 27 pruebas de Ceses, todas correctas. Los cinco escenarios quedaron cubiertos con fixtures controlados:

| Escenario | Resultado sintético |
|---|---|
| 1. Cesado con activos asignados | `Con activos`; con solicitud pendiente de devolución pasa a `En devolución` |
| 2. Declaración incorrecta del Excel | Discrepancia explícita en ambos sentidos: declara activos y Zoho desasigna; declara sin activos y Zoho asigna |
| 3. Devolución finalizada | `Sin activos confirmados`; liberación proponible si no hay pendientes |
| 4. Múltiples activos y solicitudes | 2 equipos, 1 pendiente, 2 solicitudes relevantes; la solicitud pendiente queda en `pendientes` |
| 5. Reingreso | 2 expedientes para el mismo documento; asociaciones ambiguas reportadas; relación BUK se intenta casar por fecha de ingreso/cese |

Pruebas nuevas relevantes:

- `Diagnostico_de_expediente_es_solo_lectura_y_no_persiste`
- `Diagnostico_por_documento_reporta_ambiguedad_por_reingreso`
- `Diagnostico_no_confunde_error_de_zoho_con_ausencia`
- `Diagnostico_marca_discrepancia_cuando_excel_declara_activos_y_zoho_desasigna`
- `Diagnostico_marca_discrepancia_cuando_excel_declara_sin_activos_y_zoho_asigna`
- `Diagnostico_expone_multiples_equipos_y_solicitudes`
- `Solicitudes_sync_es_idempotente_y_no_duplica_eventos`

### 2.3 Validación real con documentos autorizados

Ejecución: 2026-11-30 17:51 UTC, con `ICesesDiagnosticoService.DiagnoseDocumentoAsync` (la misma implementación que usan los endpoints de diagnóstico), `connectionId=1` (`BukPeru`, empresa IBR). No se usó `SaveChanges`, no se sincronizó y no se modificó ningún expediente.

Identificadores enmascarados: `DOC-01` a `DOC-05`; los `CesadoProcesoID` reales quedan en el registro de autorización y no se publican aquí.

| Caso | Declaración Excel | BUK | Relación | Kardex | Equipos A/D | Solicitudes Zoho | Clasificación | CesesEvaluador | Liberación |
|---|---|---|---|---|---|---|---|---|---|
| DOC-01 | Activo=Sí; Liq=Sí; Neto=NULL; Macros=Sí; Pago=2026-11-11; Admin=Liberado | inactivo; cesado; 2026-07-02 → 2026-10-31 | Coincide exactamente | 0 | 0 / 0 | 0 | Sin evidencia suficiente | Sin evidencia | No propuesta; requiere revisión |
| DOC-02 | Activo=Sí; Liq=Sí; Neto=NULL; Macros=Sí; Pago=2026-11-11; Admin=Liberado | inactivo; cesado; 2026-07-06 → 2026-10-31 | Coincide exactamente | 0 | 0 / 0 | 0 | Sin evidencia suficiente | Sin evidencia | No propuesta; requiere revisión |
| DOC-03 | Activo=Sí; Liq=Sí; Neto=NULL; Macros=No; Pago=NULL; Admin=Liberado | inactivo; cesado; 2026-09-21 → 2026-10-20 | Coincide exactamente | 0 | 0 / 0 | 0 | Sin evidencia suficiente | Sin evidencia | No propuesta; requiere revisión |
| DOC-04 | Activo=Sí; Liq=Sí; Neto=NULL; Macros=Sí; Pago=NULL; Admin=Liberado | inactivo; cesado; 2026-09-04 → 2026-11-04 | Coincide exactamente | 0 | 0 / 0 | 0 | Sin evidencia suficiente | Sin evidencia | No propuesta; requiere revisión |
| DOC-05 | Activo=Sí; Liq=No; Neto=NULL; Macros=No; Pago=NULL; Admin=Liberado | inactivo; cesado; 2026-10-05 → 2026-10-05 | Coincide exactamente | 0 | 0 / 0 | 0 | Sin evidencia suficiente | Sin evidencia | No propuesta; requiere revisión |

Notas de la matriz:

- Todos los expedientes tienen `EstadoGeneral = Abierto` y `AdministracionPunto = Liberado`. El estado “Liberado” de Administración está en el campo administrativo, no en el estado general del sistema.
- En todos los casos Zoho respondió sin error de consulta, pero no devolvió cabeceras de Kardex para el documento normalizado; el snapshot local también tiene 0 Kardex. No se interpreta como ausencia de activos.
- No se encontraron solicitudes Zoho ni solicitudes locales; no hay solicitudes descartadas ni asociaciones ambiguas.
- No hay equipos, por lo que no existen fechas de asignación o desasignación que reportar.
- La clasificación operativa es **Sin evidencia suficiente** en los cinco casos; no es “Sin activos confirmados”, “Tuvo activos devueltos” ni “Activos pendientes”.

#### Comparación caso a caso

**Caso 1 (DOC-01)**
- Declaración: activo declarado, liquidación y macros registradas, pago 2026-11-11, liberación administrativa 2026-11-05.
- BUK: vínculo inactivo/cesado, relación 2026-07-02 a 2026-10-31, motivo `terminacion_de_la_obra`; coincide con el expediente.
- Zoho: 0 Kardex, 0 equipos, 0 solicitudes.
- Resultado: `Sin evidencia`; liberación no propuesta porque no hay evidencia suficiente, no porque existan pendientes.
- Comparación: coinciden Administración liberada, liquidación, macros y pago; **no se confirma** la declaración de activos. La ausencia de solicitudes no demuestra ausencia de equipos.

**Caso 2 (DOC-02)**
- Declaración: activo declarado, liquidación y macros registradas, pago 2026-11-11, liberación administrativa 2026-11-05.
- BUK: vínculo inactivo/cesado, relación 2026-07-06 a 2026-10-31, motivo `terminacion_de_la_obra`; coincide con el expediente.
- Zoho: 0 Kardex, 0 equipos, 0 solicitudes.
- Resultado: `Sin evidencia`; liberación no propuesta por falta de evidencia.
- Comparación: coinciden Administración liberada, liquidación, macros y pago; la declaración de activos sigue sin respaldo en Zoho.

**Caso 3 (DOC-03)**
- Declaración: activo declarado, liquidación registrada, macros no registradas, sin fecha de pago, liberación administrativa 2026-10-23.
- BUK: vínculo inactivo/cesado, relación 2026-09-21 a 2026-10-20, motivo `despido`; coincide con el expediente.
- Zoho: 0 Kardex, 0 equipos, 0 solicitudes.
- Resultado: `Sin evidencia`; liberación no propuesta por falta de evidencia.
- Comparación: coincide “Administración liberada” y la ausencia de pago; **diferencia de dato**: el Excel indicaba LBS en 0 y la base local tiene `NetoLbs = NULL` (no 0). Requiere corrección o aclaración de Remuneraciones.

**Caso 4 (DOC-04)**
- Declaración: activo declarado, liquidación y macros registradas, sin fecha de pago, liberación administrativa 2026-11-23.
- BUK: vínculo inactivo/cesado, relación 2026-09-04 a 2026-11-04, motivo `renuncia`; coincide con el expediente.
- Zoho: 0 Kardex, 0 equipos, 0 solicitudes.
- Resultado: `Sin evidencia`; liberación no propuesta por falta de evidencia.
- Comparación: coinciden Administración liberada, liquidación, macros y ausencia de pago; la declaración de activos no tiene evidencia Zoho.

**Caso 5 (DOC-05)**
- Declaración: activo declarado, sin liquidación, sin macros, sin pago, liberación administrativa 2026-10-14.
- BUK: vínculo inactivo/cesado, relación 2026-10-05 a 2026-10-05, motivo `no_se_inicio_relacion_laboral`; coincide con el expediente.
- Zoho: 0 Kardex, 0 equipos, 0 solicitudes.
- Resultado: `Sin evidencia`; liberación no propuesta por falta de evidencia.
- Comparación: coinciden Administración liberada, ausencia de liquidación/macros/pago; la declaración de activos no tiene evidencia Zoho. La relación de un solo día refuerza la necesidad de validación administrativa antes de cualquier cierre.

## 3. Verificación de idempotencia

Entorno: SQLite en memoria, reloj fijo, lector Zoho falso. No se tocó producción.

| Verificación | Resultado |
|---|---|
| Repetir sincronización sin cambios | Correcta: segunda corrida inserta 0 y omite los existentes |
| No duplicar Kardex | Correcta: 1 cabecera tras dos corridas |
| No duplicar equipos | Correcta: 1 detalle por `ZohoDetalleRecordId` |
| No duplicar solicitudes | Correcta: 1 solicitud por `ZohoRecordId`; segunda corrida omite |
| No duplicar eventos | Correcta: el historial de solicitud no repite estado/fecha; el Kardex solo registra cambios reales |
| Registrar cambios reales | Correcta: una reasignación posterior genera nuevo evento y actualiza el detalle |
| Preservar snapshots históricos | Correcta: los eventos históricos se conservan; no se borran registros previos |
| Mantener información ante error parcial | Correcta: un error de Zoho no elimina el Kardex previo y conserva la verificación anterior |

## 4. Discrepancias identificadas

1. **Excel declarativo:** 179 de 325 expedientes declaran activos; no hay evidencia Zoho persistida que lo confirme.
2. **Verificación pendiente:** los 325 expedientes están en `Sin verificar` para activos.
3. **Sin periodos históricos:** `EmpleadoPeriodos` está vacío. Los reingresos detectados por BUK aún no se materializan como periodos cerrados.
4. **FK de `EmpleadoPeriodos.CompanyID`:** la FK `FK_EmpleadoPeriodos_Company` ya existe en la base revisada, creada el 2026-11-30 12:14:51, con `NO ACTION`. El script 75 ahora es idempotente y no requiere ejecución.
5. **Origen de la FK:** no fue ejecutada por esta validación. Se encontró ya presente al revisar el esquema; se documenta el estado real, no se atribuye la ejecución.
6. **Zoho y fechas:** el lector usa `Last_Activity_Time` y `Modified_Time` del detalle; no se confirmó un cursor incremental por `Modified_Time` a nivel de cabecera.
7. **Reingreso:** si BUK devuelve varios vínculos y el expediente no coincide exactamente por ingreso/cese, el diagnóstico lo reporta como ambiguo; no fuerza una asociación.
8. **Cinco casos autorizados:** los 5 declararon `TieneActivoEmpresa = true`, pero Zoho devolvió 0 Kardex y 0 equipos. No se confirma la declaración ni se afirma ausencia: los 5 quedaron en `Sin evidencia`.
9. **Solicitudes:** los 5 casos tuvieron 0 solicitudes Zoho y 0 locales. La ausencia de solicitudes no se usó como prueba de ausencia de activos.
10. **Estado administrativo vs estado del sistema:** en los 5 casos `AdministracionPunto = Liberado`, pero `EstadoGeneral = Abierto`; no hay liberación persistida ni verificación de activos.
11. **NetoLbs del caso 3:** el Excel indicaba LBS en 0 y la base local tiene `NetoLbs = NULL`; se reporta como diferencia de dato, no como ausencia de liquidación.
12. **Tipo de `Liquidacion`:** la columna real es `bit`, no `decimal`; la primera ejecución real falló con `InvalidCastException` y se corrigió el mapeo a `bool?`.
13. **Alcance de la búsqueda Zoho:** se usó igualdad exacta sobre `Name` normalizado. Si Zoho guardara el documento con prefijo o formato distinto, el resultado podría ser un falso negativo; no se amplió a búsquedas difusas ni masivas.

## 5. Errores encontrados durante la validación

| Error | Impacto | Tratamiento |
|---|---|---|
| Duplicación potencial de reglas entre verificador, liberación y diagnóstico | Riesgo de resultados distintos | Se extrajo `CesesEvaluador` y ambos servicios y el diagnóstico usan la misma regla |
| Script 75 sin prevalidación de huérfanos | Podía fallar al agregar la FK con datos inconsistentes | Se agregó conteo de huérfanos y `THROW` antes del `ALTER` |
| Proceso `Ibr.Web` bloqueando `bin` | `dotnet test` no podía copiar `Ibr.Infrastructure.dll`/`Ibr.Api.dll` | Se compiló a `BaseOutputPath` temporal para el subconjunto y se ejecutó la suite completa con `BuildProjectReferences=false` |
| Pruebas de contenido fallan con `BaseOutputPath` temporal | Falsos negativos de Excel/UI por rutas de contenido | Se confirmó que no eran regresiones; la suite completa en la ruta normal pasó |
| Lector Zoho devolvía lista vacía ante HTTP no exitoso | Un error podía parecer ausencia de Kardex | `ZohoKardexReader` ahora lanza excepción en HTTP no exitoso/JSON inválido; sincronización y diagnóstico la reportan como error, no como ausencia |
| `Liquidacion` mapeada como `decimal(18,2)` cuando la columna real es `bit` | La consulta real de expedientes falló con `InvalidCastException` | Se corrigió entidad, configuración y DTOs a `bool?`; se verificó el esquema y la suite completa volvió a pasar |
| Sin documentos autorizados | No se pudieron ejecutar los cinco casos reales | Se recibieron y ejecutaron los cinco documentos autorizados el 2026-11-30 |

## 6. Evaluación de la migración 75

Archivo: `db/migrations/75_2026-11-30_empleado_periodos_company_fk.sql`

| Criterio | Resultado |
|---|---|
| Registros huérfanos | 0 en la base revisada; el script ahora bloquea la creación si aparecen |
| Nulabilidad | `EmpleadoPeriodos.CompanyID` es `NULL`; compatible con periodos históricos sin empresa |
| Tipo de dato | Ambos `CompanyID` son `int` |
| Integridad referencial | `FK_EmpleadoPeriodos_Company` existe y referencia `Companies(CompanyID)` |
| Acción de borrado | `NO ACTION` |
| Compatibilidad con BUK | El alta de reingreso en `BukSyncService` inserta `EmployeePeriod` sin `CompanyID` (NULL), por lo que la FK no bloquea la sincronización |
| Idempotencia | Verifica tabla, columna y FK existente; si ya existe, no hace nada |
| Transacción | `SET XACT_ABORT ON`, `BEGIN TRAN`, `COMMIT`; el `THROW` por huérfanos revierte |
| Lista para ejecución | **Sí, pero ya está aplicada en el entorno revisado.** Reejecutarla es un no-op |

No se ejecutó el script en esta fase.

## 7. Contratos disponibles para el frontend

### 7.1 Endpoints internos

| Funcionalidad | Endpoint | Política | Notas |
|---|---|---|---|
| Dashboard / bandeja | `GET /api/ceses/expedientes?term=&estado=&incluirInactivos=` | Read | Filtra empresa IBR; devuelve resúmenes |
| Diagnóstico global | `GET /api/ceses/expedientes/diagnostico` | Read | Conteos de faltantes y duplicados |
| Detalle de liquidación | `GET /api/ceses/expedientes/{id}` | Read | Incluye activos, historial y solicitudes |
| Registro de expediente | `POST /api/ceses/expedientes` | Write | Requiere guard; valida vínculo activo y duplicados |
| Edición administrativa | `PUT /api/ceses/expedientes/{id}` | Write | Audita cambios |
| Desactivar seguimiento | `POST /api/ceses/expedientes/{id}/desactivar` | Write | No borra |
| Verificación de activos persistente | `POST /api/ceses/expedientes/{id}/verificar-activos` | Write | Sincroniza Zoho y guarda evidencia |
| Evaluar liberación | `POST /api/ceses/expedientes/{id}/evaluar-liberacion` | Read | No confirma |
| Confirmar liberación | `POST /api/ceses/expedientes/{id}/confirmar-liberacion` | Write | Exige fecha oficial explícita |
| Sincronizar Zoho manual | `POST /api/ceses/expedientes/{id}/sincronizar-zoho` | Write | Kardex + solicitudes |
| Buscar empleado local | `GET /api/ceses/empleados?term=` | Read | Hasta 50 resultados |
| Verificación BUK | `GET /api/ceses/buk/vinculos?connectionId=&documento=` | Read | Vínculos activos e históricos |
| Refrescar BUK individual | `POST /api/ceses/buk/refrescar` | Write | Upsert local; no escribe en BUK |
| Diagnóstico por expediente | `GET /api/ceses/diagnostico/expediente/{id}` | Read | Solo lectura, sin persistencia |
| Diagnóstico por documento | `GET /api/ceses/diagnostico/documento?documento=` | Read | Solo lectura, sin persistencia |

### 7.2 DTOs principales

- `CesadoExpedienteResumenDto`: bandeja y dashboard.
- `CesadoExpedienteDetalleDto`: detalle, activos, historial y solicitudes.
- `VerificacionActivosResultDto`: estado, conteos, discrepancias y observaciones.
- `LiberacionEvaluacionDto`: propuesta, pendientes y observaciones.
- `BukVinculoDto`, `BukRefrescoResultDto`: verificación BUK.
- `DiagnosticoCeseDto`: diagnóstico completo.
- `DiagnosticoExpedienteDto`: relación, verificación, liberación, equipos, solicitudes y motivos.
- `DiagnosticoBukItemDto`, `DiagnosticoKardexDto`, `DiagnosticoEquipoDto`, `DiagnosticoSolicitudDto`, `DiagnosticoSolicitudDescartadaDto`.

### 7.3 Servicios reutilizables

- `ICesadoService`: bandeja, detalle, alta, edición, desactivación, diagnóstico global y confirmación.
- `IBukEmployeeIndividualService`: búsqueda local, vínculos y refresco individual.
- `IActivoVerificacionService`: verificación persistente (escritura).
- `ILiberacionService`: evaluación sin escritura.
- `ICesesDiagnosticoService`: diagnóstico de solo lectura (nuevo).
- `IZohoKardexReader`: lectura live de Kardex y solicitudes (sin persistencia).

### 7.4 Mapeo a pantallas

| Pantalla | Contratos |
|---|---|
| Dashboard de ceses | `GET /expedientes` + `GET /expedientes/diagnostico` |
| Bandeja de expedientes | `GET /expedientes` con `term`/`estado` |
| Registro de nuevo expediente | `POST /expedientes`; antes `GET /empleados` y `GET /buk/vinculos` |
| Detalle de liquidación | `GET /expedientes/{id}` |
| Verificación BUK | `GET /buk/vinculos`; refresco explícito con `POST /buk/refrescar` |
| Verificación de activos | Diagnóstico read-only con `GET /diagnostico/expediente/{id}`; persistir solo con `POST /verificar-activos` |
| Timeline de solicitudes | `GET /expedientes/{id}` (`solicitudes` e `historial`) |
| Discrepancias | `GET /diagnostico/expediente/{id}` (`discrepancias`, `asociacionesAmbiguas`) |
| Historial | `GET /expedientes/{id}` (`historial`) |

## 8. Estado y pendientes

1. Confirmado: los cinco casos autorizados ya fueron ejecutados y registrados en la sección 2.3.
2. Confirmar con Administración si los cinco casos tuvieron devolución física o si realmente no tuvieron activos; Zoho no aportó evidencia.
3. Validar un reingreso real contra `EmpleadoPeriodos` (hoy vacío) y decidir si se materializa el periodo al crear el expediente histórico.
4. Revisar los 325 expedientes de forma puntual; no hacer actualización masiva.
5. Definir si `TieneActivoEmpresa` se conservará como dato declarado o se reemplazará por evidencia verificada en la UI.

## 9. Recomendaciones para Fase 4

1. **Portal interno Blazor**: construir dashboard, bandeja, alta, detalle, verificación y timeline reutilizando los endpoints y DTOs anteriores.
2. **Diagnóstico visible**: exponer primero la vista read-only; exigir una acción explícita para persistir la verificación.
3. **Casos reales**: usar los resultados de los cinco casos ya ejecutados; antes de acciones masivas, obtener confirmación administrativa de la existencia o devolución física.
4. **Datos declarados**: mostrar `TieneActivoEmpresa` con etiqueta de “declarado por Remuneraciones” y separar el estado verificado.
5. **Reingreso**: completar `CompanyID` en el `EmployeePeriod` que crea BUK y enlazarlo al expediente cuando corresponda.
6. **Portal externo**: implementar token/OTP con `PortalExternoAcceso` y exponer solo mensajes públicos y timeline seguro.
7. **Zoho incremental**: si se habilita un scope mayor, evaluar `Modified_Time` o COQL; mientras tanto, mantener búsquedas puntuales por documento.
8. **UI de conexión**: incluir selector de conexión BUK cuando exista más de una habilitada.
9. **Auditoría de diagnóstico**: registrar quién consultó un documento autorizado, sin duplicar la lógica de negocio.
10. **Migración 75**: no reejecutar; ya está aplicada. Mantener el script como respaldo idempotente.

## 10. Cierre técnico

- Suite completa: **568 pruebas superadas, 0 fallidas, 0 omitidas**.
- Subconjunto Ceses: **27 pruebas superadas**.
- Builds: `Ibr.Domain`, `Ibr.Application`, `Ibr.Infrastructure`, `Ibr.Api` e `Ibr.Web` correctos, sin advertencias nuevas.
- Nuevos artefactos: `ICesesDiagnosticoService`, `CesesDiagnosticoService`, `CesesEvaluador`, endpoints de diagnóstico y pruebas asociadas.
- Validación real: **5 documentos autorizados**, 5 expedientes leídos, 0 Kardex, 0 equipos, 0 solicitudes, 0 errores de consulta; **0 escrituras**.
- Corrección derivada: `CesadoProceso.Liquidacion` se alineó a la columna real `bit` (`bool?`), incluida su configuración y DTOs.
- Sin cambios en vacaciones, sin eliminación de expedientes, sin nuevas tablas, sin escrituras en BUK/Zoho, sin migraciones ejecutadas, sin schedulers, sin commit ni despliegue.

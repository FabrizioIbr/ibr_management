# Auditoría cuantitativa de trazabilidad — Zoho CRM e Inventory

**Corte de consulta:** 2026-12-02. **Modo:** consultas HTTP GET y SELECT de solo lectura. No se ejecutaron sincronizaciones ni jobs. Los registros con DNI, nombres, IDs y series se mantuvieron en memoria durante el cálculo; este informe contiene solo agregados.

## 1. Resumen ejecutivo

Se consultaron las APIs reales. La enumeración paginada recuperó **24,576 registros CRM** sin IDs repetidos y **5,378 OT** sin IDs repetidos. El alcance de motivos ENTREGA/CAMBIO/RECOJO contiene **3,529 OT**, cuatro más que el corte anterior. Hay DNI utilizable en **2,160/3,529 (61.2%)**.

En CRM hay **10,442 solicitudes de los ocho detalles base con fecha de solicitud desde 2023-01-01**; el corte anterior reportaba 10,438. No aparecieron registros de los dos detalles adicionales consultados (`SOLICITUD DE DESASIGNACION EN SEDE` y `SOLICITUD DE DESASIGNACION TEMPORAL`) en la enumeración actual. Hay **1,035 solicitudes `ASIGNACION EVENTUAL`** en 2025–2026, categoría distinta que requiere decisión empresarial.

La fecha de atención produjo más pares de candidatos mutuamente únicos que fecha estimada o fecha de solicitud. En el filtro de estados potencialmente ejecutables, con dirección inferida y ventana de ±3 días respecto de la atención, se encontraron **1,076 pares mutuamente únicos**. Eso es cobertura candidata; no es precisión verificada ni relación confirmada. Para solicitudes CAMBIO, **263 solicitudes** tuvieron exactamente un candidato de asignación y uno de desasignación dentro de esa ventana, antes de resolver conflictos donde varias solicitudes compiten por una OT.

Una muestra estratificada de **45 OT transferidas con DNI válido** (15 por motivo) encontró series en las 83 líneas observadas; se recuperó Kardex para 37 de 42 DNI distintos y se observó al menos una serie coincidente en 21 de las 45 OT. Esta muestra no se puede extrapolar al universo ni confirma relación solicitud–OT.

La fuente laboral local no permite separar períodos históricos: SQL devolvió **0 filas en `EmpleadoPeriodos`** y 3 expedientes de cese con fechas y vínculo laboral. Ninguno de esos tres muestra una fecha de ingreso actual posterior a su fecha de cese. Esto no prueba que no haya reingresos; prueba que las fuentes locales consultadas no los documentan con cobertura suficiente.

No hay relaciones directas verificadas en esta ejecución. El método C completo sobre todas las OT no se calculó: requiere detalles de miles de OT y lecturas de Kardex asociados. Por tanto, no se debe publicar ningún candidato como vínculo confirmado. Para nuevas operaciones, se recomienda ID CRM obligatorio por OT de alcance y función explícita de movimiento para CAMBIO.

## 2. Consultas ejecutadas y población

### 2.1 Autenticación y protección

- CRM: se cargó `src/Ibr.Web/appsettings.json` y User Secrets mediante `IConfiguration`; el token se obtuvo con el `IZohoAuthService` registrado por `AddZohoInfrastructure`.
- Inventory: se resolvieron de forma independiente `Zoho:Inventory:ClientId`, `ClientSecret`, `RefreshToken` y `OrganizationId` desde `IConfiguration`; la organización respondió HTTP 200. Las credenciales y tokens nunca se escribieron en la salida.
- SQL: cadena cargada desde `IConfiguration`, conexión configurada con `ApplicationIntent=ReadOnly` y solo consultas `SELECT`.
- API: se usó `Authorization: Zoho-oauthtoken`; se paginó con hasta 200 registros por llamada, pausas entre páginas y reintentos para HTTP 429/5xx. No se imprimieron datos personales ni cuerpos de error.

### 2.2 Llamadas y límites del análisis

| Fuente | Consulta ejecutada | Alcance |
|---|---|---|
| CRM metadata | `GET /crm/v8/settings/modules`; `GET /crm/v8/settings/fields?module=SOLICITUD_FINANZAS` | Lista de módulos y metadata/picklists de solicitudes; no muestras de personas. |
| CRM solicitudes | `GET /crm/v8/SOLICITUD_FINANZAS?fields=…&per_page=200&page=N` (continuación con `page_token`) | 24,576 filas; 24,576 IDs distintos; campos de documento, detalle, estado, fechas, lookup Kardex y referencias de ubicación/equipo. |
| Inventory organización | `GET /inventory/v1/organizations` | Confirmación de acceso. |
| Inventory OT | `GET /inventory/v1/transferorders?organization_id=…&per_page=200&page=N` | 5,378 OT; 5,378 IDs distintos. Cabeceras, estados, motivo, área, DNI, fecha, ubicación y descripción. |
| Inventory detalle | `GET /inventory/v1/transferorders/{id}?organization_id=…` | Muestra estratificada de 45 OT transferidas con DNI, 15 por motivo. |
| CRM Kardex | `GET /crm/v8/Sin_t_tulo3/search?criteria=(Name:equals:{DNI})`; luego `GET /crm/v8/Sin_t_tulo3/{id}?fields=id,Name,DETALLE_DE_EQUIPOS` | 42 DNI distintos de la muestra; 37 devolvieron Kardex, 37 detalles de Kardex leídos. |
| SQL laboral | Conteos en `Empleados`, `EmpleadoPeriodos`, `CesadoProceso` y comparación agregada de fechas entre expediente y empleado actual | Sin DNI ni valores de persona en salida. |

No se descargaron todas las líneas de las 3,529 OT de alcance ni todos los Kardex. No se consultó el catálogo completo de artículos; SKU/tipo de equipo no se usó como identidad de activo. No se descargaron ni persistieron importaciones en SQL.

## 3. Solicitudes CRM

### 3.1 Volumen por año y detalle

El filtro base se compone de los ocho detalles empresariales requeridos. Las cifras son por `FECHA_Y_HORA_DE_SOLICITUD`; el total general del módulo incluye todos los tipos y años.

| Detalle CRM exacto | 2023 | 2024 | 2025 | 2026 al corte | Total desde 2023 |
|---|---:|---:|---:|---:|---:|
| `SOLICITUD DE ASIGNACION EN DOMICILIO` | 631 | 929 | 590 | 522 | 2,672 |
| `SOLICITUD DE ASIGNACION EN SEDE` | 1,303 | 997 | 622 | 106 | 3,028 |
| `SOLICITUD DE ASIGNACION TEMPORAL` | 0 | 0 | 1 | 1 | 2 |
| `SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO) EN DOMICILIO` | 368 | 411 | 317 | 309 | 1,405 |
| `SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO) EN SEDE` | 222 | 258 | 302 | 434 | 1,216 |
| `SOLICITUD DE DESASIGNACION EN DOMICILIO` | 568 | 432 | 561 | 494 | 2,055 |
| `SOLICITUD DE DESASIGNACION POR CESE EN DOMICILIO` | 2 | 5 | 0 | 0 | 7 |
| `SOLICITUD DE DESASIGNACION POR CESE EN SEDE` | 19 | 24 | 5 | 9 | 57 |
| **Total base 8** | **3,113** | **3,056** | **2,398** | **1,875** | **10,442** |

`SOLICITUD DE DESASIGNACION EN SEDE` y `SOLICITUD DE DESASIGNACION TEMPORAL` existen como opciones de metadata revisadas anteriormente, pero tuvieron **0 filas** en el universo paginado actual. No deben sumarse al alcance histórico por el solo hecho de estar en el picklist.

Fuera del alcance base, `ASIGNACION EVENTUAL` tuvo **54** filas en 2025 y **981** en 2026 (**1,035** total); no se combinó con asignación temporal. Debe confirmarse con Administración si genera una o más OT y si identifica persona.

### 3.2 Solicitudes por estado

Estados de las 10,442 solicitudes base desde 2023:

| Estado | Total |
|---|---:|
| ATENDIDO | 3,830 |
| ATENDIDO INCONCLUSO | 173 |
| CARGO REGISTRADO | 1,099 |
| DESISTIDO | 905 |
| EN INCIDENCIA | 14 |
| EN PROCESO | 8 |
| ENTREGADO CARGO A FINANZAS | 3,295 |
| ENTREGADO CARGO A TI | 8 |
| PENDIENTE | 11 |
| RECHAZADO | 1,070 |
| SOLICITUD DE CARGO | 29 |
| **Total** | **10,442** |

El grafo de candidatos se evaluó sobre **8,405 solicitudes** con fecha desde 2023 y estado que puede indicar ejecución: ATENDIDO, ATENDIDO INCONCLUSO, ENTREGADO CARGO A TI, REVISADO POR TI, ENTREGADO CARGO A FINANZAS, CARGO REGISTRADO, EN TRASLADO o CARGO EMITIDO. Se excluyeron pendientes, incidencias, rechazadas y desistidas. Se mantuvo `ATENDIDO INCONCLUSO` como elegible, pero incierto; debe revisarse por separado.

La consulta obtuvo fechas de solicitud, estimada y atención para 10,442/10,078/8,325 filas respectivamente (antes del filtro de estado). El campo `Last_Activity_Time` no se utilizó como fecha de negocio.

### 3.3 Diferencias respecto a conteos anteriores

- El API de conteo devolvió **24,569** para `SOLICITUD_FINANZAS`; la enumeración paginada posterior devolvió **24,576 IDs distintos**. No se observaron duplicados en las páginas. La diferencia de siete queda pendiente de reconciliar entre endpoint de conteo, paginación y momento de lectura.
- El descubrimiento anterior de CRM registraba **24,509** en el módulo. Por tanto hay tres cortes/mediciones: 24,509 documental previo, 24,569 count actual y 24,576 filas actuales enumeradas.
- Las 10,442 solicitudes base desde 2023 superan en 4 el total previo de 10,438. Los subtotales antiguos sumaban 8,825; no comparten la distribución actual y dejan una brecha de 1,617 frente al total paginado actual. La distribución por detalle arriba usa los valores exactos del API en esta extracción.

## 4. Transfer Orders de Inventory

### 4.1 Volumen por año, motivo y estado

| Año | ENTREGA | CAMBIO | RECOJO | TRASLADO INTERNO | OBSOLETO | Total |
|---:|---:|---:|---:|---:|---:|---:|
| 2023 | 1 | 0 | 0 | 0 | 0 | 1 |
| 2024 | 8 | 0 | 0 | 2 | 0 | 10 |
| 2025 | 313 | 606 | 334 | 694 | 9 | 1,956 |
| 2026 | 489 | 1,511 | 267 | 1,109 | 35 | 3,411 |
| **Total** | **811** | **2,117** | **601** | **1,805** | **44** | **5,378** |

Los 3,529 movimientos del alcance se componen de 811 ENTREGA, 2,117 CAMBIO y 601 RECOJO. En 2026 se observaron 1 CAMBIO `IN_TRANSIT`, 1 ENTREGA `VOID` y 1 TRASLADO INTERNO `VOID`; las otras 5,375 OT estaban `TRANSFERRED`. No se borró ni se excluyó OT anulada del conteo.

| Motivo | OT con DNI utilizable | Sin DNI utilizable | Total | Cobertura DNI |
|---|---:|---:|---:|---:|
| ENTREGA | 598 | 213 | 811 | 73.7% |
| CAMBIO | 983 | 1,134 | 2,117 | 46.4% |
| RECOJO | 579 | 22 | 601 | 96.3% |
| **Total** | **2,160** | **1,369** | **3,529** | **61.2%** |

La descripción no estaba vacía en 1,716 de 5,378 cabeceras. No se consideró clave relacional. El descubrimiento técnico previo encontró solo cuatro campos personalizados y ausencia de un campo CRM directo; la extracción actual no identificó una referencia nueva.

### 4.2 Dirección y función en CAMBIO

Las rutas más frecuentes en OT CAMBIO fueron ALMACEN→SEDE (547), SEDE→TALLER (418), ALMACEN→PERSONA (279), PERSONA→TALLER (269), TALLER→SEDE (140), TALLER→ALMACEN (110) y SEDE→ALMACEN (95). Para ENTREGA predominó ALMACEN→PERSONA (568); para RECOJO, PERSONA→TALLER (572). “Persona” y “sede” son agrupaciones de nombres de ubicación, no identidad verificada del receptor.

La regla de dirección ayuda a separar funciones —origen de almacén/taller a HOME OFFICE/SEDE como entrega y movimiento inverso como recojo—, pero no basta: ALMACEN→SEDE puede ser traslado interno y algunas OT de ENTREGA/CAMBIO siguen rutas internas. Los conteos de ruta no prueban recepción de un colaborador.

## 5. Conciliación de métodos A y B

### 5.1 Población y lectura de métricas

Se compararon ambos métodos sobre las mismas **8,405 solicitudes** elegibles y 3,529 OT de alcance. Para el grafo se usaron 2,160 OT con DNI y fecha válida. A usa DNI + clase/motivo compatible + fecha. B agrega dirección inferida por ubicaciones. El estado fue filtrado como se describe en 3.2. Las ventanas son simétricas respecto a `transfer_order.date`; se probaron 0, ±3, ±7, ±15 y ±30 días. Las fechas CRM comparadas fueron solicitud, estimada y atención.

“Pares mutuamente únicos” exige que la solicitud tenga un solo OT candidato y la OT una sola solicitud candidata. Son candidatos, no exactitud medida. “OT 0/1/>1” y “solicitud 0/1/>1” reportan grados del grafo. En CAMBIO, grado 2 puede ser la pareja empresarial esperada (una función por OT), no ambigüedad; la pareja se mide aparte por dirección. No se utiliza un greedy que reutilice OT. El máximo matching uno-a-uno se calculó como control matemático, pero no representa la cardinalidad esperada de CAMBIO (que permite dos OT) y no se presenta como cobertura empresarial.

### 5.2 Resultados principales

| Fecha CRM | Método | Ventana | Pares candidatos | OT 0/1/>1 | Solicitudes 0/1/>1 | Pares mutuamente únicos |
|---|---|---:|---:|---:|---:|---:|
| Solicitud | A | ±3 d | 1,500 | 733 / 1,360 / 67 | 7,280 / 811 / 314 | 786 |
| Solicitud | B | ±3 d | 1,460 | 758 / 1,350 / 52 | 7,284 / 829 / 292 | 819 |
| Solicitud | A | ±7 d | 1,803 | 518 / 1,502 / 140 | 7,051 / 1,008 / 346 | 941 |
| Solicitud | B | ±7 d | 1,742 | 546 / 1,504 / 110 | 7,061 / 1,023 / 321 | 989 |
| Estimada | A | ±3 d | 1,485 | 745 / 1,351 / 64 | 7,016 / 798 / 312 | 777 |
| Estimada | B | ±3 d | 1,444 | 772 / 1,338 / 50 | 7,020 / 816 / 290 | 809 |
| Estimada | A | ±7 d | 1,729 | 590 / 1,435 / 135 | 6,847 / 933 / 346 | 873 |
| Estimada | B | ±7 d | 1,667 | 620 / 1,431 / 109 | 6,856 / 950 / 320 | 917 |
| Atención | A | ±0 d | 1,487 | 693 / 1,447 / 20 | 7,074 / 974 / 254 | 967 |
| Atención | B | ±0 d | 1,475 | 704 / 1,437 / 19 | 7,075 / 982 / 245 | 976 |
| Atención | A | ±3 d | 1,806 | 450 / 1,623 / 87 | 6,893 / 1,069 / 340 | 1,042 |
| Atención | B | ±3 d | 1,769 | 473 / 1,614 / 73 | 6,896 / 1,088 / 318 | **1,076** |
| Atención | A | ±7 d | 1,904 | 435 / 1,572 / 153 | 6,867 / 1,075 / 360 | 1,014 |
| Atención | B | ±7 d | 1,846 | 461 / 1,572 / 127 | 6,876 / 1,092 / 334 | 1,059 |
| Atención | B | ±15 d | 1,917 | 456 / 1,515 / 189 | 6,865 / 1,084 / 353 | 1,044 |
| Atención | B | ±30 d | 2,002 | 446 / 1,468 / 246 | 6,847 / 1,072 / 383 | 1,018 |

En el método B, la fecha de atención con ±3 días produjo el mayor número de pares mutuamente únicos entre las tres fechas y ventanas principales examinadas. Al ampliar de ±3 a ±30, aumentaron OT con más de un candidato (73→246) y solicitudes con más de un candidato (318→383); el número mutuamente único bajó de 1,076 a 1,018. Esto respalda preferir precisión y revisión antes que ampliar la ventana para elevar cobertura.

El método B mejoró los pares mutuamente únicos sobre A en la misma fecha y ventana: +34 en atención ±3 días y +45 en atención ±7 días. Es una mejora de filtrado por dirección dentro del grafo, no una mejora de precisión verificada. Ninguna señal en el cálculo incluyó período laboral porque SQL no encontró períodos en `EmpleadoPeriodos`.

### 5.3 Solicitudes CAMBIO: pareja complementaria

Se buscó por solicitud de CAMBIO, DNI, motivo CAMBIO y dirección una OT de asignación y otra de desasignación. Con fecha de atención ±3 días, **285 solicitudes** tuvieron al menos un candidato en cada función; **263** tuvieron exactamente un candidato por cada función dentro de su propio vecindario. Con fecha de solicitud ±3 días, las cifras fueron 273 y 249.

Estos conteos no son parejas confirmadas ni una asignación global: una OT puede formar parte del vecindario de más de una solicitud. La etapa siguiente debe resolver globalmente los conflictos, incluir artículos/series y validar una muestra humana. No se asignó ningún vínculo en Zoho ni SQL.

### 5.4 Método C: detalle de activo y Kardex

El método C no se calculó sobre toda la población. Se hizo una muestra estratificada determinista por hash del ID de OT: 15 TRANSFERRED por cada motivo con DNI utilizable, 45 OT en total. Se consultó detalle OT y Kardex actual de CRM para los 42 DNI distintos:

| Medida de la muestra | Resultado |
|---|---:|
| OT con líneas | 45/45 |
| Líneas de artículos | 83 |
| Líneas con al menos una serie | 83/83 |
| OT con al menos una serie | 45/45 |
| DNI distintos con Kardex CRM | 37/42 |
| OT con algún Kardex localizado por su DNI | 39/45 |
| OT con al menos una serie exacta coincidente con algún Kardex del DNI | 21/45 |

La serie común es evidencia fuerte de identidad individual del activo, pero el Kardex actual puede incluir asignaciones de otros períodos y el DNI no enlaza ese registro con una solicitud determinada. El 21/45 es una observación de muestra y no debe presentarse como precisión o cobertura poblacional. Para puntuar C en el mismo universo se necesitarían los detalles de OT candidatos y evaluar la secuencia de serie por persona/período; se evitó hacer miles de lecturas de detalle en esta ronda.

## 6. Períodos laborales, ceses y reingresos (SQL complementario)

Consultas SELECT de solo lectura al corte:

| Medida | Resultado |
|---|---:|
| Empleados | 1,219 |
| Empleados con `HireDate` | 1,219 |
| Empleados con `FechaCese` actual | 354 |
| Filas en `EmpleadoPeriodos` | **0** |
| Expedientes `CesadoProceso` | 3 |
| Expedientes con ingreso y cese | 3 |
| Expedientes con `VinculoLaboralId` | 3 |
| Expedientes donde el `HireDate` actual supera `FechaCese` del expediente | 0 |

Por falta de filas, los indicadores de períodos sin fecha y períodos múltiples son cero por ausencia de registros, no prueba de cobertura completa. El código de Buk archiva un período ante detección de reingreso; la base consultada confirma que ese historial aún no está poblado. Los tres expedientes no alcanzan para reconstruir secuencias de 2024–2026 ni para comprobar un caso de reingreso con el mismo DNI. No se debe vincular entre períodos solo por DNI, y no se encontró en la fuente local evidencia de un reingreso equivalente al caso simulado.

## 7. Casos y evidencia anonimizada

- **Muestra de activo:** de 45 OT seleccionadas sin imprimir IDs, 21 tuvieron al menos una serie también presente en algún Kardex localizado por DNI. Este cruce valida que la serie puede aportar evidencia de activo; no valida la solicitud relacionada ni el período.
- **CAMBIO con dos funciones candidatas:** 263 solicitudes tuvieron exactamente un candidato de asignación y uno de desasignación con fecha de atención ±3 días; la identidad técnica de persona/OT fue suprimida. Son vecinos únicos por solicitud, antes de asignación global y validación de artículos.
- **No se publica un historial individual de reingreso:** `EmpleadoPeriodos` está vacío y los tres expedientes actuales no muestran fecha de ingreso vigente posterior al cese. No hay base suficiente para narrar un caso individual real sin especular.

## 8. Clasificación de vínculos y precisión

| Clase de resultado | Evidencia en esta auditoría |
|---|---|
| Relación directa confirmada | 0 identificadas. Las consultas realizadas no hallaron una clave común utilizable; el descubrimiento de campos previo documenta ausencia de referencia CRM en OT. |
| Candidato único con evidencia fuerte | No cuantificado como población confirmable. En muestra, serie exacta común fortalece identidad de activo, no necesariamente el vínculo con solicitud. |
| Candidato único con evidencia insuficiente | Representado por pares mutuamente únicos de A/B; cantidad máxima destacada 1,076 en B, atención ±3. |
| Más de un OT candidato | 73 OT y 318 solicitudes con grado >1 en B, atención ±3; para solicitudes CAMBIO, grado 2 puede ser la pareja complementaria esperada. No equivale a 318 solicitudes ambiguas. |
| Sin coincidencia | 473 OT con DNI válido y fecha sin candidato, y 6,896 solicitudes elegibles con fecha de atención sin candidato en B, atención ±3. |
| No aplica | TRASLADO INTERNO y OBSOLETO; no requieren solicitud de colaborador por regla de negocio. |

No hay un conjunto de verdad histórica. Para medir precisión: dos revisores deben etiquetar muestras ciegas de cada clase, con sobrerrepresentación de CAMBIO, reingresos, DNI incorrecto/cero, anulaciones y OT internas; adjudicar desacuerdos; medir precisión y acuerdo por año/clase; auditar también una muestra aleatoria de “sin coincidencia”. No se puede estimar recall total confiable con verdad parcial.

## 9. Interpretación, límites y riesgos

1. **Candidatos no son vínculos.** Las cifras de ventanas miden compatibilidad por campos, no porcentaje de relaciones correctas.
2. **Una OT no debe reciclarse.** Los grados de ambigüedad reportan conflictos. Las cifras CAMBIO por dirección aún no resuelven colisiones globales ni cardinalidad histórica.
3. **Períodos laborales faltantes.** SQL mostró 0 períodos; método B no pudo aplicar el filtro de empleo solicitado. DNI y proximidad pueden unir reingresos.
4. **Estados inciertos.** `ATENDIDO INCONCLUSO` se incluyó para no perder movimientos posibles, pero requiere evaluación separada. Estados rechazados/desistidos/pending no entraron al grafo.
5. **Ubicación no prueba entrega a persona.** ALMACEN→SEDE y algunas rutas etiquetadas ENTREGA/CAMBIO pueden representar movimientos internos.
6. **Kardex actual no es necesariamente historial inmutable.** La muestra de series no confirma a qué período o solicitud pertenece un activo.
7. **Corte variable.** Conteo CRM, paginación y reportes previos difieren; congelar fecha de extracción y universo antes de comparar corridas.
8. **Cobertura incompleta de método C.** El muestreo no sustituye extracción de detalles por todos los candidatos; no se midieron todos los seriales, artículos ni movimientos parciales.
9. **Privacidad.** No se guardaron DNI, series, nombres, IDs de caso ni archivos masivos en el repositorio. En portal se recomienda DNI enmascarado y permisos mínimos.

## 10. Recomendación futura

Para cada ENTREGA/CAMBIO/RECOJO en Inventory, exigir el **ID interno del registro `SOLICITUD_FINANZAS`** y conservar `NRO_SOLICITUD` como referencia legible. Para CAMBIO, guardar además `TIPO_MOVIMIENTO = ASIGNACION | DESASIGNACION`; las dos OT comparten ID CRM y difieren en función. TRASLADO INTERNO/OBSOLETO conserva flujo independiente.

Introducir campos en modo observación, medir casos faltantes y habilitar piloto con excepción operativa antes de volverlos obligatorios. Confirmar con administración Zoho si puede imponerse obligatoriedad condicional o requiere workflow/Deluge. No se modificó Zoho.

Para integración futura, reutilizar el Motor de Conexiones y su bitácora/planificador existente, no crear otro planificador. CRM e Inventory requieren credenciales independientes y tratamiento incremental distinto; Inventory puede usar `last_modified_time` con solape después de validar la API. No se ejecutó ningún job durante esta auditoría.

El portal Administración debería presentar colaborador → período laboral → solicitud → OT → artículos/series, con frescura y cobertura visibles, advertencias por contradicción, candidato separado de confirmado y confirmación manual auditable. No mostrar falta de solicitud como ausencia de activo. Una futura escritura requiere política explícita en endpoint y `IImpersonationWriteGuard`; suplantación permanece solo lectura.

## 11. Plan de implementación por fases

1. Reconciliar el conteo CRM de 24,569 vs 24,576 y formalizar los detalles del alcance, `ASIGNACION EVENTUAL` y `ATENDIDO INCONCLUSO`.
2. Poblar/verificar períodos laborales desde fuente autorizada y definir gracia de recojo posterior al cese.
3. Ejecutar análisis C sobre el subconjunto de candidatos con detalles OT y Kardex, con límites de API acordados y persistencia todavía desactivada.
4. Validar muestras anónimas con Administración y calcular precisión por estrato antes de asignar estado “confirmado”.
5. Aprobar modelo de OT, artículos, vínculos y evidencia; si requiere esquema SQL, pedir autorización y preparar migración idempotente antes de implementar.
6. Habilitar campo ID CRM y tipo de movimiento en un piloto operacional; después establecer obligatoriedad condicional.
7. Incorporar sync por Motor de Conexiones y UI de lectura/revisión, con políticas, guard de escritura y monitoreo de calidad.

## 12. Fuentes y reproducción

- Antecedentes contrastados: `docs/modulos/administracion/descubrimiento-zoho-inventory.md`, `docs/modulos/administracion/auditoria-trazabilidad-zoho.md` y `docs/historico/ceses-liquidaciones/descubrimiento-zoho.md`.
- Código de autenticación CRM: `src/Ibr.Infrastructure/Zoho/ZohoAuthService.cs`, `ZohoServiceCollectionExtensions.cs` y `tools/Ibr.ZohoDiscovery`.
- Código y esquema laboral: `BukSyncService`, entidades/configuraciones de `Employee`, `EmployeePeriod` y `CesadoProceso`.
- Las consultas cuantitativas se ejecutaron desde utilidades temporales fuera del repositorio, con agregación en memoria y salida anonimizada. La única escritura realizada fue temporal fuera del repositorio; no hubo cambios a código productivo, Zoho ni SQL.


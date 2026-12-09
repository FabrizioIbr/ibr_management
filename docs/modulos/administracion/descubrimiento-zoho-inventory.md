# Descubrimiento técnico — Zoho Inventory y relación con solicitudes CRM (Fase 2)

> **Alcance.** Descubrimiento de **solo lectura** sobre **Zoho Inventory** (organización IBR) y su
> relación con las solicitudes de **Zoho CRM** (`SOLICITUD_FINANZAS`) usadas por Ceses y
> Liquidaciones. Se usaron las credenciales locales de Inventory
> (`Zoho:Inventory:*`) sin modificar ni revocar la integración CRM existente. **No** se escribió en
> Zoho ni en Azure SQL, **no** se crearon tablas ni migraciones, **no** se persistió el histórico y
> **no** se desarrolló el portal.
>
> **Fecha:** 2026-12-02 · **Herramientas:** OAuth refresh token de Inventory, API
> `https://www.zohoapis.com/inventory/v1`, API CRM v8 para muestras cruzadas.
>
> **Clasificación:** `[Confirmado]` verificado contra la API real · `[Estimado]` cálculo a partir de
> datos reales · `[Hipótesis]` inferido, requiere prueba · `[Sin acceso]` no verificable · `[Decisión
> pendiente]` requiere validación de Administración.

---

## 1. Resumen ejecutivo (cifras concretas)

1. **Conexión verificada.** Token renovado correctamente; organización **`695983145` — “Ibr”**
   (por defecto, activa, moneda PEN, zona `America/Lima`). El token incluye
   `ZohoInventory.transferorders.READ`, `ZohoInventory.items.READ` y
   `ZohoInventory.settings.READ`. `[Confirmado]`
2. **Universo de Inventory: 5,374 OT** entre **2023-06-21** y **2026-12-01**. El 99.8% (5,363) es de
   2025–2026; 2023–2024 solo tiene 11 OT. `[Confirmado]`
3. **Motivo de transferencia:** CAMBIO **2,113**, TRASLADO INTERNO **1,805**, ENTREGA **811**,
   RECOJO **601**, OBSOLETO **44**. En alcance inicial (ENTREGA+CAMBIO+RECOJO): **3,525 OT (65.6%)**;
   fuera de alcance: **1,849 (34.4%)**. `[Confirmado]`
4. **Unidades/artículos:** 8,582 unidades transferidas en total; **5,895** en las 3,525 OT del
   alcance (ENTREGA 1,754 + CAMBIO 2,537 + RECOJO 1,604). `[Confirmado]` (suma de
   `quantity_transfer`).
5. **Documento de identidad:** **2,258 OT (42.0%)** tienen un documento plausible (7–9 dígitos);
   **3,108 (57.8%)** traen el valor literal `"0"` y **8** tienen otros valores no utilizables.
   En alcance, solo **2,154 de 3,525 (61.1%)** tienen DNI utilizable. `[Confirmado]`
6. **No existe vínculo directo Solicitud ↔ OT.** La entidad `transfer_order` tiene **solo 4 campos
   personalizados**: MOTIVO DE TRANSFERENCIA, AREA DE ENTREGA/CAMBIO, DIAGNOSTICO DE ACTIVO y NRO DE
   DOCUMENTO DE IDENTIDAD. **No hay** campo de solicitud, ticket, Kardex ni ID de registro CRM.
   `[Confirmado]`
7. **La reconstrucción por DNI + motivo + fecha es posible pero ambigua.** Tomando una ventana
   estrecha (−2/+7 días), **1,375 OT (39.0%)** tienen exactamente un candidato; **349 (9.9%)** tienen
   varios; **430 (12.2%)** con DNI válido no tienen candidato; **1,371 (38.9%)** no tienen DNI
   utilizable. Aun resolviendo por área, el techo de vínculo inequívoco es **≈40%**. `[Estimado]`
8. **La verificación por seriales/Kardex no es confiable hoy.** En una muestra de 4 OT, solo 1 tuvo
   coincidencia de seriales con el Kardex del trabajador; el Kardex aparece incompleto/vacío con
   frecuencia. `[Confirmado]` (muestra pequeña) / `[Limitación]`
9. **CRM:** 24,570 solicitudes totales; **14,327** son de los 8 tipos relevantes; **10,438** son del
   intervalo de Inventory (desde 2023-01-01) y **4,269** desde 2025. `[Confirmado]`
10. **Recomendación de recuperación:** **Estrategia B** — recuperar los 8 tipos relevantes desde
    **2023-01-01** (≈**10,438** solicitudes), no todo el módulo. Requiere ≈**53 llamadas** con filtro
    de fecha (o 123 si se escanea todo). `[Recomendación]`
11. **Recomendación de proceso:** solicitar a Administración que registre **obligatoriamente** el
    `NRO_SOLICITUD` (idealmente el ID de registro CRM) en cada OT y, para CAMBIO, el **tipo de
    movimiento** (ASIGNACIÓN/DESASIGNACIÓN). Sin eso, el vínculo histórico seguirá dependiendo de
    reconstrucción y revisión manual. `[Decisión pendiente]`

---

## 2. Conexión verificada

| Elemento | Resultado | Clasificación |
|---|---|---|
| Renovación de token | OK vía `https://accounts.zoho.com/oauth/v2/token` (`grant_type=refresh_token`) | `[Confirmado]` |
| Scopes | `ZohoInventory.transferorders.READ`, `ZohoInventory.items.READ`, `ZohoInventory.settings.READ`, entre otros de lectura | `[Confirmado]` |
| Organización | `695983145` — **Ibr**, `is_default_org=true`, `is_org_active=true`, PEN, `America/Lima` | `[Confirmado]` |
| Organización secundaria | `830574083` — “PRUEBA IBR”, inactiva | `[Confirmado]` |
| `OrganizationId` configurado | `695983145` (coincide) | `[Confirmado]` |
| Dominio | `https://www.zohoapis.com/inventory/v1` (DC `.com`) | `[Confirmado]` |
| Listado OT | OK, `per_page=200`; `page_context.has_more_page` | `[Confirmado]` |
| Detalle OT | OK, incluye `line_items`, `custom_fields`, `locations`, `documents`, `comments` | `[Confirmado]` |
| Campos personalizados | `GET /settings/customfields` devuelve 4 para `transfer_order` | `[Confirmado]` |
| Filtros | `status`, `date_start`, `date_end`, `date_after`, `date_before`, `serial_number`, `transfer_order_number`, `search_text`, `filter_by` | `[Confirmado]` |
| Orden | `date`, `created_time`, `last_modified_time` (asc/desc) | `[Confirmado]` |
| Paginación | `page`/`per_page`, máximo observado 200; sin throttling en 27 llamadas secuenciales | `[Confirmado]` (observado) |
| Registros eliminados | No probado; Inventory usa estado `void` para anulación | `[Hipótesis]` |

> La integración CRM de Ceses/Liquidaciones permanece intacta: se usó una credencial separada
> (`Zoho:Inventory:*`) y no se modificó `Zoho:*` ni `SOLICITUD_FINANZAS`.

---

## 3. Volumen histórico real de Inventory

### 3.1 Totales (exactos)

| Métrica | Valor |
|---|---|
| Total de OT | **5,374** |
| Primera OT | **2023-06-21** |
| Última OT | **2026-12-01** |
| OT 2023–2024 | 11 (0.2%) |
| OT 2025–2026 | 5,363 (99.8%) |
| Entidades leídas en el listado | 27 páginas × 200 (última 174) |

### 3.2 Por año y motivo

| Año | ENTREGA | CAMBIO | RECOJO | TRASLADO INTERNO | OBSOLETO | Total |
|---|---:|---:|---:|---:|---:|---:|
| 2023 | 1 | 0 | 0 | 0 | 0 | **1** |
| 2024 | 8 | 0 | 0 | 2 | 0 | **10** |
| 2025 | 313 | 606 | 334 | 694 | 9 | **1,956** |
| 2026 | 489 | 1,507 | 267 | 1,109 | 35 | **3,407** |
| **Total** | **811** | **2,113** | **601** | **1,805** | **44** | **5,374** |

### 3.3 Por año-mes

| Mes | OT | Mes | OT |
|---|---:|---|---:|
| 2023-06 | 1 | 2025-05 | 165 |
| 2024-07 | 3 | 2025-06 | 208 |
| 2024-09 | 1 | 2025-07 | 189 |
| 2024-10 | 2 | 2025-08 | 188 |
| 2024-11 | 3 | 2025-09 | 242 |
| 2024-12 | 1 | 2025-10 | 275 |
| 2025-01 | 2 | 2025-11 | 192 |
| 2025-02 | 11 | 2025-12 | 196 |
| 2025-03 | 77 | 2026-01 | 236 |
| 2025-04 | 211 | 2026-02 | 266 |
| 2026-03 | 219 | 2026-08 | 389 |
| 2026-04 | 331 | 2026-09 | 375 |
| 2026-05 | 363 | 2026-10 | 335 |
| 2026-06 | 389 | 2026-11 | 134 |
| 2026-07 | 358 | 2026-12 | 12 |

### 3.4 Estado y calidad del movimiento

| Estado | OT |
|---|---:|
| `transferred` | 5,371 |
| `void` | 2 (1 ENTREGA, 1 TRASLADO INTERNO) |
| `in_transit` | 1 (CAMBIO) |
| `partially_transferred` | 0 |
| OT con `quantity_transferred < quantity_transfer` | 3 (las 2 `void` y 1 `in_transit`) |

### 3.5 Área de entrega/cambio

| Área | OT |
|---|---:|
| CALL | 4,208 |
| STAFF | 522 |
| WAYTECH | 330 |
| BPO | 314 |

### 3.6 Unidades por motivo (suma de `quantity_transfer`)

| Motivo | OT | Unidades |
|---|---:|---:|
| ENTREGA | 811 | 1,754 |
| CAMBIO | 2,113 | 2,537 |
| RECOJO | 601 | 1,604 |
| TRASLADO INTERNO | 1,805 | 2,609 |
| OBSOLETO | 44 | 78 |
| **Total** | **5,374** | **8,582** |

> “Unidades” es la suma exacta de cantidades por línea. El número de líneas es menor o igual cuando
> una línea tiene cantidad > 1; en la muestra revisada casi todas las líneas son de cantidad 1.
> `[Estimado]` para “número de líneas”.

### 3.7 Documento de identidad

| Situación | OT | % |
|---|---:|---:|
| Valor `"0"` (sin documento) | 3,108 | 57.8% |
| Documento plausible (7–9 dígitos) | 2,258 | 42.0% |
| Otros (2, 6 dígitos, valor `"7"`) | 8 | 0.1% |

En alcance inicial, con DNI plausible: ENTREGA 597/811, CAMBIO 980/2,113, RECOJO 577/601
(**2,154/3,525 = 61.1%**). Las OT del alcance con `"0"`: **1,371 (38.9%)**.

### 3.8 Ubicaciones observadas

Las ubicaciones son almacenes/sedes normalizados, no direcciones libres:

`ALMACEN IBR DISPONIBLE - LIMA / SANTA ANITA / SAN ISIDRO`, `TI - PENDIENTE DIAGNOSTICO`,
`TI - PENDIENTE REPUESTO`, `TI - OBSOLETO`, `HOME OFFICE`, `OFICINA SEDE LIMA / SANTA ANITA /
SAN ISIDRO`.

Hay **1,794 OT** con `HOME OFFICE` como origen o destino; de ellas, en alcance: ENTREGA 586,
CAMBIO 567, RECOJO 586.

---

## 4. Campos reales de la OT

### 4.1 Campos nativos (listado y detalle)

| Concepto | API Name | Tipo | Listado | Detalle |
|---|---|---|---|---|
| ID de transferencia | `transfer_order_id` | bigint | Sí | Sí |
| Número TO | `transfer_order_number` | string | Sí | Sí |
| Fecha | `date` | date | Sí | Sí |
| Estado | `status` | string | Sí | Sí |
| Descripción | `description` | string | Sí | Sí |
| Ubicación origen | `from_location_id`, `from_location_name` | string | Sí | Sí |
| Ubicación destino | `to_location_id`, `to_location_name` | string | Sí | Sí |
| ¿En tránsito? | `is_intransit_order` | boolean | Parcial (null en listado) | Sí |
| Creado | `created_time` | datetime | Sí | Sí |
| Última modificación | `last_modified_time` | datetime | Sí | Sí |
| Fecha transferencia | `transferred_date` | datetime | No | Sí |
| Cantidad | `quantity_transfer`, `quantity_transferred` | decimal | Sí | Sí |
| Líneas | `line_items` | array | No | Sí |
| Campos personalizados | `cf_*` (listado) / `custom_fields` (detalle) | mixto | Parcial | Sí |
| Comentarios | `comments` | string | No | Sí |
| Documentos | `documents` | array | No | Sí |
| Referencia | `reference_number` | string | Sí (siempre null en la muestra) | No en detalle |

### 4.2 Campos personalizados reales (4)

| Concepto | `customfield_id` | Label | Tipo | Obligatorio | Valores | Listado |
|---|---|---|---|---|---|---|
| Motivo de transferencia | `2002294000013030165` | MOTIVO DE TRANSFERENCIA | dropdown | Sí | ENTREGA, CAMBIO, RECOJO, TRASLADO INTERNO, OBSOLETO | `cf_motivo_de_transferencia` |
| Área | `2002294000013030173` | AREA DE ENTREGA/CAMBIO | dropdown | Sí | CALL, BPO, STAFF, WAYTECH | `cf_area_de_entrega_cambio` |
| Diagnóstico de activo | `2002294000013030181` | DIAGNOSTICO DE ACTIVO | multiline | No | texto libre | **No** (solo detalle, cuando tiene valor) |
| Documento de identidad | `2002294000023533649` | NRO DE DOCUMENTO DE IDENTIDAD | number | Sí | numérico; usa `0` como “sin dato” | `cf_nro_de_documento_de_identid` |

> **No existen** campos personalizados de: NRO_SOLICITUD, TICKET, ID_KARDEX, ID de registro CRM,
> número de solicitud, ni tipo de movimiento (asignación/desasignación). `[Confirmado]` vía
> `settings/customfields` y detalle de OT.

### 4.3 Líneas de OT

| Concepto | API Name | Tipo |
|---|---|---|
| Artículo | `item_id` | bigint |
| Línea | `line_item_id` | bigint |
| Nombre | `name` | string |
| Descripción | `description` | string |
| Cantidad | `quantity_transfer` | decimal |
| Unidad | `unit` | string |
| Series | `serial_numbers` | array[string] |
| Lotes / bins | `batches`, `from_storages`, `to_storages` | array |

Las líneas **no** tienen campos personalizados propios.

### 4.4 Búsqueda de referencias a solicitud en texto

Sobre las 5,374 OT (listado):

| Token en `description` | Coincidencias |
|---|---:|
| `SOL-` | 0 |
| `SOLICITUD` | 38 |
| `SR-` | 45 |
| `INC-` | 4 |
| `TICKET`, `KARDEX`, `TO-` | 0 |
| Números largos (≥12 dígitos, posibles IDs CRM) | 0 |

Las referencias `SR-`/`INC-` corresponden a **tickets de mesa de servicio**, no a
`NRO_SOLICITUD` de `SOLICITUD_FINANZAS` (formato `SOL-#####-MesAA`). `[Confirmado]`

---

## 5. Evidencia de relación Solicitud ↔ OT

### 5.1 Conclusión sobre vínculo directo

**No existe relación directa.** No hay identificador ni campo de referencia en ninguno de los dos
lados:

- CRM `SOLICITUD_FINANZAS`: sin campo de OT (verificado en Fase 1; 104 campos).
- Inventory `transfer_order`: solo 4 campos personalizados (verificado en Fase 2).
- Texto: no aparecen `SOL-#####`, `TICKET` ni IDs de registro CRM.

Por tanto, cualquier vínculo debe clasificarse como **reconstruido** hasta que exista evidencia
adicional (artículos/series) o un cambio de proceso.

### 5.2 Evidencia de direccionalidad (asignación vs desasignación)

La ruta origen → destino permite inferir el sentido del movimiento:

| Motivo | Ruta (categoría) | OT |
|---|---|---:|
| ENTREGA | ALMACEN → HOME | 568 |
| ENTREGA | TALLER → ALMACEN | 167 |
| ENTREGA | ALMACEN → SEDE | 20 |
| ENTREGA | HOME → ALMACEN | 15 |
| CAMBIO | ALMACEN → SEDE | 546 |
| CAMBIO | SEDE → TALLER | 458 |
| CAMBIO | ALMACEN → HOME | 279 |
| CAMBIO | HOME → TALLER | 269 |
| CAMBIO | TALLER → SEDE | 145 |
| CAMBIO | TALLER → ALMACEN | 113 |
| CAMBIO | SEDE → ALMACEN | 95 |
| RECOJO | HOME → TALLER | 572 |
| RECOJO | HOME → ALMACEN | 14 |

Interpretación para CAMBIO:
- **Asignación:** ALMACEN/SEDE/TALLER → HOME/SEDE.
- **Desasignación:** HOME/SEDE → TALLER/ALMACEN.

Es evidencia fuerte para separar las dos OT de un CAMBIO, pero **no** identifica por sí sola la
solicitud.

> **Excepción importante:** muchas OT marcadas ENTREGA/CAMBIO son movimientos internos
> (TALLER → ALMACEN, ALMACEN → SEDE, SEDE → TALLER) sin relación con una solicitud de un
> colaborador. El motivo por sí solo no garantiza que sea una entrega/recojo a persona.

### 5.3 Campos útiles y su calidad histórica

| Señal | Disponibilidad | Calidad |
|---|---|---|
| DNI | 42% (57.8% en `"0"`) | Baja-media; empeora en CAMBIO (54% en `"0"`) |
| Motivo | 100% | Alta, pero no distingue movimientos internos |
| Fecha (`date`) | 100% | Alta; primera OT 2023-06 |
| Área | 100% | Media; no siempre coincide con el prefijo del ticket CRM |
| Ubicaciones | 100% | Alta; permiten inferir sentido |
| Artículos (`name`) | Detalle | Alta, pero requiere 1 llamada por OT |
| Series | Detalle, ítems con tracking | Alta cuando existe; no todos los ítems la traen |
| Kardex | Parcial | Media-baja; subformulario frecuentemente vacío o desactualizado |
| Descripción | 54% no vacía | Baja; texto libre con `SR-`, nombres y códigos |

---

## 6. Resultados de reconstrucción histórica y cobertura

### 6.1 Método de prueba

Para cada OT del alcance con DNI plausible se buscaron solicitudes CRM del mismo grupo
(ENTREGA/CAMBIO/RECOJO) y mismo DNI, con la fecha de la OT dentro de una ventana alrededor de la
solicitud/atención. Se probaron ventanas −7/+60, −3/+15 y −2/+7; la ventana estrecha reduce
ambigüedad y se usa como referencia. Luego se intentó desempatar por área (OT vs prefijo del ticket
CRM).

### 6.2 Vista desde la OT (ventana −2/+7)

| Grupo | OT | Sin DNI | Sin candidato | 1 candidato | >1 candidato |
|---|---:|---:|---:|---:|---:|
| ENTREGA | 811 | 214 | 77 | **408** | 112 |
| CAMBIO | 2,113 | 1,133 | 317 | **504** | 159 |
| RECOJO | 601 | 24 | 36 | **463** | 78 |
| **Total** | **3,525** | **1,371 (38.9%)** | **430 (12.2%)** | **1,375 (39.0%)** | **349 (9.9%)** |

Al desempatar por área se resuelven 34 OT adicionales (13 ENTREGA, 10 CAMBIO, 11 RECOJO), llevando
el techo de **candidato inequívoco a 1,409/3,525 = 40.0%**. `[Estimado]`

### 6.3 Vista desde la solicitud (cobertura candidata 2025–2026)

| Año | Grupo | Solicitudes | Con alguna OT | Exacto esperado |
|---|---|---:|---:|---:|
| 2025 | ENTREGA | 1,213 | 327 (27.0%) | 322 (26.5%) |
| 2025 | CAMBIO | 619 | 178 (28.8%) | 142 (22.9%) |
| 2025 | RECOJO | 566 | 340 (60.1%) | 315 (55.7%) |
| 2026 | ENTREGA | 629 | 306 (48.6%) | 300 (47.7%) |
| 2026 | CAMBIO | 741 | 250 (33.7%) | 190 (25.6%) |
| 2026 | RECOJO | 501 | 246 (49.1%) | 237 (47.3%) |

> “Exacto esperado” significa 1 OT para ENTREGA/RECOJO y 2 OT para CAMBIO. Sigue siendo
> **candidato**, no vínculo confirmado.

### 6.4 Prueba de seriales vs Kardex

Se probaron 4 OT (2 ENTREGA, 2 RECOJO) con DNI plausible: se leyó el detalle de la OT (series) y el
Kardex del trabajador por `id` con `DETALLE_DE_EQUIPOS`. Resultado: **1 de 4** tuvo coincidencia de
series; en varios casos el Kardex estaba vacío aunque la OT tenía series. `[Confirmado]` (muestra
pequeña) → la verificación por series **no es suficiente por sí sola** con la calidad actual del
Kardex.

### 6.5 Clasificación del histórico (estimación)

| Clasificación | Criterio | % aprox. del alcance |
|---|---|---|
| Vínculo directo confirmado | ID/número de solicitud en OT o viceversa | **0%** |
| Reconstruido y verificable | DNI + grupo + fecha + validación por artículos/series | **Pendiente** (techo 40%) |
| Candidato inequívoco por DNI/fecha/área | 1 sola solicitud candidata | **≈40%** |
| Vínculo probable / ambiguo | >1 candidato | **≈10%** |
| Sin coincidencia | DNI `0` o sin candidato | **≈51%** |

**Conclusión:** hoy no es posible vincular confiablemente más de ~40% del histórico **ni siquiera**
como candidato; el resto requiere revisión de Administración o un cambio de proceso. `[Estimado]`

### 6.6 Cambio histórico del mecanismo

- 2023–2024: Inventory casi no se usó (11 OT); **no hay reconstrucción posible** en ese periodo.
- 2025: adopción parcial; cobertura candidata 27–60% según grupo.
- 2026: mejora en ENTREGA (≈48%) y RECOJO (≈49%), pero CAMBIO sigue bajo (≈26–34%) por DNI `0` y
  movimientos internos.
- No se observó un mecanismo de referencia distinto en ningún año: **nunca hubo campo de solicitud**.

---

## 7. ¿Cuántas solicitudes necesitamos recuperar?

### 7.1 Universo CRM

| Corte | Solicitudes relevantes (8 tipos) |
|---|---:|
| Todas | **14,327** |
| Desde 2023-01-01 | **10,438** |
| Desde 2024-01-01 | 7,325 |
| Desde 2025-01-01 | 4,269 |
| Total del módulo (todos los tipos) | 24,570 |

Solicitudes relevantes por detalle (todas):

| Detalle | Total | Desde 2023-01-01 |
|---|---:|---:|
| Asignación en Domicilio | 3,848 | 2,378 |
| Asignación en Sede | 3,735 | 2,335 |
| Desasignación en Domicilio | 2,945 | 1,709 |
| Cambio en Domicilio | 2,318 | 1,228 |
| Cambio en Sede | 1,352 | 1,120 |
| Desasignación por Cese en Sede | 116 | 47 |
| Desasignación por Cese en Domicilio | 11 | 6 |
| Asignación Temporal | 2 | 2 |

### 7.2 Comparación de estrategias

| Estrategia | Solicitudes | Llamadas API | Cobertura | Detecta solicitudes sin OT | Complejidad | Tiempo / almacenamiento |
|---|---:|---|---|---|---|---|
| **A. Solo referenciadas desde OT** | ≈0 (no hay referencias) | 0 | Nula | No | — | — |
| **B. 8 tipos desde 2023-01-01** | **10,438** | **≈53** (filtro fecha) / 123 (scan completo) | Todo el intervalo de Inventory + margen | **Sí** | Media | ~1–2 min de API; decenas de MB |
| **C. 8 tipos, todo el histórico** | **14,327** | **≈123** (scan del módulo) | Total | Sí | Media | ~2–3 min; algo más de almacenamiento, incluye 3,889 solicitudes previas a 2023 sin posibilidad de OT |

> La estrategia A no es viable: no existe referencia desde la OT y `SR-` pertenece a otro sistema.
> La estrategia B es la recomendada. Si se quiere incluir el único OT de 2023, usar 2023-01-01 como
> inicio; si solo interesa la operación real, 2025-01-01 (4,269 solicitudes) reduce el volumen a la
> mitad, pero pierde el margen de solicitudes creadas antes de la primera OT.
>
> **Recomendación:** **B con inicio configurable, por defecto `2023-01-01`**, y marcar las
> solicitudes 2023–2024 como “sin OT esperado” porque Inventory aún no se usaba.

### 7.3 Costo de detalles de OT

El listado entrega cabecera y campos personalizados en **27 llamadas**. Para artículos y series se
requiere **detalle por OT**:

| Alcance de detalle | OT | Llamadas |
|---|---:|---:|
| Todas | 5,374 | 5,374 |
| Solo alcance (ENTREGA/CAMBIO/RECOJO) | 3,525 | 3,525 |
| Solo alcance con DNI plausible | 2,154 | 2,154 |

**Recomendación:** no traer todos los detalles en la carga inicial. Guardar cabeceras (27 llamadas)
y obtener detalle **solo** de las OT candidatas o del alcance con DNI. Los ítems/series se cargan
bajo demanda o en un job separado.

---

## 8. Estrategia para garantizar vínculos futuros

No se modificó nada en Zoho. Para evitar depender de reconstrucciones:

1. **Campo obligatorio en Inventory:** `NRO SOLICITUD CRM` (texto) con el valor exacto
   `SOL-#####-MesAA` o, mejor, el **ID de registro** de `SOLICITUD_FINANZAS` (18–19 dígitos).
   Es el cambio de mayor impacto.
2. **Campo de tipo de movimiento** para CAMBIO: `ASIGNACION` / `DESASIGNACION`. Permite emparejar
   las dos OT sin ambigüedad.
3. **Regla operativa:** toda OT de entrega/recojo/cambio debe originarse desde una solicitud CRM y
   registrar su número. Para movimientos internos (TRASLADO INTERNO/OBSOLETO) no aplica.
4. **Detección de la segunda OT de CAMBIO:** buscar por el mismo `NRO SOLICITUD CRM` y distinto
   `TIPO MOVIMIENTO`, o por dirección (asignación vs desasignación) dentro de una ventana de
   ±30 días. La ventana debe ser configurable.
5. **Validación automática futura:** al sincronizar una OT, si trae `NRO SOLICITUD CRM`, crear el
   vínculo directo; si no, marcarla `NoVinculado` y enviarla a la cola de conciliación.

> No se pudo verificar si existe automatización/Deluge entre CRM e Inventory: requiere acceso
> administrativo a la configuración de Zoho, no solo API de lectura. `[Sin acceso]`

---

## 9. Estrategia de sincronización futura

### 9.1 Reutilización del motor existente

| Pieza existente | Uso propuesto |
|---|---|
| `IntegrationConnection` / `IntegrationEndpoint` | Alta de conexión `ZohoInventory` y endpoints (OT, solicitudes) |
| `IntegrationRunner` + `IntegrationRuns` | Bitácora de corridas |
| `IntegrationSchedulerService` | Cron por zona `America/Lima` |
| `ZohoSyncLog` / `ZohoSyncEstado` | Cursor y detalle de sincronización |
| `IImpersonationWriteGuard` | Guard en servicios que persistan |
| `SchemaDataGrid` / `PageHeader` | UI del portal futuro |

**Requisito técnico:** Inventory usa `Authorization: Zoho-oauthtoken`, no `Bearer`. El
autenticador OAuth existente envía `Bearer`; se debe crear un autenticador Zoho específico o
parametrizar el encabezado. No reutilizar el autenticador de Google tal cual. `[Confirmado]`

### 9.2 Carga histórica inicial

1. Listar OT (`per_page=200`, 27 llamadas) y persistir cabeceras + campos personalizados.
2. Persistir líneas/series solo del alcance y bajo demanda (sección 7.3).
3. Recuperar solicitudes CRM relevantes desde `2023-01-01` (≈53 llamadas con filtro de fecha).
4. Ejecutar conciliación por lotes y guardar `VinculoEstado`/evidencia.
5. No hacerlo en esta fase: no persistir todavía.

### 9.3 Sincronización incremental

| Necesidad | Mecanismo verificado |
|---|---|
| Nuevas/modificadas OT | `sort_column=last_modified_time&sort_order=D`; procesar hasta `cursor − solape` |
| Ventana de solape | 7–15 días (configurable) para capturar ediciones tardías |
| Rango por fecha de OT | `date_start` / `date_end` / `date_after` / `date_before` |
| Por número | `transfer_order_number`, `transfer_order_number_startswith`, `..._contains` |
| Por serie | `serial_number` |
| Por texto | `search_text` |
| Por estado/vista | `status`, `filter_by` (`TransferStatus.*`, `TransferDate.*`) |

> `last_modified_time` puede ser muy posterior a `date` (se observaron OT de 2024 modificadas en
> 2025). Por eso el incremental debe basarse en `last_modified_time`, no en `date`. `[Confirmado]`

### 9.4 Anulaciones, parciales y duplicados

- **Anulación:** `status=void` (2 casos). Actualizar estado, no borrar.
- **Parcial:** `quantity_transferred < quantity_transfer` (3 casos). Guardar ambas cantidades.
- **Eliminación física:** no verificada; si se requiere detección, comparar universo periódicamente
  o revisar endpoint de eliminados. `[Hipótesis]`
- **Idempotencia:** clave única `TransferOrderId`; hash de contenido para evitar updates innecesarios.
- **Reintentos:** backoff exponencial; respetar límites de API. En la prueba no hubo throttling con
  27 llamadas y pausas de 120–250 ms, pero no se debe asumir ilimitado. `[Confirmado]` (observado)

---

## 10. Modelo de persistencia recomendado

### 10.1 ¿Se puede reutilizar `TrasladoActivos` como solicitud global?

**Sí, con condiciones**, porque ya es la representación canónica e idempotente de
`SOLICITUD_FINANZAS` (`ZohoRecordId` único, estado, fechas, `CesadoID` nullable, `HashOrigen`).

| Aspecto | Evaluación |
|---|---|
| Dependencia de `CesadoID` | **Nullable**; permite solicitudes sin cese |
| Restricción de negocio | La API/UI actual está bajo portal y políticas de Remuneraciones/Ceses |
| Ciclo de vida | Importada por documento; hoy no existe sync “catálogo global” de solicitudes |
| Filtros por empleado | Índice por `(TipoDocumento, NumeroDocumento)` existe |
| Colaboradores sin cese | Se pueden almacenar con `CesadoID = NULL` |
| Impacto en Ceses | Ninguno si no se cambia el esquema; sí requiere un servicio de lectura separado |

**Recomendación:** **reutilizar la tabla `TrasladoActivos`** como fuente única de solicitudes (evita
duplicar), y **no** acoplar el portal de Administración a `CesadoProceso`. Se necesita un nuevo modo
de sincronización “catálogo de solicitudes relevantes” (independiente de expedientes de cese) en la
capa de aplicación. Alternativa solo si Administración exige aislamiento total: tabla espejo, pero
violaría la regla de no duplicar información de Ceses.

### 10.2 Modelo relacional mínimo

```
TrasladoActivos (Solicitud CRM) 1 ──── N OrdenTransferencia
                                          1 ──── N OrdenTransferenciaItem

OrdenTransferencia 1 ──── N OrdenTransferenciaCustomField (opcional)
OrdenTransferencia 1 ──── N OrdenTransferenciaEvento (opcional)
```

**`OrdenTransferencia`**
- `OrdenTransferenciaID` (PK)
- `TransferOrderId` (bigint, único)
- `TransferOrderNumber` (string, único)
- `Fecha` (DateOnly), `Estado` (string)
- `Descripcion`
- `FromLocationId/Nombre`, `ToLocationId/Nombre`
- `Area` (CALL/BPO/STAFF/WAYTECH)
- `Motivo` (ENTREGA/CAMBIO/RECOJO/TRASLADO INTERNO/OBSOLETO)
- `DiagnosticoActivo`
- `NumeroDocumento` (string; `"0"` se normaliza a NULL)
- `QuantityTransfer`, `QuantityTransferred`
- `ZohoCreatedTime`, `ZohoLastModifiedTime`, `TransferredDate`
- `HashOrigen`
- `TrasladoID` (**FK nullable**) → `TrasladoActivos`
- `VinculoEstado`: `Confirmado` | `Reconstruido` | `Probable` | `Ambiguo` | `SinCoincidencia`
- `VinculoEvidencia` (texto/JSON: mecanismo, señales, fecha de cálculo)
- `UltimaConsultaZohoEl`, `UltimaConsultaOk`

**`OrdenTransferenciaItem`**
- `OrdenTransferenciaItemID` (PK), `OrdenTransferenciaID` (FK)
- `LineItemId`, `ItemId`, `Nombre`, `Descripcion`
- `Cantidad`, `Unidad`
- `Seriales` (JSON) o tabla hija si se consultará por serie
- `HashOrigen`

**Opcionales recomendados**
- `OrdenTransferenciaCustomField` (`CustomfieldId`, `Label`, `Value`): conserva los 4 campos y permite
  búsquedas.
- `OrdenTransferenciaEvento`: cambios de estado (incluye `void`), con clave determinista.

### 10.3 Cardinalidad

- **Solicitud 1:N OT** (0..N). En CAMBIO se esperan 2; en ENTREGA/RECOJO 1; pero **no asumir**.
- **OT 0..1 Solicitud** en la práctica, pero se observaron OT con varios candidatos: eso es
  **ambigüedad**, no cardinalidad múltiple confirmada. El modelo debe permitir N:M solo si se
  demuestra; por defecto, FK nullable en la OT.
- OT huérfanas: permitidas (`TrasladoID = NULL`, `VinculoEstado = SinCoincidencia`).
- No duplicar en la OT datos del Kardex ni del expediente de cese.

---

## 11. Excepciones y limitaciones detectadas

1. **DNI `"0"` en 57.8% de las OT** (1,371 de 3,525 en alcance). Sin DNI no hay vínculo por
   documento; requiere series/Kardex o revisión.
2. **CAMBIO es el grupo más difuso:** 54% con DNI `"0"`, muchas OT internas y pares
   asignación/desasignación no siempre localizables.
3. **Movimientos internos etiquetados como ENTREGA/CAMBIO** (TALLER→ALMACEN, ALMACEN→SEDE,
   SEDE→TALLER) que no corresponden a una solicitud de colaborador.
4. **OT anuladas/parciales:** 2 `void`, 1 `in_transit`, 3 con cantidad transferida 0.
5. **Solicitudes sin OT:** la mayoría previas a 2025 (Inventory aún no operativo) y una fracción de
   2025–2026 por DNI `"0"` o falta de registro.
6. **OT sin solicitud:** 430 OT con DNI plausible sin candidato (12.2% del alcance); pueden ser
   movimientos internos, solicitudes de otro tipo o datos no registrados.
7. **Solicitudes con más OT de las esperadas:** CAMBIO 2026 mostró 18 casos con >2 OT candidatas;
   ENTREGA/RECOJO también tienen casos con >1.
8. **Kardex incompleto:** el subformulario no siempre aparece en búsqueda y a veces está vacío; la
   validación por series no es concluyente.
9. **Descripción libre:** contiene `SR-` de mesa de servicio, nombres y códigos; no es una clave.
10. **No se pudo verificar** workflows/Deluge ni automatización CRM→Inventory (requiere acceso
    administrativo a Zoho).
11. **No se pudo medir** el límite exacto de API ni la política de eliminados; solo se observó que 27
    llamadas secuenciales no fueron bloqueadas.

---

## 12. Decisiones pendientes de Administración

1. **¿Se acepta el DNI como clave principal de conciliación** cuando existe (42% del total), con
   revisión manual del resto?
2. **¿Se implementará el campo obligatorio `NRO SOLICITUD CRM`** en Inventory y el
   `TIPO MOVIMIENTO` para CAMBIO? Es la única forma de garantizar vínculos futuros confiables.
3. **Ventana de conciliación** para CAMBIO (p. ej. ±30 días) y para ENTREGA/RECOJO (±7 días).
4. **Umbral de confianza:** ¿se acepta un vínculo “candidato inequívoco por DNI/fecha/área” como
   `Probable` sujeto a revisión, o solo se publica lo verificado por artículos/series?
5. **Alcance histórico:** iniciar en 2023-01-01 (10,438 solicitudes) o en 2025-01-01 (4,269).
6. **Reutilización de `TrasladoActivos`** como tabla global de solicitudes para Administración.
7. **Privacidad:** permisos y enmascarado de DNI/nombres en el portal.
8. **Definición de negocio de CAMBIO:** confirmar que las dos OT son asignación + desasignación y
   cómo se etiquetarán en el proceso nuevo.
9. **Tratamiento de OT internas** (TRASLADO INTERNO/OBSOLETO) y de movimientos internos mal
   etiquetados: ¿se excluyen del portal o se muestran como contexto?

---

## Anexo A — Consultas verificadas (solo lectura)

```text
GET  /inventory/v1/organizations
GET  /inventory/v1/settings/customfields?organization_id=<ORG>
GET  /inventory/v1/transferorders?organization_id=<ORG>&per_page=200&page=N
GET  /inventory/v1/transferorders?organization_id=<ORG>&sort_column=last_modified_time&sort_order=D
GET  /inventory/v1/transferorders?organization_id=<ORG>&date_start=2025-01-01&date_end=2025-12-31
GET  /inventory/v1/transferorders?organization_id=<ORG>&serial_number=<SERIE>
GET  /inventory/v1/transferorders?organization_id=<ORG>&transfer_order_number=<TO>
GET  /inventory/v1/transferorders?organization_id=<ORG>&search_text=<texto>
GET  /inventory/v1/transferorders/<transfer_order_id>?organization_id=<ORG>
```

CRM (solo muestras ya documentadas):

```text
GET /crm/v8/SOLICITUD_FINANZAS?fields=id,Name,NRO_SOLICITUD,DETALLE_DE_SOLICITUD,FECHA_Y_HORA_DE_SOLICITUD,...&per_page=200
GET /crm/v8/Sin_t_tulo3/search?criteria=(Name:equals:<DNI>)   # solo para muestra de series
```

## Anexo B — Muestra anonimizada de OT (estructura real)

```json
{
  "transfer_order_number": "TO-04032",
  "date": "2025-12-26",
  "status": "transferred",
  "description": null,
  "from_location_name": "HOME OFFICE (Almacén)",
  "to_location_name": "TI - PENDIENTE DIAGNOSTICO (Almacén)",
  "custom_fields": [
    { "customfield_id": "2002294000013030165", "label": "MOTIVO DE TRANSFERENCIA", "value": "TRASLADO INTERNO" },
    { "customfield_id": "2002294000013030173", "label": "AREA DE ENTREGA/CAMBIO", "value": "CALL" },
    { "customfield_id": "2002294000013030181", "label": "DIAGNOSTICO DE ACTIVO", "value": "OPERATIVO." },
    { "customfield_id": "2002294000023533649", "label": "NRO DE DOCUMENTO DE IDENTIDAD", "value": "***" }
  ],
  "line_items": [
    { "name": "HEADSET", "quantity_transfer": 1, "serial_numbers": ["AF-H000000873"] }
  ]
}
```

## Anexo C — Glosario

- **OT:** *transfer order* de Zoho Inventory.
- **Solicitud:** registro de `SOLICITUD_FINANZAS` (tabla local `TrasladoActivos`).
- **Kardex:** `Sin_t_tulo3` / `DETALLE_DE_EQUIPOS`, activos por trabajador.
- **Candidato inequívoco:** una sola solicitud CRM compatible por DNI + grupo + ventana + (área).
- **Reconstruido verificable:** candidato inequívoco + coincidencia de artículos/series.
- **Ambiguo:** más de una solicitud compatible.
- **Sin coincidencia:** sin DNI utilizable o sin candidato.

## Anexo D — Estado de entregables

| Entregable | Estado |
|---|---|
| Conexión verificada | Sí |
| Volumen histórico real | Sí (5,374 OT) |
| Distribución año/mes/motivo/estado | Sí |
| Campos personalizados reales | Sí (4, con `customfield_id`) |
| Evidencia de relación Solicitud-OT | Sí: no existe vínculo directo |
| Resultados de reconstrucción | Sí (candidatos por DNI/fecha/área) |
| % de cobertura de vinculación | Sí (techo ≈40%; 0% directo) |
| Solicitudes a recuperar | Sí (B: 10,438 desde 2023-01-01) |
| Estrategia histórica | Sí (B recomendada) |
| Vínculos futuros | Sí (campo obligatorio + tipo movimiento) |
| Sincronización incremental | Sí (`last_modified_time` + solape) |
| Modelo de persistencia | Sí (`TrasladoActivos` + OT/Ítems) |
| Excepciones y limitaciones | Sí |
| Decisiones pendientes | Sí |

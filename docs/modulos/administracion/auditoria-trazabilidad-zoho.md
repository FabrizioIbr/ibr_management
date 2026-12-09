# Auditoría de trazabilidad entre solicitudes CRM, OT y activos

**Corte de evidencia:** 2026-12-02. **Alcance de esta auditoría:** revisión documental y estática del repositorio. No se ejecutaron consultas a Zoho o SQL durante esta fase, ni jobs, migraciones o cambios de configuración.

## 1. Resumen ejecutivo

La trazabilidad histórica solo puede reconstruirse parcialmente. El descubrimiento previo de Inventory encontró 5,374 OT y 10,438 solicitudes relevantes desde 2023; no encontró un identificador de solicitud, ticket o Kardex en las OT inspeccionadas. Con DNI, motivo y ventana temporal −2/+7 días se obtuvieron 1,375 OT con un candidato único (39.0%); un desempate adicional por área elevó el estimado a 1,409/3,525 (40.0%). Son candidatos, no vínculos confirmados. La precisión real de esas relaciones no se midió con una muestra etiquetada independiente.

Hay más evidencia de persona y activo en CRM: `SOLICITUD_FINANZAS` tiene campos de fechas, estado, ubicación y lookup a Kardex; `Sin_t_tulo3` tiene el subformulario `DETALLE_DE_EQUIPOS` con clase de activo, identificador/serie y fechas. Sin embargo, la prueba documentada encontró Kardex incompletos y solo 1 coincidencia de serie en 4 OT examinadas. Un SKU o tipo de equipo no identifica una unidad individual.

El código actual importa solicitudes y Kardex de CRM bajo flujos de Ceses, pero no implementa consulta ni persistencia de Transfer Orders de Inventory. `EmpleadoPeriodos` archiva períodos cuando el sync de Buk detecta un reingreso; no existe evidencia de que sea un historial laboral exhaustivo. El nuevo portal no debería mostrar una ausencia de solicitud como prueba de ausencia de activos ni convertir candidatos históricos en relaciones confirmadas.

La recomendación es mantener la conciliación histórica como una vista explicable, global por empleado/período, con revisión humana para evidencias insuficientes. Para operaciones nuevas, capturar en cada OT una referencia inmutable al ID de registro CRM y un tipo de movimiento explícito; en cambios ambas OT deben compartir la misma solicitud y señalar asignación o desasignación. Esta propuesta requiere validar el proceso con Administración y acceso de configuración Zoho; no se modificó Zoho.

## 2. Estado real de las fuentes

### 2.1 Evidencia y límites

| Fuente | Evidencia disponible | Lo que no se verificó en esta fase |
|---|---|---|
| Zoho CRM | `docs/historico/ceses-liquidaciones/descubrimiento-zoho.md` (2026-11-30) documenta metadata, picklists y consultas de muestra. El descubrimiento de Inventory del 2026-12-02 documenta conteos y consultas previas. | Lectura en vivo, cambios ocurridos después de esos cortes y cobertura exacta actual. |
| Zoho Inventory | `docs/modulos/administracion/descubrimiento-zoho-inventory.md` registra 5,374 OT, campos nativos/custom y resultados de una conciliación exploratoria. | Repetir conteos, recuperar payloads de detalle, comprobar límites contractuales de API, Deluge/workflows o eliminaciones físicas. |
| SQL/iBr | Revisión de entidades, configuración EF y servicios actuales. | Conteos y nulos reales de `Employee`, `EmpleadoPeriodos`, `TrasladoActivos`, `ZohoKardex` y expedientes; no hay sesión SQL disponible. |
| Motor de conexiones | Código y documentación de implementación/diagnóstico. | Ejecución de jobs o prueba de una conexión Inventory; deliberadamente no se ejecutó ningún job. |

Las consultas previas se describen como lecturas acotadas. Para cualquier repetición, usar scopes de solo lectura, filtros/paginación y muestreo anonimizado; no imprimir tokens, DNI ni nombres. El documento de descubrimiento de Inventory es evidencia previa, no una consulta ejecutada ahora.

### 2.2 Zoho CRM: solicitudes

El nombre exacto de módulo es `SOLICITUD_FINANZAS` (“SOLICITUD DE TRASLADO”). Su campo `Name` se usa como DNI en la búsqueda documentada; los campos relevantes incluyen `NRO_SOLICITUD`, `TIPO_DE_SOLICITUD`, `DETALLE_DE_SOLICITUD`, `ESTADO_GENERAL`, `FECHA_Y_HORA_DE_SOLICITUD`, `FECHA_ESTIMADA_DE_ATENCION`, `FECHA_Y_HORA_DE_ATENCION`, fechas de rechazo/desistimiento/cese/ingreso, `ID_KARDEX`, sede, origen/destino y `EQUIPO_A_ENTREGAR_O_RECOGER` (texto, no una lista de seriales). El Kardex es otra fuente relacionada y mantiene los detalles de equipos.

No asumir que el campo `Modified_Time` ofrece una marca incremental confiable para esta fuente: el descubrimiento CRM de 2026-11-30 señala que no se devolvía en la lectura de lista/búsqueda revisada. `Last_Activity_Time` no es fecha empresarial del evento.

Los ocho detalles relevantes observados (nombres exactos del picklist `DETALLE_DE_SOLICITUD`) se agrupan así:

| Clase | Valor CRM |
|---|---|
| ENTREGA | `SOLICITUD DE ASIGNACION`; `SOLICITUD DE ASIGNACION EN SEDE`; `SOLICITUD DE ASIGNACION TEMPORAL` |
| CAMBIO | `SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO)`; `SOLICITUD DE ASIGNACION Y DESASIGNACION (CAMBIO) EN SEDE` |
| RECOJO | `SOLICITUD DE DESASIGNACION`; `SOLICITUD DE DESASIGNACION POR CESE`; `SOLICITUD DE DESASIGNACION POR CESE EN SEDE` |

El picklist contiene además `SOLICITUD DE DESASIGNACION EN SEDE` y `SOLICITUD DE DESASIGNACION TEMPORAL`; el conteo publicado para ocho tipos no permite confirmar aquí si estos se excluyeron intencionalmente. Hay que validar con negocio la taxonomía y el alcance antes de usarla como filtro. La clase debe derivarse de `DETALLE_DE_SOLICITUD` más ubicación/atributos, no de una traducción heurística del campo libre.

### 2.3 Zoho Inventory: transfer orders

El corte documentado contiene **5,374 OT** entre 2023-06-21 y 2026-12-01; **3,525** son ENTREGA (811), CAMBIO (2,113) o RECOJO (601). Los 1,849 restantes incluyen 1,805 TRASLADO INTERNO y 44 OBSOLETO. Hay 8,582 unidades en todas las OT, 5,895 en el alcance de tres motivos. Entre las 3,525 OT del alcance, 2,154 (61.1%) tienen DNI utilizable y 1,371 (38.9%) llevan DNI `0`/no utilizable.

Los campos reportados incluyen ID y número de OT, `date`, `created_time`, `last_modified_time`, estado, descripción, ubicaciones origen/destino, cuatro campos personalizados (motivo, área, diagnóstico y documento), líneas de artículo, SKU/ID, cantidad transferida/solicitada y `serial_numbers` cuando existen. El descubrimiento previo no encontró referencia directa a solicitud, ticket ni Kardex en las OT revisadas. Menciones textuales como `SR-` no son clave relacional.

El corte temporal debe tratarse con cuidado: las OT de 2023–2024 son 11 (0.2%); 2025–2026, 5,363 (99.8%). Eso limita lo esperable de una conciliación anterior a la adopción operativa de Inventory, pero no prueba por sí solo que jamás existan movimientos previos fuera del universo consultado.

### 2.4 Código del repositorio

- `TrasladoActivos` representa solicitudes `SOLICITUD_FINANZAS`, con `ZohoRecordId` único, documento, fechas, estado, datos de movimiento, lookup opcional al Kardex y `CesadoID` opcional. El tipo del modelo permite reutilizar la solicitud; el servicio actual no es un catálogo global de solicitudes para Administración.
- `ZohoTrasladoSyncService.SyncByDocumentAsync` busca solicitudes por documento y persiste/actualiza por registro Zoho. Determina expediente de cese con fecha de cese exacta o ventana laboral; esto no es una conciliación con OT y no debe reutilizarse como tal.
- `ZohoKardex` y `ZohoKardexDetalle` admiten documento, ID de CRM, identificador/serie, tipo de activo, estado y fechas. El lector usa Search API por documento. Su existencia no demuestra la calidad/completitud del Kardex remoto.
- No se encontró entidad, lector ni job de `TransferOrder` de Inventory en el código revisado. El autenticador CRM existente usa `Zoho-oauthtoken` en `ZohoKardexReader`; la autenticación de Inventory debe validarse por separado antes de diseñar reutilización.
- `IntegrationRunner` y el planificador existentes son infraestructura potencial para una futura integración. La documentación `motor-conexiones-implementacion.md` indica que aún no hay procesos compuestos ni Zoho Inventory. No ejecutar el planificador para esta auditoría.

## 3. Calidad de datos

| Señal | Resultado publicado | Lectura correcta |
|---|---:|---|
| DNI utilizable en OT de alcance | 2,154/3,525 (61.1%) | Límite inicial para búsqueda por documento, no cobertura de relaciones. |
| DNI no utilizable (`0`) | 1,371/3,525 (38.9%) | Requiere otras evidencias; nunca imputar por nombre sin revisión. |
| OT con candidato único sin desempate de área (−2/+7) | 1,375/3,525 (39.0%) | Candidato individual, sin garantía de asignación uno-a-uno/global. |
| OT con más de un candidato | 349/3,525 (9.9%) | Ambigüedad observada por el método publicado. |
| OT con DNI válido sin candidato | 430/3,525 (12.2%) | Puede incluir movimientos internos mal clasificados, datos faltantes o solicitud no recuperada. |
| Coincidencia de serie con Kardex en prueba | 1/4 | Muestra demasiado pequeña para estimar cobertura/precisión. |
| Referencias directas a CRM en OT | 0% reportado | No se encontró campo o referencia utilizable en la inspección documentada. |

La calidad de campos de Inventory fue descrita como buena para fecha de OT y motivo; media para DNI/área/ubicación; baja-media para Kardex; baja para referencia libre. La etiqueta `status=void` no debe excluirse del historial: conserva evidencia de cancelación. Se reportan dos anuladas y tres transferencias con cantidad transferida cero; el conteo exploratorio también identifica casos parciales. Deben distinguirse cancelación, parcialidad y transferencia efectiva.

**Inconsistencia de conteo CRM por resolver:** descubrimiento CRM del 2026-11-30 informa 24,509 filas en `SOLICITUD_FINANZAS`; descubrimiento Inventory del 2026-12-02 informa 24,570 solicitudes totales y 14,327 relevantes. Son cortes y/o criterios distintos; la diferencia es 61. No combinar como si provinieran de una consulta única. Recalcular con mismo filtro, fecha y definición antes de estimar importación.

## 4. Auditoría temporal

La fecha empresarial preferida depende del evento y debe preservarse en columnas separadas:

| Evento | Campo preferido | Alternativa / cautela |
|---|---|---|
| Solicitud creada | `FECHA_Y_HORA_DE_SOLICITUD` | No sustituir por `Last_Activity_Time` ni `Modified_Time`. |
| Solicitud atendida | `FECHA_Y_HORA_DE_ATENCION` | Puede describir cierre del flujo y no instante físico del traslado. |
| Traslado | `transfer_order.date` / fecha efectiva si Inventory la ofrece en el detalle | `created_time` es auditoría de creación, no movimiento; `last_modified_time` es auditoría de edición. |
| Período laboral | fecha de ingreso/cese confirmadas por Buk o expediente | La fecha de solicitud de activos no reemplaza fecha laboral. |

El descubrimiento previo reporta `last_modified_time` muy posterior a `date` en ejemplos de OT, así que sirve para sincronización incremental con solape, no para emparejar eventos empresariales. En CRM el campo `Modified_Time` no se confirmó en listados revisados.

La prueba agregada disponible cuantifica solo ventana −2/+7 días: 1,375 OT con candidato único antes de desempate por área y 1,409 tras el desempate reportado. El documento menciona exploraciones −7/+60 y −3/+15, pero no proporciona matrices comparables completas de cobertura y ambigüedad para ventanas de 0, ±3, ±7, ±15 y ±30 días ni ventanas asimétricas desde fechas distintas (solicitud vs atención). No se infieren cifras faltantes. La siguiente extracción debe publicar por ventana: solicitudes candidatas, OT asignadas, candidatos únicos/ambiguos/sin coincidencia y cardinalidad esperada por clase, por año, conservando la misma población y filtro.

## 5. Reingresos e historial laboral

El algoritmo no debe unir movimientos de dos períodos porque coincidan DNI. La clave de persona puede identificar al colaborador; la adjudicación del evento requiere además un período laboral compatible, y el recojo de cese puede caer después del cese. Se debe permitir una ventana de gracia de recojo configurable y respaldada por casos confirmados; no ampliar la ventana de asignación para subir artificialmente la cobertura.

El código de `BukSyncService` crea `EmployeePeriod` cuando detecta transición de inactivo a activo con nueva fecha de ingreso (o marca previa de cese). En el código actual solo asigna `EmployeeId`, `PreviousHireDate` y `TerminationDate`; aunque el modelo ya tiene `CompanyID`, `CesadoProcesoID`, `VinculoLaboralId` y `MotivoCese`, ese bloque no los rellena. El historial nace de detección de una transición en el sync, por lo que no prueba períodos previos si el sistema comenzó a observar al empleado después del reingreso, si el sync no vio la transición o si las fuentes de origen omitieron períodos. No hay conteo SQL de integridad disponible.

Antes de usarlo como filtro, medir por persona: empleado activo con `HireDate`, expedientes con par ingreso/cese, períodos con fechas completas, duplicados/solapamientos, DNI compartido por `EmployeeID`, y referencias a `CesadoProceso`. Contrastar con historial de Buk y solicitudes CRM anonimizadas. Un ejemplo 2024→2025→2026 del pedido es una simulación de requisitos, no un caso real probado. No se afirma haber encontrado un reingreso equivalente.

## 6. Trazabilidad de activos

El Kardex CRM es una fuente por trabajador con subformulario individual, pero no necesariamente un ledger inmutable. La API observada expone el estado y fechas actuales de asignación/desasignación; sin snapshots/eventos completos no se debe asumir que cada versión histórica se conserva. El modelo local `ZohoKardexHistorial` registra cambios observados por sincronizaciones, por lo que su alcance depende de cuándo se activó el sync.

La identidad más fuerte es serie/número de serie consistente entre OT y Kardex. Luego, un ID de activo inventariable con procedencia; después, SKU/tipo solo describe clase y no unidad. Ubicación, persona y secuencia temporal ayudan como evidencia complementaria, nunca sustituyen una serie inexistente. La cobertura real de serie por cada año/clase y de `ID_KARDEX` en solicitudes no está tabulada en los resultados disponibles; el 1/4 es únicamente una muestra pequeña.

No deducir “sin activos” porque falte solicitud ligada. Mostrar “sin evidencia enlazada en las fuentes consultadas” y la cobertura/fecha de última lectura.

## 7. Casos reales anonimizados y patrones de excepción

Los casos que se pueden presentar sin inventar son agregados o muestras anonimizadas del descubrimiento:

- **OT con DNI pero sin candidato:** 430 OT (12.2% de alcance) bajo la ventana/método documentado.
- **OT ambigua:** 349 con más de un candidato en el mismo método. No consta una resolución etiquetada para medir precisión.
- **Series discrepantes:** en cuatro OT de muestra, una serie coincidió con el Kardex y en varios el Kardex estaba vacío pese a que OT sí tenía series. Identificadores omitidos deliberadamente.
- **Movimientos internos mal tipificados:** la auditoría previa observó rutas almacén/taller/sede incluso con motivos de alcance; se necesita validar si son operaciones de colaborador antes de excluirlas.
- **Anulada/parcial:** el descubrimiento reporta dos OT `void`, tres con cantidad transferida cero y movimientos parciales; no hay IDs aquí porque no hacen falta para la conclusión.

No hay evidencia anonimizada suficiente para afirmar casos reales de reingreso, solicitud duplicada, solicitud atendida sin OT, DNI incorrecto o solicitudes simultáneas. La extracción siguiente debe buscarlos por patrones, enmascarar identidad y mostrar solo claves técnicas irreversibles o tokens de caso.

## 8. Algoritmo explicable propuesto

1. **Normalizar sin perder original:** almacenar valor fuente y normalización de DNI/fecha/ubicación/artículo. `0`, vacío y documento inválido son “sin DNI”, no una persona compartida.
2. **Resolver persona y período:** buscar `EmployeeID` por tipo+número de documento; si hay duplicidad, no adjudicar automáticamente. Construir períodos desde datos laborales confirmados y señalar la fuente/calidad de cada fecha. Nunca cruzar períodos separados por cese/reingreso.
3. **Excluir o clasificar no aplicable:** TRASLADO INTERNO/OBSOLETO no requiere necesariamente solicitud. Motivo de alcance con ruta puramente interna queda como excepción para revisión, no se fuerza a una persona.
4. **Formar candidatos por semántica:** solicitud de ENTREGA busca OT de asignación; RECOJO busca desasignación; CAMBIO requiere conjunto de hasta dos funciones complementarias. Usar origen/destino, sede, fechas y líneas para comprobar dirección. Motivo CAMBIO compartido no decide función.
5. **Aplicar ventana temporal simétrica por etapa de validación:** comparar solicitud y atención por separado con OT. Probar 0, ±3, ±7, ±15, ±30, además de ventanas asimétricas; conservar qué fecha base produjo el candidato. Cese permite excepción posterior al fin del período, claramente marcada.
6. **Resolver globalmente por colaborador y período:** seleccionar asignaciones uno-a-uno sujetas a cardinalidad esperada, sin reutilizar una OT. Para CAMBIO, seleccionar pareja complementaria si la evidencia soporta ambas; no aceptar dos OT solo por proximidad. Registrar movimientos adicionales como no asignados.
7. **Puntuar evidencia determinística y publicar razones:** referencia directa/ID CRM, serie común, período, dirección, detalle de solicitud, artículo, sede/área y desfase temporal. No usar IA generativa.
8. **Estados separados:** `Relación directa confirmada`; `Candidato único con evidencia fuerte`; `Candidato único con evidencia insuficiente`; `Múltiples candidatos`; `Sin coincidencia`; `No aplica`. Solo confirmación directa verificable o revisión humana crea relación confirmada. Conservar autor, fecha y evidencia de confirmación.

Una solicitud duplicada o cancelada, OT anulada, parcial, movimiento adicional o contradicción de serie cambia el estado/evidencia; no se descarta silenciosamente. Medir precisión con revisión ciega estratificada de muestras de todos los estados y años, con dos revisores y adjudicación de desacuerdos. Reportar precisión de confirmados y candidatos por separado, intervalo de confianza, desacuerdo y cobertura; auditar también una muestra aleatoria de “sin coincidencia” para estimar falsos negativos. Sin verdad histórica completa no puede calcularse recall total exacto.

## 9. Resultados cuantitativos disponibles

### Volumen de solicitudes por año y clase (reporte previo)

| Año | Clase | Solicitudes | Con alguna OT candidata | Cardinalidad exacta esperada candidata |
|---:|---|---:|---:|---:|
| 2025 | ENTREGA | 1,213 | 327 (27.0%) | 322 (26.5%) |
| 2025 | CAMBIO | 619 | 178 (28.8%) | 142 (22.9%) |
| 2025 | RECOJO | 566 | 340 (60.1%) | 315 (55.7%) |
| 2026 | ENTREGA | 629 | 306 (48.6%) | 300 (47.7%) |
| 2026 | CAMBIO | 741 | 250 (33.7%) | 190 (25.6%) |
| 2026 | RECOJO | 501 | 246 (49.1%) | 237 (47.3%) |

“Exacta esperada” significa una OT para ENTREGA/RECOJO y dos para CAMBIO; no significa relación comprobada. Desde 2023 se cuentan 10,438 solicitudes relevantes; por detalle, la fuente registra: asignación domicilio 2,378, asignación sede 2,335, desasignación domicilio 1,709, cambio domicilio 1,228, cambio sede 1,120, cese sede 47, cese domicilio 6 y temporal 2. Estos ocho subtotales suman **8,825**, una diferencia de **1,613** respecto del total relevante publicado. Debe reconciliarse por criterio, categoría o corte temporal antes de usar la distribución; tampoco cuadra automáticamente con los ocho valores enumerados de `DETALLE_DE_SOLICITUD`.

### Cobertura vs precisión

| Métrica | Estado |
|---|---|
| Cobertura candidata OT | 1,409/3,525 (40.0%) techo estimado tras desempate por área. |
| Relaciones directas confirmadas históricas | 0% reportado en OT observadas. |
| Precisión verificada de candidatos | No medida con conjunto de verdad independiente. |
| Cambios con dos OT verificadas | No disponible; el reporte da cardinalidad candidata por solicitud, no verificación física global. |
| Movimientos contradictorios/reingresos con casos reales | No cuantificado. |
| Mejora contra método DNI+motivo+fecha previo | No calculable: faltan resultados comparables por ventana y muestra validada. |

## 10. Limitaciones y riesgos

- Candidatos aislados pueden competir por una misma OT y sobrecontar relaciones; se debe recomputar globalmente antes de presentar resultados en portal.
- Ventanas amplias suben cobertura y ambigüedad. Sin truth set, más candidatos no significan mejor resultado.
- Un DNI errado o reutilizado, períodos laborales incompletos y OT registradas tarde causan enlaces a la persona/período equivocado.
- Kardex, referencias a solicitud, seriales y estados pueden ser parciales o sobrescritos; el historial local solo cubre lo observado por el sync.
- Cambios de picklist y diferencia 24,509 vs 24,570 exigen congelar población y definición antes de reproducir números.
- DNI, nombres, domicilios, teléfonos y activos son datos sensibles. Portal con política explícita por endpoint, mínimo privilegio, enmascarado por defecto y auditoría de confirmaciones. Mantener el guard de escritura para cualquier confirmación persistida; suplantación siempre de solo lectura.
- No se inspeccionó automatización CRM→Inventory ni se probó configuración administrativa de Zoho. El proceso futuro necesita validar qué campos pueden ser obligatorios y por qué excepción.

## 11. Solución para operaciones futuras

Campos recomendados en Inventory:

1. **ID interno del registro CRM (`SOLICITUD_FINANZAS.id`) obligatorio para ENTREGA/CAMBIO/RECOJO.** Es estable y no depende del formato/renumeración de `NRO_SOLICITUD`; guardar también el número legible solo para operación humana.
2. **Función del movimiento (`ASIGNACION` / `DESASIGNACION`) obligatoria para CAMBIO.** Puede ser opcional o derivable en los otros tipos, pero debe persistirse explícitamente si el proceso permite excepciones.
3. DNI/área/ubicación y series siguen siendo datos operativos de validación, no claves sustitutas.

Ambas OT de un cambio comparten el ID CRM y difieren en función. TRASLADO INTERNO/OBSOLETO conserva flujo independiente y no exige solicitud. Para no interrumpir operaciones, desplegar en modo observación con campos opcionales, medir faltantes y documentar excepciones; luego piloto con un equipo, capacitación y validación del formulario/automatización; hacer obligatorio solo en motivos de alcance cuando exista ruta de excepción y rollback operativo. Si la obligatoriedad nativa condicional no está disponible, validar una regla/workflow Deluge con administradores. No se hizo ninguna modificación en Zoho.

## 12. Modelo funcional y técnico recomendado

- **No duplicar solicitudes:** reutilizar `TrasladoActivos` como fuente local de solicitudes CRM, condicionado a separar el servicio de lectura de catálogo del flujo específico de Ceses y a no depender de `CesadoID`.
- **No asumir que un FK único resuelve toda la conciliación:** relación histórica puede permanecer sin vínculo; entidades nuevas de OT/ítems y una entidad explícita de vínculo/evidencia (posiblemente N:M para excepciones) requieren diseño de esquema y aprobación previa. Las relaciones confirmadas y candidatas deben ser estados diferentes.
- **Activos:** reutilizar `ZohoKardex`/detalle como fuente complementaria con frescura/cobertura visible. No copiar datos del expediente de cese al historial de activos.
- **Persona/período:** usar `Employee` y expedientes/períodos existentes como señales laborales, después de medir completitud; guardar referencia al período adjudicado y fuente/certeza.
- **Portal Administración:** historial por colaborador → períodos → solicitudes/OT → líneas/series; indicadores de cobertura temporal; filtros por estado de conciliación; advertencias de DNI inválido, contradicción, duplicidad, parcialidad y fuera de período; cola de revisión manual. Distinguir “no hay vínculo encontrado” de “no tiene activos”. Toda escritura de confirmación pasa por `IImpersonationWriteGuard.EnsureCanWriteAsync`; cada endpoint lleva policy explícita. Solo Radzen y español en UI.
- **Integración:** preparar conexión/endpoints de Zoho Inventory en el Motor de Conexiones e incremental por `last_modified_time` con solape e idempotencia, tras validar API/auth scopes. CRM no debe asumir la misma estrategia incremental. No crear un planificador paralelo ni correr jobs reales durante análisis.
- **Privacidad:** DNI enmascarado por defecto; acceso a identificadores completos solo para roles con necesidad operativa, con auditoría y retención definida.

## 13. Plan de implementación por fases

1. **Cerrar calidad de evidencia:** repetir lecturas acotadas de solo lectura con fecha de corte; conciliar los 61 registros de diferencia CRM; medir nulos/series/referencias y cobertura laboral desde SQL; documentar scopes y límites.
2. **Validar reglas con operaciones:** confirmar ocho tipos, tratamiento de dos detalles adicionales, semántica de CAMBIO, movimientos internos, gracia post-cese y excepciones.
3. **Prototipo analítico fuera de escritura:** construir export anonimizado y algoritmo determinístico global; matriz de ventanas y muestras revisadas; reportar precisión/cobertura antes de persistir nada.
4. **Diseño aprobado:** definir modelo de OT, ítems, vínculos, evidencias, políticas, privacidad, índices y retención. Si cambia esquema, solicitar autorización y entregar migración SQL idempotente antes de implementación.
5. **Captura futura:** introducir referencia CRM y tipo de movimiento en modo observación, piloto y obligatoriedad gradual condicionada por motivo.
6. **Integración y portal:** sync incremental vía Motor de Conexiones; validar idempotencia, anulaciones y parciales; UI de lectura y cola de revisión. Toda acción de escritura guardada y denegada bajo suplantación.
7. **Operación:** revisar precisión por estrato, medir deriva y falsos enlaces, monitorear frescura y excepciones; permitir reversión/auditoría de confirmaciones.

### Evidencias locales consultadas

- `docs/modulos/administracion/descubrimiento-zoho-inventory.md` (descubrimiento previo de Inventory, corte 2026-12-02).
- `docs/historico/ceses-liquidaciones/descubrimiento-zoho.md` (Zoho CRM, corte 2026-11-30).
- `docs/modulos/ceses-liquidaciones/modelo-datos.md`, `docs/historico/ceses-liquidaciones/diagnostico-fase1.md` y documentos de implementación de Ceses/Liquidaciones.
- Entidades y configuraciones de `TrasladoActivos`, `ZohoKardex`, `Employee`, `EmployeePeriod`; `ZohoTrasladoSyncService`, `ZohoKardexReader`, `ZohoKardexSyncService`, `BukSyncService` y el Motor de Conexiones.


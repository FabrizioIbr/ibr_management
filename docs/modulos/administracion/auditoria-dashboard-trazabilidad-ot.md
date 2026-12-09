# Auditoría del Dashboard de trazabilidad de OT

**Corte:** 2026-12-03, hora Lima. **Modo:** consultas reales de solo lectura y actualización cuantitativa del diseño aprobado parcialmente. Se consultaron de nuevo cabeceras Inventory y solicitudes CRM; no se descargaron detalles de las miles de OT ni miles de Kardex, no se repitió el método C exhaustivo y no se modificó código productivo, Zoho, Buk ni SQL. Los secretos se leyeron mediante `IConfiguration` y User Secrets de `src/Ibr.Web`; no se listaron ni imprimieron. No se ejecutó `dotnet user-secrets list`.

## 1. Resumen ejecutivo

La consulta paginada devolvió **5,385 cabeceras de OT**; **3,535** corresponden al alcance: **811 ENTREGA, 2,123 CAMBIO y 601 RECOJO**. Se consultaron **8,366 solicitudes CRM** de los ocho tipos empresariales definidos, con fecha de atención entre 2023 y el corte, todas con ID CRM distinto.

El cotejo documental real entre cabeceras y solicitudes CRM, empleados SQL y colaboradores activos Buk identificó **1,881 OT** con un documento no vacío que coincide en al menos una fuente, **279** con documento presente que no coincide en ninguna y **1,375** con campo vacío o literal `0`. Por tanto, bajo el criterio conservador de identificabilidad empleado aquí, **1,654 OT carecen de documento identificable** (1,375 ausentes/`0` + 279 no corroboradas). No se infiere que los 279 sean documentos inválidos: quedan sin identificación con las fuentes y corte consultados.

El método B produjo **1,540 OT candidatas** vinculadas a **1,306 solicitudes CRM distintas**. Son candidatos, no relaciones confirmadas. La clasificación final, sin duplicar OT, es: 1,008 candidatas únicas sin conflicto (ENTREGA/RECOJO), 418 CAMBIO con ambas funciones candidatas, 23 CAMBIO con una función candidata, 24 conflictos reales de cardinalidad, 67 OT con solicitudes CRM alternativas, 301 con dirección indeterminada, 40 sin coincidencia y 1,654 sin documento identificable. Estas categorías suman exactamente 3,535.

En `TrasladoActivos` hay **2 de las 1,306 solicitudes candidatas**, ambas con `CesadoID`; **1,304 faltan**. La tabla contiene 15 registros en total, 12 con `CesadoID`. No se insertó ni actualizó ninguna fila.

## 2. Conexiones y consultas ejecutadas

| Fuente | Consulta real de solo lectura | Resultado |
|---|---|---|
| Zoho CRM | OAuth existente mediante `IZohoAuthService`; metadata documental y búsqueda particionada por los ocho detalles empresariales y año de `FECHA_Y_HORA_DE_ATENCION` (2023-2026), con campos de documento, tipo, estado y fecha | 8,366 filas; 8,366 IDs distintos. Particionar por año evita el límite de resultados de búsqueda sin enumerar el módulo completo. |
| Zoho Inventory | OAuth independiente desde configuración y endpoint paginado `/transferorders`, `per_page=200`; solo cabeceras | 5,385 registros devueltos. No se consultaron detalles de OT ni líneas/Kardex masivos. |
| SQL Server | Conexión configurada con intención `ReadOnly`; inspección de catálogo de solo lectura para localizar tablas/campos reales y SELECT de `Empleados` y `TrasladoActivos` | 1,224 empleados con tipo y número no vacíos; SELECT agregado de TrasladoActivos: 15 filas, 12 con `CesadoID`. |
| Buk | Cliente existente y token de `IntegrationConnections`; endpoint de empleados activos con `Accept: application/json` | 919 colaboradores activos con documento. |

Configuración cargada sin mostrar valores: `Zoho:ClientId/ClientSecret/RefreshToken`, `Zoho:Inventory:*`, `Integrations:Buk:Main:Token` y `ConnectionStrings:Default`. CRM autenticó correctamente. Inventory autenticó correctamente. Buk respondió tras enviar el encabezado Accept esperado por el cliente. SQL respondió a las consultas. No se persistieron datasets con documentos, nombres o IDs personales en el repositorio.

La metadata de CRM mostró `Name` como texto documental y `TIPO_DE_DOCUMENTO` como campo de tipo texto. En la cabecera de Inventory se observó el campo personalizado de número de documento como texto y no se halló campo de tipo documental en esa cabecera. En SQL se usaron `Empleados.NumeroDocumento` y `Empleados.TipoDocumento`; en Buk, los campos documentales del endpoint de empleados activos. La lista de tipos observados en CRM no se normalizó durante la comparación.

## 3. Universo de OT

Se filtró exclusivamente por los motivos ENTREGA, CAMBIO y RECOJO; se excluyeron TRASLADO INTERNO, OBSOLETO y ASIGNACION EVENTUAL. Las cifras de OT son conteos de registros de cabecera devueltos por la API; no se afirma unicidad de ID de Inventory porque la corrida no emitió una verificación distinta de IDs.

| Motivo | 2023 | 2024 | 2025 | 2026 al corte | Total | % universo |
|---|---:|---:|---:|---:|---:|---:|
| ENTREGA | 1 | 8 | 313 | 489 | **811** | 22.9% |
| CAMBIO | 0 | 0 | 606 | 1,517 | **2,123** | 60.1% |
| RECOJO | 0 | 0 | 334 | 267 | **601** | 17.0% |
| **Total** | **1** | **8** | **1,253** | **2,273** | **3,535** | **100%** |

El universo se establece por la fecha de cabecera/atención utilizada para el corte. Se incluyen estados originales como `void` o `in_transit` si cumplen el filtro; son estados de Inventory y no se reinterpretan como confirmación o rechazo de trazabilidad. La API devolvió 5,385 cabeceras en total; el resto de motivos queda fuera de este análisis.

## 4. Auditoría documental

### 4.1 Campos y tipos observados

| Fuente | Tipo de documento | Número/documento | Observación |
|---|---|---|---|
| Inventory OT | No disponible como campo de tipo en la cabecera revisada | Campo personalizado de texto | Se mantuvo el literal como texto. No se aplicó límite de longitud, conversión numérica ni relleno de ceros. |
| CRM `SOLICITUD_FINANZAS` | `TIPO_DE_DOCUMENTO` (texto) | `Name` (texto) | Etiquetas literales observadas en el corte: `DNI` 8,102; `CARNET DE EXTRANJERIA` 248; `PASAPORTE` 2; `C.E` 4; `CEX` 8; `CE` 1; tipo nulo 1. No se consolidaron alias. |
| SQL `Empleados` | `TipoDocumento` | `NumeroDocumento` | 1,224 filas con ambos valores; 1,223 números distintos normalizados; un número está asociado a más de un `EmployeeID` y se conserva como colisión, sin fusionar personas. Tipos: `dni` 1,194 y `carnet_ext` 30. |
| Buk, empleados activos | Campos documentales del endpoint | Número de documento | 919 empleados activos con documento: `dni` 891 y `carnet_extranjeria` 28. |

Los tipos reportados son los valores observados en cada fuente; no se asumió que las etiquetas parecidas representen automáticamente la misma categoría. El campo de Inventory no permite determinar por sí solo si un número es DNI, carné de extranjería, pasaporte u otro documento.

### 4.2 Resultado de identificación en las OT

El cotejo se realizó en memoria, preservando el texto original. La comparación ignoró espacios y separadores de presentación, sin completar ceros ni convertir letras a números. `0`, vacío y nulo se trataron como ausencia. Una OT se considera identificable si su valor no vacío coincidió con alguna fuente consultada; la unión de fuentes no es aditiva por solapamientos.

| Resultado documental por OT | ENTREGA | CAMBIO | RECOJO | Total |
|---|---:|---:|---:|---:|
| Coincide con al menos una fuente (SQL, Buk activo o CRM) | 535 | 798 | 548 | **1,881** |
| Tiene valor, pero no coincide con ninguna fuente | 63 | 185 | 31 | **279** |
| Vacío, nulo o literal `0` | 213 | 1,140 | 22 | **1,375** |
| **Sin documento identificable** (las dos últimas filas) | **276** | **1,325** | **53** | **1,654** |
| **Total OT** | **811** | **2,123** | **601** | **3,535** |

Cruces por fuente (no sumables): SQL coincidió con 917 OT, Buk con 608 y CRM con 1,856; la unión identificó 1,881. Seis valores no habrían pasado la regla antigua de 7-9 dígitos; ninguno de esos seis se recuperó por coincidencia con las fuentes disponibles. Inventory no proporciona tipo documental para esos valores, por lo que no se puede concluir si son válidos, extranjeros o errores. La cifra de 1,654 responde a "identificable por evidencia disponible", no a una declaración de invalidez de los 279 documentos no corroborados.

## 5. Solicitudes CRM y universo elegible

Se consultaron los ocho detalles empresariales definidos: asignación a domicilio, asignación a sede, asignación temporal; cambio a domicilio y cambio a sede; desasignación a domicilio y las dos variantes por cese. No se incluyó asignación eventual. Las 8,366 solicitudes consultadas se distribuyen por año de atención así:

| Detalle CRM | 2023 | 2024 | 2025 | 2026 al corte | Total |
|---|---:|---:|---:|---:|---:|
| Asignación domicilio | 474 | 682 | 364 | 351 | 1,871 |
| Asignación sede | 1,147 | 903 | 582 | 79 | 2,711 |
| Asignación temporal | 0 | 0 | 1 | 1 | 2 |
| Cambio domicilio | 281 | 292 | 193 | 189 | 955 |
| Cambio sede | 199 | 226 | 263 | 401 | 1,089 |
| Desasignación domicilio | 470 | 361 | 454 | 425 | 1,710 |
| Cese domicilio | 2 | 3 | 0 | 0 | 5 |
| Cese sede | 9 | 9 | 2 | 3 | 23 |
| **Total** | **2,582** | **2,476** | **1,859** | **1,449** | **8,366** |

La búsqueda de conciliación consideró el conjunto de estados elegibles usado por la integración existente: ATENDIDO, ATENDIDO INCONCLUSO, ENTREGADO CARGO A TI, REVISADO POR TI, ENTREGADO CARGO A FINANZAS, CARGO REGISTRADO, EN TRASLADO y CARGO EMITIDO. 8,342 de las 8,366 filas están en esos estados. La extracción queda acotada a registros con fecha de atención en 2023-2026; no mide solicitudes sin fecha de atención ni anteriores a 2023.

## 6. Método B y clasificación mutuamente excluyente

Se recalculó método B usando coincidencia documental, detalle CRM compatible, dirección/función de movimiento inferida y diferencia de hasta ±3 días entre fecha de OT y `FECHA_Y_HORA_DE_ATENCION`. Las funciones son asignación (A) y desasignación (D). Para CAMBIO, la cardinalidad esperada es una OT A y una OT D para la misma solicitud; por ello dos OT de funciones complementarias no constituyen conflicto. Una OT con dirección indeterminada no se promueve a candidata de función. Ningún candidato se confirmó automáticamente.

Las categorías de esta tabla son excluyentes y las filas por año suman el universo de cada motivo:

| Motivo / año | Total OT | Sin documento identificable | Dirección indeterminada | Sin coincidencia | Candidata única sin conflicto | CAMBIO ambas funciones | CAMBIO una función | Conflicto real cardinalidad | Múltiples solicitudes candidatas |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| ENTREGA 2023 | 1 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 0 |
| ENTREGA 2024 | 8 | 0 | 0 | 0 | 7 | 0 | 0 | 0 | 1 |
| ENTREGA 2025 | 313 | 47 | 2 | 13 | 247 | 0 | 0 | 2 | 2 |
| ENTREGA 2026 | 489 | 229 | 1 | 4 | 251 | 0 | 0 | 0 | 4 |
| **ENTREGA total** | **811** | **276** | **3** | **17** | **506** | **0** | **0** | **2** | **7** |
| CAMBIO 2023 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| CAMBIO 2024 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| CAMBIO 2025 | 606 | 302 | 67 | 8 | 0 | 192 | 15 | 4 | 18 |
| CAMBIO 2026 | 1,517 | 1,023 | 230 | 7 | 0 | 226 | 8 | 4 | 19 |
| **CAMBIO total** | **2,123** | **1,325** | **297** | **15** | **0** | **418** | **23** | **8** | **37** |
| RECOJO 2023 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| RECOJO 2024 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| RECOJO 2025 | 334 | 16 | 0 | 3 | 284 | 0 | 0 | 14 | 17 |
| RECOJO 2026 | 267 | 37 | 1 | 5 | 218 | 0 | 0 | 0 | 6 |
| **RECOJO total** | **601** | **53** | **1** | **8** | **502** | **0** | **0** | **14** | **23** |
| **Total general** | **3,535** | **1,654** | **301** | **40** | **1,008** | **418** | **23** | **24** | **67** |

"Candidata única sin conflicto" es una OT con una única solicitud compatible y cardinalidad admisible; en CAMBIO se reporta por separado el conjunto con ambas funciones o con una sola. "Múltiples solicitudes candidatas" señala varias solicitudes CRM para una OT. "Conflicto real de cardinalidad" señala competencia por más de una OT en la misma función esperada; para CAMBIO, la competencia se evalúa por función, no por solicitud en conjunto. Ninguna categoría implica verdad de terreno.

| Dirección inferida | ENTREGA | CAMBIO | RECOJO |
|---|---:|---:|---:|
| Asignación (A) | 571 | 283 | 0 |
| Desasignación (D) | 15 | 286 | 586 |
| Indeterminada | 225 | 1,554 | 15 |

La dirección se infiere de ubicaciones/ruta y puede ser indeterminada en movimientos entre almacenes, taller u otras rutas que no describen claramente el traslado desde/hacia una persona. La tabla conserva esas OT en el universo y evita convertir una inferencia débil en vínculo.

## 7. Solicitudes candidatas e inventario local

### 7.1 Métricas por OT y por solicitud

| Métrica de candidatos | ENTREGA | CAMBIO | RECOJO | Total |
|---|---:|---:|---:|---:|
| OT con al menos una solicitud candidata | 515 | 486 | 539 | **1,540** |
| Solicitudes CRM distintas candidatas | 517 | 255 | 534 | **1,306** |
| OT con varias solicitudes alternativas | 7 | 37 | 23 | **67** |
| Solicitudes alternativas distintas asociadas a esas OT | 10 | 23 | 25 | **58** |

En ENTREGA, las 517 solicitudes se relacionan con 512 solicitudes de una sola OT y 5 con más de una OT candidata. En RECOJO, 506 solicitudes tienen exactamente una OT y 28 participan en solicitudes con múltiples OT candidatas. En CAMBIO, 255 solicitudes candidatas se componen de 234 con candidatos en ambas funciones, 16 solo con función A y 5 solo con función D. De las solicitudes CAMBIO con ambas funciones, 214 tienen exactamente una OT en cada función y 20 presentan más de una OT en al menos una función. Una misma solicitud CAMBIO puede contar correctamente con una OT de asignación y otra de desasignación.

Los 58 son IDs de solicitud distintos observados en los conjuntos de alternativas de OT ambiguas; no son filas para sumar a los 1,306 IDs del conjunto distinto global y los identificadores no se publican. Distribución por año de solicitud candidata: 2023 ENTREGA 1; 2024 ENTREGA 9; 2025 ENTREGA 250, CAMBIO 121, RECOJO 310; 2026 ENTREGA 257, CAMBIO 134, RECOJO 224. Total: 1,306.

### 7.2 Consulta de `TrasladoActivos`

Se comparó por SELECT el conjunto distinto de IDs CRM candidatos con la tabla local `TrasladoActivos`, sin modificar filas:

| Solapamiento de solicitudes candidatas | Solicitudes |
|---|---:|
| Candidatas ya existentes en `TrasladoActivos` | **2** |
| Candidatas faltantes | **1,304** |
| Candidatas existentes con `CesadoID` asociado | **2** |
| Filas totales actuales de `TrasladoActivos` | **15** |
| Filas actuales con `CesadoID` asociado | **12** |

Los dos registros existentes candidatos tienen `CesadoID`. No se actualizó ninguno. Antes de cualquier carga futura se debe preservar la semántica de Ceses y verificar el flujo que mantiene esta tabla.

## 8. Conciliación automática futura

Inventory entrega `last_modified_time` en las cabeceras y permite paginar `transferorders` con `page`/`per_page` (hasta 200 observado). Usar watermark con solape temporal, ordenar por modificación y hacer reconciliación periódica completa de estados/IDs; incluir `void` y detectar correcciones. Las eliminaciones físicas no fueron probadas.

CRM soporta paginación `page` + `page_token`, pero `Modified_Time` no se observó en la lectura revisada; `Last_Activity_Time` no es equivalente a modificación. No asumir filtro incremental. Validar `If-Modified-Since` por API y módulo; hasta entonces, reconsultar por fecha de negocio con solape y ejecutar reconciliación de catálogo de IDs. CRM e Inventory requieren credenciales OAuth independientes; no ampliar scopes sin autorización empresarial.

Flujo idempotente propuesto: guardar watermark por fuente; detectar alta/cambio; recalcular candidatos solo para OT/solicitudes afectadas y su vecindario de persona/fecha/motivo; versionar huella de evidencia para no duplicar propuestas; dejar pendiente aprobación; registrar aceptación/rechazo con actor, UTC, versión de evidencia y motivo. Rechazo no reaparece salvo evidencia nueva; vínculo confirmado no se sobrescribe. Si el origen contradice una confirmación, crear observación de revisión. Nunca escribir en Zoho. No correo.

Escenarios: (A) solicitud primero: su ingestión revisa OT abiertas compatibles; (B) OT primero: su ingestión busca solicitudes compatibles y reevalúa pendientes cuando cambie CRM. Usar una ventana de solape para modificaciones tardías. Ante 429, respetar `Retry-After`, checkpoint por página y reanudación; distinguir parcial de éxito total y limitar concurrencia. No correr jobs durante esta fase.

## 9. Modelo de datos mínimo

`TrasladoActivos` puede servir como lectura local de solicitud CRM: ya conserva ID remoto, tipo, estado, documento, fechas, ubicación, equipo, lookup Kardex y `CesadoID`. No es hoy un catálogo global dedicado al dashboard: su sync está orientado a ceses, relaciona expedientes por reglas laborales, tiene historial de estado y puede ser actualizado por ese flujo. Antes de reutilizarlo se debe comprobar su política de retención, filtros, permisos y que el dashboard no cambie ni borre `CesadoID`, estados, evidencias o historial administrativo.

Modelo mínimo a aprobar después de esta auditoría (no implementado):

| Entidad propuesta | Motivo y datos mínimos |
|---|---|
| `TransferOrderSnapshot` | ID/número OT único, fecha negocio, `last_modified_time`, estado Inventory, motivo, documento original, tipo si existe, área, origen/destino, descripción controlada, payload hash y fecha de consulta. |
| `TransferOrderLineSnapshot` (solo si detalle bajo demanda se aprueba) | OT, artículo/SKU, descripción, cantidad solicitada/transferida y series. Mantener separado de cabecera; no hidratar todo el Kardex. |
| `TransferOrderReconciliation` | OT, solicitud CRM candidata/confirmada, clase de relación (asignación/desasignación), estado local, versión de evidencia y restricción para impedir una OT confirmada en dos solicitudes simultáneas. Para CAMBIO, dos OT pueden compartir solicitud con función distinta. |
| `TransferOrderEvidence` | Tipo de señal, valor no sensible o hash/token, origen, fecha comparada, diferencia en días, dirección, resultado y versión. Evita guardar datos personales duplicados como evidencia libre. |
| `TransferOrderReviewAudit` | Acción confirmar/rechazar/reabrir/contradicción, usuario, timestamp UTC, motivo y versión anterior/nueva. Historial append-only para la acción administrativa. |

No crear tabla espejo de solicitudes si `TrasladoActivos` puede consultarse sin afectar Ceses. No duplicar tablas de Kardex. Las tablas nuevas requieren autorización de esquema y script idempotente transaccional; esta propuesta no autoriza migración.

## 10. Integración con Motor de Conexiones

Reutilizar `IntegrationConnection`, `IntegrationEndpoint`, `IntegrationRun`, `IIntegrationJob` y `IntegrationRunner`. El motor ya aporta cron/timezone, corrida manual/automática, paginación configurable, claim, estados `Success`/`PartialSuccess`/`Failed` y bitácora; la optimización documentada mantiene cero sondeos SQL durante espera inactiva. No crear planificador paralelo.

Diseño inicial: una conexión independiente por proveedor/autenticación y dos endpoints lógicos (OT Inventory y solicitudes CRM), más conciliación local disparada tras ingestión o como parte del job de solicitudes. Separar detalle OT como lectura bajo demanda o lote pequeño, no necesariamente endpoint periódico. La API Inventory no está integrada al código actual y usa header `Zoho-oauthtoken`; el autenticador OAuth genérico actual envía `Bearer`, por lo que requiere autenticador/adaptador Zoho específico. Buk conserva su autenticación `auth_token` configurada en Integration Engine; no hace falta consultar Buk para cada conciliación una vez que el vínculo documental local esté validado.

Registrar checkpoints por endpoint/página y clave externa; proteger concurrencia por proveedor; reintentos exponenciales respetando `Retry-After`; aplicar cambios solo a snapshots no confirmados; generar conflicto ante contradicción. Las APIs no comparten filtros ni paginación. No asumir que `IntegrationRun` por sí sola sea checkpoint de origen; su contrato actual guarda conteos/estado, no token de continuación.

## 11. Diseño funcional del Dashboard

Una sola página principal del portal Administración, sin implementación en esta fase. Indicadores: total OT de alcance; propuestas pendientes; relaciones confirmadas; múltiples candidatos/conflictos; con documento sin coincidencia; sin documento identificable. Mostrar siempre fecha de frescura y filtros de motivo, conciliación, estado Inventory y fecha.

DataGrid Radzen (`SchemaDataGrid`): N° OT, fecha, motivo, tipo/número de documento (enmascarado), colaborador localizado si hay correspondencia inequívoca, origen, destino, estado original Inventory, solicitud CRM y estado local de conciliación. Mantener visibles OT sin trazabilidad; estados `transferred`, `in_transit`, `void` no se confunden con candidato/confirmado.

Detalle MasterDetail o diálogo: cabecera; artículos/series disponibles; solicitud propuesta/confirmada; señales y fechas; alternativas; conflictos y estado de solicitudes; botones confirmar/rechazar con motivo. Aprobación individual primero. Lote solo para conjunto sin conflictos y con previsualización. Toda acción local auditable y protegida por política explícita; el servicio que escriba SQL debe ejecutar `EnsureCanWriteAsync`. Suplantación permanece solo lectura. Reutilizar Radzen, `PageHeader`, `SchemaDataGrid` y `SchemaForm` según convenciones; textos en español. No se implementa interfaz ahora.

## 12. Riesgos y limitaciones

- Los 5,385 registros de cabecera Inventory son filas devueltas por paginación; el conteo de IDs distintos de Inventory no se emitió, por lo que no se presenta como conteo de OT únicas.
- CRM se consultó por los ocho detalles y año de fecha de atención 2023-2026; no incluye solicitudes sin fecha de atención ni fechas anteriores. Es una población de búsqueda de candidatos, no un conteo total de CRM.
- No se consultó detalle de las miles de OT ni Kardex masivo; no se repitió método C. El dashboard debe hidratar detalle solo bajo demanda si se autoriza.
- El tipo documental no está disponible en la cabecera de Inventory. Seis valores que la regla antigua de longitud excluiría no coinciden con las fuentes cotejadas; su naturaleza sigue indeterminada.
- Las 279 OT con un valor documental no vacío sin coincidencia pueden corresponder a documentos ausentes de las fuentes actuales, registros inactivos, discrepancias o errores. Se contabilizan como no identificables para este corte, sin etiquetarlas inválidas.
- SQL tiene una colisión de documento entre empleados. El cruce es por documento y puede abarcar reingresos; no se dispuso de período laboral utilizable en esta consulta para resolverlos temporalmente.
- Las etiquetas de tipo CRM/SQL/Buk se reportan literalmente. No se equipararon automáticamente `C.E`, `CEX`, `CE`, `carnet_ext` y `carnet_extranjeria`.
- La dirección inferida por origen/destino no es evidencia de operación individual; 301 OT quedaron con dirección indeterminada y se excluyeron del vecindario de candidatos por función.
- Las candidaturas de método B no se validaron manualmente con Administración y no miden precisión. No confirmar vínculos automáticamente.
- El conteo SQL se ejecutó con intención ReadOnly. No se ejecutaron escrituras, migraciones, jobs ni cambios en las fuentes.

## 13. Siguientes pasos

1. Revisar con Administración una muestra anonimizada de casos candidatos, alternativas, rutas indeterminadas y conflictos, conservando las categorías separadas.
2. Acordar catálogo explícito de equivalencias de tipos documentales con fuentes laborales; revisar la colisión SQL y los 279 valores no corroborados sin modificar literales ni completar ceros.
3. Validar reglas de función A/D para rutas internas, estados void/in_transit y movimientos parciales con responsables operativos.
4. Con evidencia revisada, aprobar el modelo mínimo y la autorización separada antes de cualquier migración o implementación. Luego aplicar el diseño de pantalla única y su política/guard de acciones.

### Referencias

- `docs/modulos/administracion/auditoria-cuantitativa-zoho.md` - contexto de extracción previa; sus agregados no sustituyen los conteos nuevos de este documento.
- `docs/modulos/administracion/auditoria-trazabilidad-zoho.md` - auditoría documental y límites históricos.
- `docs/modulos/administracion/descubrimiento-zoho-inventory.md` - metadata y capacidades Inventory.
- `docs/integraciones/motor-conexiones-implementacion.md` y `docs/modulos/administracion/optimizacion-planificador-serverless.md` - motor y planificador.
- `docs/historico/ceses-liquidaciones/descubrimiento-zoho.md` - campos CRM/Kardex y evidencia de muestras.
- `src/Ibr.Domain/Entities/TrasladoActivos.cs`, `ZohoKardex.cs`, `Employee.cs`, `EmployeePeriod.cs`, `IntegrationConnection.cs`, `IntegrationEndpoint.cs`, `IntegrationRun.cs`.
- `src/Ibr.Infrastructure/Ceses/ZohoTrasladoSyncService.cs`, `src/Ibr.Infrastructure/Integrations/IntegrationRunner.cs`, `src/Ibr.Infrastructure/Buk/BukApiClient.cs`.


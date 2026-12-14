# Sistema visual — Portal de Remuneraciones

## Alcance y criterio

Este documento registra el sistema existente y los ajustes locales de interfaz de Remuneraciones. La vista es una herramienta operativa: la cola de incidencias y sus recomendaciones deben dominar la primera vista. Se preservan marca, contenido factual, acciones y contratos funcionales.

No define estilos globales ni modifica Indicadores, layouts, componentes compartidos, reglas empresariales o datos. Los cambios visuales de conciliación viven junto a `RemuneracionesConvenios.razor` en CSS aislado.

## Sistema existente

- Blazor Server y Radzen son la base de composición y controles.
- Los listados existentes usan `SchemaDataGrid`; las páginas de portal mantienen `PageHeader`.
- La paleta corporativa y sus tokens ya viven en `wwwroot/css/ibr-theme.css`: azul `--ibr-blue` / `--ibr-blue-strong`, rosado `--ibr-pink`, superficies, bordes, texto, estados y radios `--ibr-*`.
- La tipografía del sistema es Inter con fallback Segoe UI/system UI; los valores numéricos se presentan con cifras tabulares.
- El portal ya dispone de CSS aislado para saldos, solicitudes y gestión de alertas. Este trabajo no altera esos estilos comunes ni el tema global.
- La planificación de Control de Vacaciones aporta el patrón de panel lateral contextual, encabezado persistente y contenido operativo compacto. La Issue List adopta ese lenguaje de panel para revisar evidencia sin abandonar la cola.

## Auditoría de usabilidad

1. La conciliación mostraba seis tarjetas de igual peso antes de la tabla, consumiendo espacio que corresponde a atender incidencias.
2. El filtro no tenía etiqueta visible y los controles dependían de anchos en línea; la paginación carecía de una región accesible con nombre.
3. En el expediente, identidad, estado, saldos y corte de Buk aparecían como texto corrido. La búsqueda y la selección de colaborador tampoco tenían una agrupación clara.
4. Los formularios de regularización y varias pestañas contienen información densa. La mejora prioriza la legibilidad del contexto, sin mover ni modificar su flujo funcional.

## Decisiones visuales aplicadas

- Resumen compacto en una sola franja; pendientes y críticos retienen jerarquía sin seis tarjetas elevadas.
- Cola de incidencias, filtros y paginación tienen regiones semánticas y disposición adaptable.
- La búsqueda del expediente tiene etiqueta persistente y un grupo visual propio; el encabezado separa identidad, situación laboral, saldos y corte.
- El ajuste de derechos queda visualmente delimitado y conserva el contenido del antes/después.
- La conciliación usa `OperationalIssueList`, componente compacto y genérico de `Shared` preparado para futuras colas de operación. Agrupa por colaborador, expande hallazgos relacionados y presenta avatar/documento, tipo, prioridad, confianza, días y período.
- El buscador consulta nombre, documento e ID del colaborador; los filtros rápidos de tipo y estado se envían junto con la página al servicio existente. La cola no pagina ni filtra en el navegador.
- Las métricas distinguen colaboradores pendientes únicos (`EmployeesPending`), hallazgos con impacto de planificación (`PlanningImpacts`) y hallazgos que coinciden con los filtros (`Total`). La paginación indica el rango recibido del servidor.
- La incidencia abre un panel lateral con evidencia, diagnóstico, recomendación, simulación y la operación existente compatible para suspense y derechos adquiridos. El expediente usa tablas HTML compactas para períodos, solicitudes y movimientos, conservando los datos contables y de trazabilidad del grid anterior.
- Foco visible para teclado, movimiento breve solo en escritorio y controles, y respeto a `prefers-reduced-motion`.
- Los breakpoints reordenan indicadores, filtros y balances para pantallas estrechas. La tabla conserva su desplazamiento horizontal propio mediante el grid actual.

## Validación

La revisión del markup confirma que la secuencia de pestañas, handlers, permisos y operaciones existentes se mantiene; no hay `SchemaDataGrid` en la conciliación ni en el expediente de esta vista. La compilación focalizada de `Ibr.Web` pasó sin advertencias usando una ruta de salida aislada porque una instancia local ya abierta mantiene bloqueados los binarios normales. La página renderizada a 1440, 1024, 768 y 390 px queda pendiente de captura: no había puerto CDP de navegador disponible y no se detuvo ni reinició la instancia existente. No se incluyen cambios funcionales, SQL, dependencias ni cambios para Indicadores.

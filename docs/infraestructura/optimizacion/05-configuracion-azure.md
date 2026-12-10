# 05 · Configuración Azure, disponibilidad y costos

> No se accedió a Azure. Los recursos/cantidades de la sección inicial son reportados por el solicitante y requieren exportación de configuración y facturación para validar.

## Clasificación de opciones

| Opción | Aplicabilidad/evidencia | Costo/confirmación | Decisión diagnóstica |
|---|---|---|---|
| App Service B1 / Always On | B1, una instancia y Always On habilitado reportados. Always On conserva proceso para scheduler. | Precio comercial reportado USD 26.90/mes sin IGV, no verificado; confirmar factura y contrato Claro, sobre todo redondeo por hora, moneda y condiciones. | Preservar Always On. Revisar CPU/working set/latencia, no escalar de forma preventiva. |
| Azure SQL Serverless Gen5 | Reportado 0.5–1 vCore, 32 GB, auto-pause 60 min. | Computación según uso y almacenamiento/backups; tarifas dependen de región, moneda, redundancia y contrato. | Medir vCore-segundos/costo y pausa efectiva antes de comparar con provisionado. |
| `MinPoolSize=5` | En appsettings y aplicado por `AddInfrastructure`; valor efectivo desconocido. Pool puede mantener conexiones ociosas; comportamiento de auto-pause requiere validar proveedor/telemetría. | Ahorro potencial no cuantificado; latencia/cold-resume puede aumentar. | Experimento de staging con una variable; no cambiar aún. |
| Health Check `/health` | Controlador ejecuta `SELECT 1`; configuración del App Service desconocida. | Frecuencia puede activar consumo SQL continuamente. | Leer `healthCheckPath` y frecuencia. Separar liveness/readiness si necesario sin retirar monitorización de DB. |
| WebSockets/afinidad | Blazor Server necesita conexión persistente; afinidad es relevante en despliegue multiinstancia. No se verificó configuración del sitio. | WebSockets normalmente capacidad de plataforma; confirmar que la tarifa/plan de Claro no altera soporte. Varias instancias sí incrementan costo. | Mantener habilitado según configuración funcional. Una instancia actual minimiza complejidad; no escalar horizontal sin estrategia de estado/señales. |
| Application Insights | No se encontró instrumentación explícita en referencias principales; arquitectura lo plantea como proyectado. Puede estar añadido por agente/extensión fuera del repo. | Ingesta, retención, sampling y workspace pueden cobrar; free grant no implica uso ilimitado. Confirmar SKU/cuota/retención y contrato. | Revisar configuración/dependencias antes de habilitar. Sampling preservando errores, dependencias fallidas y transacciones de baja frecuencia. |
| Query Store | Azure SQL proporciona Query Store según tier/capacidad, pero estado y retención no verificados. | Almacenamiento de Query Store ocupa cuota de BD; confirmar límites/tier. | Consultar estado y captura; habilitar/alterar solo tras revisar costo/espacio y con autorización de operación. |
| Automatic Tuning | Puede recomendar/aplicar índices según disponibilidad/configuración del tier. Estado no verificado. | No asumir gratuidad de cómputo/almacenamiento adicional o cero riesgo. | Revisar policy y cambios automáticos actuales. Empezar en recomendaciones/manual review; no activar force-last-good-plan o create/drop automático durante diagnóstico. |
| Azure Advisor | Recomendaciones de confiabilidad/costo/rendimiento disponibles según suscripción y telemetría. | No implica cambiar recursos; confirmar ámbito y soporte de Claro. | Exportar recomendaciones con fecha y resource ID; evaluar contra uso real. |
| Log Analytics | Inventario/retención/ingestión desconocidos. | Ingesta GB, retención y exportación pueden costar. | Consultar volumen y política; filtrar logs de alta cardinalidad/sensibles, revisar retención. |
| Azure Monitor métricas/Activity Log | Métricas del recurso y activity events para SQL/app; retención/exportación depende configuración. | Métricas estándar y actividad no equivalen a exportación ilimitada. | Extraer 30 días y costo; correlacionar pause/resume con métricas. |
| Key Vault/Managed Identity | Despliegue documenta Key Vault y MI. | Operaciones de Key Vault y soporte/contrato deben confirmarse. | No alterar autenticación; inventariar dependencias/cargos. |
| Escalado vertical/horizontal | No hay evidencia de necesidad con baja adopción, CPU acumulada reportada baja y memoria modesta. | Mayor SKU/instancia sube costo y puede cambiar límites. | No escalar por defecto; justificar con saturación y SLO. |
| Aislamiento de workers | No existe host separado; jobs co-residen. | Requiere nueva instancia/servicio, despliegue y monitoreo. | Solo si correlación job→degradación UI y costo lo justifica. |

## Peligros específicos de pausa y reanudación

- SQL Serverless puede seguir ocupado por sesiones/conexiones, consultas legítimas, warm-up, health check, trabajos o actividad de tooling. `MinPoolSize=0` no demuestra pausa.
- `DatabaseWarmupService` y limpieza de corridas consultan al iniciar; reinicios pueden reanudar SQL.
- Scheduler optimizado evita sondeo periódico en inactividad, ventaja que debe conservarse.
- La primera lectura tras reanudación puede tardar más que la media reportada. El presupuesto `UiTimeout` (donde aplica), los reintentos de EF y el timeout de comando deben analizarse juntos; no incrementar timeout global como sustituto de observabilidad.
- Escrituras que agotan timeout requieren comprobar resultado/idempotencia antes de reintentar, especialmente ledger y sync.

## Checklist de lectura Azure/Claro

Obtener resource IDs y exportación JSON de SQL server/db (region, SKU, min/max capacity, auto-pause, zone redundancy, max size, backup retention), App Service/plan (SKU, Always On, healthCheckPath, WebSockets, ARR affinity, instances, slots), Diagnostic Settings, App Insights/workspace, Query Store/Automatic Tuning y Azure Advisor; exportar Usage/Cost por resource ID 6–12 meses. Solicitar a Claro moneda, descuentos, cargos por soporte, inclusión de Application Insights/Log Analytics, retención, egress, backups, impuestos, mínimo de facturación y límites del paquete.

## Modelo financiero pendiente

No hay datos suficientes para coste anual: falta factura por recurso, horas activas/vCore-s, storage facturable/backups, región/moneda y tarifa. No extrapolar USD 26.90 como costo total de plataforma hasta confirmar qué incluye. La plantilla de `docs/infraestructura/capacidad-costos/05-metricas-azure-requeridas.md` sirve de lista de extracción, no como dato verificado.

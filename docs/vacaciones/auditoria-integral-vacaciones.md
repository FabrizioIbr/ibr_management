# Auditoría integral del Portal de Vacaciones

**Corte:** 2026-12-10 · **Alcance:** revisión del árbol de trabajo actual, pruebas focalizadas locales y documentación. No se accedió a Azure SQL, bases productivas, Buk o Zoho; no se enviaron correos, no se hicieron sincronizaciones reales ni se modificaron reglas funcionales/datos. No se declara el portal listo para producción.

## Alcance y evidencia

Se revisaron controllers de vacaciones y planificación, servicios de equipo/planes/conciliación/envío, disponibilidad 7-8-15, reglas temporales, MPAV, proyección Ledger V2, posting/sync Buk, capacidades/tutoriales Ibri, componentes principales del portal y pruebas relacionadas. El árbol ya tenía cambios sin commit antes de comenzar; se preservaron. Las observaciones describen ese estado, por lo que no todas pueden atribuirse al último commit.

- **Comprobado:** fuente o prueba local verificable.
- **Riesgo:** escenario plausible que requiere más evidencia, no incidente demostrado.
- **Pendiente de validación:** necesita base real, proveedor externo, interacción autenticada, configuración efectiva o cobertura de prueba que no se ejecutó.
- Los estados de la matriz describen validación local de código/pruebas, no certificación productiva.

## Diagnóstico general

La arquitectura aplica defensas relevantes: controladores de lectura de Control de Vacaciones tienen políticas explícitas; los endpoints de equipo validan IBR y el servicio valida jerarquía; planes usan un gate compartido con sincronización, transacción, revalidación de disponibilidad y una búsqueda de plan confirmado para el reintento; scheduler/sync y posting Buk tienen cobertura unitaria; las recomendaciones de disponibilidad aplican la regla de prioridad temporal compartida. El Ledger V2 conserva la escritura como responsabilidad de movimientos y hay pruebas de proyección/idempotencia.

La revisión inicial detectó un defecto de codificación en textos del Centro de Planificación, cuatro fallos de pruebas Ibri por expectativas incompatibles con el alcance vigente y dependencias vulnerables en Web e Infrastructure. Se aplicaron cambios para VAC-001/002/003; la ejecución de pruebas posteriores está bloqueada por errores de compilación locales descritos abajo. No se halló con las pruebas anteriores una falla funcional contable demostrada. Permanecen sin verificación datos productivos, planes/requests reales de Buk, concurrencia en SQL Server y recorrido visual autenticado. **Estado de salida: VAC-001/002/003 modificados; validación de tests incompleta; VAC-004/005/006 siguen pendientes.**

## Hallazgos priorizados

### VAC-001 · Textos visibles con mojibake en planificación

- **Severidad/estado:** P2 — corregido en el presenter; ejecución de regresión bloqueada por errores de compilación preexistentes.
- **Módulo:** Control de Vacaciones / Centro de Planificación.
- **Ubicación:** [PlanningCenterPresenter.cs](/C:/Users/fabrizio.diaz/Desktop/proyectos/ibr_management/src/Ibr.Web/Components/Portals/ControlVacaciones/PlanningCenterPresenter.cs:624), líneas 624, 869, 877 y 893.
- **Descripción:** se corrigieron los literales runtime y comentario XML en `PlanningCenterPresenter.cs`, el comentario CSS, textos de `VacationFractionationAttributionService.cs`/`VacationFractionationPolicyService.cs` y comentarios de DTO/motor. La prueba `PlanningCenterPresenterEncodingTests` fija textos en español y rechaza `Ã`/U+FFFD.
- **Evidencia verificable:** diff de los archivos de presentación/fraccionamiento y prueba de regresión; el barrido de Web, Ibri y código de Vacaciones no protegido ya no encuentra secuencias mojibake. Persisten coincidencias dentro de servicios de Ledger V2 y posting/sync Buk; no se modificaron por la restricción explícita. Se preservó UTF-8.
- **Reproducción:** abrir la planificación individual en Control de Vacaciones, con los buckets que muestran explicación, o forzar la advertencia de adelanto/justificación; revisar las cadenas entregadas por el presenter.
- **Impacto:** texto no profesional y menor comprensión de prioridades, adelantos y advertencias. No modifica el cálculo.
- **Resolución:** corregidos textos detectados en el presenter, DTOs y servicios de fraccionamiento, incluidas “después”, “decisión”, “días”, “Salvación” y signos tipográficos; se agregó prueba de regresión. No se cambió cálculo ni regla funcional. Permanecen hallazgos en áreas protegidas de Ledger V2/Buk, listados como riesgo residual.
- **Prueba de aceptación:** prueba agregada, pendiente de ejecución por errores de compilación locales; validación visual autenticada sigue pendiente bajo VAC-006. La palabra de estado del código vigente es “Salvación”, que se preservó semánticamente.

### VAC-002 · Pruebas Ibri contradicen el alcance vigente y fallan

- **Severidad/estado:** P2 — expectativas actualizadas; ejecución bloqueada por errores de compilación locales.
- **Módulo:** Ibri en Control de Vacaciones.
- **Ubicación:** [IbriCapabilityRegistryTests.cs](/C:/Users/fabrizio.diaz/Desktop/proyectos/ibr_management/tests/Ibr.Tests/IbriCapabilityRegistryTests.cs:24) líneas 24, 45, 57 y [IbriAssistantRenderTests.cs](/C:/Users/fabrizio.diaz/Desktop/proyectos/ibr_management/tests/Ibr.Tests/IbriAssistantRenderTests.cs:27); catálogo actual en `src/Ibr.Web/Components/Ibri/Modules/Vacations/IbriVacationsModule.cs`.
- **Descripción:** las pruebas obsoletas ahora protegen el alcance V1: 2 categorías informativas, 4 tutoriales, 5 guías y 9 capacidades; prohíben el asesor, `vacations.mpav-advisor` y cualquier ID MPAV activo.
- **Evidencia verificable:** cambios en `IbriCapabilityRegistryTests` y `IbriAssistantRenderTests`; la línea base previa fue 4 fallos/233 aprobaciones de 237, causados por expectativas de asesor/12 entradas. La ejecución posterior quedó bloqueada antes de entrar a tests por compilación de Infrastructure.
- **Reproducción:** `dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationFractionationEngineTests|...|FullyQualifiedName~Ibri"` (el comando completo se conserva en historial de terminal de esta sesión; resultado 4 fallos).
- **Impacto:** la validación automatizada de Ibri queda roja aunque el catálogo observado coincide con el alcance documentado. Puede ocultar regresiones futuras si las expectativas no se alinean.
- **Resolución:** `IbriCapabilityRegistryTests` y `IbriAssistantRenderTests` verifican explícitamente los conteos y exclusiones del catálogo V1; se mantuvo la cobertura de render y aislamiento CSS.
- **Prueba de aceptación:** pruebas Ibri actualizadas para el catálogo vigente; pendientes de ejecución por errores de compilación locales. El asesor continúa fuera del catálogo activo.

### VAC-003 · Dependencias vulnerables reportadas por NuGet

- **Severidad/estado:** P1 — paquetes actualizados al parche corregido; exploitabilidad en este producto no evaluada.
- **Módulo:** cadena de suministro .NET que alcanza la aplicación.
- **Ubicación:** `src/Ibr.Infrastructure/Ibr.Infrastructure.csproj` ahora fija `Microsoft.Bcl.Cryptography 10.0.16`, `Microsoft.Extensions.Identity.Core 10.0.16` y `Microsoft.Extensions.Options.ConfigurationExtensions 10.0.16` (este último por NU1605 transitivo). Antes: Bcl 10.0.2 (transitivo en Web/tests), Identity.Core 10.0.0 (directo en Infrastructure), Options.ConfigurationExtensions 10.0.13.
- **Descripción:** advisory fija 10.0.16 como parche de ambos paquetes en la línea .NET 10; IdentityModel/OIDC/SqlClient continúan en sus versiones anteriores. La actualización es puntual; no se actualizó indiscriminadamente el grafo.
- **Evidencia verificable:** advisories [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) y [GHSA-47j5-f64q-w7xc](https://github.com/advisories/GHSA-47j5-f64q-w7xc); restauración focalizada exitosa; `dotnet list ... --vulnerable` no informa paquetes vulnerables en Domain, Application, Infrastructure, Api, Web ni Tests.
- **Reproducción:** ejecutar el comando anterior en los proyectos Web e Infrastructure con assets actuales.
- **Impacto:** incertidumbre de seguridad y de cumplimiento de dependencias en artefacto que contiene el portal. La relevancia concreta depende de componentes alcanzables y versiones corregidas compatibles.
- **Resolución:** directas/transitivas inspeccionadas con `dotnet nuget why`; versiones parcheadas y corrección de downgrade aplicadas. Inventario sin vulnerabilidades; las pruebas de auth, scope e integraciones no se pudieron repetir por los errores de compilación.
- **Prueba de aceptación:** inventario de proyectos sin vulnerabilidades conocido; validación runtime focalizada pendiente de compilar.

### VAC-004 · Consistencia con datos productivos no certificada

- **Severidad:** P1 — riesgo de salida a producción, pendiente de validación; no es incidente confirmado.
- **Módulo:** Ledger V2, sincronización Buk, saldos, conciliación y solicitudes.
- **Ubicación:** servicios `VacationFractionationService`, `VacationTeamService`, `BukVacationLedgerPostingService`, `VacationConsolidationOrchestrator`, `VacationConciliationService`, `PlanificacionEnvioService`; diagnóstico de solo lectura previo en `docs/infraestructura/optimizacion/06-diagnostico-produccion.sql`.
- **Descripción:** pruebas unitarias/SQLite no prueban que datos reales legacy estén completos, únicos, correctamente vinculados a vínculo/período, ni que todas las migraciones estén aplicadas. No se comprobó una conciliación de origen Buk → solicitud → reserva/consumo Ledger → plan/envío sobre una copia anonimizada de producción.
- **Evidencia verificable:** no hay extracto ni acceso productivo en esta auditoría; documentos de capacidad previos marcan conteos/índices/volúmenes reales pendientes.
- **Escenario de reproducción/validación:** tomar snapshot anonimizado autorizado; muestrear colaboradores nuevos, sin saldo, varios vínculos/períodos, 15.06 días, acumulados protegidos, vencimiento, truncas, solicitud dividida, cancelación/cambio Buk, apertura y compensación; reconciliar días fuente, ledger, reservas, planes y exportación.
- **Impacto:** posible discrepancia contable, reserva duplicada o falsa disponibilidad si existen datos incompatibles o faltan constraints/datos esperados. No se afirma que haya ocurrido.
- **Propuesta:** ejecutar consultas de reconciliación read-only y un dry-run en snapshot; registrar excepciones con evidencia antes de cualquier escritura correctiva.
- **Prueba de aceptación:** cero discrepancias inexplicadas; toda excepción tiene origen y resolución; ninguna operación cambia datos productivos durante auditoría.

### VAC-005 · Concurrencia y commit durable requieren entorno SQL Server

- **Severidad:** P1 — riesgo pendiente de validación.
- **Módulo:** escritura/edición/eliminación de planes y sincronización de vacaciones.
- **Ubicación:** `src/Ibr.Infrastructure/Vacations/VacationPlanningGate.cs`, `VacationTeamService.cs` (Planificar/Actualizar/Eliminar), `VacationFractionationConcurrencyLocks.cs`; pruebas de integración `VacationFractionationSqlServerTests`, `VacationPlanningGateSqlServerTests` y `VacationLedgerSqlServerConcurrencyTests`.
- **Descripción:** el servicio usa transaction execution strategy, gate compartido y locks al existir allocation; la batería local filtrada no ejercitó SQL Server real. SQLite no modela `sp_getapplock`, bloqueos de fila ni la semántica transaccional/retry Azure SQL. El resultado `Succeeded` no se ha confrontado con commit observado bajo fallo de conexión ambiguo.
- **Reproducción/validación:** en SQL Server de QA aislado, disparar guardados concurrentes iguales y solapados mientras inicia sync endpoint 3; inyectar fallo antes/después de commit y fallo de actualización secundaria de indicadores; volver a consultar por una conexión nueva y verificar único plan/IDs y distribución.
- **Impacto:** en escenario no cubierto podría haber rechazo no esperado, duplicación tras retry o diferencia entre respuesta al usuario y persistencia; la revisión de código y tests existentes reducen pero no eliminan el riesgo.
- **Propuesta:** ejecutar pruebas SQL Server existentes en base temporal aprobada; añadir caso de commit ambiguo/idempotencia y de indicador post-commit si falta en la suite.
- **Prueba de aceptación:** exactamente un plan/distribución durable por operación idempotente, respuesta coherente con estado persistido, liberación del lock y ledger/sync sin intercalado inválido.

### VAC-006 · Validación visual autenticada y responsive pendiente

- **Severidad:** P2 — pendiente de validación.
- **Módulo:** todas las pantallas de Control de Vacaciones e Ibri/tutoriales.
- **Ubicación:** `src/Ibr.Web/Components/Portals/ControlVacaciones/*.razor`, `src/Ibr.Web/Components/Ibri/Modules/Vacations/*.razor`, `wwwroot/js/ibri-tutorial.js` y CSS relacionado.
- **Descripción:** render tests cubren composición puntual, pero no interacción real de calendario, drawer/dialog, foco, navegación de pestañas, layout mobile, carga/error/vacío, JS tutorial ni guía visual con elementos reales.
- **Evidencia verificable:** no se ejecutó navegador ni sesión autenticada. Los tests Ibri fueron alineados con V1, pero no pudieron repetirse por errores de compilación locales.
- **Reproducción/validación:** QA autenticado por rol/portal a ancho desktop y móvil; recorrer saldos, planning, selección de período, editor de bloques, enviar, conciliar, filtros, modal de resolución y cada tutorial; ejecutar step anterior/siguiente, minimizar/cerrar y volver a abrir.
- **Impacto:** defectos de foco, acciones no disponibles, tutorial desalineado o estado confuso pueden escapar a la compilación.
- **Propuesta:** capturas/trazas guiadas en entorno QA, verificar cada selector/anchor usado por el tutorial y accesibilidad de teclado; registrar por viewport.
- **Prueba de aceptación:** no hay solapamientos ni controles inaccesibles; navegación y tutoriales reflejan el estado activo; cadenas en UTF-8; roles ven y ejecutan solo sus acciones permitidas.

## Matriz de funcionalidades

| Funcionalidad / escenario | Estado | Evidencia / límite |
|---|---|---|
| Motor fijo 7-8-15 y simulación de distribuciones | Validado (local) | `VacationFractionationEngineTests`, `VacationFractionationServiceTests`, EF/persistence; no certifica datos de producción. |
| Flexible heredada, política personalizada y adopción/atribuciones | Validado (local) | Tests de engine/service/policy/persistence; reglas con evidencia de vínculo/earning period. Casos de datos históricos reales pendientes. |
| Saldos decimales y precisión de asientos | Validado (local) | `VacationLedgerBalanceTests`, `VacationDecimalPrecisionModelTests`; pruebas SQL Server no ejecutadas. |
| Descanso continuo/fraccionado y reglas por período | Validado (local, parcial) | Tests de motor y temporal priority pasan; cruces reales de períodos/vínculos requieren fixtures de negocio y QA. |
| Prioridad temporal/vencimiento y mensajes de assessment | Validado (local) | `VacationPlanningTemporalPriorityTests`; escenarios con compromisos ambiguos/legacy en producción pendientes. |
| Carry/Freeze, días protegidos y acumulados | Pendiente de validación | Existe enum/regla y tests de motor, pero no se certificó matriz íntegra con configuración vigente y ejemplos autorizados. |
| Derechos truncos/adelantos y fecha real de consolidación | Pendiente de validación | Código/tests locales; requiere comparar fechas/evidencia Buk/C3 y casos reales anonimizados. |
| Colaborador nuevo/sin saldo y 15.06 días | Pendiente de validación | No hubo prueba específica con dato productivo/copia anonimizada para la lista completa del encargo. |
| Varios períodos y varios vínculos laborales | Validado (local, parcial) | Resolución/proyección y tests existentes; cadena completa y reconciliación real pendientes. |
| Restricción de planificación entre períodos y saldos insuficientes | Validado (local, parcial) | Availability + temporal priority tests; aceptación operacional requiere probar guardado con snapshot de datos reales. |
| Selección/creación/edición/eliminación de plan | Validado (local, parcial) | `VacationPlanDesgloseBolsasTests`, `PlanningDataSourceTests`; interacción de browser y commit SQL no verificados. |
| Duplicados, cruces, actualizaciones simultáneas y locking real | Pendiente de validación | Hay constraints/gate y pruebas SQL Server, pero las pruebas reales de SQL no se ejecutaron. |
| Persistencia transaccional y retry de commit ambiguo | Pendiente de validación | Patrón en código y tests existentes; no comprobado contra SQL Server/Azure SQL. |
| Refresco de indicadores tras commit y fallo secundario | Pendiente de validación | Cambios locales difieren snapshot diferido; falta ejecutar flujo de error y confirmar registro ya guardado sin repetición UI. |
| Algoritmo MPAV, zonas, pisos y capacidad | Validado (local, parcial) | Tests MPAV/planning disponibles; ejecución no prueba toda combinación de política/datos. Recomendación vs guardado debe verificarse end-to-end QA. |
| Asesor MPAV fuera del catálogo activo de Ibri | Validado en catálogo; prueba actualizada | `IbriVacationsModule` registra guías/tutoriales; pruebas actualizadas exigen que el asesor no se registre. Ejecución bloqueada por compilación local. |
| Recomendación válida siempre aceptada al guardar | Pendiente de validación | Temporal assessment compartido por disponibilidad y advisor; requiere verificar exactamente mismas fechas, exclusiones y snapshot concurrente. |
| Sync Buk colaboradores/derechos/solicitudes/estados | Validado (local, parcial) | `VacationSyncServiceTests`, `BukVacationLedgerPostingServiceTests`, `BukVacationConsolidationJobTests` pasan; no llamadas reales a Buk. |
| Buk 404, payload incompleto, parcial, reintentos, duplicados/superpuestos | Pendiente de validación | Pruebas simuladas locales no sustituyen fixtures de respuestas reales versionadas ni observación de proveedor. No se llamó a Buk. |
| Error de integración no cambia injustificadamente status laboral ni saldo | Pendiente de validación | Requiere inyección/conciliación sobre snapshot de datos; ninguna escritura productiva ejecutada. |
| Ledger, FIFO, goce, compensación, reversión y conciliación | Validado (local, parcial) | Tests locales de servicios/proyección pasan; SQL Server concurrency/ledger tests no ejecutadas. Reconciliación productiva pendiente (VAC-004/005). |
| Solicitudes Buk canceladas/modificadas y reserva efectiva | Validado (local, parcial) | Tests de posting/sync locales; cambios reales y eventos tardíos pendientes. |
| Correo preview, doble envío, Excel/PDF, trazabilidad | Validado (local, parcial) | `PlanificacionCommunicationTests` pasa; no se envió correo real y exportación visual/cliente final pendiente. |
| Conciliación local no modifica solicitud oficial Buk | Validado (código/prueba local, parcial) | `PlanificacionCommunicationTests` ejerce `VacationConciliationService`; validar que toda resolución llama solo a servicios locales en QA con request mock y sin credencial real. |
| Controlador, política y jerarquía/IDs manipulados | Validado (local, parcial) | `ApiAuthorizationMatrixTests`, `EndpointAuthorizationArchitectureTests`, scope tests pasan (186 en ejecución relacionada); no es pentest de sesión productiva. |
| Seguridad de movimientos Remuneraciones asociado a vacaciones | No aplica al alcance funcional del portal | Endpoints usan políticas de Remuneraciones; requieren auditoría separada de ese portal y sus roles.
| Secretos/credenciales | Pendiente de validación | No se revisó configuración efectiva ni secretos de entorno; no se imprimieron ni solicitaron. |
| Carga N+1, DB roundtrips, latencia y rendimiento productivo | Pendiente de validación | No hay profiler/Query Store ni datos reales; pruebas funcionales no miden capacidad. |
| UX visual responsive y tutoriales/guías ancladas | Pendiente de validación | Falta navegador autenticado; ver VAC-006. |
| Codificación UTF-8 de textos de planificación | Remediado en fuente; ejecución focalizada pendiente | Literales corregidos y `PlanningCenterPresenterEncodingTests` agregado. Render visual autenticado pendiente (VAC-006). |
| Ibri: categorías informativas y controles abrir/minimizar/cerrar | Pruebas alineadas; ejecución focalizada pendiente | Catálogo V1 tiene 2 categorías, 4 tutoriales, 5 guías y 9 capacidades; pruebas afirman asesor/MPAV ausente. Render visual pendiente. |
| Asesor Ibri no ejecuta operaciones fuera del alcance | Validado (catálogo/código, parcial) | No está en catálogo activo. La implementación reutilizable existe, por lo que deben conservarse pruebas de que no se registra ni se alcanza desde UI. |
| Dependencias vulnerables en artefacto | Remediado en inventario local | Bcl.Cryptography e Identity.Core resuelven 10.0.16; `dotnet list ... --vulnerable` no reporta vulnerabilidades para los seis proyectos. |

## Pruebas ejecutadas

1. **Motor, planificación, precisión, Ledger local e Ibri seleccionada (reintento tras remediación):**

   ```powershell
   dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationFractionationEngineTests|FullyQualifiedName~VacationFractionationServiceTests|FullyQualifiedName~VacationFractionationEfCoreTests|FullyQualifiedName~VacationFractionationPersistenceTests|FullyQualifiedName~PlanningDomainTests|FullyQualifiedName~PlanningPolicyTests|FullyQualifiedName~PlanningCoveragePolicyTests|FullyQualifiedName~VacationPlanningTemporalPriorityTests|FullyQualifiedName~VacationPlanDesgloseBolsasTests|FullyQualifiedName~VacationPlanningGateTests|FullyQualifiedName~VacationMatrixServiceTests|FullyQualifiedName~VacationMovementServiceTests|FullyQualifiedName~VacationEffectiveAssignmentsTests|FullyQualifiedName~VacationLedgerBalanceTests|FullyQualifiedName~VacationPeriodResolverTests|FullyQualifiedName~Ibri|FullyQualifiedName~PlanningCenterPresenterEncodingTests"
   ```

   Se intentó ejecutar nuevamente después de actualizar dependencias y pruebas. La primera compilación reportó incoherencia de accesibilidad en `VacationOpeningReviewPolicy.cs`; el reintento más reciente se detuvo con CS9105 en `VacationTeamService.cs` (líneas 2801-2802), antes de ejecutar tests. Ambos archivos tenían cambios locales preexistentes y no se modificaron como parte de VAC-001/002/003. La línea base anterior fue **237 total, 233 aprobadas, 4 fallidas** por expectativas obsoletas de Ibri.
2. **Autorización, scope, sync, posting Buk simulado, conciliación/comunicación, historia y consolidación:**

   ```powershell
   dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~ApiAuthorizationMatrixTests|FullyQualifiedName~EndpointAuthorizationArchitectureTests|FullyQualifiedName~VacationAdminScopeTests|FullyQualifiedName~VacationDashboardClassificationTests|FullyQualifiedName~VacationColaboradorResumenTests|FullyQualifiedName~VacationSyncServiceTests|FullyQualifiedName~BukVacationLedgerPostingServiceTests|FullyQualifiedName~BukVacationConsolidationJobTests|FullyQualifiedName~PlanificacionCommunicationTests|FullyQualifiedName~VacationOpeningSimulationServiceTests|FullyQualifiedName~VacationHistoryServiceTests|FullyQualifiedName~VacationConsolidationOrchestratorTests"
   ```

   No se pudo repetir después de la actualización de dependencias porque la compilación de Infrastructure se detuvo por los errores anteriores. La ejecución anterior sobre los binarios previos a la actualización dio **186 aprobadas, 0 fallidas**. La cobertura del flujo de conciliación está dentro de `PlanificacionCommunicationTests`; no existe una clase de pruebas llamada `VacationConciliationServiceTests` ni `VacationPlanReconcilerTests`.
3. **Inventario de vulnerabilidades:** `dotnet list <proyecto> package --include-transitive --vulnerable --no-restore` en Domain, Application, Infrastructure, Api, Web y Tests — los seis informan **sin paquetes vulnerables** en los orígenes actuales.
4. **Grafo de dependencias:** `dotnet list ... package --include-transitive` confirma Bcl.Cryptography 10.0.16 en Web/Infrastructure/tests e Identity.Core 10.0.16 en Infrastructure. `dotnet restore tests/Ibr.Tests/Ibr.Tests.csproj` termina correctamente. IdentityModel/OIDC/SqlClient no se actualizaron.
5. **Pruebas de regresión nuevas/actualizadas:** `PlanningCenterPresenterEncodingTests`, `IbriCapabilityRegistryTests` e `IbriAssistantRenderTests`; pendientes de ejecución hasta resolver los errores de compilación locales indicados.

No se ejecutó la suite completa ni pruebas `*SqlServer*`, Azure, Buk o bases reales. La restauración se completó; las pruebas posteriores no pudieron ejecutarse por errores de compilación locales ajenos a las tres VAC abordadas. El inventario de vulnerabilidades está limpio, pero la compatibilidad runtime de autenticación/integraciones requiere repetir pruebas focalizadas cuando compile Infrastructure.

## Remediación ordenada

1. **P1:** repetir pruebas focalizadas de auth/integraciones tras corregir los errores de compilación preexistentes; el inventario de paquetes está limpio, pero estas pruebas aún no validan comportamiento runtime con el grafo nuevo.
2. **P1:** obtener autorización y usar snapshot anonimizado para conciliación Buk → solicitudes → movimientos/ledger → planes, priorizando colaboradores/períodos extremos; mantenerlo read-only.
3. **P1:** ejecutar pruebas existentes de concurrency/commit contra SQL Server de QA aislado, con base temporal; no contra Azure/prod sin autorización explícita.
4. **P2:** ejecutar `PlanningCenterPresenterEncodingTests` y pruebas Ibri después de restablecer compilación.
5. **P2:** completar recorrido visual autenticado responsive y validación de anclas/controles de los tutoriales.
6. **P2/P3:** una vez resueltos los anteriores, medir roundtrips/latencia de jobs y navegación con telemetría comparable antes de optimizar rendimiento.

No modificar políticas, sincronización, suplantación, reglas contables ni esquema durante estas acciones sin la autorización requerida por `AGENTS.md`.

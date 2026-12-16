# Motor de correo: ingresos futuros y carga de Notificaciones

Fecha: 16/12/2026. Alcance: `RemuneracionesGestionAlertas` y `VacationAlertReportBuilder`.

## Elegibilidad

Indicadores V2 excluye ingresos futuros cuando `HireDate > clock.PeruToday()` antes de cargar Ledger, planes, solicitudes y snapshots. El constructor del Motor de Correo ahora aplica la misma condición, conservando `HireDate == null` en el universo como hace Indicadores, y pasa únicamente los IDs elegibles a `IPlanningLedgerReader`. El filtro también se aplica a candidatos, aprobadores del Simulador y alcance del objetivo. El generador oficial y las vistas previas usan el mismo constructor; ningún saldo se reescribe.

Se añadió una prueba SQLite con Areli Antuanet Villa Noriega (26378) y Elizabeth Cristina Polo Almache (26379), ambas con fecha 18/12/2026. El stub marca sus IDs como bloqueados y verifica que no llegan al Ledger ni aparecen como bloqueos del informe de William. Esta prueba confirma el criterio con el caso representativo; no es una consulta a los datos reales del entorno activo.

## Notificaciones y circuito

El skeleton de Gestión de envíos dependía de `officialLoading`, que se mantenía activo mientras `GetRecipientsAsync` completaba el cálculo del informe. Las cargas de Notificaciones no tenían medición ni registro de excepción; capturaban el error y solo mostraban un toast genérico. La inicialización de la pestaña directa sí esperaba las dos cargas con `Task.WhenAll`; cambiar a Simulador no era un requisito funcional, pero entrar/salir durante una carga podía iniciar otra consulta porque no se comprobaba el indicador en el cambio de pestaña.

Ahora se evita esa carga duplicada, se propagan tokens de cancelación ligados al ciclo de vida, existe un límite de dos minutos y `finally` apaga el indicador en éxito, error o cancelación. Se registran por separado duración, cantidad recibida y excepción en la carga de destinatarios e historial.

El drawer y la vista previa individual de Gestión de envíos se eliminaron. También se retiró el callback de `Progress<T>` que ejecutaba `StateHasChanged()` desde una operación larga: podía intentar actualizar el componente tras desmontarlo. La vista individual queda en Simulador.

## Límite del diagnóstico de SignalR y tiempos

No hay logs locales de la excepción `ObjectDisposedException` ni del circuito anteriores a `SetCircuitUser` / `ComponentHub.ConnectCircuit`. Ese stack aparece al conectar/reconectar un circuito ya dispuesto y no identifica por sí mismo la excepción que lo precedió. Las cargas de datos no llamaban explícitamente a `StateHasChanged`; la operación de progreso del envío sí lo hacía y se eliminó. No se puede atribuir con certeza la excepción original sin los logs del proceso que la produjo.

El repositorio tampoco contiene una medición anterior ni el entorno autenticado del caso. No se reportan cifras de milisegundos inventadas: el código registra los tiempos reales desde el próximo acceso con esta versión. `dotnet test` mide SQLite de prueba, no la carga de UI contra el entorno de William.

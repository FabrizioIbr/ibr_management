@AGENTS.md
@docs/estandares/ui-standards.md

## Planificador de vacaciones — estado actual

- Motor puro en `src/Ibr.Application/Vacations/Planning/PlanningTwoAxis.cs`; no depende de BD, reloj ni Razor.
- `Piso = ceil(DíasPendientes / MesesRestantes)`. Para la UI, los días pendientes salen del periodo seleccionado (`Faltante`) y el límite real del periodo; los meses ya cubiertos se excluyen del divisor.
- `Elección` es el máximo de días opcionales sobre el piso, limitado por `MaxDiasEleccion` y por los días pendientes reales. Si no quedan días extra, no se muestra “opcional”.
- `Modo Libre`: `M = 1` y `piso > 15`; no exige mínimo y permite planificar lo posible.
- Un mes está cubierto cuando sus días planificados/aprobados alcanzan el piso objetivo. Se marca `IsMonthCovered`, se muestra banner verde en el panel y no se vuelve a pedir mínimo para ese mes.
- Plan Individual: un rango. Plan Conjunto: dos rangos atómicos con el mismo `ConnectId`; la suma por mes debe cubrir el piso.
- La UI bloquea guardar un plan por debajo del mínimo salvo que el mes ya esté cubierto o sea modo Libre. El servidor (`VacationTeamService.ValidarPisoAsync`) sigue siendo la autoridad.
- Las tarjetas del calendario anual no muestran mínimos; el ritmo y la elección se explican solo en el panel derecho.
- Pruebas: `dotnet test`; la suite usa SQLite en memoria y reloj fijo. Verificar también `dotnet build` sin advertencias nuevas.

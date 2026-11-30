using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Web.Components.Portals;

namespace Ibr.Web.Components.Portals.ControlVacaciones;

public sealed record SuggestedMonthVm(MesPlanVm Month, decimal Days, bool IsMinimum);

public sealed record SuggestedDistributionVm(
    IReadOnlyList<SuggestedMonthVm> Months,
    string? Warning,
    bool IsViable);

public static class PlanningDistributionBuilder
{
    public static SuggestedDistributionVm Build(
        decimal pending,
        DateOnly reference,
        DateOnly limit,
        IReadOnlyList<MesPlanVm> sourceMonths)
    {
        var months = sourceMonths
            .Where(month => month.Habilitado && month.Zona is not null && !month.IsMonthCovered)
            .OrderBy(month => month.Year)
            .ThenBy(month => month.Month)
            .ToList();
        if (months.Count == 0 || pending <= 0m)
        {
            return new SuggestedDistributionVm([], null, true);
        }

        var remaining = Math.Max(0m, Math.Round(pending));
        var result = new List<SuggestedMonthVm>();
        var blocks = new List<BloqueSimulacion>();
        var entrada = new EntradaRitmo(
            reference,
            limit,
            pending,
            pending,
            Nivel: "operativo");

        foreach (var month in months)
        {
            if (remaining <= 0m) break;

            var monthStart = new DateOnly(month.Year, month.Month, 1);
            if (monthStart > limit) break;

            var current = MotorRitmoForma.Calcular(entrada with
            {
                DiasEnRiesgo = remaining,
                SaldoUsable = remaining
            });
            var point = current.CurvaPiso.FirstOrDefault(item => item.Mes == monthStart);
            if (point is null) continue;

            var target = point.Zona == MotorRitmoForma.ModoObligatoria
                ? point.Piso
                : point.Recomendado > 0m ? point.Recomendado : point.Piso;
            var available = Math.Max(0m, Math.Min((decimal)point.DiasDisponibles, remaining));
            var take = Math.Min(Math.Max(0m, target), available);
            if (point.Zona == MotorRitmoForma.ModoObligatoria && take < point.Piso)
            {
                return new SuggestedDistributionVm([], $"El mes {month.Label} necesita {VacationUi.Days(point.Piso)} días y solo hay capacidad para {VacationUi.Days(available)} con el saldo actual.", false);
            }
            if (take <= 0m) continue;

            var start = monthStart < reference ? reference : monthStart;
            var end = start.AddDays((int)Math.Ceiling(take) - 1);
            if (end > limit) end = limit;
            if (end < start) continue;
            take = end.DayNumber - start.DayNumber + 1;

            result.Add(new SuggestedMonthVm(month, take, point.Zona == MotorRitmoForma.ModoObligatoria));
            blocks.Add(new BloqueSimulacion(start, end));
            remaining = Math.Max(0m, remaining - take);
        }

        if (remaining > 0m && result.Count > 0)
        {
            var last = result[^1];
            var lastMonth = last.Month;
            var lastPoint = MotorRitmoForma.Calcular(entrada with
            {
                DiasEnRiesgo = remaining,
                SaldoUsable = remaining
            }).CurvaPiso.FirstOrDefault(item => item.Mes == new DateOnly(lastMonth.Year, lastMonth.Month, 1));
            if (lastPoint is not null && lastPoint.DiasDisponibles >= remaining)
            {
                var lastStart = new DateOnly(lastMonth.Year, lastMonth.Month, 1) < reference
                    ? reference
                    : new DateOnly(lastMonth.Year, lastMonth.Month, 1);
                var lastEnd = lastStart.AddDays((int)remaining - 1);
                if (lastEnd <= limit)
                {
                    result[^1] = last with { Days = last.Days + remaining };
                    blocks[^1] = new BloqueSimulacion(lastStart, lastEnd);
                    remaining = 0m;
                }
            }
        }

        var simulation = MotorRitmoForma.SimularPlan(new EntradaSimulacion(entrada, blocks, []));
        var invalid = simulation.Meses
            .Where(month => month.Zona == MotorRitmoForma.ModoObligatoria)
            .Any(month => month.Tomados < month.Piso);
        string? warning = null;
        if (remaining > 0m)
        {
            warning = $"Quedan {VacationUi.Days(remaining)} días sin ubicar: no hay capacidad suficiente en los meses disponibles del periodo.";
        }
        else if (invalid)
        {
            var faltantes = simulation.Meses
                .Where(month => month.Zona == MotorRitmoForma.ModoObligatoria && month.Tomados < month.Piso)
                .Select(month => month.Mes.ToString("MMMM yyyy", new System.Globalization.CultureInfo("es-PE")));
            warning = $"La propuesta no completa el mínimo de {string.Join(", ", faltantes)}. Los meses disponibles no permiten cumplir todos los mínimos con este saldo.";
        }

        return new SuggestedDistributionVm(result, warning, warning is null);
    }
}

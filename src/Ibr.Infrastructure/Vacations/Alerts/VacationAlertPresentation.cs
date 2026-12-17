using Ibr.Application.Vacations.ManagementGoals;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>Proyección de presentación para tablas del correo y del PDF; conserva los resultados del motor.</summary>
internal sealed record VacationAlertPlanningRow(
    int? EmployeeId,
    string Collaborator,
    string Priority,
    decimal Days,
    DateOnly? DueDate);

internal sealed record VacationAlertGoalCategory(string Label, decimal Days);

internal static class VacationAlertPresentation
{
    public static VacationAlertRequestProgress ClassifyRequestProgress(
        IReadOnlyList<VacationRequest> requests,
        IReadOnlyList<VacationEffectiveAssignmentRow> effectiveGoce,
        DateOnly asOf)
    {
        var approved = requests
            .Where(request => string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (approved.Count == 0) return VacationAlertRequestProgress.None;

        var approvedIds = approved.Select(request => request.VacationId).ToHashSet();
        var requestedDays = approved.Select(request => Math.Max(0m, request.CalendarDays)).DefaultIfEmpty(0m).Max();
        var effectiveDays = effectiveGoce
            .Where(item => approvedIds.Contains(item.VacationId) && item.MovementDate <= asOf)
            .Sum(item => Math.Max(0m, item.Days));

        if (requestedDays > 0m && effectiveDays >= requestedDays - 0.00005m)
            return VacationAlertRequestProgress.FullyAccounted;
        if (effectiveDays > 0m)
            return VacationAlertRequestProgress.PartiallyAccounted;
        if (approved.All(request => request.StartDate > asOf))
            return VacationAlertRequestProgress.Future;
        if (approved.Any(request => request.StartDate <= asOf && request.EndDate >= asOf))
            return VacationAlertRequestProgress.InProgress;
        return VacationAlertRequestProgress.AwaitingAccounting;
    }

    public static string ActionStatusLabel(VacationAlertActionItem action) => action.ProgresoSolicitud switch
    {
        VacationAlertRequestProgress.Future => "Aprobada, fecha futura",
        VacationAlertRequestProgress.InProgress => "Aprobada, en curso",
        VacationAlertRequestProgress.PartiallyAccounted => "Aprobada, goce parcial",
        VacationAlertRequestProgress.FullyAccounted => "Aprobada y gozada",
        VacationAlertRequestProgress.AwaitingAccounting => "Aprobada, goce por contabilizar",
        _ => action.DescansoCompletado
            ? "Aprobada y gozada"
            : string.Equals(action.Estado, "approved", StringComparison.OrdinalIgnoreCase)
                ? "Aprobada, fecha futura"
                : string.Empty
    };

    public static string DayCount(decimal days) =>
        $"{days.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("es-PE"))} {(days == 1m ? "día" : "días")}";

    public static IReadOnlyList<VacationAlertGoalCategory> RequiredCategories(VacationManagementGoalResult goal)
    {
        var critical = goal.PriorityNeeds
            .Where(item => item.Status is VacationManagementPriorityStatus.Overdue or VacationManagementPriorityStatus.InPlanningHorizon)
            .Sum(item => item.PendingDays);
        var preventive = goal.PriorityNeeds
            .Where(item => item.Status == VacationManagementPriorityStatus.Preventive)
            .Sum(item => item.PendingDays);
        var additional = Math.Max(0m, goal.PendingPlanningDays - goal.PriorityGapDays);
        var categories = new List<VacationAlertGoalCategory>();
        if (critical > 0m) categories.Add(new("Prioridad crítica", decimal.Round(critical, 2, MidpointRounding.AwayFromZero)));
        if (preventive > 0m) categories.Add(new("Prevención obligatoria", decimal.Round(preventive, 2, MidpointRounding.AwayFromZero)));
        if (additional > 0m) categories.Add(new("Gestión adicional", decimal.Round(additional, 2, MidpointRounding.AwayFromZero)));
        if (categories.Count == 0) return categories;

        var required = decimal.Round(goal.PendingPlanningDays, 2, MidpointRounding.AwayFromZero);
        var difference = required - categories.Sum(item => item.Days);
        if (difference != 0m)
        {
            var last = categories[^1];
            categories[^1] = last with { Days = last.Days + difference };
        }
        return categories;
    }

    public static IReadOnlyList<VacationAlertPlanningRow> RequiredPlanning(VacationManagementGoalResult goal)
    {
        var rows = goal.PriorityNeeds
            .Where(item => item.PendingDays > 0m)
            .GroupBy(item => (item.EmployeeId, item.Status))
            .Select(group =>
            {
                var first = group.OrderBy(item => item.DueDate).First();
                return new VacationAlertPlanningRow(
                    group.Key.EmployeeId,
                    first.EmployeeName ?? $"Colaborador {group.Key}",
                    PriorityLabel(group.Key.Status),
                    group.Sum(item => item.PendingDays),
                    first.DueDate);
            })
            .ToList();

        rows.AddRange(goal.AdditionalRecommendations
            .GroupBy(item => item.EmployeeId)
            .Select(group =>
            {
                var first = group.OrderBy(item => item.DueDate ?? DateOnly.MaxValue).First();
                return new VacationAlertPlanningRow(
                    group.Key,
                    first.EmployeeName ?? $"Colaborador {group.Key}",
                    "Sugerencia gerencial",
                    group.Sum(item => item.Days),
                    first.DueDate);
            }));

        if (goal.UnassignedAdditionalDays > 0m)
            rows.Add(new(null, "Días adicionales por distribuir entre colaboradores elegibles", "Gestión adicional",
                goal.UnassignedAdditionalDays, null));

        return rows.OrderBy(item => item.DueDate ?? DateOnly.MaxValue)
            .ThenBy(item => item.Priority, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Collaborator, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<VacationAlertPlanningRow> PreventiveFollowUp(VacationManagementGoalResult goal) =>
        goal.FollowUpNeeds
            .Where(item => item.PendingDays > 0m)
            .GroupBy(item => item.EmployeeId)
            .Select(group =>
            {
                var first = group.OrderBy(item => item.DueDate).First();
                return new VacationAlertPlanningRow(group.Key,
                    first.EmployeeName ?? $"Colaborador {group.Key}", "Seguimiento preventivo",
                    group.Sum(item => item.PendingDays), first.DueDate);
            })
            .OrderBy(item => item.DueDate)
            .ThenBy(item => item.Collaborator, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static string PriorityLabel(VacationManagementPriorityStatus status) => status switch
    {
        VacationManagementPriorityStatus.Overdue => "Vencida",
        VacationManagementPriorityStatus.InPlanningHorizon => "Crítica",
        VacationManagementPriorityStatus.Preventive => "Preventiva",
        _ => "Complementaria"
    };
}

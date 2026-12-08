using System.Globalization;
using System.Text;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Selección de filas de inventario y CSV del simulador de fraccionamiento; no escribe el Ledger.</summary>
public static class VacationFractionationInventoryExport
{
    public static VacationFractionationDiagnosticResolution ResolveDiagnosticIdentities(
        IEnumerable<VacationFractionationDiagnostic> diagnostics)
    {
        var selected = new Dictionary<(int EmployeeId, string Vinculo, string Earning), VacationFractionationDiagnostic>();
        var conflicts = new Dictionary<(int EmployeeId, string Vinculo, string Earning), string>();
        foreach (var diagnostic in diagnostics)
        {
            var key = DiagnosticKey(diagnostic.EmployeeId, diagnostic.VinculoLaboralId, diagnostic.EarningPeriodId);
            if (!selected.TryGetValue(key, out var existing))
            {
                selected.Add(key, diagnostic);
                continue;
            }

            if (EquivalentDiagnostic(existing, diagnostic)) continue;

            var details = conflicts.GetValueOrDefault(key);
            if (string.IsNullOrEmpty(details)) details = Describe(existing);
            details += " || " + Describe(diagnostic);
            conflicts[key] = details;
            selected[key] = existing with
            {
                Policy = VacationFractionationPolicy.ReviewRequired,
                PolicyReason = "Conflicto entre fuentes para la misma identidad funcional.",
                FunctionalState = VacationFractionationFunctionalState.IdentityAmbiguous,
                IsAvailableForPlanning = false,
                PlanifiableBalance = 0m,
                AuthorizedAvailability = 0m,
                ProjectedAvailability = 0m,
                Issues = existing.Issues
                    .Append(new VacationFractionationIssue(
                        VacationFractionationIssueType.IdentityAmbiguous,
                        $"Colisión de identidad {key}: {details}"))
                    .ToList()
            };
        }

        return new VacationFractionationDiagnosticResolution(selected, conflicts);
    }

    public static VacationFractionationFunctionalState GetExpiredState(ExpiredDaysPolicy policy) =>
        policy == ExpiredDaysPolicy.Freeze
            ? VacationFractionationFunctionalState.ExpiredFreeze
            : VacationFractionationFunctionalState.ExpiredCarry;

    public static IReadOnlyList<VacationLedgerFinal> MergeCurrentRows(
        IEnumerable<VacationLedgerFinal> projectedRows,
        IEnumerable<VacationLedgerFinal> ledgerEvidence)
    {
        var rows = projectedRows.Concat(ledgerEvidence)
            .Where(row => row.IsCurrent
                          && (row.BagType == VacationLedgerCategory.Legales
                              || row.BagType == VacationLedgerCategory.LegalesVencidas)
                          && !string.IsNullOrWhiteSpace(row.Period))
            .GroupBy(row => (
                row.EmployeeId,
                Vinculo: Normalize(row.VinculoLaboralId),
                Period: Normalize(row.Period),
                Earning: Normalize(string.IsNullOrWhiteSpace(row.EarningPeriodId)
                    ? row.Period : row.EarningPeriodId),
                row.BagType));

        return rows.Select(group => group
                .OrderByDescending(row => row.CalculatedAt)
                .ThenByDescending(row => row.Id)
                .First())
            .OrderBy(row => row.EmployeeId)
            .ThenBy(row => row.VinculoLaboralId)
            .ThenBy(row => row.Period)
            .ThenBy(row => row.BagType, StringComparer.Ordinal)
            .ToList();
    }

    public static string BuildCsv(IReadOnlyList<VacationFractionationInventoryRow> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(",",
            "EmployeeID", "LedgerID", "VinculoLaboralId", "EarningPeriodId", "TipoPeriodo",
            "DerechoNominal", "DerechoReconocido", "Truncas", "Tomadas", "Compensadas",
            "SaldoContable", "PoliticaPropuesta", "MotivoClasificacion",
            "Fijo7Reconocido", "Fijo7Pendiente", "Fijo8Reconocido", "Fijo8Pendiente",
            "FlexibleConsumido", "FlexiblePendiente", "Reservas", "Planificaciones",
            "DisponibilidadEfectiva", "ResiduoDecimal", "EstadoFuncional", "PoliticaAdoptada",
            "PoliticaProyectada", "Fijo7PendienteProyectado", "Fijo8PendienteProyectado",
            "FlexiblePendienteProyectado", "DisponibilidadActualAutorizada",
            "DisponibilidadFuturaProyectada", "CompromisosEfectivos", "PeriodoAgotado",
            "Excepciones", "ElegibleParaAdopcion"));

        foreach (var row in rows)
        {
            builder.AppendLine(string.Join(",",
                row.EmployeeId.ToString(CultureInfo.InvariantCulture),
                row.LedgerId.ToString(CultureInfo.InvariantCulture),
                Escape(row.VinculoLaboralId), Escape(row.EarningPeriodId), Escape(row.TipoPeriodo),
                Num(row.DerechoNominal), Num(row.DerechoReconocido), Num(row.Truncas), Num(row.Tomadas),
                Num(row.Compensadas), Num(row.SaldoContable), Escape(row.PoliticaPropuesta),
                Escape(row.MotivoClasificacion), Num(row.Fijo7Reconocido), Num(row.Fijo7Pendiente),
                Num(row.Fijo8Reconocido), Num(row.Fijo8Pendiente), Num(row.FlexibleConsumido),
                Num(row.FlexiblePendiente), Num(row.Reservas), Num(row.Planificaciones),
                Num(row.DisponibilidadEfectiva), Num(row.ResiduoDecimal), Escape(row.EstadoFuncional),
                Escape(row.PoliticaAdoptada), Escape(row.PoliticaProyectada),
                Num(row.Fijo7PendienteProyectado), Num(row.Fijo8PendienteProyectado),
                Num(row.FlexiblePendienteProyectado),
                Num(row.DisponibilidadActualAutorizada), Num(row.DisponibilidadFuturaProyectada),
                Num(row.CompromisosEfectivos), row.PeriodoAgotado ? "true" : "false",
                Escape(row.Excepciones), row.ElegibleParaAdopcion ? "true" : "false"));
        }

        return builder.ToString();
    }

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();
    private static (int EmployeeId, string Vinculo, string Earning) DiagnosticKey(
        int employeeId, string? vinculo, string? earning) =>
        (employeeId, Normalize(vinculo), Normalize(earning));

    private static bool EquivalentDiagnostic(
        VacationFractionationDiagnostic left,
        VacationFractionationDiagnostic right) =>
        left.Period == right.Period
        && left.Policy == right.Policy
        && left.NominalEntitlement == right.NominalEntitlement
        && left.RecognizedEntitlement == right.RecognizedEntitlement
        && left.AccountingPendingBalance == right.AccountingPendingBalance
        && left.Fixed7 == right.Fixed7
        && left.Fixed8 == right.Fixed8
        && left.Flexible == right.Flexible
        && left.FunctionalState == right.FunctionalState
        && left.IsInAccrual == right.IsInAccrual
        && left.EffectiveCommitments == right.EffectiveCommitments
        && left.Issues.Select(issue => (issue.Type, issue.Detail))
            .SequenceEqual(right.Issues.Select(issue => (issue.Type, issue.Detail)));

    private static string Describe(VacationFractionationDiagnostic row) =>
        $"periodo={row.Period}; estado={row.FunctionalState}; política={row.Policy}; " +
        $"nominal={row.NominalEntitlement}; reconocido={row.RecognizedEntitlement}; " +
        $"saldo={row.AccountingPendingBalance}; vencido={row.Fixed7.Pending + row.Fixed8.Pending + row.Flexible.Pending}; " +
        $"compromisos={row.EffectiveCommitments}";

    private static string Num(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Escape(string value) =>
        value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
}

public sealed record VacationFractionationDiagnosticResolution(
    IReadOnlyDictionary<(int EmployeeId, string Vinculo, string Earning), VacationFractionationDiagnostic> Diagnostics,
    IReadOnlyDictionary<(int EmployeeId, string Vinculo, string Earning), string> Conflicts);

public sealed record VacationFractionationInventoryRow(
    int EmployeeId, int LedgerId, string VinculoLaboralId, string EarningPeriodId, string TipoPeriodo,
    decimal DerechoNominal, decimal DerechoReconocido, decimal Truncas, decimal Tomadas, decimal Compensadas,
    decimal SaldoContable, string PoliticaPropuesta, string MotivoClasificacion,
    decimal Fijo7Reconocido, decimal Fijo7Pendiente, decimal Fijo8Reconocido, decimal Fijo8Pendiente,
    decimal FlexibleConsumido, decimal FlexiblePendiente, decimal Reservas, decimal Planificaciones,
    decimal DisponibilidadEfectiva, decimal ResiduoDecimal, string EstadoFuncional, string PoliticaAdoptada,
    string PoliticaProyectada, decimal Fijo7PendienteProyectado, decimal Fijo8PendienteProyectado,
    decimal FlexiblePendienteProyectado, decimal DisponibilidadActualAutorizada, decimal DisponibilidadFuturaProyectada,
    decimal CompromisosEfectivos, bool PeriodoAgotado, string Excepciones, bool ElegibleParaAdopcion);

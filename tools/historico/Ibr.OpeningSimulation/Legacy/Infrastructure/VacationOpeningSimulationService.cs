using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Simulación DryRun de apertura histórica. No escribe movimientos ni tablas Temp.
/// La reconstrucción existente se usa como evidencia de partida, nunca como orden contable.
/// </summary>
public sealed class VacationOpeningSimulationService(
    IDbContextFactory<IbrDbContext> dbContextFactory) : IVacationOpeningSimulationService
{
    private static readonly string[] RequiredFiles =
    [
        "db/db_queries/empleados.csv",
        "db/db_queries/empleados_primer_periodo.csv",
        "db/db_queries/ledger_final_completo.csv",
        "db/db_queries/reservas_aprobadas.csv",
        "db/db_queries/solicitudes.csv",
        "db/db_queries/truncas.csv",
        "docs/arquitectura/macro_indemnizable.xlsm",
        "docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/REPORTE_CIERRE_AUDITORIA_ESCENARIO_B_846.md",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/escenarioB846_por_empleado_periodo.csv",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/escenarioB846_por_empleado.csv",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/escenarioB846_alternativa_derechos_por_empleado_periodo.csv",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/escenarioB846_alternativa_derechos_por_empleado.csv",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/evidencia_manual_derechos_reducidos.csv",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/compensaciones_globales_sin_periodo.csv",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/solicitudes_escenarioB_detalle.csv",
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/reservas_escenarioB_detalle.csv",
    ];

    public async Task<VacationOpeningSimulationResult> SimulateAsync(
        VacationOpeningSimulationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var missingFiles = ProbeFiles(request.SourceRoot);
        if (!request.SourceIntegrityOk)
        {
            return new VacationOpeningSimulationResult(
                true,
                "Fuentes incompletas o hashes no coincidentes; no se permite aprobar ni preparar staging.",
                missingFiles, 0, 0, 0, 0, 0, [], [], [], false);
        }

        if (request.Candidates.Count == 0)
        {
            return new VacationOpeningSimulationResult(
                true,
                missingFiles.Count == 0
                    ? "No se recibieron candidatos de reconstrucción."
                    : "Faltan archivos fuente de la reconstrucción.",
                missingFiles, 0, 0, 0, 0, 0, [], [], [], false);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        if (await db.VacationMovements
                .AsNoTracking()
                .AnyAsync(movement => movement.OpeningRunId == request.OpeningRunId, cancellationToken))
        {
            return new VacationOpeningSimulationResult(
                true,
                $"La corrida de apertura {request.OpeningRunId} ya tiene movimientos publicados.",
                missingFiles, 0, 0, 0, 0, 0, [], [], [], false);
        }

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => request.Candidates.Select(candidate => candidate.EmployeeId)
                .Distinct()
                .Contains(employee.EmployeeId))
            .ToDictionaryAsync(employee => employee.EmployeeId, cancellationToken);

        var periods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => request.Candidates.Select(candidate => candidate.EmployeeId)
                .Distinct()
                .Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);

        var items = new List<VacationOpeningCandidateResult>(request.Candidates.Count);

        foreach (var candidate in request.Candidates)
        {
            var reasons = new List<string>();
            if (candidate.DerechosGenerados < 0m || candidate.TruncasGeneradas < 0m
                || candidate.GoceEfectivo < 0m || candidate.Compensaciones < 0m
                || candidate.ReservasAprobadas < 0m)
                reasons.Add("Componentes negativos.");

            if (!employees.TryGetValue(candidate.EmployeeId, out var employee))
            {
                reasons.Add("Empleado no encontrado.");
            }
            else
            {
                try
                {
                    var links = VacationLaborLinkResolver.Resolve(
                        employee,
                        periods.Where(period => period.EmployeeId == candidate.EmployeeId));
                    if (!links.Any(link => string.Equals(link.VinculoLaboralId, candidate.VinculoLaboralId,
                            StringComparison.OrdinalIgnoreCase)))
                        reasons.Add("Vínculo no resuelto para el empleado.");
                }
                catch (Exception exception)
                {
                    reasons.Add($"Vínculo ambiguo: {exception.Message}");
                }
            }

            if (string.Equals(candidate.Confidence, VacationOpeningConfidence.Baja, StringComparison.OrdinalIgnoreCase))
                reasons.Add("Confianza baja: requiere revisión funcional.");

            var existingOfficial = await db.VacationMovements
                .AsNoTracking()
                .AnyAsync(movement => movement.EmployeeId == candidate.EmployeeId
                                      && movement.VinculoLaboralId == candidate.VinculoLaboralId
                                      && movement.Period == candidate.Period
                                      && movement.ReferenceType != VacationMovementReference.Apertura
                                      && movement.State == VacationMovementState.Vigente,
                    cancellationToken);
            if (existingOfficial)
                reasons.Add("Existen movimientos oficiales para el mismo vínculo/período; validar aislamiento.");

            var legacyOfficial = await db.VacationMovements
                .AsNoTracking()
                .AnyAsync(movement => movement.EmployeeId == candidate.EmployeeId
                                      && movement.VinculoLaboralId == null
                                      && movement.Period == candidate.Period
                                      && movement.ReferenceType != VacationMovementReference.Apertura
                                      && movement.State == VacationMovementState.Vigente,
                    cancellationToken);
            if (legacyOfficial)
                reasons.Add("Existen movimientos oficiales legacy sin VinculoLaboralId para el período; resolver conflicto.");

            var existingAssignments = await db.VacationRequestAssignments
                .AsNoTracking()
                .AnyAsync(assignment => assignment.Movement.EmployeeId == candidate.EmployeeId
                                        && assignment.Movement.VinculoLaboralId == candidate.VinculoLaboralId
                                        && assignment.Movement.Period == candidate.Period
                                        && assignment.Movement.State == VacationMovementState.Vigente,
                    cancellationToken);
            if (existingAssignments)
                reasons.Add("Existen asignaciones oficiales para el empleado/período; no duplicar contabilización.");

            var existingOpening = await db.VacationMovements
                .AsNoTracking()
                .AnyAsync(movement => movement.EmployeeId == candidate.EmployeeId
                                      && (movement.VinculoLaboralId == candidate.VinculoLaboralId
                                          || movement.VinculoLaboralId == null)
                                      && movement.Period == candidate.Period
                                      && movement.ReferenceType == VacationMovementReference.Apertura
                                      && movement.State == VacationMovementState.Vigente,
                    cancellationToken);
            if (existingOpening)
                reasons.Add("Ya existe una apertura publicada para el vínculo/período.");

            var goceMacro = candidate.GoceMacro;
            var goceSolicitudes = candidate.GoceSolicitudes != 0m
                ? candidate.GoceSolicitudes
                : candidate.GoceEfectivo - goceMacro;
            var compensacionesPeriodo = candidate.CompensationWithoutPeriod
                ? 0m
                : candidate.Compensaciones;
            var suspense = candidate.CompensationWithoutPeriod
                ? candidate.Compensaciones
                : 0m;

            var neto = candidate.DerechosGenerados + candidate.TruncasGeneradas
                       - candidate.GoceEfectivo
                       - compensacionesPeriodo;

            var bukBalance = employee?.SaldoActualBuk;
            decimal? bukDifference = bukBalance is null ? null : neto - bukBalance.Value;
            var sourceHash = candidate.SourceHash ?? CesesClaves.Sha256(
                candidate.EmployeeId.ToString(),
                candidate.VinculoLaboralId,
                candidate.Period,
                candidate.Bag,
                candidate.DerechosGenerados,
                candidate.TruncasGeneradas,
                candidate.GoceEfectivo,
                candidate.Compensaciones,
                candidate.ReservasAprobadas,
                candidate.Confidence,
                candidate.SourceRowKey,
                candidate.CompensationWithoutPeriod,
                goceMacro,
                goceSolicitudes);

            var postingKey = BuildPostingKey(request.OpeningRunId, candidate);
            var requiresReview = reasons.Count > 0;

            items.Add(new VacationOpeningCandidateResult(
                candidate.EmployeeId,
                candidate.VinculoLaboralId,
                candidate.Period,
                candidate.Bag,
                candidate.Confidence,
                requiresReview ? "Revision" : "Aceptado",
                reasons.Count == 0 ? null : string.Join(" ", reasons),
                candidate.DerechosGenerados,
                candidate.TruncasGeneradas,
                candidate.GoceEfectivo,
                compensacionesPeriodo,
                candidate.ReservasAprobadas,
                neto,
                suspense,
                bukBalance,
                bukDifference,
                postingKey,
                sourceHash,
                requiresReview,
                candidate.CompensationWithoutPeriod,
                goceMacro,
                goceSolicitudes));
        }

        var totals = items
            .GroupBy(item => (item.EmployeeId, item.VinculoLaboralId, item.Period, item.Bag))
            .Select(group => new VacationOpeningTotal(
                group.Key.EmployeeId,
                group.Key.VinculoLaboralId,
                group.Key.Period,
                group.Key.Bag,
                group.Sum(item => item.DerechosGenerados),
                group.Sum(item => item.TruncasGeneradas),
                group.Sum(item => item.GoceEfectivo),
                group.Sum(item => item.Compensaciones),
                group.Sum(item => item.ReservasAprobadas),
                group.Sum(item => item.Neto),
                group.Sum(item => item.Suspense)))
            .OrderBy(total => total.EmployeeId)
            .ThenBy(total => total.Period)
            .ThenBy(total => total.Bag)
            .ToList();

        var comparisons = items
            .GroupBy(item => item.EmployeeId)
            .Select(group =>
            {
                var balance = group.Sum(item => item.Neto)
                              - group.Sum(item => item.Suspense)
                              - group.Sum(item => item.ReservasAprobadas);
                var buk = employees.TryGetValue(group.Key, out var employee)
                    ? employee.SaldoActualBuk
                    : null;
                return new VacationOpeningBukComparison(
                    group.Key,
                    group.Count(),
                    balance,
                    buk,
                    buk is null ? null : balance - buk.Value);
            })
            .OrderBy(item => item.EmployeeId)
            .ToList();

        return new VacationOpeningSimulationResult(
            false,
            null,
            missingFiles,
            items.Count,
            items.Count(item => !item.RequiresReview),
            items.Count(item => item.RequiresReview),
            items.Count(item => item.Suspense > 0m),
            items.Count(item => string.Equals(item.Confidence, VacationOpeningConfidence.Baja,
                StringComparison.OrdinalIgnoreCase)),
            items,
            totals,
            comparisons,
            PromotionAllowed: false);
    }

    private static IReadOnlyList<string> ProbeFiles(string? sourceRoot)
    {
        var root = string.IsNullOrWhiteSpace(sourceRoot)
            ? Directory.GetCurrentDirectory()
            : sourceRoot;

        return RequiredFiles
            .Select(relative => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)))
            .Where(path => !File.Exists(path))
            .ToList();
    }

    private static string BuildPostingKey(int runId, VacationOpeningCandidate candidate)
    {
        var key = $"Opening:{runId}:{candidate.EmployeeId}:{candidate.Period}:{candidate.Bag}:{candidate.SourceRowKey}";
        return key.Length <= 200 ? key : $"Opening:{runId}:{CesesClaves.Sha256(key)}";
    }
}

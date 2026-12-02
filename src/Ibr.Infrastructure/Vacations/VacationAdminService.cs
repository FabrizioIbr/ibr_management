using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

public sealed class VacationAdminService(IDbContextFactory<IbrDbContext> dbContextFactory, TimeProvider clock) : IVacationAdminService
{
    private static readonly string[] PendingStatuses = ["submitted", "pre_approved"];

    public Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default) =>
        GetKpisAsync(null, cancellationToken);

    public async Task<VacationKpisDto> GetKpisAsync(IReadOnlyCollection<int>? employeeIds, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var counts = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.Employee.CompanyId == 2 && request.Employee.Status == "activo")
            .Where(request => employeeIds == null || employeeIds.Contains(request.EmployeeId))
            .GroupBy(request => request.Status)
            .Select(group => new { Status = group.Key, Total = group.Count() })
            .ToListAsync(cancellationToken);

        var byStatus = counts.ToDictionary(item => item.Status, item => item.Total, StringComparer.OrdinalIgnoreCase);
        return new VacationKpisDto(
            byStatus.GetValueOrDefault("approved"),
            byStatus.GetValueOrDefault("submitted") + byStatus.GetValueOrDefault("pre_approved"),
            byStatus.GetValueOrDefault("rejected"),
            byStatus.GetValueOrDefault("signature_required"));
    }

    public Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(
        VacationRequestFilterDto filter,
        CancellationToken cancellationToken = default) =>
        SearchRequestsAsync(filter, null, cancellationToken);

    public async Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(
        VacationRequestFilterDto filter,
        IReadOnlyCollection<int>? employeeIds,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.VacationRequests
            .AsNoTracking()
            .Where(request => request.Employee.CompanyId == 2 && request.Employee.Status == "activo")
            .Where(request => employeeIds == null || employeeIds.Contains(request.EmployeeId));

        if (!string.IsNullOrWhiteSpace(filter.Employee))
        {
            var term = filter.Employee.Trim();
            var terms = term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = terms.Aggregate(query, (current, part) =>
                current.Where(request => request.Employee.FullName.Contains(part)));
        }

        if (filter.StartFrom is { } from)
        {
            query = query.Where(request => request.StartDate >= from);
        }

        if (!string.IsNullOrWhiteSpace(filter.Status) && !string.Equals(filter.Status, "all", StringComparison.OrdinalIgnoreCase))
        {
            var status = filter.Status.Trim().ToLowerInvariant();
            query = status switch
            {
                "pending" => query.Where(request => PendingStatuses.Contains(request.Status)),
                "eliminada" => query.Where(request => request.RequiereAuditoria == true),
                _ => query.Where(request => request.Status == status)
            };
        }

        return await query
            .OrderByDescending(request => request.StartDate)
            .ThenBy(request => request.Employee.FullName)
            .Select(request => new VacationRequestDto(
                request.VacationId,
                request.EmployeeId,
                request.Employee.FullName,
                request.Employee.Email,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                request.WorkingDays,
                request.Status,
                request.VacationTypeId,
                request.RequestedAt,
                request.ApprovedAt,
                request.RequiereAuditoria ?? false,
                request.FechaDeteccionAnulacion))
            .ToListAsync(cancellationToken);
    }

    public Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default) =>
        SearchEmployeesAsync(term, null, cancellationToken);

    public async Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, IReadOnlyCollection<int>? employeeIds, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Employees
            .AsNoTracking()
            .Where(employee => employee.CompanyId == 2 && employee.Status == "activo")
            .Where(employee => employeeIds == null || employeeIds.Contains(employee.EmployeeId));

        if (!string.IsNullOrWhiteSpace(term))
        {
            var text = term.Trim();
            var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = terms.Aggregate(query, (current, part) =>
                current.Where(employee => employee.FullName.Contains(part) || employee.Email.Contains(part)));
        }

        return await query
            .OrderBy(employee => employee.FullName)
            .Take(25)
            .Select(employee => new EmployeeSearchDto(employee.EmployeeId, employee.FullName, employee.Email))
            .ToListAsync(cancellationToken);
    }

    public async Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employee = await db.Employees
            .AsNoTracking()
            .Where(candidate => candidate.EmployeeId == employeeId
                                && candidate.CompanyId == 2
                                && candidate.Status == "activo")
            .Select(candidate => new
            {
                candidate.EmployeeId,
                candidate.FullName,
                candidate.Email,
                candidate.SaldoActualBuk,
                candidate.SaldoLegalesBuk,
                candidate.SaldoLegalesVencidasBuk
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (employee is null) return null;

        // RESET 4 CAPAS: Vacaciones_Periodos y Vacaciones_MasterState ya no existen. El ledger de
        // periodos se recableará sobre C1/C3/C4; por ahora se devuelve el saldo crudo de Buk sin
        // desglose por periodo, para no consultar tablas inexistentes.
        var periods = new List<VacationPeriod>();

        var hasMasterLedger = false;

        // Se conserva la foto completa para rescatar el histórico de vencidas de Buk cuando el
        // ledger maestro no insertó una fila prioritaria (días ya consumidos).
        var allPeriods = periods.ToList();

        // Con ledger maestro, las filas de Buk son histórico: no se mezclan con el ledger visible.
        if (hasMasterLedger)
        {
            periods = periods
                .Where(period => string.Equals(period.Origin, VacationPeriodOrigin.Master, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId
                && request.Status == "approved"
                && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);

        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        // Dos bolsas: la Caja A (periodos normales) y la Caja B (Def-16 / legales vencidas).
        // El motor reparte cada tipo de solicitud en su bolsa y deja los descuadres a la vista.
        var today = clock.PeruToday();
        var cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);
        var fifo = VacationFifoEngine.Compute(periods, requests, definitions, today, cutoff, hasMasterLedger);
        var result = new List<VacationPeriodDto>(periods.Count);
        foreach (var period in periods)
        {
            var row = fifo.Periods.First(candidate => ReferenceEquals(candidate.Period, period));
            var used = row.EsAjuste ? period.EarnedDays : row.Consumed;
            var remaining = row.EsAjuste ? 0 : row.Remaining;
            var definition = definitions.GetValueOrDefault(period.VacationDefinitionId ?? 0);
            var expiration = VacationFifoEngine.EffectiveExpiration(period);
            var esTransferido = !hasMasterLedger
                                && !row.EsVencida && !row.EsAjuste
                                && remaining > 0
                                && expiration is { } vencimiento
                                && vencimiento < today;

            result.Add(new VacationPeriodDto(
                period.PeriodId,
                period.PeriodStartDate,
                period.PeriodEndDate,
                period.EarnedDays,
                used,
                remaining,
                expiration,
                period.IsProportional ?? false,
                period.VacationDefinitionId,
                definition?.Name,
                definition?.Code,
                definition?.EsNoVencible ?? false,
                period.VacationDefinitionId == VacationDefinition.DefinicionLegalesVencidasId
                    || definition?.EsVencidasPorBuk == true,
                esTransferido,
                TipoBolsa: period.BagType));
        }

        // Trazabilidad exacta: cada periodo recibe las asignaciones reales del motor.
        for (var index = 0; index < periods.Count; index++)
        {
            var allocations = fifo.Allocations
                .Where(allocation => ReferenceEquals(allocation.Period, periods[index]))
                .Select(allocation => MapAllocation(allocation, definitions))
                .ToList();
            if (allocations.Count > 0)
            {
                result[index] = result[index] with { Allocations = allocations };
            }
        }

        // Caja A y Caja B SON los stocks exactos de Buk (diario): `legales` puede ser negativo
        // porque Buk debita allí el consumo de vencidas y el traspaso. La suma real (A + B)
        // es la única cifra con sentido y debe cuadrar con las filas físicas: si Σ Def-16 no
        // coincide con el stock se expone como descuadre de sincronización, sin inventar ajustes.
        var cajaALocal = result
            .Where(period => !period.EsVencidasPorBuk && !period.EsTransferido)
            .Sum(period => period.RemainingDays);
        var cajaBLocal = result
            .Where(period => period.EsVencidasPorBuk)
            .Sum(period => period.RemainingDays);
        var vencidasFisicas = periods
            .Where(period => VacationFifoEngine.IsVencidaPeriod(period, definitions)
                && period.EarnedDays > 0 && !period.Compensated)
            .Sum(period => period.EarnedDays);
        var cajaA = employee.SaldoLegalesBuk ?? cajaALocal;
        var cajaB = employee.SaldoLegalesVencidasBuk ?? cajaBLocal;
        var descuadre = employee.SaldoLegalesVencidasBuk is { } objetivoB
            ? vencidasFisicas - objetivoB
            : (decimal?)null;

        // Ledger maestro: tres bolsas visibles. Cuando existe, manda sobre el stock de Buk;
        // la diferencia con Buk se explica como reconciliación histórica, no como descuadre.
        var masterRows = fifo.Periods
            .Where(row => !row.EsAjuste
                          && string.Equals(row.Period.Origin, VacationPeriodOrigin.Master, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var diasPrioritarios = masterRows
            .Where(row => row.EsVencida || string.Equals(row.Period.BagType, VacationBagType.Priority, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Remaining);
        var diasNormales = masterRows
            .Where(row => !row.EsVencida && string.Equals(row.Period.BagType, VacationBagType.Normal, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Remaining);
        var diasTruncas = masterRows
            .Where(row => string.Equals(row.Period.BagType, VacationBagType.Truncated, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Remaining);
        var historicosPrioritarios = masterRows
            .Where(row => row.EsVencida || string.Equals(row.Period.BagType, VacationBagType.Priority, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Period.EarnedDays);

        // Si el ledger no insertó prioritaria (días históricos ya consumidos), se recupera el
        // total de las filas Def-16 de Buk para explicar la reconciliación sin inventar saldo.
        if (hasMasterLedger && historicosPrioritarios == 0)
        {
            historicosPrioritarios = allPeriods
                .Where(period => !string.Equals(period.Origin, VacationPeriodOrigin.Master, StringComparison.OrdinalIgnoreCase)
                                 && VacationFifoEngine.IsVencidaPeriod(period, definitions)
                                 && period.EarnedDays > 0
                                 && !period.Compensated)
                .Sum(period => period.EarnedDays);
        }
        var prioridadVence = masterRows
            .Where(row => (row.EsVencida || string.Equals(row.Period.BagType, VacationBagType.Priority, StringComparison.OrdinalIgnoreCase))
                          && row.Remaining > 0)
            .Select(row => VacationFifoEngine.EffectiveExpiration(row.Period))
            .Where(date => date is not null)
            .Min();

        if (hasMasterLedger)
        {
            cajaA = diasNormales + diasTruncas;
            cajaB = diasPrioritarios;
            descuadre = null;
        }
        else
        {
            // Sin ledger maestro se muestran las cajas locales como bolsas equivalentes.
            diasPrioritarios = cajaBLocal;
            diasNormales = cajaALocal;
            diasTruncas = 0;
        }

        var currentBalance = hasMasterLedger
            ? diasPrioritarios + diasNormales + diasTruncas
            : employee.SaldoActualBuk is { } saldoBuk
                ? saldoBuk
                : cajaA + cajaB;

        return new EmployeeVacationDto(
            employee.EmployeeId,
            employee.FullName,
            employee.Email,
            fifo.Generated,
            fifo.Consumed,
            currentBalance,
            result,
            employee.SaldoLegalesBuk,
            employee.SaldoLegalesVencidasBuk,
            cajaA,
            cajaB,
            descuadre,
            diasPrioritarios,
            diasNormales,
            diasTruncas,
            historicosPrioritarios,
            prioridadVence,
            hasMasterLedger);
    }

    public async Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        // RESET 4 CAPAS: Auditoria_Discrepancias fue eliminada (la reemplaza Vacaciones_Conciliacion).
        // Se devuelve vacío hasta recablear la auditoría sobre las nuevas capas.
        await Task.CompletedTask;
        return [];
    }

    private static VacationFifoAllocationDto MapAllocation(
        VacationFifoAllocation allocation,
        IReadOnlyDictionary<int, VacationDefinition> definitions) =>
        new(
            allocation.Request?.VacationId ?? 0,
            allocation.Request?.StartDate ?? allocation.StartDate,
            allocation.Period.PeriodId,
            PeriodLabel(allocation.Period),
            allocation.Days,
            allocation.Request is null ? allocation.TipoAjuste : RequestType(allocation.Request, definitions),
            allocation.EsPartida,
            allocation.DiasOtrosPeriodos,
            allocation.Request?.CalendarDays ?? allocation.Days,
            allocation.StartDate,
            allocation.EndDate,
            allocation.Request is null);

    private static string PeriodLabel(VacationPeriod period) =>
        PeriodLabel(period.PeriodStartDate, period.PeriodEndDate);

    private static string PeriodLabel(DateOnly start, DateOnly end) =>
        start.Year == end.Year
            ? start.Year.ToString()
            : $"{start.Year} - {end.Year}";

    private static string RequestType(
        VacationRequest request,
        IReadOnlyDictionary<int, VacationDefinition> definitions)
    {
        if (request.VacationTypeId is { } typeId
            && definitions.GetValueOrDefault(typeId) is { } definition)
        {
            return !string.IsNullOrWhiteSpace(definition.VacationTypeCode)
                ? definition.VacationTypeCode.Trim()
                : definition.Code;
        }

        return VacationFifoEngine.IsVencidaRequest(request, definitions)
            ? VacationDefinition.TipoLegalesVencidas
            : VacationDefinition.TipoLegales;
    }
}

using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Vista previa de cambios y asignaciones en memoria. No escribe: aplica los cambios aceptados como
/// movimientos sintéticos y recalcula la matriz y las sugerencias FIFO.
/// </summary>
public sealed class VacationPreviewService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock) : IVacationPreviewService
{
    private static readonly string[] BagOrder =
        [VacationMovementBag.LegalesVencidas, VacationMovementBag.Legales, VacationMovementBag.Truncas];

    public async Task<VacationPreviewDto> PreviewAsync(
        VacationPreviewInput input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == input.EmployeeId
                                         && item.CompanyId == 2
                                         && item.Status == "activo", cancellationToken)
            ?? throw new InvalidOperationException($"El empleado {input.EmployeeId} no existe o no está activo.");

        var realMovements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == input.EmployeeId
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == input.EmployeeId
                              && request.Status == "approved"
                              && request.RequiereAuditoria != true)
            .OrderBy(request => request.StartDate)
            .ThenBy(request => request.VacationId)
            .ToListAsync(cancellationToken);

        var persistedDrafts = await db.VacationAssignmentDrafts
            .AsNoTracking()
            .Where(draft => draft.EmployeeId == input.EmployeeId)
            .ToListAsync(cancellationToken);

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == input.EmployeeId)
            .ToListAsync(cancellationToken);

        var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, employeePeriods);

        var movements = realMovements.ToList();
        var effects = new List<VacationPreviewEffectDto>();
        var warnings = new List<VacationPreviewWarningDto>();
        var syntheticId = -1;

        foreach (var change in input.Cambios)
        {
            ApplyChange(change, movements, effects, warnings, ref syntheticId);
        }

        var goceByRequest = movements
            .Where(movement => movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId is not null)
            .GroupBy(movement => movement.ReferenceId!.Value)
            .ToDictionary(group => group.Key, group => group.First());

        var allocations = persistedDrafts
            .Select(draft => new VacationPreviewAllocationInput(
                draft.VacationId, draft.Bag, draft.Period, draft.EsAcumulada, draft.Days))
            .Concat(input.Asignaciones)
            .ToList();

        var allocationTotals = allocations
            .GroupBy(item => (item.Period, item.Bag, item.EsAcumulada))
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Days));

        var rows = BuildRows(movements, allocationTotals);

        var formattedRequests = new List<VacationPreviewRequestDto>();
        var lots = BuildLots(movements);

        foreach (var group in allocations.GroupBy(item => item.VacationId))
        {
            var request = requests.FirstOrDefault(item => item.VacationId == group.Key);
            if (request is not null && group.Sum(item => item.Days) > request.CalendarDays)
            {
                warnings.Add(new VacationPreviewWarningDto(
                    request.VacationId,
                    "BorradorExcedeSolicitud",
                    $"El borrador suma {group.Sum(item => item.Days):0.##} y la solicitud tiene {request.CalendarDays:0.##}."));
            }
        }

        foreach (var request in requests.Where(request => !goceByRequest.ContainsKey(request.VacationId)))
        {
            IReadOnlyList<VacationDraftSuggestionDto> suggestions = Allocate(request, lots, anchor);

            formattedRequests.Add(new VacationPreviewRequestDto(
                request.VacationId,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                suggestions));
        }

        return new VacationPreviewDto(
            input.EmployeeId,
            employee.FullName,
            employee.DocumentNumber,
            clock.PeruToday(),
            rows,
            formattedRequests,
            effects,
            warnings,
            rows.Sum(row => row.Saldo));
    }

    private static void ApplyChange(
        VacationPreviewChangeInput change,
        List<VacationMovement> movements,
        List<VacationPreviewEffectDto> effects,
        List<VacationPreviewWarningDto> warnings,
        ref int syntheticId)
    {
        if (change.Days <= 0m)
        {
            warnings.Add(new VacationPreviewWarningDto(null, "CambioSinDias", "Los días deben ser mayores que cero."));
            return;
        }

        switch (change.Kind)
        {
            case VacationPreviewChangeKind.Ganadas:
                movements.Add(Synthetic(VacationMovementType.Devengo, VacationMovementBag.Legales,
                    change.Period, change.Days, ref syntheticId));
                effects.Add(new VacationPreviewEffectDto(change.Kind,
                    $"Suma {change.Days:0.##} ganadas en Legales/{change.Period ?? "sin periodo"}."));
                break;

            case VacationPreviewChangeKind.Vencidas:
                movements.Add(Synthetic(VacationMovementType.Vencimiento, VacationMovementBag.Legales,
                    change.Period, -change.Days, ref syntheticId));
                movements.Add(Synthetic(VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas,
                    change.Period, change.Days, ref syntheticId));
                effects.Add(new VacationPreviewEffectDto(change.Kind,
                    $"Mueve {change.Days:0.##} de Legales a Vencidas en {change.Period ?? "sin periodo"}."));
                break;

            case VacationPreviewChangeKind.Acumulada:
                var vencida = movements
                    .Where(movement => movement.Type == VacationMovementType.Vencimiento
                                       && movement.Bag == VacationMovementBag.LegalesVencidas
                                       && movement.Days > 0m
                                       && movement.Period == change.Period)
                    .OrderByDescending(movement => movement.Id)
                    .FirstOrDefault();
                if (vencida is null)
                {
                    warnings.Add(new VacationPreviewWarningDto(null, "AcumuladaSinVencida",
                        $"No hay vencidas en {change.Period ?? "sin periodo"}; define primero las vencidas."));
                    break;
                }

                vencida.EsAcumulada = true;
                effects.Add(new VacationPreviewEffectDto(change.Kind,
                    $"Marca {change.Days:0.##} como acumuladas en {change.Period ?? "sin periodo"}; no altera el saldo."));
                break;

            case VacationPreviewChangeKind.Compra:
                if (!string.Equals(change.Bag, VacationMovementBag.Legales, StringComparison.Ordinal))
                {
                    warnings.Add(new VacationPreviewWarningDto(null, "CompensacionInvalida",
                        "La compra/compensación solo se admite en la bolsa Legales."));
                    break;
                }

                movements.Add(Synthetic(VacationMovementType.Compensacion, VacationMovementBag.Legales,
                    change.Period, -change.Days, ref syntheticId));
                effects.Add(new VacationPreviewEffectDto(change.Kind,
                    $"Registra compra de {change.Days:0.##} como Compensación negativa en Legales/{change.Period ?? "sin periodo"}."));
                break;

            case VacationPreviewChangeKind.Truncas:
                movements.Add(Synthetic(VacationMovementType.Devengo, VacationMovementBag.Truncas,
                    change.Period, change.Days, ref syntheticId));
                effects.Add(new VacationPreviewEffectDto(change.Kind,
                    $"Suma {change.Days:0.##} truncas en {change.Period ?? "sin periodo"}."));
                break;

            default:
                warnings.Add(new VacationPreviewWarningDto(null, "CambioDesconocido",
                    $"Tipo de cambio desconocido: {change.Kind}."));
                break;
        }
    }

    private static VacationMovement Synthetic(
        string type,
        string bag,
        string? period,
        decimal days,
        ref int syntheticId) => new()
    {
        Id = syntheticId--,
        Type = type,
        Bag = bag,
        Period = period,
        Date = DateOnly.FromDateTime(DateTime.UtcNow),
        Days = days,
        State = VacationMovementState.Vigente,
    };

    private static IReadOnlyList<VacationPreviewRowDto> BuildRows(
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyDictionary<(string? Period, string Bag, bool EsAcumulada), decimal> allocationTotals)
    {
        var cells = new Dictionary<(string? Period, string Bag, bool EsAcumulada), Cell>();

        foreach (var movement in movements.Where(movement => movement.Bag is not null))
        {
            var esAcumulada = movement.Bag == VacationMovementBag.LegalesVencidas && movement.EsAcumulada;
            var key = (movement.Period, movement.Bag!, esAcumulada);
            if (!cells.TryGetValue(key, out var cell))
            {
                cell = new Cell();
                cells[key] = cell;
            }

            if (string.Equals(movement.ReferenceType, VacationMovementReference.Apertura, StringComparison.OrdinalIgnoreCase))
                cell.Apertura += movement.Days;
            if (movement.Type == VacationMovementType.Devengo) cell.Ganadas += movement.Days;
            if (movement.Type == VacationMovementType.Ajuste
                && !string.Equals(movement.ReferenceType, VacationMovementReference.Apertura, StringComparison.OrdinalIgnoreCase))
                cell.Ganadas += movement.Days;
            if (movement.Type == VacationMovementType.Compensacion && movement.Days < 0m) cell.Compensadas += -movement.Days;
            if (movement.Type == VacationMovementType.Vencimiento && movement.Days < 0m) cell.Vencidas += -movement.Days;
            if (movement.Type == VacationMovementType.Vencimiento && movement.Days > 0m && movement.EsAcumulada)
                cell.Acumuladas += movement.Days;
            if (movement.Bag == VacationMovementBag.Truncas) cell.Truncas += movement.Days;
            cell.Saldo += movement.Days;
        }

        var keys = cells.Keys.Union(allocationTotals.Keys);
        var rows = new List<VacationPreviewRowDto>();

        foreach (var key in keys)
        {
            cells.TryGetValue(key, out var cell);
            cell ??= new Cell();
            var tomadas = allocationTotals.GetValueOrDefault(key);

            var baseDisponible = cell.Ganadas + cell.Apertura;
            var consumido = tomadas + cell.Compensadas + cell.Vencidas;
            // Adelantada es consumo del periodo actual cubierto por Truncas, no un exceso.
            var excede = key.Bag != VacationMovementBag.Adelantada && consumido > baseDisponible;
            var saldo = cell.Saldo - tomadas;

            rows.Add(new VacationPreviewRowDto(
                key.Period,
                key.Bag,
                key.EsAcumulada,
                cell.Apertura,
                cell.Ganadas,
                tomadas,
                cell.Compensadas,
                cell.Vencidas,
                cell.Acumuladas,
                cell.Truncas,
                saldo,
                baseDisponible,
                excede,
                excede
                    ? $"Tomadas + Compensadas + Vencidas ({consumido:0.##}) supera Ganadas + Apertura ({baseDisponible:0.##})."
                    : null));
        }

        return rows
            .OrderByDescending(row => row.Period)
            .ThenBy(row => row.Bag)
            .ToList();
    }

    private static List<Lot> BuildLots(IReadOnlyList<VacationMovement> movements)
    {
        var lots = new List<Lot>();

        foreach (var movement in movements.Where(movement => movement.Days > 0m && movement.Bag is not null))
        {
            lots.Add(new Lot(
                movement.Bag!,
                movement.Period,
                movement.Bag == VacationMovementBag.LegalesVencidas ? null : movement.Date.AddMonths(12),
                movement.Days));
        }

        foreach (var movement in movements.Where(movement => movement.Days < 0m && movement.Bag is not null))
        {
            var pending = -movement.Days;
            foreach (var lot in lots
                         .Where(lot => lot.Bag == movement.Bag)
                         .OrderBy(lot => lot.ExpiresOn ?? DateOnly.MaxValue))
            {
                if (pending <= 0m) break;
                var take = Math.Min(pending, lot.Remaining);
                lot.Remaining -= take;
                pending -= take;
            }
        }

        return lots;
    }

    private static IReadOnlyList<VacationDraftSuggestionDto> Allocate(
        VacationRequest request,
        List<Lot> lots,
        DateOnly? anchor)
    {
        var suggestions = new List<VacationDraftSuggestionDto>();
        var remaining = request.CalendarDays;
        var day = request.StartDate;

        while (remaining > 0m)
        {
            var dayCapacity = Math.Min(1m, remaining);
            var dayRemaining = dayCapacity;
            while (dayRemaining > 0m)
            {
                var lot = BagOrder
                    .SelectMany(bag => lots.Where(candidate => candidate.Bag == bag
                                                               && candidate.Remaining > 0m
                                                               && (candidate.ExpiresOn is null || day <= candidate.ExpiresOn)))
                    .OrderBy(candidate => candidate.ExpiresOn ?? DateOnly.MaxValue)
                    .FirstOrDefault();

                if (lot is null)
                {
                    var period = anchor is { } start ? VacationPeriodResolver.Resolve(day, start) : null;
                    if (period?.IsFirst == true)
                    {
                        suggestions.Add(new VacationDraftSuggestionDto(
                            VacationMovementBag.Adelantada, period.Label, dayRemaining, true));
                    }
                    else
                    {
                        suggestions.Add(new VacationDraftSuggestionDto("SinSaldo", null, dayRemaining, false));
                    }

                    dayRemaining = 0m;
                }
                else
                {
                    var take = Math.Min(dayRemaining, lot.Remaining);
                    lot.Remaining -= take;
                    suggestions.Add(new VacationDraftSuggestionDto(lot.Bag, lot.Period, take, false));
                    dayRemaining -= take;
                }
            }

            remaining -= dayCapacity;
            day = day.AddDays(1);
        }

        return suggestions
            .GroupBy(item => (item.Bag, item.Period))
            .Select(group => new VacationDraftSuggestionDto(
                group.Key.Bag, group.Key.Period, group.Sum(item => item.Days), group.First().EsAdelantada))
            .ToList();
    }

    private sealed class Cell
    {
        public decimal Apertura { get; set; }
        public decimal Ganadas { get; set; }
        public decimal Compensadas { get; set; }
        public decimal Vencidas { get; set; }
        public decimal Acumuladas { get; set; }
        public decimal Truncas { get; set; }
        public decimal Saldo { get; set; }
    }

    private sealed class Lot(string bag, string? period, DateOnly? expiresOn, decimal remaining)
    {
        public string Bag { get; } = bag;
        public string? Period { get; } = period;
        public DateOnly? ExpiresOn { get; } = expiresOn;
        public decimal Remaining { get; set; } = remaining;
    }
}

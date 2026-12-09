using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Communication;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Communication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Prepara y envía la planificación. No crea otro cliente de correo: reutiliza IMailService.
/// El Excel se genera en memoria con ClosedXML y se conserva el snapshot en Planificacion_Envios.
/// </summary>
public sealed class PlanificacionEnvioService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationTeamService teamService,
    IImpersonationWriteGuard? writeGuard,
    IMailService mailService,
    TimeProvider clock,
    IOptions<PlanificacionEnvioOptions> options,
    string? contentRootPath = null,
    IOptions<PlanificacionControlOptions>? controlOptions = null,
    IOptions<VacationOpeningPlanningOptions>? openingPlanning = null,
    IPlanningLedgerReader? planningLedgerReader = null,
    IVacationPlanningGate? vacationPlanningGate = null) : IPlanificacionEnvioService
{
    private readonly DateOnly planningControlStart = controlOptions?.Value.FechaInicioControlPlanificacion ?? PlanificacionControlOptions.DefaultStart;
    private static readonly string[] ClosedStatuses = ["rejected", "cancelled", "canceled"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<PlanificacionEnvioPageDto?> GetAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        if (!await InScopeAsync(bossEmployeeId, employeeId, unrestricted, cancellationToken)) return null;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (vacationPlanningGate is null)
            await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken, planningLedgerReader);
        else if (await vacationPlanningGate.TryEnterPlanningReconciliationAsync(cancellationToken) is { } reconciliationLease)
            await using (reconciliationLease)
                await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken, planningLedgerReader);

        var employee = await db.Employees
            .AsNoTracking()
            .Include(row => row.BossMap)
            .Include(row => row.Boss)
            .FirstOrDefaultAsync(row => row.EmployeeId == employeeId, cancellationToken);
        if (employee is null) return null;

        var today = clock.PeruToday();
        var requests = await LoadActiveRequestsAsync(db, employeeId, cancellationToken);
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Include(plan => plan.CreatedByEmployee)
            .Where(plan => plan.EmployeeId == employeeId
                           && plan.Estado == VacationPlanStatus.Pendiente
                           && plan.FechaFinPropuesta >= today)
            .OrderBy(plan => plan.FechaInicioPropuesta)
            .ThenBy(plan => plan.Id)
            .ToListAsync(cancellationToken);

        var periods = await LoadHistoricalPeriodsAsync(db, employeeId, plans, cancellationToken);
        var ledgerBlocked = await IsLedgerBlockedAsync(db, employeeId, today, cancellationToken);
        var sends = await LoadSendDetailsAsync(db, employeeId, cancellationToken);
        var coverage = BuildCoverage(employeeId, today, plans, requests);
        var items = BuildItems(plans, requests, periods, sends, coverage, ledgerBlocked);
        var email = NormalizeEmail(await LoadCorporateEmailAsync(db, employeeId, cancellationToken));
        var (emailAuthorized, emailWarning) = ValidateCorporateEmail(email);

        var summary = new PlanificacionEnvioSummaryDto(
            items.Count,
            items.Count(item => item.EstadoComunicacion == PlanificacionEnvioEstado.SinComunicar),
            items.Where(item => item.CanSelect).Sum(item => item.Days));

        return new PlanificacionEnvioPageDto(
            employee.EmployeeId,
            employee.FullName,
            string.IsNullOrWhiteSpace(email) ? null : email,
            emailAuthorized,
            emailWarning,
            items,
            summary,
            await GetSyncStatusAsync(db, cancellationToken),
            options.Value.DominiosAutorizados.ToArray());
    }

    public async Task<PlanificacionEnvioPreviewDto> PrepareAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        IReadOnlyList<int> planIds,
        CancellationToken cancellationToken = default)
    {
        if (!await InScopeAsync(bossEmployeeId, employeeId, unrestricted, cancellationToken))
            return EmptyPreview("El colaborador no está en tu equipo.");

        var ids = planIds.Distinct().ToArray();
        if (ids.Length == 0)
            return EmptyPreview("Selecciona al menos una planificación.");
        if (ids.Length != planIds.Count)
            return EmptyPreview("Hay planificaciones repetidas en la selección.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (vacationPlanningGate is null)
            await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken, planningLedgerReader);
        else if (await vacationPlanningGate.TryEnterPlanningReconciliationAsync(cancellationToken) is { } reconciliationLease)
            await using (reconciliationLease)
                await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock, cancellationToken, planningLedgerReader);

        var employee = await db.Employees
            .AsNoTracking()
            .Include(row => row.BossMap)
            .Include(row => row.Boss)
            .FirstOrDefaultAsync(row => row.EmployeeId == employeeId, cancellationToken);
        if (employee is null)
            return EmptyPreview("No se encontró al colaborador.");

        var today = clock.PeruToday();
        var requests = await LoadActiveRequestsAsync(db, employeeId, cancellationToken);
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Include(plan => plan.CreatedByEmployee)
            .Where(plan => plan.EmployeeId == employeeId
                           && plan.Estado == VacationPlanStatus.Pendiente
                           && plan.FechaFinPropuesta >= today)
            .OrderBy(plan => plan.FechaInicioPropuesta)
            .ThenBy(plan => plan.Id)
            .ToListAsync(cancellationToken);

        var periods = await LoadHistoricalPeriodsAsync(db, employeeId, plans, cancellationToken);
        var ledgerBlocked = await IsLedgerBlockedAsync(db, employeeId, today, cancellationToken);
        if (ledgerBlocked)
            return EmptyPreview("El saldo oficial requiere revisión de confianza antes de comunicar la planificación.");
        var sends = await LoadSendDetailsAsync(db, employeeId, cancellationToken);
        var coverage = BuildCoverage(employeeId, today, plans, requests);
        var items = BuildItems(plans, requests, periods, sends, coverage, ledgerBlocked);
        var selected = items.Where(item => ids.Contains(item.PlanId)).ToList();
        var selectedIds = selected.Select(item => item.PlanId).ToHashSet();

        if (selected.Count != ids.Length)
            return EmptyPreview("Una o más planificaciones ya no están disponibles. Actualiza la lista.");
        if (selected.Any(item => !item.CanSelect))
            return EmptyPreview("La selección contiene una planificación que requiere conciliación previa.");

        var snapshots = selected
            .Select(item => SnapshotFor(plans.First(plan => plan.Id == item.PlanId), item.Periodo, item.TipoVacaciones, item.Periodos))
            .OrderBy(snapshot => snapshot.StartDate)
            .ThenBy(snapshot => snapshot.PlanId)
            .ToList();
        snapshots = await AttachFractionationAsync(db, snapshots, cancellationToken);

        var signature = Signature(snapshots);
        var email = NormalizeEmail(await LoadCorporateEmailAsync(db, employeeId, cancellationToken));
        var (authorized, _) = ValidateCorporateEmail(email);
        var manager = ManagerName(employee, plans);
        var emissionDate = today;
        var subject = PlanificacionEnvioDocumentBuilder.Asunto;
        var html = PlanificacionEnvioDocumentBuilder.BuildHtml(
            employee.FullName, manager, snapshots, options.Value, emissionDate);
        var excel = PlanificacionEnvioDocumentBuilder.BuildExcel(
            employee.FullName,
            manager,
            snapshots,
            options.Value,
            emissionDate,
            LogoPath());
        var prior = await HasPriorAcceptedAsync(db, employeeId, cancellationToken);

        return new PlanificacionEnvioPreviewDto(
            Guid.NewGuid().ToString("N"),
            signature,
            prior ? PlanificacionEnvioTipo.Reenvio : PlanificacionEnvioTipo.Inicial,
            subject,
            html,
            PlanificacionEnvioDocumentBuilder.BuildFileName(employee.FullName, emissionDate),
            excel,
            snapshots.Count,
            snapshots.Sum(snapshot => snapshot.Days),
            email,
            authorized,
            null,
            options.Value.DominiosAutorizados.ToArray(),
            snapshots);
    }

    public async Task<PlanificacionEnvioSendResult> SendAsync(
        PlanificacionEnvioSendRequest request,
        CancellationToken cancellationToken = default)
    {
        if (openingPlanning?.Value.Enabled == true)
        {
            return new(
                false,
                false,
                "Modo de validación OpeningPlanning: envío deshabilitado. No se guardan ni envían planificaciones.",
                null,
                null);
        }

        if (writeGuard is not null)
            await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var planningWrite = vacationPlanningGate is null
            ? NoopAsyncDisposable.Instance
            : await vacationPlanningGate.EnterPlanningWriteAsync(cancellationToken);

        if (request.PlanIds.Count == 0)
            return new(false, false, "Selecciona al menos una planificación.", null, null);
        if (string.IsNullOrWhiteSpace(request.ClaveIdempotencia))
            return new(false, false, "La solicitud de envío no tiene clave de idempotencia.", null, null);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.PlanificacionEnvios
            .AsNoTracking()
            .FirstOrDefaultAsync(envio => envio.ClaveIdempotencia == request.ClaveIdempotencia, cancellationToken);
        if (existing is not null)
        {
            return existing.Resultado == PlanificacionEnvioResultado.Aceptado
                ? new(true, false, null, existing.Id, existing.Resultado)
                : new(false, false,
                    existing.Resultado == PlanificacionEnvioResultado.Enviando
                        ? "El envío ya está en curso."
                        : existing.Error ?? "El envío anterior falló. Genera una nueva vista previa para reintentar.",
                    existing.Id,
                    existing.Resultado);
        }

        if (!await InScopeAsync(request.BossEmployeeId, request.EmployeeId, request.Unrestricted, cancellationToken))
            return new(false, false, "El colaborador no está en tu equipo.", null, null);

        await VacationPlanReconciler.ReconcileAsync(db, [request.EmployeeId], clock, cancellationToken, planningLedgerReader);

        var employee = await db.Employees
            .AsNoTracking()
            .Include(row => row.BossMap)
            .Include(row => row.Boss)
            .FirstOrDefaultAsync(row => row.EmployeeId == request.EmployeeId, cancellationToken);
        if (employee is null)
            return new(false, false, "No se encontró al colaborador.", null, null);

        var today = clock.PeruToday();
        var requests = await LoadActiveRequestsAsync(db, request.EmployeeId, cancellationToken);
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Include(plan => plan.CreatedByEmployee)
            .Where(plan => plan.EmployeeId == request.EmployeeId
                           && plan.Estado == VacationPlanStatus.Pendiente
                           && plan.FechaFinPropuesta >= today)
            .OrderBy(plan => plan.FechaInicioPropuesta)
            .ThenBy(plan => plan.Id)
            .ToListAsync(cancellationToken);

        var periods = await LoadHistoricalPeriodsAsync(db, request.EmployeeId, plans, cancellationToken);
        var ledgerBlocked = await IsLedgerBlockedAsync(db, request.EmployeeId, today, cancellationToken);
        if (ledgerBlocked)
            return new(false, false, "El saldo oficial requiere revisión de confianza antes de comunicar la planificación.", null, null);
        var sends = await LoadSendDetailsAsync(db, request.EmployeeId, cancellationToken);
        var coverage = BuildCoverage(request.EmployeeId, today, plans, requests);
        var items = BuildItems(plans, requests, periods, sends, coverage, ledgerBlocked);
        var selected = items.Where(item => request.PlanIds.Contains(item.PlanId)).ToList();
        var selectedIds = selected.Select(item => item.PlanId).ToHashSet();

        var snapshots = selected
            .Where(item => item.CanSelect)
            .Select(item => SnapshotFor(plans.First(plan => plan.Id == item.PlanId), item.Periodo, item.TipoVacaciones, item.Periodos))
            .OrderBy(snapshot => snapshot.StartDate)
            .ThenBy(snapshot => snapshot.PlanId)
            .ToList();
        snapshots = await AttachFractionationAsync(db, snapshots, cancellationToken);
        var currentSignature = Signature(snapshots);

        if (selected.Count != request.PlanIds.Distinct().Count()
            || selected.Any(item => !item.CanSelect)
            || !string.Equals(currentSignature, request.HuellaPlanes, StringComparison.Ordinal))
        {
            var refreshed = await PrepareAsync(
                request.BossEmployeeId,
                request.EmployeeId,
                request.Unrestricted,
                request.PlanIds,
                cancellationToken);
            return new(false, true,
                "La planificación cambió, fue eliminada o se concilió después de la vista previa. Revisa y confirma nuevamente.",
                null,
                null,
                refreshed);
        }

        if (snapshots.Count == 0)
            return new(false, false, "No hay planificaciones válidas para enviar.", null, null);

        var to = NormalizeEmail(request.Destinatario);
        if (!IsAuthorizedEmail(to, out var toError))
            return new(false, false, toError, null, null);

        var cc = (request.Cc ?? [])
            .SelectMany(value => (value ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(NormalizeEmail)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (cc.Count > Math.Max(0, options.Value.MaxCC))
            return new(false, false, $"Puedes agregar como máximo {options.Value.MaxCC} destinatarios en CC.", null, null);
        foreach (var address in cc)
        {
            if (!IsAuthorizedEmail(address, out var ccError))
                return new(false, false, $"CC inválido: {ccError}", null, null);
        }

        var manager = ManagerName(employee, plans);
        var subject = PlanificacionEnvioDocumentBuilder.Asunto;
        var html = PlanificacionEnvioDocumentBuilder.BuildHtml(
            employee.FullName, manager, snapshots, options.Value, today);
        var excel = PlanificacionEnvioDocumentBuilder.BuildExcel(
            employee.FullName,
            manager,
            snapshots,
            options.Value,
            today,
            LogoPath());
        var fileName = PlanificacionEnvioDocumentBuilder.BuildFileName(employee.FullName, today);
        var now = clock.UtcStamp();
        var tipo = await HasPriorAcceptedAsync(db, request.EmployeeId, cancellationToken)
            ? PlanificacionEnvioTipo.Reenvio
            : PlanificacionEnvioTipo.Inicial;

        var envio = new PlanificacionEnvio
        {
            EmployeeId = request.EmployeeId,
            EnviadoPorEmployeeId = request.BossEmployeeId,
            Tipo = tipo,
            Destinatario = to,
            CC = cc.Count == 0 ? null : string.Join("; ", cc),
            FechaEnvio = now,
            Asunto = subject,
            CuerpoHtml = html,
            SnapshotJson = JsonSerializer.Serialize(snapshots, JsonOptions),
            Resultado = PlanificacionEnvioResultado.Enviando,
            Intentos = 1,
            ClaveIdempotencia = request.ClaveIdempotencia,
            CreatedAt = now
        };
        envio.Detalles = snapshots.Select(snapshot => new PlanificacionEnvioDetalle
        {
            PlanId = snapshot.PlanId,
            ConnectId = snapshot.ConnectId,
            FechaInicio = snapshot.StartDate,
            FechaFin = snapshot.EndDate,
            Dias = snapshot.Days,
            Periodo = snapshot.Periodo,
            TipoVacaciones = snapshot.TipoVacaciones,
            PlanUpdatedAt = snapshot.UpdatedAt,
            SnapshotJson = JsonSerializer.Serialize(snapshot, JsonOptions)
        }).ToList();
        db.PlanificacionEnvios.Add(envio);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            var duplicate = await db.PlanificacionEnvios
                .AsNoTracking()
                .FirstOrDefaultAsync(row => row.ClaveIdempotencia == request.ClaveIdempotencia, cancellationToken);
            if (duplicate is not null)
            {
                return duplicate.Resultado == PlanificacionEnvioResultado.Aceptado
                    ? new(true, false, null, duplicate.Id, duplicate.Resultado)
                    : new(false, false, "Otro envío con la misma clave está en curso o falló. Genera una nueva vista previa.", duplicate.Id, duplicate.Resultado);
            }

            throw;
        }

        try
        {
            await mailService.SendAsync(new MailRequest(
                [to],
                subject,
                html,
                IsHtml: true,
                Cc: cc.Count == 0 ? null : cc,
                Attachments:
                [
                    new MailAttachment(
                        fileName,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        excel)
                ]), cancellationToken);

            envio.Resultado = PlanificacionEnvioResultado.Aceptado;
            envio.Error = null;
            await db.SaveChangesAsync(cancellationToken);
            return new(true, false, null, envio.Id, envio.Resultado);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            envio.Resultado = PlanificacionEnvioResultado.Error;
            envio.Error = Truncate(exception.Message, 1000);
            await db.SaveChangesAsync(CancellationToken.None);
            return new(false, false, "Microsoft Graph no aceptó el envío. " + envio.Error, envio.Id, envio.Resultado);
        }
    }

    private async Task<bool> InScopeAsync(int bossEmployeeId, int employeeId, bool unrestricted, CancellationToken cancellationToken) =>
        unrestricted || await teamService.IsInScopeAsync(bossEmployeeId, employeeId, cancellationToken);

    private async Task<bool> IsLedgerBlockedAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly asOf,
        CancellationToken cancellationToken)
    {
        var snapshot = await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(clock))
            .LoadAsync(db, [employeeId], asOf, cancellationToken);
        return snapshot.BlockedEmployees.Contains(employeeId);
    }

    private static async Task<List<VacationRequest>> LoadActiveRequestsAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken) =>
        await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId
                              && request.VacationId > 0
                              && request.RequiereAuditoria != true
                              && !ClosedStatuses.Contains(request.Status))
            .ToListAsync(cancellationToken);

    private async Task<Dictionary<int, IReadOnlyList<PlanificacionEnvioPeriodoDto>>> LoadHistoricalPeriodsAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<VacationPlan> plans,
        CancellationToken cancellationToken)
    {
        // La fuente vigente de periodos es Planificación Histórica.
        // Se usan solo filas Legales vigentes para identificar los ciclos principales; las
        // bolsas vencidas siguen participando en la contabilización de saldos.
        var snapshot = await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(clock))
            .LoadAsync(db, [employeeId], clock.PeruToday(), cancellationToken);
        var rows = snapshot.Rows
            .Where(row => row.EmployeeId == employeeId
                          && row.IsCurrent
                          && row.BagType == VacationLedgerCategory.Legales
                          && row.PeriodStartDate != null
                          && row.PeriodEndDate != null)
            .Select(row => new
            {
                row.Period,
                Start = row.PeriodStartDate!.Value,
                End = row.PeriodEndDate!.Value
            })
            .ToList();

        var windows = rows
            .GroupBy(row => row.Period)
            .Select(group => new HistoricalPeriodWindow(
                group.Key,
                group.Min(row => row.Start),
                group.Max(row => row.End)))
            .OrderBy(window => window.Start)
            .ThenBy(window => window.End)
            .ToList();

        var result = new Dictionary<int, IReadOnlyList<PlanificacionEnvioPeriodoDto>>();
        foreach (var plan in plans)
        {
            result[plan.Id] = DistributeAcrossHistoricalPeriods(plan, windows);
        }

        return result;
    }

    private static IReadOnlyList<PlanificacionEnvioPeriodoDto> DistributeAcrossHistoricalPeriods(
        VacationPlan plan,
        IReadOnlyList<HistoricalPeriodWindow> windows)
    {
        if (windows.Count == 0 || plan.DiasPropuestos <= 0m)
        {
            return plan.DiasPropuestos <= 0m
                ? []
                : [new PlanificacionEnvioPeriodoDto("Planificación histórica actual", plan.DiasPropuestos)];
        }

        var remaining = plan.DiasPropuestos;
        var overlaps = windows
            .Where(window => window.Start <= plan.FechaFinPropuesta && window.End >= plan.FechaInicioPropuesta)
            .ToList();

        var allocations = new List<PlanificacionEnvioPeriodoDto>();
        foreach (var window in overlaps)
        {
            if (remaining <= 0m) break;

            var start = window.Start > plan.FechaInicioPropuesta ? window.Start : plan.FechaInicioPropuesta;
            var end = window.End < plan.FechaFinPropuesta ? window.End : plan.FechaFinPropuesta;
            var available = Math.Max(0m, end.DayNumber - start.DayNumber + 1);
            var days = Math.Min(remaining, available);
            if (days <= 0m) continue;

            allocations.Add(new PlanificacionEnvioPeriodoDto(window.Period, days));
            remaining -= days;
        }

        if (remaining > 0m)
        {
            var fallback = overlaps.LastOrDefault()
                ?? windows.LastOrDefault(window => window.Start <= plan.FechaInicioPropuesta)
                ?? windows[0];
            allocations.Add(new PlanificacionEnvioPeriodoDto(fallback.Period, remaining));
        }

        return allocations;
    }

    private static string FormatHistoricalPeriods(IReadOnlyList<PlanificacionEnvioPeriodoDto> periods) =>
        periods.Count == 0
            ? "Planificación histórica actual"
            : string.Join(" + ", periods.Select(period =>
                $"{period.Periodo} ({period.Dias.ToString("0.##", CultureInfo.InvariantCulture)} d)"));

    private sealed record HistoricalPeriodWindow(string Period, DateOnly Start, DateOnly End);
    private static async Task<List<SendDetailRow>> LoadSendDetailsAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken) =>
        await (from detail in db.PlanificacionEnvioDetalles.AsNoTracking()
               join envio in db.PlanificacionEnvios.AsNoTracking() on detail.EnvioId equals envio.Id
               where envio.EmployeeId == employeeId
               orderby envio.FechaEnvio descending, detail.Id descending
               select new SendDetailRow(
                   detail.PlanId,
                   envio.FechaEnvio,
                   envio.Resultado,
                   detail.PlanUpdatedAt))
            .Take(500)
            .ToListAsync(cancellationToken);

    private PlanningCoverageResult BuildCoverage(
        int employeeId,
        DateOnly today,
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests) =>
        PlanningCoverageBuilder.Build(new PlanningCoverageInput(
            employeeId,
            today,
            0m,
            PlanningCoverageReader.MapPlans(plans),
            PlanningCoverageReader.MapRequests(requests),
            HistoricalRegularizationStart: planningControlStart));

    private List<PlanificacionEnvioItemDto> BuildItems(
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests,
        IReadOnlyDictionary<int, IReadOnlyList<PlanificacionEnvioPeriodoDto>> periods,
        IReadOnlyList<SendDetailRow> sends,
        PlanningCoverageResult coverage,
        bool ledgerBlocked = false)
    {
        var conciliatedIds = coverage.ConciliatedPlans.Select(plan => plan.PlanId).ToHashSet();
        var result = new List<PlanificacionEnvioItemDto>();

        foreach (var plan in plans.Where(plan => !VacationPlanOrigin.IsAutoGenerated(plan)))
        {
            if (conciliatedIds.Contains(plan.Id)) continue;

            var requires = coverage.PendingPlanIds.Contains(plan.Id);
            var status = CommunicationStatus(plan, sends);
            var canSelect = !requires && !ledgerBlocked;
            var reason = ledgerBlocked
                ? "El saldo oficial requiere revisión de confianza antes de comunicar la planificación."
                : requires
                ? "La planificación se cruza con una solicitud de BUK. Resuélvelo en Conciliación."
                : null;

            if (requires) status = PlanificacionEnvioEstado.RequiereConciliacion;

            var historicalPeriods = periods.GetValueOrDefault(plan.Id) ?? [];
            result.Add(new PlanificacionEnvioItemDto(
                plan.Id,
                plan.ConnectId,
                plan.FechaInicioPropuesta,
                plan.FechaFinPropuesta,
                plan.DiasPropuestos,
                FormatHistoricalPeriods(historicalPeriods),
                VacationType(plan),
                status,
                canSelect,
                reason,
                requires,
                requires ? "Existe una solicitud oficial que no coincide exactamente con este plan." : null,
                sends.FirstOrDefault(row => row.PlanId == plan.Id && row.Resultado == PlanificacionEnvioResultado.Aceptado)?.SentAt,
                plan.UpdatedAt,
                plan.ConnectId is not null,
                historicalPeriods));
        }

        return result
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.PlanId)
            .ToList();
    }
    private static string CommunicationStatus(VacationPlan plan, IReadOnlyList<SendDetailRow> sends)
    {
        var latest = sends.FirstOrDefault(row => row.PlanId == plan.Id);
        if (latest is null) return PlanificacionEnvioEstado.SinComunicar;
        if (latest.Resultado == PlanificacionEnvioResultado.Error) return PlanificacionEnvioEstado.Error;
        if (latest.Resultado != PlanificacionEnvioResultado.Aceptado) return PlanificacionEnvioEstado.SinComunicar;
        return latest.PlanUpdatedAt == plan.UpdatedAt
            ? PlanificacionEnvioEstado.Comunicado
            : PlanificacionEnvioEstado.Modificado;
    }

    private static PlanificacionEnvioSnapshotDto SnapshotFor(VacationPlan plan, string period, string vacationType, IReadOnlyList<PlanificacionEnvioPeriodoDto>? periods = null) => new(
        plan.Id,
        plan.ConnectId,
        plan.FechaInicioPropuesta,
        plan.FechaFinPropuesta,
        plan.DiasPropuestos,
        period,
        vacationType,
        plan.UpdatedAt,
        plan.SolicitudId?.ToString(CultureInfo.InvariantCulture),
        plan.Estado,
        periods);

    private static async Task<List<PlanificacionEnvioSnapshotDto>> AttachFractionationAsync(
        IbrDbContext db,
        IReadOnlyList<PlanificacionEnvioSnapshotDto> snapshots,
        CancellationToken cancellationToken)
    {
        var planIds = snapshots.Select(snapshot => snapshot.PlanId).Distinct().ToArray();
        if (planIds.Length == 0) return snapshots.ToList();
        var rows = await db.VacationFractionationAttributions.AsNoTracking()
            .Where(row => planIds.Contains(row.OriginId)
                          && row.OriginType == VacationFractionationOriginType.Plan)
            .ToListAsync(cancellationToken);
        var byPlan = rows.GroupBy(row => row.OriginId).ToDictionary(group => group.Key, group =>
            (IReadOnlyList<PlanificacionEnvioFraccionamientoDto>)group.Select(row =>
                new PlanificacionEnvioFraccionamientoDto(row.VinculoLaboralId, row.EarningPeriodId,
                    row.Block, row.Days, row.Attribution, row.EvidenceJson)).ToList());
        return snapshots.Select(snapshot => snapshot with
        {
            AtribucionesFraccionamiento = byPlan.GetValueOrDefault(snapshot.PlanId, [])
        }).ToList();
    }

    private static string VacationType(VacationPlan plan)
    {
        var allocations = VacationBagFifo.Parse(plan.DesgloseBolsas);
        return allocations.Any(item => item.Tipo is "Adelantada" or "SinSaldo")
            ? "Adelantadas"
            : "Ganadas";
    }

    private static string Signature(IReadOnlyList<PlanificacionEnvioSnapshotDto> snapshots)
    {
        var raw = string.Join("|", snapshots.Select(snapshot =>
            $"{snapshot.PlanId}:{snapshot.StartDate:yyyyMMdd}:{snapshot.EndDate:yyyyMMdd}:{snapshot.Days:0.####}:{snapshot.UpdatedAt:O}:{snapshot.EstadoPlan}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private static string ManagerName(Employee employee, IReadOnlyList<VacationPlan> plans)
    {
        var creator = plans
            .Select(plan => plan.CreatedByEmployee?.FullName ?? plan.CreatedByEmail)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        return creator
            ?? employee.BossMap?.FullName
            ?? employee.Boss?.FullName
            ?? "Jefe directo";
    }

    private static async Task<bool> HasPriorAcceptedAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken) =>
        await db.PlanificacionEnvios
            .AsNoTracking()
            .AnyAsync(envio => envio.EmployeeId == employeeId
                               && envio.Resultado == PlanificacionEnvioResultado.Aceptado,
                cancellationToken);

    /// <summary>
    /// Correo corporativo de la cuenta de usuario vinculada al colaborador. Es la fuente del
    /// destinatario en el envío de planificación; no se toma el correo del maestro de empleados.
    /// </summary>
    private static async Task<string?> LoadCorporateEmailAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var emails = await db.AppUsers
            .AsNoTracking()
            .Where(user => user.EmployeeId == employeeId
                           && user.EmailCorporativo != null
                           && user.EmailCorporativo != "")
            .OrderByDescending(user => user.IsActive == true)
            .ThenBy(user => user.UserId)
            .Select(user => user.EmailCorporativo)
            .ToListAsync(cancellationToken);

        return emails
            .Select(value => value?.Trim())
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    private (bool Authorized, string? Warning) ValidateCorporateEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return (false, "El usuario no tiene correo corporativo registrado. Ingresa un destinatario corporativo antes de enviar.");
        if (!IsAuthorizedEmail(email, out var error))
            return (false, error);
        return (true, null);
    }

    private bool IsAuthorizedEmail(string? email, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(email))
        {
            error = "Ingresa un correo destinatario.";
            return false;
        }

        if (!MailAddress.TryCreate(email.Trim(), out var address)
            || !string.Equals(address.Address, email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            error = $"El correo «{email}» no es válido.";
            return false;
        }

        var domain = address.Host.Trim().TrimEnd('.');
        var allowed = options.Value.DominiosAutorizados
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim().TrimStart('@').TrimEnd('.'))
            .ToList();
        if (allowed.Count == 0)
        {
            error = "No hay dominios de correo autorizados configurados.";
            return false;
        }

        if (!allowed.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            error = $"El correo «{email}» no pertenece a un dominio autorizado ({string.Join(", ", allowed)}).";
            return false;
        }

        return true;
    }

    private string? LogoPath()
    {
        if (string.IsNullOrWhiteSpace(contentRootPath)) return null;
        var path = Path.Combine(contentRootPath, "wwwroot", "img", "brand", "ibr-logo.png");
        return File.Exists(path) ? path : null;
    }

    private static string NormalizeEmail(string? value) =>
        value?.Trim() ?? string.Empty;

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private static PlanificacionEnvioPreviewDto EmptyPreview(string block) => new(
        string.Empty,
        string.Empty,
        PlanificacionEnvioTipo.Inicial,
        PlanificacionEnvioDocumentBuilder.Asunto,
        string.Empty,
        string.Empty,
        [],
        0,
        0,
        null,
        false,
        block,
        [],
        []);

    private async Task<PlanificacionSyncStatusDto> GetSyncStatusAsync(IbrDbContext db, CancellationToken cancellationToken)
    {
        var endpoint = await db.IntegrationEndpoints
            .AsNoTracking()
            .Where(row => row.Code == "vacations")
            .OrderBy(row => row.EndpointId)
            .Select(row => new { row.EndpointId, row.CronExpression, row.TimeZoneId })
            .FirstOrDefaultAsync(cancellationToken);

        if (endpoint is null)
            return new(false, null, null, null, null, null, "America/Lima");

        var runs = await db.IntegrationRuns
            .AsNoTracking()
            .Where(run => run.EndpointId == endpoint.EndpointId)
            .OrderByDescending(run => run.StartedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        var lastSuccess = runs.FirstOrDefault(run => run.Status == IntegrationRunStatus.Success);
        var lastFailure = runs.FirstOrDefault(run => run.Status == IntegrationRunStatus.Failed);
        var last = runs.FirstOrDefault();
        return new PlanificacionSyncStatusDto(
            runs.Any(run => run.Status == IntegrationRunStatus.Running),
            lastSuccess?.FinishedAt ?? lastSuccess?.StartedAt,
            lastFailure?.FinishedAt ?? lastFailure?.StartedAt,
            last?.StartedAt,
            lastFailure?.ErrorMessage,
            endpoint.CronExpression,
            endpoint.TimeZoneId);
    }

    private sealed record SendDetailRow(int PlanId, DateTime SentAt, string Resultado, DateTime? PlanUpdatedAt);
}

using Ibr.Application.Time;
using Ibr.Application.Vacations;
using static Ibr.Application.Vacations.VacationConfidenceReevaluation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// INC-06A: la atribución de regularización debe salir del goce efectivo, no de la suma bruta
/// de Solicitud_Asignaciones. El historial se conserva; lo que cambia es lo que se cuenta.
/// </summary>
public sealed class VacationLedgerRegularizationAttributionTests : IAsyncLifetime
{
    private const int EmployeeId = 99001;
    private const int CompanyId = 2;
    private const string Vinculo = "BUK:99001:2025-09-01";
    private const string Period = "2025-2026";
    private static readonly DateOnly Cutoff = new(2026, 12, 9);
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FixedClock _clock = new(Now);
    private DbContextOptions<IbrDbContext> _options = null!;
    private IbrDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => _clock.GetUtcNow().UtcDateTime);
        _connection.CreateFunction("sysutcdatetime", () => _clock.GetUtcNow().UtcDateTime);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();
        _db.Companies.Add(new Company { CompanyId = CompanyId, Name = "IBR", IsActive = true });
        _db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = CompanyId,
            FullName = "INC-06A",
            Email = "inc06a@example.test",
            HireDate = new DateOnly(2025, 9, 1),
            Status = "activo",
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Setenta_y_uno_historicos_y_trece_efectivos_reconocen_solo_trece()
    {
        const int vacationId = 61001;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 17), 13m);
        foreach (var days in new[] { 8m, 8m, 9m, 10m, 11m, 12m })
        {
            var historical = await AddMovementAsync(
                vacationId, -days, Period, state: VacationMovementState.Anulado);
            await AddAssignmentAsync(vacationId, historical.Id, days, Period);
        }

        var current = await AddMovementAsync(vacationId, -13m, Period);
        await AddAssignmentAsync(vacationId, current.Id, 13m, Period);

        // Evidencia del defecto anterior: la suma bruta de la tabla era 71.
        Assert.Equal(71m, await _db.VacationRequestAssignments
            .Where(row => row.VacationId == vacationId)
            .SumAsync(row => row.Days));

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        Assert.Equal(13m, evidence.AttributedDays);
        Assert.Equal(13m, evidence.AttributionSlices.Sum(row => row.Days));

        var result = Evaluate([evidence], Cutoff);
        Assert.Equal(VacationConfidenceReevaluation.RequestAttributionStatus.Completa,
            Assert.Single(result.RequestAttributions).Status);
    }

    [Fact]
    public async Task Movimiento_anulado_con_asignaciones_no_atribuye_dias()
    {
        const int vacationId = 61002;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 9), 5m);
        var cancelled = await AddMovementAsync(vacationId, -5m, Period, state: VacationMovementState.Anulado);
        await AddAssignmentAsync(vacationId, cancelled.Id, 5m, Period);

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        Assert.Equal(0m, evidence.AttributedDays);
        Assert.Equal(RequestAttributionStatus.Insuficiente,
            Assert.Single(Evaluate([evidence], Cutoff).RequestAttributions).Status);
    }

    [Fact]
    public async Task Movimiento_completamente_neutralizado_no_atribuye_dias()
    {
        const int vacationId = 61003;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 9), 5m);
        var original = await AddMovementAsync(vacationId, -5m, Period);
        await AddAssignmentAsync(vacationId, original.Id, 5m, Period);
        await AddReversalAsync(vacationId, original.Id, 5m);

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        Assert.Equal(0m, evidence.AttributedDays);
        var result = Evaluate([evidence], Cutoff);
        Assert.Equal(RequestAttributionStatus.Insuficiente,
            Assert.Single(result.RequestAttributions).Status);
        Assert.Equal(VacationConfidenceReevaluation.Media, result.ProposedConfidence);
    }

    [Fact]
    public async Task Solicitud_distribuida_en_multiples_periodos_conserva_el_reparto()
    {
        const int vacationId = 61004;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 17), 13m);
        var movement = await AddMovementAsync(vacationId, -13m, null);
        await AddAssignmentAsync(vacationId, movement.Id, 8m, "2025-2026");
        await AddAssignmentAsync(vacationId, movement.Id, 5m, "2026-2027");

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        Assert.Equal(13m, evidence.AttributedDays);
        Assert.Equal(2, evidence.AttributionSlices.Count);
        Assert.Contains(evidence.AttributionSlices, row => row.Period == "2025-2026" && row.Days == 8m);
        Assert.Contains(evidence.AttributionSlices, row => row.Period == "2026-2027" && row.Days == 5m);

        var result = Evaluate([evidence], Cutoff);
        Assert.Equal(RequestAttributionStatus.Completa,
            Assert.Single(result.RequestAttributions).Status);
    }

    [Fact]
    public async Task Atribucion_insuficiente_ocultada_por_historico_ya_no_es_completa()
    {
        const int vacationId = 61005;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 17), 13m);
        var historical = await AddMovementAsync(vacationId, -5m, Period, state: VacationMovementState.Anulado);
        await AddAssignmentAsync(vacationId, historical.Id, 5m, Period);
        var current = await AddMovementAsync(vacationId, -8m, Period);
        await AddAssignmentAsync(vacationId, current.Id, 8m, Period);

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        Assert.Equal(8m, evidence.AttributedDays);
        var result = Evaluate([evidence], Cutoff);
        Assert.Contains(vacationId, result.RequestsWithoutAttribution);
        Assert.Equal(RequestAttributionStatus.Insuficiente,
            Assert.Single(result.RequestAttributions).Status);
    }

    [Fact]
    public async Task Atribucion_excesiva_no_se_considera_completa()
    {
        const int vacationId = 61006;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 9), 5m);
        var movement = await AddMovementAsync(vacationId, -7m, Period);
        await AddAssignmentAsync(vacationId, movement.Id, 7m, Period);

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        var result = Evaluate([evidence], Cutoff);
        Assert.Equal(RequestAttributionStatus.Excesiva,
            Assert.Single(result.RequestAttributions).Status);
        Assert.Contains(vacationId, result.RequestsWithExcessiveAttribution);
        Assert.DoesNotContain(vacationId, result.RequestsWithCompleteAttribution);
        Assert.Equal(VacationConfidenceReevaluation.Media, result.ProposedConfidence);
    }

    [Fact]
    public async Task Goce_progresivo_compara_contra_dias_exigibles_a_la_fecha()
    {
        const int vacationId = 61007;
        await AddRequestAsync(vacationId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), 10m);
        var movement = await AddMovementAsync(vacationId, -5m, Period);
        await AddAssignmentAsync(vacationId, movement.Id, 5m, Period);

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        var result = Evaluate([evidence], new DateOnly(2026, 12, 5));
        var attribution = Assert.Single(result.RequestAttributions);
        Assert.Equal(5m, attribution.ExpectedDays);
        Assert.Equal(RequestAttributionStatus.Completa, attribution.Status);
        Assert.Empty(result.RequestsWithoutAttribution);
        Assert.Equal(VacationConfidenceReevaluation.Media, result.ProposedConfidence);
    }

    [Fact]
    public async Task Identidad_incompleta_se_reporta_sin_marcar_la_atribucion_como_completa()
    {
        const int vacationId = 61008;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 9), 5m);
        var movement = await AddMovementAsync(vacationId, -5m, Period, vinculo: null);
        await AddAssignmentAsync(vacationId, movement.Id, 5m, Period, vinculo: null);

        var evidence = Assert.Single(await LoadEffectiveRequestsAsync());
        Assert.False(evidence.IdentityComplete);
        var result = Evaluate([evidence], Cutoff);
        var attribution = Assert.Single(result.RequestAttributions);
        Assert.Equal(RequestAttributionStatus.IdentidadIncompleta, attribution.Status);
        Assert.Contains(vacationId, result.RequestsWithIncompleteIdentity);
        Assert.Equal(VacationConfidenceReevaluation.Media, result.ProposedConfidence);
    }

    [Fact]
    public async Task Diagnostico_simulacion_y_confirmacion_utilizan_la_misma_atribucion()
    {
        const int vacationId = 61009;
        await AddRequestAsync(vacationId, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 7), 3m);
        var movement = await AddMovementAsync(vacationId, -3m, Period);
        await AddAssignmentAsync(vacationId, movement.Id, 3m, Period);
        await AddOpeningEvidenceAsync();

        var directEvidence = Assert.Single(await LoadEffectiveRequestsAsync());
        var direct = Evaluate([directEvidence], Cutoff);
        var dry = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: false)).Employees);
        var applied = Assert.Single((await CreateService().RunAsync([EmployeeId], apply: true)).Employees);

        Assert.Equal(
            Snapshot(direct.RequestAttributions),
            Snapshot(dry.RequestAttributions));
        Assert.Equal(
            Snapshot(direct.RequestAttributions),
            Snapshot(applied.RequestAttributions));
    }

    private VacationLedgerRegularizationService CreateService() =>
        new(new TestDbContextFactory(_options), _clock);

    private async Task<IReadOnlyList<VacationConfidenceReevaluation.RequestEvidence>> LoadEffectiveRequestsAsync() =>
        await VacationLedgerRegularizationService.LoadRequestsAsync(_db, EmployeeId, CancellationToken.None);

    private static VacationConfidenceReevaluation.Result Evaluate(
        IReadOnlyList<VacationConfidenceReevaluation.RequestEvidence> requests,
        DateOnly cutoff) =>
        VacationConfidenceReevaluation.Evaluate(new VacationConfidenceReevaluation.Input(
            EmployeeId,
            cutoff,
            Vinculo,
            Period,
            GanadasC3: 30m,
            TruncasC3: 0m,
            RecognizedTruncasMovements: 0m,
            GanadasC4: 30m,
            HasC3: true,
            Requests: requests));

    private static string Snapshot(IReadOnlyList<VacationConfidenceReevaluation.RequestAttribution> rows) =>
        string.Join("|", rows.OrderBy(row => row.VacationId).Select(row =>
            $"{row.VacationId}:{row.ExpectedDays:0.####}:{row.AttributedDays:0.####}:{row.Status}:{row.IdentityComplete}"));

    private async Task AddRequestAsync(int vacationId, DateOnly start, DateOnly end, decimal days)
    {
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = vacationId,
            EmployeeId = EmployeeId,
            StartDate = start,
            EndDate = end,
            CalendarDays = days,
            WorkingDays = days,
            Status = "approved",
            EstadoMapeo = VacationRequestMapeoEstado.Mapeada,
            RequiereAuditoria = false,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task<VacationMovement> AddMovementAsync(
        int vacationId,
        decimal days,
        string? period,
        string? vinculo = Vinculo,
        string state = VacationMovementState.Vigente)
    {
        var movement = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales,
            Period = period,
            EarningPeriodId = period,
            Date = new DateOnly(2026, 1, 5),
            Days = days,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = vacationId,
            State = state,
            CreatedBy = "test",
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = vinculo,
            PostingKey = $"INC06A:{vacationId}:{Guid.NewGuid():N}",
        };
        _db.VacationMovements.Add(movement);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return movement;
    }

    private async Task AddReversalAsync(int vacationId, int originalId, decimal days)
    {
        var reversal = new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            EarningPeriodId = Period,
            Date = new DateOnly(2026, 1, 6),
            Days = days,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = vacationId,
            State = VacationMovementState.Vigente,
            CreatedBy = "test",
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = Vinculo,
            PostingKey = $"INC06A:Reversal:{Guid.NewGuid():N}",
            ReversalOfMovementId = originalId,
        };
        _db.VacationMovements.Add(reversal);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task AddAssignmentAsync(
        int vacationId,
        int movementId,
        decimal days,
        string? period,
        string? vinculo = Vinculo)
    {
        _db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = vacationId,
            MovementId = movementId,
            Bag = VacationMovementBag.Legales,
            Period = period,
            Days = days,
            VinculoLaboralId = vinculo,
            EarningPeriodId = period,
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task AddOpeningEvidenceAsync()
    {
        _db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = EmployeeId,
            VacationDefinitionId = 8,
            PeriodStartDate = new DateOnly(2025, 9, 1),
            PeriodEndDate = new DateOnly(2026, 8, 31),
            EarnedDays = 30m,
            IsProportional = false,
            SyncedAt = Now.UtcDateTime,
        });
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = EmployeeId,
            Period = Period,
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            PendingBalance = 30m,
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
            Confidence = "Alta",
            VinculoLaboralId = Vinculo,
            EarningPeriodId = Period,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }
}

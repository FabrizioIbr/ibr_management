using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations.Indicators;

internal sealed class IndicatorGoalsService(
    IDbContextFactory<IbrDbContext> dbFactory,
    TimeProvider clock,
    IImpersonationWriteGuard writeGuard) : IIndicatorGoalsService
{
    public async Task<IndicatorGoalsDto> GetForDateAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.IndicatorGoalPolicies.AsNoTracking()
            .Where(x => x.VigenteDesde <= date)
            .OrderByDescending(x => x.VigenteDesde)
            .FirstOrDefaultAsync(cancellationToken);
        return row is null
            ? new IndicatorGoalsDto(new DateOnly(2026, 12, 1), 100m, 95m, 50m)
            : Map(row);
    }

    public async Task<IReadOnlyList<IndicatorGoalsDto>> GetHistoryAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return (await db.IndicatorGoalPolicies.AsNoTracking()
                .OrderByDescending(x => x.VigenteDesde).ToListAsync(cancellationToken))
            .Select(Map).ToList();
    }

    public async Task ScheduleAsync(IndicatorGoalsDto goals, string createdBy, CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        var currentMonth = new DateOnly(clock.PeruToday().Year, clock.PeruToday().Month, 1);
        if (goals.VigenteDesde.Day != 1 || goals.VigenteDesde <= currentMonth)
            throw new ArgumentException("La vigencia debe iniciar el primer día de un ciclo futuro.", nameof(goals));
        if (!Valid(goals.ObjetivoPlanificacion) || !Valid(goals.ObjetivoRegistroBuk) || !Valid(goals.ObjetivoGoce))
            throw new ArgumentOutOfRangeException(nameof(goals), "Los objetivos deben estar entre 0% y 100%.");
        if (string.IsNullOrWhiteSpace(createdBy))
            throw new ArgumentException("Debe registrarse quién programa los objetivos.", nameof(createdBy));

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.IndicatorGoalPolicies.Add(new IndicatorGoalPolicy
        {
            VigenteDesde = goals.VigenteDesde,
            ObjetivoPlanificacion = goals.ObjetivoPlanificacion,
            ObjetivoRegistroBuk = goals.ObjetivoRegistroBuk,
            ObjetivoGoce = goals.ObjetivoGoce,
            CreadoEl = clock.UtcStamp(),
            CreadoPor = createdBy.Trim(),
            Nota = string.IsNullOrWhiteSpace(goals.Nota) ? null : goals.Nota.Trim()
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private static bool Valid(decimal value) => value is >= 0m and <= 100m;

    private static IndicatorGoalsDto Map(IndicatorGoalPolicy row) => new(
        row.VigenteDesde, row.ObjetivoPlanificacion, row.ObjetivoRegistroBuk,
        row.ObjetivoGoce, row.CreadoEl, row.CreadoPor, row.Nota);
}

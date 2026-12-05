using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

public sealed class VacationC4RecoveryService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard = null) : IVacationC4RecoveryService
{
    public async Task<int> RunAsync(
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await VacationC4EvidenceIncorporation.EnsureAsync(
            db,
            employeeIds,
            asOf,
            clock.UtcStamp(),
            cancellationToken,
            writeGuard ?? VacationSystemWriteGuard.Instance);
    }
}

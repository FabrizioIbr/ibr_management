using Ibr.Application.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Auth;

/// <inheritdoc />
public sealed class AppUserDirectory(IDbContextFactory<IbrDbContext> dbContextFactory) : IAppUserDirectory
{
    public async Task<ResolvedAppUser?> ResolveByEmployeeAsync(
        int employeeId,
        bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0)
        {
            return null;
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var source = await dbContext.Employees
            .AsNoTracking()
            .Where(employee => employee.EmployeeId == employeeId)
            .Select(employee => new { employee.PersonId })
            .SingleOrDefaultAsync(cancellationToken);

        if (source is null)
        {
            return null;
        }

        var personId = source.PersonId;

        var candidates = await dbContext.AppUsers
            .AsNoTracking()
            .Where(user => user.EmployeeId == employeeId
                || (personId != null
                    && user.EmployeeId != null
                    && user.Employee!.PersonId == personId))
            .Select(user => new Candidate(
                user.UserId,
                user.EmployeeId!.Value,
                user.Employee!.PersonId,
                user.Employee!.FullName,
                user.EmailCorporativo,
                user.IsActive == true,
                user.CanImpersonate,
                user.Roles.Select(role => role.RoleName).ToList()))
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return null;
        }

        // 1) Cuenta activa del vínculo exacto. Si hubiera dos, es un dato inconsistente: no se adivina.
        var exactActive = candidates.Where(candidate => candidate.EmployeeId == employeeId && candidate.Active).ToList();
        if (exactActive.Count > 0)
        {
            return exactActive.Count == 1
                ? Map(exactActive[0], AppUserResolution.Exact)
                : null;
        }

        // 2) Cuenta activa de otro vínculo de la misma persona (vínculo re-creado en Buk).
        var personActive = candidates.Where(candidate => candidate.EmployeeId != employeeId && candidate.Active).ToList();
        if (personActive.Count > 0)
        {
            return personActive.Count == 1
                ? Map(personActive[0], AppUserResolution.SamePerson)
                : null;
        }

        // Camino seguro por defecto: sin cuenta activa, se deniega (el llamador recibe null).
        if (!includeInactive)
        {
            return null;
        }

        // 3) Cuentas inactivas: se devuelven una sola vez y marcadas como Inactive.
        var exactInactive = candidates.Where(candidate => candidate.EmployeeId == employeeId).ToList();
        if (exactInactive.Count == 1)
        {
            return Map(exactInactive[0], AppUserResolution.Inactive);
        }

        return candidates.Count == 1 ? Map(candidates[0], AppUserResolution.Inactive) : null;
    }

    private static ResolvedAppUser Map(Candidate candidate, AppUserResolution resolution) =>
        new(
            candidate.UserId,
            candidate.EmployeeId,
            candidate.PersonId,
            candidate.FullName,
            candidate.EmailCorporativo,
            candidate.Active,
            candidate.CanImpersonate,
            candidate.Roles,
            resolution);

    private sealed record Candidate(
        int UserId,
        int EmployeeId,
        int? PersonId,
        string FullName,
        string? EmailCorporativo,
        bool Active,
        bool CanImpersonate,
        IReadOnlyList<string> Roles);
}

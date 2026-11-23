using Ibr.Application.Auth;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Auth;

/// <inheritdoc />
public sealed class ImpersonationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IAppUserDirectory directory,
    TimeProvider clock) : IImpersonationService
{
    public async Task<ImpersonationStartResult> StartAsync(
        int adminUserId,
        int employeeId,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        // Contexto propio por operación: el buscador del picker vive en un diálogo del circuito y
        // sus consultas no pueden solaparse con las de la página en el mismo DbContext.
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var admin = await dbContext.AppUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.UserId == adminUserId, cancellationToken);

        if (admin is null || admin.IsActive != true)
        {
            return ImpersonationStartResult.Fail("La cuenta no existe o está desactivada.");
        }

        if (!admin.CanImpersonate)
        {
            return ImpersonationStartResult.Fail("Tu cuenta no tiene permiso para suplantar usuarios.", forbidden: true);
        }

        if (admin.EmployeeId == employeeId)
        {
            return ImpersonationStartResult.Fail("Ya estás viendo tu propia cuenta.");
        }

        var employee = await dbContext.Employees
            .AsNoTracking()
            .Where(candidate => candidate.EmployeeId == employeeId && candidate.CompanyId == 2)
            .Select(candidate => new { candidate.EmployeeId, candidate.FullName })
            .SingleOrDefaultAsync(cancellationToken);

        if (employee is null)
        {
            return ImpersonationStartResult.Fail("El colaborador no existe o no pertenece a IBR Perú.");
        }

        var account = await directory.ResolveByEmployeeAsync(employee.EmployeeId, includeInactive: false, cancellationToken);
        if (account is null)
        {
            return ImpersonationStartResult.Fail("El colaborador no tiene una cuenta activa; no se puede suplantar.");
        }

        var log = new ImpersonationLog
        {
            AdminUserId = adminUserId,
            ImpersonatedEmployeeId = employee.EmployeeId,
            ResolvedAppUserId = account.UserId,
            ResolvedEmployeeId = account.EmployeeId,
            ResolutionMode = account.Resolution.ToString(),
            Ip = ip,
            StartedAt = clock.GetUtcNow().UtcDateTime
        };

        dbContext.ImpersonationLogs.Add(log);
        await dbContext.SaveChangesAsync(cancellationToken);

        return new ImpersonationStartResult(true, null, employee.EmployeeId, account.FullName, log.ImpersonationId);
    }

    public async Task EndAsync(int logId, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var log = await dbContext.ImpersonationLogs
            .SingleOrDefaultAsync(candidate => candidate.ImpersonationId == logId, cancellationToken);

        if (log is null || log.EndedAt is not null)
        {
            return;
        }

        log.EndedAt = clock.GetUtcNow().UtcDateTime;
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Tope duro del buscador del picker: 20 filas por tecla, con índice IX_Empleados_CompanyID_FullName
    /// detrás (sql/2026-11-19_empleados_indices_busqueda_camaleon.sql).
    /// </summary>
    private const int MaxSearchResults = 20;

    public async Task<IReadOnlyList<ImpersonationEmployeeDto>> SearchAsync(
        string term,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var query = dbContext.Employees
            .AsNoTracking()
            .Where(employee => employee.CompanyId == 2);

        if (!string.IsNullOrWhiteSpace(term))
        {
            var parts = term.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = parts.Aggregate(query, (current, part) =>
                current.Where(employee => employee.FullName.Contains(part) || employee.Email.Contains(part)));
        }

        // Proyecta antes de ordenar/tomar: el SELECT del SQL solo lleva EmployeeID, FullName y Email.
        // El mapeo final al DTO ocurre en memoria sobre las ~20 filas devueltas (OrderBy sobre un
        // constructor de record no es traducible por EF).
        var rows = await query
            .Select(employee => new { employee.EmployeeId, employee.FullName, employee.Email })
            .OrderBy(row => row.FullName)
            .Take(MaxSearchResults)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new ImpersonationEmployeeDto(row.EmployeeId, row.FullName, row.Email))
            .ToList();
    }
}

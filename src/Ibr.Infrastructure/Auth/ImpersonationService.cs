using Ibr.Application.Auth;
using Microsoft.Extensions.Logging;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Auth;

/// <inheritdoc />
public sealed class ImpersonationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IAppUserDirectory directory,
    IOptions<SecurityOptions> options,
    TimeProvider clock,
    ILogger<ImpersonationService> logger) : IImpersonationService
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

        var targetCanImpersonate = await dbContext.AppUsers
            .AsNoTracking()
            .AnyAsync(candidate => candidate.UserId == account.UserId && candidate.CanImpersonate, cancellationToken);

        if (targetCanImpersonate)
        {
            logger.LogWarning(
                "Intento de suplantar a una cuenta con CanImpersonate. Admin={AdminUserId} Objetivo={TargetUserId} Empleado={EmployeeId} Ip={Ip}",
                adminUserId, account.UserId, employee.EmployeeId, ip);

            return ImpersonationStartResult.Fail("No se puede suplantar a este usuario.");
        }

        // Una sesión abierta del mismo actor no puede quedar huérfana al iniciar otra.
        await CloseOpenSessionsAsync(adminUserId, cancellationToken);

        var now = clock.GetUtcNow().UtcDateTime;
        var log = new ImpersonationLog
        {
            AdminUserId = adminUserId,
            ImpersonatedEmployeeId = employee.EmployeeId,
            ResolvedAppUserId = account.UserId,
            ResolvedEmployeeId = account.EmployeeId,
            ResolutionMode = account.Resolution.ToString(),
            Ip = ip,
            StartedAt = now
        };

        dbContext.ImpersonationLogs.Add(log);
        await dbContext.SaveChangesAsync(cancellationToken);

        return new ImpersonationStartResult(
            true, null, employee.EmployeeId, account.FullName, log.ImpersonationId,
            ExpiresAtUtc: Deadline(log), Renewals: 0);
    }

    public async Task EndAsync(int logId, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;

        // Cierre atómico: no pisa un cierre ya escrito por la expiración u otro stop.
        await dbContext.ImpersonationLogs
            .Where(log => log.ImpersonationId == logId && log.EndedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(log => log.EndedAt, now)
                    .SetProperty(log => log.CloseReason, ImpersonationCloseReasons.Manual),
                cancellationToken);
    }

    public async Task CloseOpenSessionsAsync(int adminUserId, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;

        await dbContext.ImpersonationLogs
            .Where(log => log.AdminUserId == adminUserId && log.EndedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(log => log.EndedAt, now)
                    .SetProperty(log => log.CloseReason, ImpersonationCloseReasons.Expired),
                cancellationToken);
    }

    public async Task<ImpersonationSessionState> ValidateSessionAsync(
        int adminUserId,
        int logId,
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var log = await dbContext.ImpersonationLogs
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.ImpersonationId == logId, cancellationToken);

        if (log is null || log.AdminUserId != adminUserId || log.ImpersonatedEmployeeId != employeeId)
        {
            return new ImpersonationSessionState(false, null, 0);
        }

        if (log.EndedAt is not null)
        {
            return new ImpersonationSessionState(false, null, log.Renewals);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (now >= Deadline(log))
        {
            await CloseExpiredAsync(dbContext, logId, now, cancellationToken);
            return new ImpersonationSessionState(false, null, log.Renewals);
        }

        return new ImpersonationSessionState(true, Deadline(log), log.Renewals);
    }

    public async Task<ImpersonationRenewResult> RenewAsync(
        int adminUserId,
        int logId,
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var snapshot = await dbContext.ImpersonationLogs
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.ImpersonationId == logId, cancellationToken);

        if (snapshot is null
            || snapshot.AdminUserId != adminUserId
            || snapshot.ImpersonatedEmployeeId != employeeId)
        {
            return new ImpersonationRenewResult(false, "La suplantación no es válida.", false, null, 0);
        }

        if (snapshot.EndedAt is not null)
        {
            return new ImpersonationRenewResult(false, "La suplantación ya terminó.", false, null, snapshot.Renewals);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (now >= Deadline(snapshot))
        {
            await CloseExpiredAsync(dbContext, logId, now, cancellationToken);
            return new ImpersonationRenewResult(false, "La suplantación expiró.", true, null, snapshot.Renewals);
        }

        var maxRenewals = Math.Max(0, options.Value.ImpersonationMaxRenewals);
        if (snapshot.Renewals >= maxRenewals)
        {
            return new ImpersonationRenewResult(
                false, "La suplantación alcanzó su límite de renovaciones.", false, null, snapshot.Renewals);
        }

        // Compare-and-swap: solo una renovación concurrente puede pasar de N a N+1. Si otra llegó
        // primero, las filas afectadas son 0 y no se supera el máximo.
        var affected = await dbContext.ImpersonationLogs
            .Where(log => log.ImpersonationId == logId
                && log.AdminUserId == adminUserId
                && log.ImpersonatedEmployeeId == employeeId
                && log.EndedAt == null
                && log.Renewals == snapshot.Renewals
                && log.Renewals < maxRenewals)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(log => log.Renewals, log => log.Renewals + 1),
                cancellationToken);

        if (affected == 0)
        {
            var current = await dbContext.ImpersonationLogs
                .AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.ImpersonationId == logId, cancellationToken);

            if (current is null || current.EndedAt is not null)
            {
                return new ImpersonationRenewResult(
                    false, "La suplantación ya terminó.", false, null, current?.Renewals ?? snapshot.Renewals);
            }

            if (now >= Deadline(current))
            {
                await CloseExpiredAsync(dbContext, logId, now, cancellationToken);
                return new ImpersonationRenewResult(false, "La suplantación expiró.", true, null, current.Renewals);
            }

            return new ImpersonationRenewResult(
                false, "Otra renovación se procesó primero.", false, null, current.Renewals);
        }

        var updated = await dbContext.ImpersonationLogs
            .AsNoTracking()
            .SingleAsync(candidate => candidate.ImpersonationId == logId, cancellationToken);

        return new ImpersonationRenewResult(true, null, false, Deadline(updated), updated.Renewals);
    }

    private static Task<int> CloseExpiredAsync(
        IbrDbContext dbContext,
        int logId,
        DateTime now,
        CancellationToken cancellationToken) =>
        dbContext.ImpersonationLogs
            .Where(log => log.ImpersonationId == logId && log.EndedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(log => log.EndedAt, now)
                    .SetProperty(log => log.CloseReason, ImpersonationCloseReasons.Expired),
                cancellationToken);

    /// <summary>
    /// Fin de la ventana vigente, calculado desde <c>StartedAt</c> del log. La ventana es de
    /// <c>ImpersonationWindowMinutes</c> por cada renovación concedida y nunca pasa del tope
    /// absoluto (<c>ventana × (máximo de renovaciones + 1)</c>).
    /// </summary>
    private DateTime Deadline(ImpersonationLog log)
    {
        var window = Math.Max(1, options.Value.ImpersonationWindowMinutes);
        var maxRenewals = Math.Max(0, options.Value.ImpersonationMaxRenewals);
        var cap = log.StartedAt.AddMinutes(window * (maxRenewals + 1));
        var deadline = log.StartedAt.AddMinutes(window * (Math.Min(log.Renewals, maxRenewals) + 1));

        return deadline > cap ? cap : deadline;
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

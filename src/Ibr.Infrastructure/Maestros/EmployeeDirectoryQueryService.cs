using Ibr.Application.Maestros;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Maestros;

public sealed class EmployeeDirectoryQueryService(IDbContextFactory<IbrDbContext> dbContextFactory)
    : IEmployeeDirectoryQueryService
{
    public async Task<EmployeeDirectoryPage> SearchAsync(
        EmployeeDirectoryQuery query,
        CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 10, 100);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var totalEmployees = await db.Employees.AsNoTracking().CountAsync(cancellationToken);
        var employees = db.Employees.AsNoTracking();
        if (query.CompanyId is { } companyId)
            employees = employees.Where(employee => employee.CompanyId == companyId);
        if (!string.IsNullOrWhiteSpace(query.EmploymentStatus))
            employees = employees.Where(employee => employee.Status == query.EmploymentStatus);
        if (!string.IsNullOrWhiteSpace(query.Department))
            employees = employees.Where(employee => employee.Departamento == query.Department
                || employee.Area!.DepartmentName == query.Department);
        if (!string.IsNullOrWhiteSpace(query.Area))
            employees = employees.Where(employee => employee.Area != null && employee.Area.Name == query.Area);
        if (query.CargoId is { } cargoId)
            employees = employees.Where(employee => employee.CargoId == cargoId);
        if (query.BossEmployeeId is { } bossId)
            employees = employees.Where(employee => employee.BossIdMap == bossId || employee.BossId == bossId);
        if (query.HireFrom is { } hireFrom)
            employees = employees.Where(employee => employee.HireDate >= hireFrom);
        if (query.HireTo is { } hireTo)
            employees = employees.Where(employee => employee.HireDate <= hireTo);

        var terms = (query.Search ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        foreach (var term in terms)
        {
            var searchTerm = term;
            var numericTerm = searchTerm.TrimStart('#');
            var numericId = int.TryParse(numericTerm, out var parsedId) ? parsedId : (int?)null;
            employees = employees.Where(employee =>
                employee.FullName.Contains(searchTerm)
                || employee.Email.Contains(searchTerm)
                || (numericId.HasValue && employee.EmployeeId == numericId.Value));
        }

        var total = await employees.CountAsync(cancellationToken);
        var items = await employees
            .OrderBy(employee => employee.FullName)
            .ThenBy(employee => employee.EmployeeId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(employee => new EmployeeDirectoryRow(
                employee.EmployeeId,
                employee.FullName,
                employee.Email,
                employee.DocumentNumber,
                employee.Cargo == null ? null : employee.Cargo.Name,
                employee.Area == null ? null : employee.Area.Name,
                employee.Area == null ? null : employee.Area.DepartmentName,
                employee.Departamento,
                employee.Company == null ? null : employee.Company.Name,
                employee.Status,
                employee.HireDate,
                employee.Boss == null ? null : employee.Boss.FullName,
                employee.BossMap == null ? null : employee.BossMap.FullName))
            .ToListAsync(cancellationToken);

        var companies = await db.Companies.AsNoTracking()
            .OrderBy(company => company.Name)
            .Select(company => new EmployeeDirectoryOption(company.CompanyId, company.Name))
            .ToListAsync(cancellationToken);
        var cargos = await db.Cargos.AsNoTracking()
            .OrderBy(cargo => cargo.Name)
            .Select(cargo => new EmployeeDirectoryOption(cargo.CargoId, cargo.Name))
            .ToListAsync(cancellationToken);
        var bosses = await db.Employees.AsNoTracking()
            .Where(candidate => db.Employees.Any(employee => employee.BossIdMap == candidate.EmployeeId
                || employee.BossId == candidate.EmployeeId))
            .OrderBy(employee => employee.FullName)
            .Select(employee => new EmployeeDirectoryOption(employee.EmployeeId, employee.FullName))
            .ToListAsync(cancellationToken);
        var statuses = await db.Employees.AsNoTracking()
            .Where(employee => employee.Status != null && employee.Status != string.Empty)
            .Select(employee => employee.Status!)
            .Distinct()
            .OrderBy(status => status)
            .ToListAsync(cancellationToken);
        var employeeDepartments = db.Employees.AsNoTracking()
            .Where(employee => employee.Departamento != null && employee.Departamento != string.Empty)
            .Select(employee => employee.Departamento!);
        var areaDepartments = db.Areas.AsNoTracking()
            .Where(area => area.DepartmentName != null && area.DepartmentName != string.Empty)
            .Select(area => area.DepartmentName!);
        var departments = await employeeDepartments.Union(areaDepartments)
            .Distinct().OrderBy(department => department).ToListAsync(cancellationToken);
        var areas = await db.Areas.AsNoTracking()
            .OrderBy(area => area.Name)
            .Select(area => area.Name)
            .Distinct()
            .ToListAsync(cancellationToken);

        return new EmployeeDirectoryPage(items, total, totalEmployees, page, pageSize,
            new EmployeeDirectoryFilters(companies, cargos, bosses, statuses, departments, areas));
    }

    public async Task<EmployeeProfile?> GetProfileAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0) return null;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Employees.AsNoTracking()
            .Where(employee => employee.EmployeeId == employeeId)
            .Select(employee => new EmployeeProfile(
                employee.EmployeeId,
                employee.FullName,
                employee.Email,
                employee.DocumentType,
                employee.DocumentNumber,
                employee.Company == null ? null : employee.Company.Name,
                employee.CompanyId,
                employee.Status,
                employee.HireDate,
                employee.FechaCese,
                employee.MotivoCese,
                employee.Cargo == null ? null : employee.Cargo.Name,
                employee.Area == null ? null : employee.Area.Name,
                employee.Area == null ? null : employee.Area.DepartmentName,
                employee.Departamento,
                employee.Boss == null ? null : employee.Boss.FullName,
                employee.BossMap == null ? null : employee.BossMap.FullName,
                employee.TipoContrato,
                employee.RegimenLaboral,
                employee.JornadaHorasSemana,
                employee.DiasLaboralesSemana,
                employee.DiasLaboralesDetalle,
                employee.DiasVacacionesAnuales,
                employee.SaldoActualBuk,
                employee.SaldosBukSyncAt))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EmployeeVacationMovement>> GetVacationMovementsAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0) return [];
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId)
            .OrderByDescending(movement => movement.Date)
            .ThenByDescending(movement => movement.Id)
            .Select(movement => new EmployeeVacationMovement(
                movement.Id,
                movement.Date,
                movement.Type,
                movement.Bag,
                movement.Period,
                movement.Days,
                movement.State,
                movement.ReferenceType,
                movement.ReferenceId,
                movement.ReversalOfMovementId,
                movement.EarningPeriodId))
            .ToListAsync(cancellationToken);
    }
}

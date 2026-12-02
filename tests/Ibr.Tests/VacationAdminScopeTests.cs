using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Los endpoints globales de vacaciones deben poder limitarse al ámbito autorizado sin cambiar
/// el comportamiento de administrador/RRHH (employeeIds = null).
/// </summary>
public sealed class VacationAdminScopeTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();

        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        db.Employees.AddRange(
            Employee(10, "Jefe Diez"),
            Employee(11, "Miembro Once"),
            Employee(20, "Ajeno Veinte"));
        db.VacationRequests.AddRange(
            Request(1001, 11),
            Request(1002, 20));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Admin_sin_ambito_ve_todos_y_con_ambito_solo_su_equipo()
    {
        var service = new VacationAdminService(
            new TestDbContextFactory(_options),
            new FixedClock(new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero)));

        var allKpis = await service.GetKpisAsync();
        var scopedKpis = await service.GetKpisAsync([11]);

        Assert.Equal(2, allKpis.Pending);
        Assert.Equal(1, scopedKpis.Pending);

        var allEmployees = await service.SearchEmployeesAsync(string.Empty);
        var scopedEmployees = await service.SearchEmployeesAsync(string.Empty, [11]);

        Assert.Equal(3, allEmployees.Count);
        Assert.Single(scopedEmployees);
        Assert.Equal(11, scopedEmployees[0].EmployeeId);

        var allRequests = await service.SearchRequestsAsync(new VacationRequestFilterDto(null, null, null));
        var scopedRequests = await service.SearchRequestsAsync(
            new VacationRequestFilterDto(null, null, null), [11]);

        Assert.Equal(2, allRequests.Count);
        Assert.Single(scopedRequests);
        Assert.Equal(11, scopedRequests[0].EmployeeId);
    }

    private static Employee Employee(int id, string name) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"{id}@example.test",
        Status = "activo",
        HireDate = new DateOnly(2020, 1, 1)
    };

    private static VacationRequest Request(int id, int employeeId) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = new DateOnly(2026, 10, 1),
        EndDate = new DateOnly(2026, 10, 5),
        CalendarDays = 5,
        WorkingDays = 5,
        Status = "submitted",
        RequestedAt = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)
    };
}

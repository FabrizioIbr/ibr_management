using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class PlanificacionConciliacionSchemaTests
{
    [Fact]
    public async Task Plan_con_ConnectId_y_SolicitudId_se_guarda_y_lee()
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = new VacationPlan
        {
            EmployeeId = 10,
            FechaInicioPropuesta = new DateOnly(2026, 12, 2),
            FechaFinPropuesta = new DateOnly(2026, 12, 10),
            DiasPropuestos = 9,
            Estado = "Pendiente",
            ConnectId = "GRP-001",
            SolicitudId = 100
        };

        fixture.Db.VacationPlans.Add(plan);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var stored = await fixture.Db.VacationPlans.SingleAsync();
        Assert.Equal("GRP-001", stored.ConnectId);
        Assert.Equal(100, stored.SolicitudId);
    }

    [Fact]
    public async Task Plan_existente_sin_ConnectId_ni_SolicitudId_sigue_funcionando()
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = new VacationPlan
        {
            EmployeeId = 10,
            FechaInicioPropuesta = new DateOnly(2026, 12, 2),
            FechaFinPropuesta = new DateOnly(2026, 12, 10),
            DiasPropuestos = 9,
            Estado = "Pendiente"
        };

        fixture.Db.VacationPlans.Add(plan);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var stored = await fixture.Db.VacationPlans.SingleAsync();
        Assert.Null(stored.ConnectId);
        Assert.Null(stored.SolicitudId);
    }

    [Fact]
    public async Task Log_de_conciliacion_se_inserta_y_lee()
    {
        await using var fixture = await Fixture.CreateAsync();

        var log = new PlanificacionConciliacionLog
        {
            EmployeeId = 10,
            UsuarioEmployeeId = 1,
            Accion = PlanificacionConciliacionAccion.Emparejar,
            PlanIds = "1,2",
            SolicitudIds = "100,101",
            ConnectId = "GRP-001",
            Justificacion = "Prueba de auditoría",
            Fecha = new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc)
        };

        fixture.Db.PlanificacionConciliacionLogs.Add(log);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var stored = await fixture.Db.PlanificacionConciliacionLogs.SingleAsync();
        Assert.Equal(10, stored.EmployeeId);
        Assert.Equal(1, stored.UsuarioEmployeeId);
        Assert.Equal(PlanificacionConciliacionAccion.Emparejar, stored.Accion);
        Assert.Equal("GRP-001", stored.ConnectId);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(SqliteConnection connection, IbrDbContext db)
        {
            Connection = connection;
            Db = db;
        }

        private SqliteConnection Connection { get; }
        public IbrDbContext Db { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction("getdate", () => DateTime.UtcNow);
            connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
            connection.CreateFunction("getutcdate", () => DateTime.UtcNow);

            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
            var db = new IbrDbContext(options);
            await db.Database.EnsureCreatedAsync();

            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
            db.Employees.AddRange(
                new Employee
                {
                    EmployeeId = 1,
                    CompanyId = 2,
                    FullName = "Jefe",
                    Email = "jefe@example.test",
                    Status = "activo",
                    HireDate = new DateOnly(2018, 1, 1)
                },
                new Employee
                {
                    EmployeeId = 10,
                    CompanyId = 2,
                    FullName = "Colaborador",
                    Email = "colaborador@example.test",
                    Status = "activo",
                    BossId = 1,
                    HireDate = new DateOnly(2020, 1, 1)
                });

            db.VacationRequests.Add(new VacationRequest
            {
                VacationId = 100,
                EmployeeId = 10,
                StartDate = new DateOnly(2026, 12, 2),
                EndDate = new DateOnly(2026, 12, 10),
                CalendarDays = 9,
                WorkingDays = 9,
                Status = "approved",
                RequiereAuditoria = false
            });

            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new Fixture(connection, db);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}

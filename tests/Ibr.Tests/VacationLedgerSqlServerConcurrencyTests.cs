using Ibr.Application.Buk;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Pruebas transaccionales que SQLite no puede sustituir. Requieren
/// <c>IBR_SQLSERVER_TEST_CONNECTION</c> apuntando a una instancia autorizada para crear una BD
/// temporal y aislada. Nunca se ejecutan contra <c>ibr_management</c> por defecto.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class VacationLedgerSqlServerConcurrencyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 15, 0, 0, TimeSpan.Zero);
    private const int EmployeeId = 9801;
    private const int RequestA = 98011;
    private const int RequestB = 98012;
    private const string Vinculo = "BUK:9801:2026-01-01";
    private const string Period = "2026-2027";

    [SqlServerFact]
    public async Task Dos_debitos_concurrentes_solo_permiten_uno()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var builder = new SqlConnectionStringBuilder(baseConnection);
        var databaseName = $"ibr_ledger_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString,
            $"CREATE DATABASE [{databaseName}];");

        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                await SeedAsync(db);
            }

            var factory = new TestDbContextFactory(options);
            var serviceA = new VacationMovementService(factory, new AllowAllWriteGuard(), new FixedClock(Now));
            var serviceB = new VacationMovementService(factory, new AllowAllWriteGuard(), new FixedClock(Now));

            await serviceA.RegistrarDevengoAsync(new VacationAccrualInput(
                EmployeeId, 10m, VacationMovementBag.Legales, Period, new DateOnly(2026, 1, 1),
                VinculoLaboralId: Vinculo,
                EarningPeriodId: "EP-2026",
                PostingKey: "Accrual:sql:1"));

            var tasks = new[]
            {
                TryGoceAsync(serviceA, RequestA, "Goce:sql:1"),
                TryGoceAsync(serviceB, RequestB, "Goce:sql:2"),
            };

            var results = await Task.WhenAll(tasks);

            Assert.Single(results, result => result);
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.VacationMovements.CountAsync(
                movement => movement.Type == VacationMovementType.Goce));
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    private static async Task<bool> TryGoceAsync(
        VacationMovementService service,
        int requestId,
        string postingKey)
    {
        try
        {
            await service.RegistrarGoceAsync(new VacationGoceInput(
                EmployeeId, requestId, 6m, new DateOnly(2026, 2, 1),
                Period, VacationMovementBag.Legales,
                VinculoLaboralId: Vinculo,
                EarningPeriodId: "EP-2026",
                PostingKey: postingKey));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task SeedAsync(IbrDbContext db)
    {
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Concurrencia SQL",
            Email = "concurrencia@example.test",
            DocumentType = "DNI",
            DocumentNumber = "98000001",
            HireDate = new DateOnly(2026, 1, 1),
            Status = "activo",
        });
        db.VacationRequests.AddRange(
            new VacationRequest
            {
                VacationId = RequestA,
                EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 2, 1),
                EndDate = new DateOnly(2026, 2, 6),
                CalendarDays = 6m,
                WorkingDays = 6m,
                Status = "approved",
                RequestedAt = Now.UtcDateTime,
            },
            new VacationRequest
            {
                VacationId = RequestB,
                EmployeeId = EmployeeId,
                StartDate = new DateOnly(2026, 3, 1),
                EndDate = new DateOnly(2026, 3, 6),
                CalendarDays = 6m,
                WorkingDays = 6m,
                Status = "approved",
                RequestedAt = Now.UtcDateTime,
            });

        await db.SaveChangesAsync();
    }

    private static async Task CreateSchemaAsync(IbrDbContext db)
    {
        // EnsureCreated no puede crear la FK histórica Roles.RoleID (int) ->
        // Portals.RoleID (nvarchar). Esta prueba solo necesita el esquema EF de prueba.
        var script = db.Database.GenerateCreateScript();
        var withoutIncompatibleForeignKey = Regex.Replace(
            script,
            @",\s*CONSTRAINT \[FK_Portals_Roles_RoleID\][\s\S]*?\)\r?\n",
            "\r\n",
            RegexOptions.IgnoreCase);
        var tablesOnly = Regex.Replace(
            withoutIncompatibleForeignKey,
            @"ALTER TABLE[\s\S]*?;",
            string.Empty,
            RegexOptions.IgnoreCase);
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        foreach (var batch in Regex.Split(
                     tablesOnly, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(batch)) continue;
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExecuteAsync(string connectionString, string command)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var sql = new SqlCommand(command, connection) { CommandTimeout = 120 };
        await sql.ExecuteNonQueryAsync();
    }

    private static async Task DropDatabaseAsync(string masterConnection, string databaseName)
    {
        await ExecuteAsync(masterConnection,
            $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];");
    }
}

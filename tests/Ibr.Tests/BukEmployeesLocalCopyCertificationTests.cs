using Ibr.Application.Buk;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Ibr.Tests;

public sealed class BukEmployeesLocalCopyCertificationTests
{
    [LocalVacationCopyFact]
    public async Task Real_employee_sync_uses_controlled_snapshot_and_preserves_vacation_accounts()
    {
        var configured = Environment.GetEnvironmentVariable("IBR_VACATION_CERT_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(configured));
        var sql = new SqlConnectionStringBuilder(configured!);
        Assert.True(IsLocal(sql.DataSource), $"Refusing non-local SQL target: {sql.DataSource}");
        Assert.StartsWith("ibr_vacation_cert_", sql.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        Assert.True(sql.IntegratedSecurity);

        var dbOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(sql.ConnectionString).Options;
        var factory = new EmployeeCopyFactory(dbOptions);
        var controlledApi = await ControlledEmployeeApi.LoadAsync(factory);
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 0, 23, 44, TimeSpan.Zero));
        int connectionId;
        await using (var db = new IbrDbContext(dbOptions))
        {
            connectionId = await db.IntegrationEndpoints.AsNoTracking()
                .Where(row => row.Code == BukEmployeesJob.JobCode)
                .Select(row => row.ConnectionId)
                .FirstAsync();
        }

        var before = await VacationAnchors.ReadAsync(sql.ConnectionString);
        var sync = new BukSyncService(
            factory,
            controlledApi,
            Options.Create(new BukOptions
            {
                CompanyId = 2,
                EmployeeDetailDelayMilliseconds = 0,
                MissingSyncsBeforeInactive = 3,
                MaxMissingRatio = 0.05,
                MaxDegreeOfParallelism = 4,
                RequestsPerSecond = 1000,
            }),
            NullLogger<BukSyncService>.Instance,
            clock);

        var result = await sync.SyncAsync(connectionId);
        var after = await VacationAnchors.ReadAsync(sql.ConnectionString);

        Assert.Equal(controlledApi.ActiveCount, result.EmployeesRead);
        Assert.Equal(0, result.TechnicalErrors);
        Assert.False(result.MissingDeactivationSkipped);
        Assert.Equal(before, after);
        Console.WriteLine("BUK_EMPLOYEES_LOCAL_CERT=" + JsonSerializer.Serialize(new
        {
            Database = sql.InitialCatalog,
            Source = controlledApi.Source,
            controlledApi.ActiveCount,
            result.EmployeesRead,
            result.EmployeesSaved,
            result.NewUsers,
            result.TechnicalErrors,
            result.MissingDeactivationSkipped,
            VacationAnchorsPreserved = true,
        }));
    }

    private static bool IsLocal(string source) =>
        source.Equals("(local)", StringComparison.OrdinalIgnoreCase)
        || source.Equals(".", StringComparison.OrdinalIgnoreCase)
        || source.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || source.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || source.Contains("PEAR-ETR3000058", StringComparison.OrdinalIgnoreCase);

    private sealed record VacationAnchors(long LedgerRows, decimal LedgerBalance, long MovementRows,
        decimal MovementDays, long Requests, long Assignments, long Closures, long Evidences, long Snapshots)
    {
        public static async Task<VacationAnchors> ReadAsync(string connectionString)
        {
            const string query = """
                SELECT
                  (SELECT COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal) LedgerRows,
                  (SELECT COALESCE(SUM(SaldoPendiente),0) FROM dbo.Vacaciones_LedgerFinal) LedgerBalance,
                  (SELECT COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos) MovementRows,
                  (SELECT COALESCE(SUM(Dias),0) FROM dbo.Vacaciones_Movimientos WHERE Estado='Vigente') MovementDays,
                  (SELECT COUNT_BIG(*) FROM dbo.Solicitudes_Vacaciones) Requests,
                  (SELECT COUNT_BIG(*) FROM dbo.Solicitud_Asignaciones) Assignments,
                  (SELECT COUNT_BIG(*) FROM dbo.Vacaciones_Cierres) Closures,
                  (SELECT COUNT_BIG(*) FROM dbo.Vacaciones_Consolidacion_Evidencia) Evidences,
                  (SELECT COUNT_BIG(*) FROM dbo.Indicadores_Snapshot_Mensual) Snapshots;
                """;
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = query;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return new VacationAnchors(
                reader.GetInt64(0), reader.GetDecimal(1), reader.GetInt64(2), reader.GetDecimal(3),
                reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8));
        }
    }

    private sealed class ControlledEmployeeApi : IBukApiClient
    {
        private readonly IReadOnlyList<BukArea> areas;
        private readonly IReadOnlyList<BukCargo> cargos;
        private readonly IReadOnlyList<BukEmployee> allEmployees;
        private readonly IReadOnlyDictionary<int, BukEmployee> employeesById;

        private ControlledEmployeeApi(IReadOnlyList<BukArea> areas, IReadOnlyList<BukCargo> cargos,
            IReadOnlyList<BukEmployee> employees)
        {
            this.areas = areas;
            this.cargos = cargos;
            allEmployees = employees;
            employeesById = employees.ToDictionary(row => row.Id);
        }

        public int ActiveCount => allEmployees.Count(IsActive);
        public string Source => "Respuesta controlada generada del snapshot local; sin conexión HTTP ni credenciales Buk";

        public static async Task<ControlledEmployeeApi> LoadAsync(IDbContextFactory<IbrDbContext> factory)
        {
            await using var db = await factory.CreateDbContextAsync();
            var areas = await db.Areas.AsNoTracking().ToListAsync();
            var cargos = await db.Cargos.AsNoTracking().Include(row => row.Areas).ToListAsync();
            var employees = await db.Employees.AsNoTracking().ToListAsync();
            return new ControlledEmployeeApi(
                areas.Select(row => new BukArea
                {
                    Id = row.AreaId,
                    Name = row.Name,
                    Status = row.Status,
                    ParentArea = row.ParentAreaId is null ? null : new BukAreaParent { Id = row.ParentAreaId },
                    FirstLevelId = row.DivisionId,
                    FirstLevelName = row.DivisionName,
                    SecondLevelId = row.DepartmentId,
                    SecondLevelName = row.DepartmentName,
                    CostCenter = row.CostCenter,
                }).ToArray(),
                cargos.Select(row => new BukCargo
                {
                    Id = row.CargoId,
                    Code = row.Code,
                    Name = row.Name,
                    Description = row.Description,
                    Requirements = row.Requirements,
                    RoleFamily = row.RoleFamilyId is null && row.RoleFamilyName is null ? null : new BukRoleFamily
                    {
                        Id = row.RoleFamilyId,
                        Name = row.RoleFamilyName,
                    },
                    AreaIds = row.Areas.Select(area => area.AreaId).ToList(),
                }).ToArray(),
                employees.Select(row => ToBuk(row)).ToArray());
        }

        private static BukEmployee ToBuk(Employee employee) => new()
        {
            Id = employee.EmployeeId,
            PersonId = employee.PersonId,
            CodeSheet = employee.CodeSheet,
            DocumentType = employee.DocumentType,
            DocumentNumber = employee.DocumentNumber,
            FirstName = employee.FirstName,
            Surname = employee.Surname,
            SecondSurname = employee.SecondSurname,
            FullName = employee.FullName,
            Email = employee.Email,
            ActiveSince = employee.HireDate?.ToString("yyyy-MM-dd"),
            Status = employee.Status,
            ActiveUntil = employee.FechaCese?.ToString("yyyy-MM-dd"),
            TerminationReason = employee.MotivoCese,
            ProgressiveVacationsStart = employee.VacacionesProgresivasDesde?.ToString("yyyy-MM-dd"),
            CurrentJob = new BukEmployeeJob
            {
                CompanyId = employee.CompanyId,
                MainAreaId = employee.AreaId,
                AreaId = employee.AreaId,
                Role = employee.CargoId is null ? null : new BukEmployeeRole { Id = employee.CargoId },
                Boss = employee.BossId is null ? null : new BukEmployeeBoss { Id = employee.BossId },
                ContractType = employee.TipoContrato,
                EmploymentRegimen = employee.RegimenLaboral,
                RegularHours = employee.JornadaHorasSemana,
            },
            CustomAttributes = JsonSerializer.SerializeToElement(new Dictionary<string, string?>
            {
                ["DPTO"] = employee.Departamento,
            }),
        };

        private static bool IsActive(BukEmployee employee) =>
            string.Equals(employee.Status, "activo", StringComparison.OrdinalIgnoreCase)
            || string.Equals(employee.Status, "active", StringComparison.OrdinalIgnoreCase);

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult(areas);
        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult(cargos);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>(allEmployees.Where(IsActive).ToArray());
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int connectionId, string path, CancellationToken cancellationToken) => Task.FromResult(allEmployees);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int connectionId, string documentNumber, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>(allEmployees.Where(row => string.Equals(row.DocumentNumber, documentNumber, StringComparison.OrdinalIgnoreCase)).ToArray());
        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult(employeesById.GetValueOrDefault(employeeId));
        public Task<BukEmployeeLookup> LookupEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult(employeesById.TryGetValue(employeeId, out var employee) ? new BukEmployeeLookup(BukEmployeeLookupStatus.Found, employee) : new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound));
        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEarnedVacation>>([]);
        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukVacationRequest>>([]);
        public Task<BukVacationRequest?> GetRequestedVacationAsync(int connectionId, int vacationId, CancellationToken cancellationToken) => Task.FromResult<BukVacationRequest?>(null);
        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukCompany>>([]);
        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult<BukVacationsAvailable?>(null);
        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
    }

    private sealed class EmployeeCopyFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(new IbrDbContext(options));
    }
}

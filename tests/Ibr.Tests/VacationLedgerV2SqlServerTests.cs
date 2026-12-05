using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using System.Text.RegularExpressions;

namespace Ibr.Tests;

/// <summary>
/// Escenarios contables del Ledger V2 sobre SQL Server físico: ajuste de truncas por delta y
/// publicación idempotente de solicitudes Buk. Usa una base temporal aislada.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class VacationLedgerV2SqlServerTests
{
    private const int EmployeeId = 9901;
    private const int RequestId = 99011;
    private const string Vinculo = "BUK:9901:2026-08-01";
    private const string Period = "2026-2027";
    private static readonly DateOnly HireDate = new(2026, 8, 1);
    private static readonly DateOnly Today = new(2026, 11, 19);
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 17, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    public async Task Truncas_y_solicitudes_Buk_son_idempotentes_en_sqlserver()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var builder = new SqlConnectionStringBuilder(baseConnection);
        var databaseName = $"ibr_ledger_v2_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                await SeedAsync(db);
            }

            var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            await movementService.RegistrarDevengoAsync(new VacationAccrualInput(
                EmployeeId, 30m, VacationMovementBag.Legales, Period, HireDate,
                VinculoLaboralId: Vinculo, EarningPeriodId: Period, PostingKey: "SqlV2:Accrual"));
            await movementService.RegistrarTruncaAjusteAsync(new VacationTruncaInput(
                EmployeeId, 10m, Period, HireDate,
                Reason: "Apertura SQL", CreatedBy: "test", VinculoLaboralId: Vinculo,
                EarningPeriodId: Period, PostingKey: "SqlV2:OpeningTruncas",
                SourceSystem: VacationMovementSource.Opening));

            var evidence = new List<BukEarnedVacation>
            {
                new()
                {
                    VacationDefinitionId = 8,
                    PeriodStartDate = "2026-08-01",
                    EarnedDays = 12.5m,
                    Proportional = true,
                },
            };

            await using (var db = new IbrDbContext(options))
            {
                var first = await VacationBukTruncasPosting.ApplyAsync(
                    db, movementService, EmployeeId, evidence, Today);
                Assert.True(first.Posted);
                Assert.Equal(2.5m, first.Delta);

                var replay = await VacationBukTruncasPosting.ApplyAsync(
                    db, movementService, EmployeeId, evidence, Today);
                Assert.False(replay.Posted);
            }

            await using (var db = new IbrDbContext(options))
            {
                Assert.Equal(12.5m, await db.VacationMovements
                    .Where(row => row.EmployeeId == EmployeeId
                                  && row.State == VacationMovementState.Vigente
                                  && row.Type == VacationMovementType.Truncas)
                    .SumAsync(row => row.Days));
                Assert.Equal(2, await db.VacationMovements.CountAsync(row =>
                    row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas));
            }

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Vacations:PriorizarLegales"] = "true",
                })
                .Build();
            var posting = new BukVacationLedgerPostingService(
                factory,
                new VacationFifoProposalService(factory, configuration, clock),
                movementService,
                clock,
                Options.Create(new VacationBukLedgerOptions
                {
                    Enabled = true,
                    DryRun = false,
                    MaxRequests = 50,
                }));

            var firstPosting = await posting.ProcessAsync(EmployeeId);
            Assert.Equal(1, firstPosting.Posted);
            var secondPosting = await posting.ProcessAsync(EmployeeId);
            Assert.Equal(0, secondPosting.Posted);
            Assert.Equal(1, secondPosting.Skipped);

            await using (var db = new IbrDbContext(options))
            {
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.EmployeeId == EmployeeId
                    && row.Type == VacationMovementType.Goce
                    && row.ReferenceId == RequestId));
                Assert.Equal(1, await db.VacationRequestAssignments.CountAsync(row =>
                    row.VacationId == RequestId));
            }
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Cierre_no_suma_vencidas_como_derecho_anual()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_close_target_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var clock = new FixedClock(Now);
            var factory = new TestDbContextFactory(options);
            const int employeeId = 6887;
            const string period = "2021-2022";
            const string vinculo = "BUK:6887:2020-01-01";
            var periodStart = new DateOnly(2021, 1, 1);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.Employees.Add(new Employee
                {
                    EmployeeId = employeeId,
                    CompanyId = 2,
                    FullName = "Erick Raul Escalante",
                    Email = "erick@example.test",
                    DocumentType = "DNI",
                    DocumentNumber = "68870001",
                    HireDate = new DateOnly(2020, 1, 1),
                    Status = "activo",
                });
                db.VacationDefinitions.AddRange(
                    new VacationDefinition { DefinitionId = 8, Code = "general", Name = "General" },
                    new VacationDefinition
                    {
                        DefinitionId = 16,
                        Code = "politica_legales_vencidas",
                        Name = "Política Legales vencidas",
                        VacationTypeCode = "legales_vencidas",
                        VacationTypeName = "Legales vencidas",
                    });
                db.PeriodosApiBuk.AddRange(
                    new VacationApiBuk
                    {
                        EmployeeId = employeeId,
                        VacationDefinitionId = 16,
                        PeriodStartDate = periodStart,
                        EarnedDays = 12m,
                        IsProportional = false,
                        SyncedAt = Now.UtcDateTime,
                    },
                    new VacationApiBuk
                    {
                        EmployeeId = employeeId,
                        VacationDefinitionId = 8,
                        PeriodStartDate = periodStart,
                        EarnedDays = 30m,
                        IsProportional = false,
                        SyncedAt = Now.UtcDateTime,
                    });
                db.VacationMovements.AddRange(
                    new VacationMovement
                    {
                        EmployeeId = employeeId,
                        Type = VacationMovementType.Ajuste,
                        Bag = VacationMovementBag.Legales,
                        Period = period,
                        Date = new DateOnly(2026, 11, 30),
                        Days = 30m,
                        ReferenceType = VacationMovementReference.Apertura,
                        State = VacationMovementState.Vigente,
                        CreatedBy = "test",
                        CreatedAt = Now.UtcDateTime,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = period,
                        PostingKey = "Opening:6887:2021-2022:Derechos",
                        SourceSystem = VacationMovementSource.Opening,
                        SourceRecordKey = VacationOpeningComponent.Derechos,
                    },
                    new VacationMovement
                    {
                        EmployeeId = employeeId,
                        Type = VacationMovementType.Ajuste,
                        Bag = VacationMovementBag.Legales,
                        Period = period,
                        Date = new DateOnly(2026, 11, 30),
                        Days = -30m,
                        ReferenceType = VacationMovementReference.Apertura,
                        State = VacationMovementState.Vigente,
                        CreatedBy = "test",
                        CreatedAt = Now.UtcDateTime,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = period,
                        PostingKey = "Opening:6887:2021-2022:GoceMacro",
                        SourceSystem = VacationMovementSource.Opening,
                        SourceRecordKey = VacationOpeningComponent.GoceMacro,
                    });
                await db.SaveChangesAsync();
            }

            var service = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            await using (var db = new IbrDbContext(options))
            {
                var result = await VacationPeriodCloseV2.ApplyAsync(
                    db, service, employeeId, new DateOnly(2026, 11, 19), Now.UtcDateTime);
                Assert.Equal(1, result.Closed);
            }

            await using (var db = new IbrDbContext(options))
            {
                var closure = await db.VacationClosures.SingleAsync(row =>
                    row.EmployeeId == employeeId && row.Period == period);
                Assert.Equal(30m, closure.EarnedDays);
                Assert.Equal(0m, closure.ClosingBalance);
                Assert.False(await db.VacationMovements.AnyAsync(row =>
                    row.EmployeeId == employeeId
                    && row.ReferenceType == VacationMovementReference.Cierre
                    && row.Days == 12m));

                db.LedgerFinales.Add(new VacationLedgerFinal
                {
                    EmployeeId = employeeId,
                    Period = period,
                    BagType = VacationLedgerCategory.Legales,
                    IsCurrent = true,
                    PendingBalance = 12m,
                    VinculoLaboralId = vinculo,
                    EarningPeriodId = period,
                    CalculatedAt = Now.UtcDateTime,
                });
                await db.SaveChangesAsync();

                await VacationOfficialLedgerProjection.SynchronizeAsync(
                    db, [employeeId], new DateOnly(2026, 11, 19), clock);
                var projected = await db.LedgerFinales.SingleAsync(row =>
                    row.EmployeeId == employeeId
                    && row.Period == period
                    && row.BagType == VacationLedgerCategory.Legales
                    && row.IsCurrent);
                Assert.Equal(0m, projected.PendingBalance);
                Assert.NotEqual(12m, projected.PendingBalance);
            }
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Reparacion_general_detecta_aplica_y_es_idempotente()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_close_repair_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var clock = new FixedClock(Now);
            var factory = new TestDbContextFactory(options);
            const string period = "2021-2022";
            var cutoff = new DateOnly(2021, 12, 31);
            var start = new DateOnly(2021, 1, 1);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.VacationDefinitions.AddRange(
                    new VacationDefinition { DefinitionId = 8, Code = "general", Name = "General" },
                    new VacationDefinition
                    {
                        DefinitionId = 16,
                        Code = "politica_legales_vencidas",
                        Name = "Politica Legales vencidas",
                        VacationTypeCode = "legales_vencidas",
                        VacationTypeName = "Legales vencidas",
                    });

                async Task SeedCase(int employeeId, decimal incorrectTarget, decimal vencidas, bool opening)
                {
                    var vinculo = $"BUK:{employeeId}:2020-01-01";
                    db.Employees.Add(new Employee
                    {
                        EmployeeId = employeeId,
                        CompanyId = 2,
                        FullName = $"Reparacion {employeeId}",
                        Email = $"{employeeId}@example.test",
                        DocumentType = "DNI",
                        DocumentNumber = $"R{employeeId}",
                        HireDate = new DateOnly(2020, 1, 1),
                        Status = "activo",
                    });
                    if (vencidas > 0m)
                    {
                        db.PeriodosApiBuk.Add(new VacationApiBuk
                        {
                            EmployeeId = employeeId,
                            VacationDefinitionId = 16,
                            PeriodStartDate = start,
                            EarnedDays = vencidas,
                            IsProportional = false,
                            SyncedAt = Now.UtcDateTime,
                        });
                    }
                    if (incorrectTarget >= vencidas && vencidas > 0m)
                    {
                        db.PeriodosApiBuk.Add(new VacationApiBuk
                        {
                            EmployeeId = employeeId,
                            VacationDefinitionId = 8,
                            PeriodStartDate = start,
                            EarnedDays = incorrectTarget - vencidas,
                            IsProportional = false,
                            SyncedAt = Now.UtcDateTime,
                        });
                    }
                    else if (vencidas == 0m && incorrectTarget > 0m)
                    {
                        db.PeriodosApiBuk.Add(new VacationApiBuk
                        {
                            EmployeeId = employeeId,
                            VacationDefinitionId = 8,
                            PeriodStartDate = start,
                            EarnedDays = incorrectTarget,
                            IsProportional = false,
                            SyncedAt = Now.UtcDateTime,
                        });
                    }

                    var closure = new VacationClosure
                    {
                        EmployeeId = employeeId,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = period,
                        Period = period,
                        CutoffDate = cutoff,
                        EarnedDays = incorrectTarget,
                        TakenDays = 30m,
                        RecognizedRights = 30m,
                        CompensatedDays = 0m,
                        ClosingBalance = incorrectTarget - 30m,
                        ClosedBy = "Run82",
                        ClosedAt = Now.UtcDateTime,
                    };
                    db.VacationClosures.Add(closure);
                    await db.SaveChangesAsync();

                    var residual = incorrectTarget - 30m;
                    if (residual > 0m)
                    {
                        db.VacationMovements.Add(new VacationMovement
                        {
                            EmployeeId = employeeId,
                            Type = VacationMovementType.Devengo,
                            Bag = VacationMovementBag.Legales,
                            Period = period,
                            Date = cutoff,
                            Days = residual,
                            ReferenceType = VacationMovementReference.Cierre,
                            ReferenceId = closure.Id,
                            Reason = "Residual incorrecto",
                            State = VacationMovementState.Vigente,
                            CreatedBy = "Run82",
                            CreatedAt = Now.UtcDateTime,
                            VinculoLaboralId = vinculo,
                            EarningPeriodId = period,
                            OpeningRunId = opening ? 847 : null,
                            PostingKey = $"IncorrectClosing:{closure.Id}:{employeeId}",
                            SourceSystem = VacationMovementSource.Ibr,
                        });
                        await db.SaveChangesAsync();
                    }

                    return;
                }

                await SeedCase(6887, 42m, 12m, opening: false);
                await SeedCase(6888, 35m, 5m, opening: false);
                await SeedCase(6889, 30m, 0m, opening: false);
                await SeedCase(6890, 42m, -1m, opening: false);
                await SeedCase(6891, 42m, 12m, opening: true);
                await SeedCase(6892, 42m, 12m, opening: false);
            }

            var service = new VacationClosingRepairService(factory, clock);
            var diagnostics = await service.DiagnoseAsync();
            var byEmployee = diagnostics.ToDictionary(row => row.EmployeeId);
            Assert.Equal(VacationClosingRepairStatus.Incorrect, byEmployee[6887].Status);
            Assert.Equal(12m, byEmployee[6887].Difference);
            Assert.Equal(VacationClosingRepairStatus.Incorrect, byEmployee[6888].Status);
            Assert.Equal(5m, byEmployee[6888].Difference);
            Assert.Equal(VacationClosingRepairStatus.Valid, byEmployee[6889].Status);
            Assert.Equal(VacationClosingRepairStatus.InsufficientEvidence, byEmployee[6890].Status);
            Assert.Equal(VacationClosingRepairStatus.Protected, byEmployee[6891].Status);
            Assert.Equal(VacationClosingRepairStatus.Incorrect, byEmployee[6892].Status);

            var concurrentId = byEmployee[6892].ClosureId;
            var concurrent = await Task.WhenAll(
                service.ApplyAsync([concurrentId], "RepairConcurrentA"),
                service.ApplyAsync([concurrentId], "RepairConcurrentB"));
            var concurrentStatuses = concurrent.SelectMany(rows => rows).Select(row => row.Status).ToList();
            Assert.Contains(VacationClosingRepairStatus.Applied, concurrentStatuses);
            Assert.Contains(VacationClosingRepairStatus.AlreadyComplete, concurrentStatuses);

            var incorrectIds = new[] { byEmployee[6887].ClosureId, byEmployee[6888].ClosureId };
            var applied = await service.ApplyAsync(incorrectIds, "RepairTest");
            Assert.All(applied, row => Assert.Equal(VacationClosingRepairStatus.Applied, row.Status));

            await using (var db = new IbrDbContext(options))
            {
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6887].ClosureId}:v1"));
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6888].ClosureId}:v1"));
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6892].ClosureId}:v1"));
                Assert.Equal(30m, (await db.VacationClosures.SingleAsync(row =>
                    row.EmployeeId == 6887 && row.Period == period)).EarnedDays);
                Assert.Equal(0m, (await db.VacationClosures.SingleAsync(row =>
                    row.EmployeeId == 6887 && row.Period == period)).ClosingBalance);
            }

            var replay = await service.ApplyAsync(incorrectIds, "RepairTest");
            Assert.All(replay, row => Assert.Equal(VacationClosingRepairStatus.AlreadyComplete, row.Status));

            await using (var verify = new IbrDbContext(options))
            {
                Assert.Equal(1, await verify.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6887].ClosureId}:v1"));
                Assert.Equal(1, await verify.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6888].ClosureId}:v1"));
            }
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Cierres_concurrentes_por_vinculo_periodo_son_idempotentes_y_sin_deadlock()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_close_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            var employees = Enumerable.Range(9910, 5).ToArray();
            const string period = "2025-2026";
            var hireDate = new DateOnly(2025, 8, 1);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                foreach (var employeeId in employees)
                {
                    var vinculo = $"BUK:{employeeId}:2025-08-01";
                    db.Employees.Add(new Employee
                    {
                        EmployeeId = employeeId,
                        CompanyId = 2,
                        FullName = $"Cierre concurrente {employeeId}",
                        Email = $"{employeeId}@example.test",
                        DocumentType = "DNI",
                        DocumentNumber = $"99{employeeId}",
                        HireDate = hireDate,
                        Status = "activo",
                    });
                    db.VacationMovements.AddRange(
                        OpeningMovement(employeeId, vinculo, "Derechos", VacationMovementBag.Legales, 20m),
                        OpeningMovement(employeeId, vinculo, "Truncas", VacationMovementBag.Truncas, 10m),
                        OpeningMovement(employeeId, vinculo, "Goce", VacationMovementBag.Legales, -4m));
                }

                await db.SaveChangesAsync();
            }

            var service = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            VacationEarningCloseCommand Command(int employeeId) => new(
                employeeId,
                $"BUK:{employeeId}:2025-08-01",
                period,
                period,
                TargetRight: 30m,
                RecognizedRights: 0m,
                ConsumedDays: 0m,
                ClosureDate: new DateOnly(2026, 7, 31),
                Actor: "ConcurrencyTest",
                PostingKeyPrefix: $"Close:concurrent:{employeeId}");

            // Misma clave: debe crear un cierre y dos piernas, y las demÃ¡s ejecuciones deben
            // reutilizar exactamente el mismo resultado.
            var sameKey = Enumerable.Range(0, 8)
                .Select(_ => service.RegistrarCierrePeriodoAsync(Command(employees[0])))
                .ToArray();
            var sameResults = await Task.WhenAll(sameKey);
            var expectedIds = sameResults[0].Select(row => row.MovementId).OrderBy(id => id).ToArray();
            Assert.All(sameResults, rows =>
                Assert.Equal(expectedIds, rows.Select(row => row.MovementId).OrderBy(id => id)));

            // Claves distintas: todas deben terminar sin deadlock ni duplicar su propio cierre.
            var differentResults = await Task.WhenAll(
                employees.Select(employeeId => service.RegistrarCierrePeriodoAsync(Command(employeeId))));
            Assert.All(differentResults, rows => Assert.Equal(2, rows.Count));

            await using var verify = new IbrDbContext(options);
            Assert.Equal(employees.Length, await verify.VacationClosures
                .CountAsync(row => row.EmployeeId >= 9910 && row.EmployeeId < 9915));
            Assert.Equal(1, await verify.VacationClosures
                .CountAsync(row => row.EmployeeId == employees[0]));
            Assert.Equal(employees.Length * 2, await verify.VacationMovements
                .CountAsync(row => row.EmployeeId >= 9910 && row.EmployeeId < 9915
                                   && row.ReferenceType == VacationMovementReference.Cierre));
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    private static VacationMovement OpeningMovement(
        int employeeId,
        string vinculo,
        string component,
        string bag,
        decimal days) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Ajuste,
            Bag = bag,
            Period = "2025-2026",
            Date = new DateOnly(2025, 8, 1),
            Days = days,
            ReferenceType = VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            CreatedBy = "test",
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = vinculo,
            EarningPeriodId = "2025-2026",
            PostingKey = $"Opening:concurrent:{employeeId}:{component}",
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = component switch
            {
                "Derechos" => VacationOpeningComponent.Derechos,
                "Truncas" => VacationOpeningComponent.Truncas,
                "Goce" => VacationOpeningComponent.Goce,
                _ => component,
            },
        };

    private static async Task SeedAsync(IbrDbContext db)
    {
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Ledger V2 SQL",
            Email = "ledger.v2.sql@example.test",
            DocumentType = "DNI",
            DocumentNumber = "99010001",
            HireDate = HireDate,
            Status = "activo",
        });
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2026, 11, 2),
            EndDate = new DateOnly(2026, 11, 6),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
            ApprovedAt = Now.UtcDateTime,
        });
        await db.SaveChangesAsync();
    }

    private static async Task CreateSchemaAsync(IbrDbContext db)
    {
        // EnsureCreated falla por una FK histÃ³rica Rol/PÃ³rtico con tipos distintos. Para este
        // escenario contable alcanza con materializar las tablas (sin FKs ni Ã­ndices accesorios).
        var script = db.Database.GenerateCreateScript();
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        var sanitized = Regex.Replace(
            script,
            @",\s*CONSTRAINT \[FK_Portals_Roles_RoleID\][\s\S]*?\)\r?\n",
            "\r\n",
            RegexOptions.IgnoreCase);
        var tablesOnly = Regex.Replace(
            sanitized,
            @"ALTER TABLE[\s\S]*?;",
            string.Empty,
            RegexOptions.IgnoreCase);
        var batches = Regex.Split(
            tablesOnly, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        foreach (var batch in batches)
        {
            if (string.IsNullOrWhiteSpace(batch)) continue;
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            command.CommandTimeout = 120;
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


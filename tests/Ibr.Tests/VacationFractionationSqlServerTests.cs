using System.Data.Common;
using Ibr.Application.Time;
using Ibr.Application.Mail;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Communication;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationFractionationSqlServerTests
{
    [Fact]
    public async Task Dos_instancias_adoptan_idempotentemente_sobre_base_temporal()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91001, CompanyId = 2, FullName = "SQL test",
                    Email = "sql-test@ibr.test", DocumentType = "DNI", DocumentNumber = "91001001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91001));
                await setup.SaveChangesAsync();
            }

            var factory = new TestDbContextFactory(options);
            var first = new VacationFractionationPolicyService(factory, new AllowAllWriteGuard(), new FixedClock(
                new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
            var second = new VacationFractionationPolicyService(factory, new AllowAllWriteGuard(), new FixedClock(
                new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
            var request = new VacationFractionationPolicyAdoptionRequest(
                91001, "BUK:91001:2020-01-01", "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, "test-v1", null,
                "Prueba de concurrencia", VacationFractionationPolicyOrigin.Confirmed,
                9001, "sql-test@ibr.test");

            var results = await Task.WhenAll(first.AdoptAsync(request), second.AdoptAsync(request));

            Assert.Single(results, result => result.Status == VacationFractionationPolicyAdoptionStatus.Created);
            Assert.Single(results, result => result.Status == VacationFractionationPolicyAdoptionStatus.AlreadyAdopted);
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.VacationFractionationPolicies.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task La_politica_adoptada_se_conserva_en_historial_temporal()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_temporal_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91002, CompanyId = 2, FullName = "Temporal test",
                    Email = "temporal-test@ibr.test", DocumentType = "DNI", DocumentNumber = "91002001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91002));
                await setup.SaveChangesAsync();
            }

            var service = new VacationFractionationPolicyService(
                new TestDbContextFactory(options), new AllowAllWriteGuard(), new FixedClock(
                    new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
            await service.AdoptAsync(new VacationFractionationPolicyAdoptionRequest(
                91002, "BUK:91002:2020-01-01", "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, "test-v1", null,
                "Prueba temporal", VacationFractionationPolicyOrigin.Confirmed,
                9001, "sql-test@ibr.test"));

            await using (var update = new IbrDbContext(options))
                await update.Database.ExecuteSqlRawAsync("UPDATE dbo.Vacaciones_Fraccionamiento_Politica SET Motivo = N'Prueba temporal actualizada' WHERE EmployeeID = 91002;");
            await using var verify = new IbrDbContext(options);
            var versions = await verify.VacationFractionationPolicies
                .TemporalAll()
                .CountAsync(row => row.EmployeeId == 91002);
            Assert.Equal(2, versions);
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Atribuciones_concurrentes_compiten_por_la_capacidad_del_bloque_en_SQL_Server()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_capacity_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91003, CompanyId = 2, FullName = "Capacity test",
                    Email = "capacity-test@ibr.test", DocumentType = "DNI", DocumentNumber = "91003001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91003, "2026-2027", new DateOnly(2026, 12, 5), new DateOnly(2027, 12, 4)));
                setup.VacationFractionationPolicies.Add(Policy(91003, "2026-2027"));
                setup.VacationRequests.AddRange(
                    Request(910031, 91003, new DateOnly(2026, 12, 10)),
                    Request(910032, 91003, new DateOnly(2026, 12, 20)));
                await setup.SaveChangesAsync();
            }

            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var first = new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock);
            var second = new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock);
            var writes = await Task.WhenAll(
                TrySaveAsync(first, 910031),
                TrySaveAsync(second, 910032));

            Assert.Single(writes, success => success);
            Assert.Single(writes, success => !success);
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.VacationFractionationAttributions.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Adopcion_espera_cambio_concurrente_de_evidencia_y_revalida_en_la_misma_transaccion()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_evidence_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91004, CompanyId = 2, FullName = "Evidence race",
                    Email = "evidence-race@ibr.test", DocumentType = "DNI", DocumentNumber = "91004001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91004));
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationFractionationPolicyService(
                new TestDbContextFactory(options), new AllowAllWriteGuard(), clock);
            await using var writer = new IbrDbContext(options);
            await using var writerTransaction = await writer.Database.BeginTransactionAsync();
            await writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.Vacaciones_LedgerFinal
                SET SaldoPendiente = -1
                WHERE EmployeeID = {91004} AND Periodo = {"2025-2026"};
                """);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var adoption = Task.Run(async () =>
            {
                started.SetResult();
                return await service.AdoptAsync(new VacationFractionationPolicyAdoptionRequest(
                    91004, "BUK:91004:2020-01-01", "2025-2026",
                    VacationFractionationPolicy.FixedFlexible7815, "test-v1", null,
                    "Prueba de revalidación concurrente", VacationFractionationPolicyOrigin.Confirmed,
                    9001, "sql-test@ibr.test"));
            });
            await started.Task;
            await Task.Delay(500);
            Assert.False(adoption.IsCompleted, "La adopción no respetó el bloqueo distribuido sobre LedgerFinal.");

            await writerTransaction.CommitAsync();
            await Assert.ThrowsAnyAsync<InvalidOperationException>(async () => await adoption);

            await using var verify = new IbrDbContext(options);
            Assert.Equal(0, await verify.VacationFractionationPolicies.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Atribucion_espera_cambio_concurrente_de_solicitud_y_revalida_en_la_misma_transaccion()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_request_evidence_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91005, CompanyId = 2, FullName = "Request evidence race",
                    Email = "request-evidence@ibr.test", DocumentType = "DNI", DocumentNumber = "91005001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91005, "2026-2027", new DateOnly(2026, 12, 5), new DateOnly(2027, 12, 4)));
                setup.VacationFractionationPolicies.Add(Policy(91005, "2026-2027"));
                setup.VacationRequests.Add(Request(910051, 91005, new DateOnly(2026, 12, 10)));
                await setup.SaveChangesAsync();
            }

            var optionsFactory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationFractionationAttributionService(
                optionsFactory, new AllowAllWriteGuard(), clock);
            await using var writer = new IbrDbContext(options);
            await using var writerTransaction = await writer.Database.BeginTransactionAsync();
            await writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.Solicitudes_Vacaciones
                SET Status = {"cancelled"}
                WHERE VacationID = {910051};
                """);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attribution = Task.Run(async () =>
            {
                started.SetResult();
                await service.SaveAsync(new VacationFractionationAttributionWriteRequest(
                    91005, "BUK:91005:2020-01-01", "2026-2027",
                    VacationFractionationOriginType.Request, 910051,
                    VacationFractionationBlock.Fixed7, 7m,
                    VacationFractionationAttribution.Confirmed, null, 9001, "sql-test@ibr.test"));
            });
            await started.Task;
            await Task.Delay(500);
            Assert.False(attribution.IsCompleted, "La atribución no respetó el bloqueo distribuido sobre la solicitud.");

            await writerTransaction.CommitAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await attribution);

            await using var verify = new IbrDbContext(options);
            Assert.Equal(0, await verify.VacationFractionationAttributions.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Guardado_integrado_persiste_las_tres_alternativas_de_ocho_dias_sin_persistencia_parcial()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_ui_save_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var transientFailure = new FailOnceOnPlanningInsertInterceptor();
            var options = CreateRetryingSqlServerOptions(target.ConnectionString, transientFailure);
            var employeeIds = new[] { 91011, 91012, 91013, 91014, 91015, 91016, 91017, 91018, 91019, 91020 };
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.AddRange(employeeIds.Select(employeeId => new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = employeeId, CompanyId = 2, FullName = $"UI save {employeeId}",
                    Email = $"ui-save-{employeeId}@ibr.test", DocumentType = "DNI",
                    DocumentNumber = $"{employeeId}01", HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                }));
                setup.AppUsers.Add(new Ibr.Domain.Entities.AppUser
                {
                    EmployeeId = employeeIds[8], EmailCorporativo = "split-plan@ibr.test",
                    IsActive = true, AuthenticationSource = Ibr.Domain.Entities.AppUserAuthentication.EntraId
                });
                setup.LedgerFinales.AddRange(employeeIds.Select(employeeId =>
                {
                    var ledger = Ledger(employeeId);
                    ledger.PendingBalance = 27m;
                    return ledger;
                }));
                setup.VacationFractionationPolicies.AddRange(employeeIds.Select(id => Policy(id, "2025-2026")));
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var factory = new TestDbContextFactory(options);
            var fractionation = new VacationFractionationService(factory, clock);
            var availability = new VacationPlanningAvailabilityService(fractionation);
            var teams = employeeIds.ToDictionary(id => id, id => CreateTeamService(factory, clock,
                new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock, fractionation)));
            var start = new DateOnly(2027, 1, 5);
            var end = new DateOnly(2027, 1, 12);
            var selections = new[]
            {
                (EmployeeId: employeeIds[0], Block: VacationFractionationBlock.Fixed8),
                (EmployeeId: employeeIds[1], Block: VacationFractionationBlock.Fixed7),
                (EmployeeId: employeeIds[2], Block: VacationFractionationBlock.Flexible)
            };

            foreach (var selection in selections)
            {
                var simulation = await availability.SimulateAsync(selection.EmployeeId, start, end, clock.PeruToday());
                Assert.True(simulation.IsCovered);
                var selected = Assert.Single(simulation.Alternatives, alternative =>
                    selection.Block switch
                    {
                        VacationFractionationBlock.Fixed8 => alternative.Legs.All(leg => leg.Block == VacationFractionationBlock.Fixed8),
                        VacationFractionationBlock.Fixed7 => alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
                            && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible),
                        _ => alternative.Legs.All(leg => leg.Block == VacationFractionationBlock.Flexible)
                    });
                var result = await teams[selection.EmployeeId].PlanificarAsync(
                    9001, selection.EmployeeId, start, end, unrestricted: true, allocation: selected.Legs);
                Assert.True(result.Succeeded, result.Error);

                await using var verify = new IbrDbContext(options);
                var storedPlans = await verify.VacationPlans.AsNoTracking()
                    .Where(plan => plan.EmployeeId == selection.EmployeeId).OrderBy(plan => plan.FechaInicioPropuesta).ToListAsync();
                var expectedPlanCount = selection.Block == VacationFractionationBlock.Fixed7 ? 2 : 1;
                Assert.Equal(expectedPlanCount, storedPlans.Count);
                Assert.Equal(start, storedPlans[0].FechaInicioPropuesta);
                Assert.Equal(end, storedPlans[^1].FechaFinPropuesta);
                Assert.Equal(storedPlans.Sum(plan => plan.DiasPropuestos), selected.Legs.Sum(leg => leg.Days));
                var storedRows = await verify.VacationFractionationAttributions.AsNoTracking()
                    .Where(row => row.EmployeeId == selection.EmployeeId && storedPlans.Select(plan => plan.Id).Contains(row.OriginId))
                    .OrderBy(row => row.OriginId).ThenBy(row => row.Block).ToListAsync();
                Assert.Equal(selected.Legs.Sum(leg => leg.Days), storedRows.Sum(row => row.Days));
                foreach (var plan in storedPlans)
                {
                    var planLegs = selected.Legs.Where(leg => leg.StartDate >= plan.FechaInicioPropuesta && leg.EndDate <= plan.FechaFinPropuesta).ToList();
                    Assert.Equal(plan.DiasPropuestos, planLegs.Sum(leg => leg.Days));
                    var planRows = storedRows.Where(row => row.OriginId == plan.Id).ToList();
                    Assert.Equal(planLegs.Sum(leg => leg.Days), planRows.Sum(row => row.Days));
                    foreach (var row in planRows)
                    {
                        using var evidence = System.Text.Json.JsonDocument.Parse(row.EvidenceJson!);
                        Assert.Equal(planLegs.Where(leg => VacationFractionationPersistenceMap.BlockToDb(leg.Block) == row.Block)
                            .Sum(leg => leg.Days), evidence.RootElement.EnumerateArray().Sum(item => item.GetProperty("days").GetInt32()));
                        Assert.All(evidence.RootElement.EnumerateArray(), item =>
                        {
                            var persistedStart = DateOnly.Parse(item.GetProperty("startDate").GetString()!);
                            var persistedEnd = DateOnly.Parse(item.GetProperty("endDate").GetString()!);
                            var persistedDays = item.GetProperty("days").GetInt32();
                            Assert.Contains(planLegs, leg => leg.VinculoLaboralId == row.VinculoLaboralId
                                && leg.EarningPeriodId == row.EarningPeriodId
                                && VacationFractionationPersistenceMap.BlockToDb(leg.Block) == row.Block
                                && leg.StartDate == persistedStart && leg.EndDate == persistedEnd && leg.Days == persistedDays);
                        });
                    }
                }
                var replay = await teams[selection.EmployeeId].PlanificarAsync(
                    9001, selection.EmployeeId, start, end, unrestricted: true, allocation: selected.Legs);
                Assert.False(replay.Succeeded);
                await using (var replayVerify = new IbrDbContext(options))
                {
                    Assert.Equal(expectedPlanCount, await replayVerify.VacationPlans.AsNoTracking()
                        .CountAsync(plan => plan.EmployeeId == selection.EmployeeId));
                    Assert.Equal(storedRows.Count, await replayVerify.VacationFractionationAttributions.AsNoTracking()
                        .CountAsync(row => row.EmployeeId == selection.EmployeeId));
                }

                if (selection.EmployeeId == employeeIds[0])
                {
                    var editedStart = new DateOnly(2027, 2, 5);
                    var editedEnd = new DateOnly(2027, 2, 12);
                    var editSimulation = await availability.SimulateAsync(selection.EmployeeId, editedStart, editedEnd,
                        clock.PeruToday(), [result.PlanId!.Value]);
                    var editedDistribution = Assert.Single(editSimulation.Alternatives, alternative =>
                        alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
                        && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible));
                    var edit = await teams[selection.EmployeeId].ActualizarPlanAsync(9001, result.PlanId.Value,
                        editedStart, editedEnd, unrestricted: true, allocation: editedDistribution.Legs);
                    Assert.True(edit.Succeeded, edit.Error);

                    await using var editedVerify = new IbrDbContext(options);
                    var editedPlans = await editedVerify.VacationPlans.AsNoTracking()
                        .Where(plan => plan.EmployeeId == selection.EmployeeId).OrderBy(plan => plan.FechaInicioPropuesta).ToListAsync();
                    var editedRows = await editedVerify.VacationFractionationAttributions.AsNoTracking()
                        .Where(row => row.EmployeeId == selection.EmployeeId && editedPlans.Select(item => item.Id).Contains(row.OriginId)).ToListAsync();
                    Assert.Equal(2, editedPlans.Count);
                    Assert.Equal(8m, editedPlans.Sum(item => item.DiasPropuestos));
                    Assert.Equal(8m, editedRows.Sum(row => row.Days));
                    Assert.Equal((editedStart, editedStart.AddDays(6)), (editedPlans[0].FechaInicioPropuesta, editedPlans[0].FechaFinPropuesta));
                    Assert.Equal((editedStart.AddDays(7), editedEnd), (editedPlans[1].FechaInicioPropuesta, editedPlans[1].FechaFinPropuesta));
                    Assert.Contains(editedRows, row => row.OriginId == editedPlans[0].Id && row.Block == "Fijo7" && row.Days == 7m);
                    Assert.Contains(editedRows, row => row.OriginId == editedPlans[1].Id && row.Block == "Flexible" && row.Days == 1m);
                }
            }

            // Selected fixed blocks are persisted as separate rests, while the flexible tail of
            // a composite alternative is a third independently addressable plan.
            var fixed15Employee = employeeIds[4];
            var fixed15Start = new DateOnly(2027, 1, 5);
            var fixed15End = fixed15Start.AddDays(14);
            var fixed15Availability = await availability.SimulateAsync(
                fixed15Employee, fixed15Start, fixed15End, clock.PeruToday());
            var fixed15 = Assert.Single(fixed15Availability.Alternatives, alternative =>
                alternative.Legs.Sum(leg => leg.Days) == 15
                && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
                && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8)
                && alternative.Legs.All(leg => leg.Block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8));
            var fixed15Result = await teams[fixed15Employee].PlanificarAsync(
                9001, fixed15Employee, fixed15Start, fixed15End, unrestricted: true, allocation: fixed15.Legs);
            Assert.True(fixed15Result.Succeeded, fixed15Result.Error);

            var mixed20Employee = employeeIds[5];
            var mixed20Start = new DateOnly(2027, 1, 5);
            var mixed20End = mixed20Start.AddDays(19);
            var mixed20Availability = await availability.SimulateAsync(
                mixed20Employee, mixed20Start, mixed20End, clock.PeruToday());
            var mixed20 = Assert.Single(mixed20Availability.Alternatives, alternative =>
                alternative.Legs.Sum(leg => leg.Days) == 20
                && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
                && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8)
                && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible));
            var mixed20Result = await teams[mixed20Employee].PlanificarAsync(
                9001, mixed20Employee, mixed20Start, mixed20End, unrestricted: true, allocation: mixed20.Legs);
            Assert.True(mixed20Result.Succeeded, mixed20Result.Error);
            await using (var groupedVerify = new IbrDbContext(options))
            {
                var fixedPlans = await groupedVerify.VacationPlans.AsNoTracking()
                    .Where(plan => plan.EmployeeId == fixed15Employee).OrderBy(plan => plan.FechaInicioPropuesta).ToListAsync();
                Assert.Equal(2, fixedPlans.Count);
                Assert.Equal(new[] { 7m, 8m }, fixedPlans.Select(plan => plan.DiasPropuestos).ToArray());
                var fixedRows = await groupedVerify.VacationFractionationAttributions.AsNoTracking()
                    .Where(row => row.EmployeeId == fixed15Employee).ToListAsync();
                Assert.Equal(2, fixedRows.Count);
                Assert.All(fixedPlans, plan => Assert.Single(fixedRows, row => row.OriginId == plan.Id));

                var mixedPlans = await groupedVerify.VacationPlans.AsNoTracking()
                    .Where(plan => plan.EmployeeId == mixed20Employee).OrderBy(plan => plan.FechaInicioPropuesta).ToListAsync();
                Assert.Equal(3, mixedPlans.Count);
                Assert.Equal(new[] { 7m, 8m, 5m }, mixedPlans.Select(plan => plan.DiasPropuestos).ToArray());
                Assert.Equal(mixed20.Legs.Sum(leg => leg.Days), mixedPlans.Sum(plan => plan.DiasPropuestos));
                var mixedRows = await groupedVerify.VacationFractionationAttributions.AsNoTracking()
                    .Where(row => row.EmployeeId == mixed20Employee).ToListAsync();
                Assert.Equal(3, mixedRows.Count);
                Assert.All(mixedPlans, plan => Assert.Single(mixedRows, row => row.OriginId == plan.Id));
                for (var index = 0; index < mixedPlans.Count; index++)
                {
                    Assert.Equal(mixed20.Legs[index].StartDate, mixedPlans[index].FechaInicioPropuesta);
                    Assert.Equal(mixed20.Legs[index].EndDate, mixedPlans[index].FechaFinPropuesta);
                    if (index > 0)
                        Assert.Equal(mixedPlans[index - 1].FechaFinPropuesta.AddDays(1), mixedPlans[index].FechaInicioPropuesta);
                    var leg = mixed20.Legs[index];
                    var row = Assert.Single(mixedRows, candidate => candidate.OriginId == mixedPlans[index].Id);
                    Assert.Equal(mixed20.Legs[index].Block, VacationFractionationPersistenceMap.BlockFromDb(row.Block));
                    Assert.Equal(leg.VinculoLaboralId, row.VinculoLaboralId);
                    Assert.Equal(leg.EarningPeriodId, row.EarningPeriodId);
                    Assert.Equal(leg.Days, row.Days);
                    Assert.Contains(leg.StartDate.ToString("yyyy-MM-dd"), row.EvidenceJson);
                    Assert.Contains(leg.EndDate.ToString("yyyy-MM-dd"), row.EvidenceJson);
                }

                groupedVerify.VacationRequests.AddRange(mixedPlans.Select((plan, index) => new Ibr.Domain.Entities.VacationRequest
                {
                    VacationId = 98001 + index,
                    EmployeeId = mixed20Employee,
                    StartDate = plan.FechaInicioPropuesta,
                    EndDate = plan.FechaFinPropuesta,
                    CalendarDays = plan.DiasPropuestos,
                    WorkingDays = plan.DiasPropuestos,
                    Status = "approved",
                    RequestedAt = clock.UtcStamp(),
                    ApprovedAt = clock.UtcStamp(),
                    CreatedAt = clock.UtcStamp()
                }));
                await groupedVerify.SaveChangesAsync();
                await VacationPlanReconciler.ReconcileAsync(groupedVerify, [mixed20Employee], clock);
                groupedVerify.ChangeTracker.Clear();
                var reconciledPlans = await groupedVerify.VacationPlans.AsNoTracking()
                    .Where(plan => plan.EmployeeId == mixed20Employee).OrderBy(plan => plan.FechaInicioPropuesta).ToListAsync();
                Assert.Equal(new int?[] { 98001, 98002, 98003 }, reconciledPlans.Select(plan => plan.SolicitudId).ToArray());
                var requestAttributions = await groupedVerify.VacationFractionationAttributions.AsNoTracking()
                    .Where(row => row.EmployeeId == mixed20Employee && row.OriginType == VacationFractionationOriginType.Request)
                    .ToListAsync();
                Assert.Equal(3, requestAttributions.Count);
                Assert.Equal(20m, requestAttributions.Sum(row => row.Days));
                Assert.Equal(20m, await groupedVerify.VacationFractionationAttributions.AsNoTracking()
                    .Where(row => row.EmployeeId == mixed20Employee && row.OriginType == VacationFractionationOriginType.Plan)
                    .SumAsync(row => row.Days));

                var editedTarget = fixedPlans.Single(plan => plan.DiasPropuestos == 7m);
                var preservedRest = fixedPlans.Single(plan => plan.DiasPropuestos == 8m);
                var movedStart = new DateOnly(2027, 2, 5);
                var movedEnd = movedStart.AddDays(6);
                var movedAvailability = await availability.SimulateAsync(
                    fixed15Employee, movedStart, movedEnd, clock.PeruToday(), [editedTarget.Id]);
                var movedAlternative = Assert.Single(movedAvailability.Alternatives,
                    candidate => candidate.Legs.All(leg => leg.Block == VacationFractionationBlock.Fixed7));
                var moved = await teams[fixed15Employee].ActualizarPlanAsync(
                    9001, editedTarget.Id, movedStart, movedEnd, unrestricted: true, allocation: movedAlternative.Legs);
                Assert.True(moved.Succeeded, moved.Error);
                await using (var afterEdit = new IbrDbContext(options))
                {
                    var editedRest = await afterEdit.VacationPlans.AsNoTracking().SingleAsync(plan => plan.Id == editedTarget.Id);
                    var stillPresentRest = await afterEdit.VacationPlans.AsNoTracking().SingleAsync(plan => plan.Id == preservedRest.Id);
                    Assert.Equal((movedStart, movedEnd), (editedRest.FechaInicioPropuesta, editedRest.FechaFinPropuesta));
                    Assert.Equal((fixed15Start.AddDays(7), fixed15End),
                        (stillPresentRest.FechaInicioPropuesta, stillPresentRest.FechaFinPropuesta));
                    Assert.Single(await afterEdit.VacationFractionationAttributions.AsNoTracking()
                        .Where(row => row.OriginId == preservedRest.Id).ToListAsync());
                }

                var deleted = await teams[fixed15Employee].EliminarPlanAsync(9001, editedTarget.Id, unrestricted: true);
                Assert.True(deleted.Succeeded, deleted.Error);
                await using (var afterDelete = new IbrDbContext(options))
                {
                    Assert.NotNull((await afterDelete.VacationPlans.IgnoreQueryFilters().AsNoTracking()
                        .SingleAsync(plan => plan.Id == editedTarget.Id)).DeletedAt);
                    Assert.Single(await afterDelete.VacationFractionationAttributions.AsNoTracking()
                        .Where(row => row.OriginId == preservedRest.Id).ToListAsync());
                    Assert.False(await afterDelete.VacationFractionationAttributions.AsNoTracking()
                        .AnyAsync(row => row.OriginId == editedTarget.Id));
                }
            }

            var tenDayStart = new DateOnly(2027, 3, 5);
            var tenDayEnd = tenDayStart.AddDays(9);
            var tenDayFlexibleEmployee = employeeIds[7];
            var tenDayFlexibleAvailability = await availability.SimulateAsync(
                tenDayFlexibleEmployee, tenDayStart, tenDayEnd, clock.PeruToday());
            var tenDayFlexible = Assert.Single(tenDayFlexibleAvailability.Alternatives, alternative =>
                alternative.Legs.Sum(leg => leg.Days) == 10
                && alternative.Legs.All(leg => leg.Block == VacationFractionationBlock.Flexible));
            var tenDayFlexibleResult = await teams[tenDayFlexibleEmployee].PlanificarAsync(
                9001, tenDayFlexibleEmployee, tenDayStart, tenDayEnd, unrestricted: true, allocation: tenDayFlexible.Legs);
            Assert.True(tenDayFlexibleResult.Succeeded, tenDayFlexibleResult.Error);

            foreach (var selection in new[]
            {
                (EmployeeId: employeeIds[8], Fixed: VacationFractionationBlock.Fixed7, FlexibleDays: 3),
                (EmployeeId: employeeIds[9], Fixed: VacationFractionationBlock.Fixed8, FlexibleDays: 2)
            })
            {
                var simulation = await availability.SimulateAsync(selection.EmployeeId, tenDayStart, tenDayEnd, clock.PeruToday());
                var alternative = Assert.Single(simulation.Alternatives, candidate =>
                    candidate.Legs.Sum(leg => leg.Days) == 10
                    && candidate.Legs.Any(leg => leg.Block == selection.Fixed)
                    && candidate.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible
                        && leg.Days == selection.FlexibleDays));
                var save = await teams[selection.EmployeeId].PlanificarAsync(
                    9001, selection.EmployeeId, tenDayStart, tenDayEnd, unrestricted: true, allocation: alternative.Legs);
                Assert.True(save.Succeeded, save.Error);
                await using var splitVerify = new IbrDbContext(options);
                var plans = await splitVerify.VacationPlans.AsNoTracking().Where(plan => plan.EmployeeId == selection.EmployeeId)
                    .OrderBy(plan => plan.FechaInicioPropuesta).ToListAsync();
                Assert.Equal(new[] { selection.Fixed == VacationFractionationBlock.Fixed7 ? 7m : 8m,
                    (decimal)selection.FlexibleDays }, plans.Select(plan => plan.DiasPropuestos).ToArray());
                Assert.Equal(plans[0].FechaFinPropuesta.AddDays(1), plans[1].FechaInicioPropuesta);
            }

            var sendEmployee = employeeIds[8];
            List<int> sendPlanIds;
            await using (var sendPlansDb = new IbrDbContext(options))
                sendPlanIds = await sendPlansDb.VacationPlans.AsNoTracking()
                    .Where(plan => plan.EmployeeId == sendEmployee).Select(plan => plan.Id).ToListAsync();
            var sendService = new PlanificacionEnvioService(
                factory,
                teams[sendEmployee],
                new AllowAllWriteGuard(),
                new NoopMailService(),
                clock,
                Options.Create(new PlanificacionEnvioOptions { DominiosAutorizados = ["ibr.test"], MaxCC = 10 }));
            var preview = await sendService.PrepareAsync(9001, sendEmployee, true, sendPlanIds);
            Assert.Equal(2, preview.PlanesCount);
            Assert.Equal(sendPlanIds.Order(), preview.Planes.Select(item => item.PlanId).Order());
            var sendResult = await sendService.SendAsync(new PlanificacionEnvioSendRequest(
                9001, sendEmployee, true, sendPlanIds, preview.ClaveIdempotencia, preview.HuellaPlanes, "qa@ibr.test"));
            Assert.True(sendResult.Succeeded, sendResult.Error);
            await using (var sendVerify = new IbrDbContext(options))
            {
                var sentDetails = await sendVerify.PlanificacionEnvioDetalles.AsNoTracking().ToListAsync();
                Assert.Equal(2, sentDetails.Count);
                Assert.Equal(sendPlanIds.Order(), sentDetails.Select(detail => detail.PlanId).Order());
            }

            var rollbackEmployee = employeeIds[6];
            var failingAttribution = new FailOnSecondAttributionInsertInterceptor();
            var rollbackOptions = CreateRetryingSqlServerOptions(target.ConnectionString, failingAttribution);
            var rollbackFactory = new TestDbContextFactory(rollbackOptions);
            var rollbackFractionation = new VacationFractionationService(rollbackFactory, clock);
            var rollbackTeam = CreateTeamService(rollbackFactory, clock,
                new VacationFractionationAttributionService(rollbackFactory, new AllowAllWriteGuard(), clock, rollbackFractionation));
            var rollbackStart = new DateOnly(2027, 1, 5);
            var rollbackEnd = rollbackStart.AddDays(14);
            var rollbackSimulation = await new VacationPlanningAvailabilityService(rollbackFractionation)
                .SimulateAsync(rollbackEmployee, rollbackStart, rollbackEnd, clock.PeruToday());
            var rollbackAlternative = Assert.Single(rollbackSimulation.Alternatives, alternative =>
                alternative.Legs.Sum(leg => leg.Days) == 15
                && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
                && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8)
                && alternative.Legs.All(leg => leg.Block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8));
            failingAttribution.Arm();
            await Assert.ThrowsAsync<DbUpdateException>(() => rollbackTeam.PlanificarAsync(
                9001, rollbackEmployee, rollbackStart, rollbackEnd, unrestricted: true,
                allocation: rollbackAlternative.Legs));
            await using (var rollbackVerify = new IbrDbContext(options))
            {
                Assert.False(await rollbackVerify.VacationPlans.AsNoTracking()
                    .AnyAsync(plan => plan.EmployeeId == rollbackEmployee));
                Assert.False(await rollbackVerify.VacationFractionationAttributions.AsNoTracking()
                    .AnyAsync(row => row.EmployeeId == rollbackEmployee));
            }

            var invalidSimulation = await availability.SimulateAsync(employeeIds[3], start, end, clock.PeruToday());
            var invalidLeg = Assert.Single(invalidSimulation.Alternatives,
                alternative => alternative.Legs.All(leg => leg.Block == VacationFractionationBlock.Fixed8)).Legs[0] with { Days = 7 };
            var rejected = await teams[employeeIds[3]].PlanificarAsync(
                9001, employeeIds[3], start, end, unrestricted: true, allocation: [invalidLeg]);
            Assert.False(rejected.Succeeded);

            await using var finalVerify = new IbrDbContext(options);
            var livePlans = await finalVerify.VacationPlans.AsNoTracking().ToListAsync();
            Assert.True(livePlans.Count == 14, string.Join("; ", livePlans.Select(plan =>
                $"{plan.Id}:{plan.EmployeeId}:{plan.FechaInicioPropuesta:yyyy-MM-dd}..{plan.FechaFinPropuesta:yyyy-MM-dd}:{plan.SolicitudId}")));
            Assert.Equal(17, await finalVerify.VacationFractionationAttributions.CountAsync());
            Assert.Equal(1, transientFailure.Failures);
            Assert.False(await finalVerify.VacationPlans.AnyAsync(plan => plan.EmployeeId == employeeIds[3]));
            Assert.False(await finalVerify.VacationFractionationAttributions.AnyAsync(row => row.EmployeeId == employeeIds[3]));
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Planificaciones_concurrentes_guardan_plan_y_atribucion_atomicos_y_solo_una_compite_por_bloque()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_plans_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = CreateRetryingSqlServerOptions(target.ConnectionString);
            const int employeeId = 91006;
            var link = $"BUK:{employeeId}:2020-01-01";
            var startA = new DateOnly(2026, 12, 10);
            var startB = new DateOnly(2026, 12, 20);
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = employeeId, CompanyId = 2, FullName = "Plan race",
                    Email = "plan-race@ibr.test", DocumentType = "DNI", DocumentNumber = "91006001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(employeeId));
                setup.VacationFractionationPolicies.Add(Policy(employeeId, "2025-2026"));
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var factory = new TestDbContextFactory(options);
            var writerA = new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock);
            var writerB = new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock);
            var before = await new VacationFractionationService(factory, clock).BuildAsync([employeeId], clock.PeruToday());
            Assert.NotEmpty(before);
            Assert.Contains(before, row => row.EarningPeriodId == "2025-2026" && row.RecognizedEntitlement == 30m);
            var planAvailability = await new VacationPlanningAvailabilityService(new VacationFractionationService(factory, clock))
                .SimulateAsync(employeeId, startA, startA.AddDays(6), clock.PeruToday());
            Assert.True(planAvailability.IsCovered,
                $"available={planAvailability.AvailableDays}; periods={string.Join(" | ", planAvailability.Periods.Select(row => $"{row.EarningPeriodId}:available={row.IsAvailableForPlanning}/{row.ExecutableDaysAvailable}, state={row.FunctionalState}, issues={string.Join(',', row.Issues.Select(issue => issue.Type + ':' + issue.Detail))}"))}");
            var teamA = CreateTeamService(factory, clock, writerA);
            var teamB = CreateTeamService(factory, clock, writerB);
            var plans = new[]
            {
                new Ibr.Domain.Entities.VacationPlan { EmployeeId = employeeId, FechaInicioPropuesta = startA, FechaFinPropuesta = startA.AddDays(6), DiasPropuestos = 7m },
                new Ibr.Domain.Entities.VacationPlan { EmployeeId = employeeId, FechaInicioPropuesta = startB, FechaFinPropuesta = startB.AddDays(6), DiasPropuestos = 7m }
            };
            var legs = plans.Select(plan => new VacationPlanningAllocationLeg("2025-2026", link, "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Fixed7, 7,
                plan.FechaInicioPropuesta, plan.FechaFinPropuesta)).ToArray();
            var outcomes = await Task.WhenAll(
                teamA.PlanificarAsync(9001, employeeId, startA, startA.AddDays(6), unrestricted: true, allocation: [legs[0]]),
                teamB.PlanificarAsync(9001, employeeId, startB, startB.AddDays(6), unrestricted: true, allocation: [legs[1]]));

            Assert.Single(outcomes, result => result.Succeeded);
            var rejected = Assert.Single(outcomes, result => !result.Succeeded);
            Assert.Contains("disponibilidad cambió", rejected.Error, StringComparison.OrdinalIgnoreCase);
            await using var independent = new IbrDbContext(options);
            var storedPlans = await independent.VacationPlans.AsNoTracking().ToListAsync();
            var storedAttributions = await independent.VacationFractionationAttributions.AsNoTracking().ToListAsync();
            Assert.Single(storedPlans);
            Assert.Single(storedAttributions);
            Assert.Equal(7m, storedAttributions[0].Days);
            Assert.Equal("Fijo7", storedAttributions[0].Block);

            var editedStart = new DateOnly(2027, 1, 15);
            var editedEnd = editedStart.AddDays(6);
            var editedAllocation = new VacationPlanningAllocationLeg("2025-2026", link, "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Fixed7, 7,
                editedStart, editedEnd);
            var edit = await teamA.ActualizarPlanAsync(9001, storedPlans[0].Id, editedStart, editedEnd,
                unrestricted: true, allocation: [editedAllocation]);
            Assert.True(edit.Succeeded, edit.Error);
            await using var afterEdit = new IbrDbContext(options);
            var changedPlan = await afterEdit.VacationPlans.AsNoTracking().SingleAsync();
            var changedAttribution = await afterEdit.VacationFractionationAttributions.AsNoTracking().SingleAsync();
            Assert.Equal(editedStart, changedPlan.FechaInicioPropuesta);
            Assert.Equal(editedStart, DateOnly.Parse(System.Text.Json.JsonDocument.Parse(changedAttribution.EvidenceJson!).RootElement[0].GetProperty("startDate").GetString()!));
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Planificaciones_concurrentes_con_capacidad_suficiente_se_guardan_ambas()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_available_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            const int employeeId = 91008;
            var link = $"BUK:{employeeId}:2020-01-01";
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = employeeId, CompanyId = 2, FullName = "Capacity available",
                    Email = "capacity-available@ibr.test", DocumentType = "DNI", DocumentNumber = "91008001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(employeeId));
                setup.VacationFractionationPolicies.Add(Policy(employeeId, "2025-2026"));
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var factory = new TestDbContextFactory(options);
            var before = await new VacationFractionationService(factory, clock).BuildAsync([employeeId], clock.PeruToday());
            Assert.NotEmpty(before);
            Assert.Contains(before, row => row.EarningPeriodId == "2025-2026" && row.RecognizedEntitlement == 30m);
            var writers = new[]
            {
                new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock),
                new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock)
            };
            var teams = writers.Select(writer => CreateTeamService(factory, clock, writer)).ToArray();
            var plans = new[]
            {
                new Ibr.Domain.Entities.VacationPlan { EmployeeId = employeeId, FechaInicioPropuesta = new DateOnly(2026, 12, 10), FechaFinPropuesta = new DateOnly(2026, 12, 14), DiasPropuestos = 5m },
                new Ibr.Domain.Entities.VacationPlan { EmployeeId = employeeId, FechaInicioPropuesta = new DateOnly(2026, 12, 20), FechaFinPropuesta = new DateOnly(2026, 12, 24), DiasPropuestos = 5m }
            };
            var legs = plans.Select(plan => new VacationPlanningAllocationLeg("2025-2026", link, "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Flexible, 5,
                plan.FechaInicioPropuesta, plan.FechaFinPropuesta)).ToArray();
            var outcomes = await Task.WhenAll(
                teams[0].PlanificarAsync(9001, employeeId, plans[0].FechaInicioPropuesta, plans[0].FechaFinPropuesta,
                    unrestricted: true, allocation: [legs[0]]),
                teams[1].PlanificarAsync(9001, employeeId, plans[1].FechaInicioPropuesta, plans[1].FechaFinPropuesta,
                    unrestricted: true, allocation: [legs[1]]));

            Assert.All(outcomes, result => Assert.True(result.Succeeded, result.Error));
            await using var independent = new IbrDbContext(options);
            Assert.Equal(2, await independent.VacationPlans.AsNoTracking().CountAsync());
            var attributions = await independent.VacationFractionationAttributions.AsNoTracking().ToListAsync();
            Assert.Equal(2, attributions.Count);
            Assert.All(attributions, row => Assert.Equal("Flexible", row.Block));
            Assert.Equal(10m, attributions.Sum(row => row.Days));
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Prioridad_temporal_SQL_Server_recalcula_cobertura_persistida_con_reintentos()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_temporal_priority_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            const int employeeId = 91009;
            var link = $"BUK:{employeeId}:2020-01-01";
            var expiration = new DateOnly(2026, 12, 31);
            var options = CreateRetryingSqlServerOptions(target.ConnectionString);
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = employeeId, CompanyId = 2, FullName = "Temporal priority",
                    Email = "temporal-priority@ibr.test", DocumentType = "DNI", DocumentNumber = "91009001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                var ledger = Ledger(employeeId, "2024-2025", new DateOnly(2024, 1, 1), new DateOnly(2025, 12, 31));
                ledger.MaxUseDate = expiration;
                ledger.EarnedDays = 22m;
                ledger.PendingBalance = 22m;
                setup.LedgerFinales.Add(ledger);
                var laterLedger = Ledger(employeeId, "2025-2026", new DateOnly(2025, 12, 9), new DateOnly(2026, 12, 8));
                laterLedger.MaxUseDate = new DateOnly(2027, 12, 8);
                setup.LedgerFinales.Add(laterLedger);
                setup.VacationFractionationPolicies.Add(Policy(employeeId, "2024-2025"));
                setup.VacationFractionationPolicies.Add(Policy(employeeId, "2025-2026"));
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
            var factory = new TestDbContextFactory(options);
            var expiredPolicy = new FixedExpiredDaysPolicy(ExpiredDaysPolicy.Freeze);
            var availability = new VacationPlanningAvailabilityService(new VacationFractionationService(
                factory, clock, expiredPolicy));
            var future = await availability.SimulateAsync(employeeId, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 11), clock.PeruToday());
            Assert.False(future.IsCovered);
            Assert.Contains("22 días", future.RejectionReason);
            Assert.Contains("2024-2025", future.RejectionReason);

            var beforeExpiration = await availability.SimulateAsync(employeeId, new DateOnly(2026, 12, 10), expiration, clock.PeruToday());
            Assert.True(beforeExpiration.IsCovered, beforeExpiration.RejectionReason);
            var selected = Assert.Single(beforeExpiration.Alternatives);
            Assert.Contains("2024-2025", selected.TemporalAssessment!.ConsumedPeriods);
            Assert.All(selected.Legs, leg => Assert.Equal("2024-2025", leg.EarningPeriodId));
            Assert.Equal(22, selected.Legs.Sum(leg => leg.Days));

            var planStart = new DateOnly(2026, 12, 10);
            var writer = new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock);
            var team = CreateTeamService(factory, clock, writer, expiredPolicy);
            var saveResult = await team.PlanificarAsync(
                9001, employeeId, planStart, expiration, unrestricted: true, allocation: selected.Legs);
            Assert.True(saveResult.Succeeded, saveResult.Error);

            int firstPlanId;
            await using (var independent = new IbrDbContext(options))
            {
                var savedPlans = await independent.VacationPlans.AsNoTracking()
                    .Where(plan => plan.EmployeeId == employeeId).OrderBy(plan => plan.FechaInicioPropuesta).ToListAsync();
                Assert.NotEmpty(savedPlans);
                firstPlanId = savedPlans[0].Id;
                Assert.Equal(22m, await independent.VacationFractionationAttributions.AsNoTracking()
                    .Where(row => row.EmployeeId == employeeId && row.OriginType == VacationFractionationOriginType.Plan)
                    .SumAsync(row => row.Days));
            }
            var afterPersistedCoverage = await availability.SimulateAsync(
                employeeId, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 11), clock.PeruToday());
            Assert.True(afterPersistedCoverage.IsCovered, afterPersistedCoverage.RejectionReason);

            var changedDates = await team.ActualizarPlanAsync(
                9001, firstPlanId, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 11), unrestricted: true);
            Assert.False(changedDates.Succeeded);
            Assert.Contains("7 días", changedDates.Error);

            var deleted = await team.EliminarPlanAsync(9001, firstPlanId, unrestricted: true);
            Assert.True(deleted.Succeeded, deleted.Error);
            var afterDeletion = await availability.SimulateAsync(
                employeeId, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 11), clock.PeruToday());
            Assert.False(afterDeletion.IsCovered);
            Assert.Contains("7 días", afterDeletion.RejectionReason);
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }


    [Fact]
    public async Task Fallo_de_atribucion_revierte_plan_y_sustitucion_atomica_se_verifica_en_contexto_independiente()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_atomic_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = CreateRetryingSqlServerOptions(target.ConnectionString);
            const int employeeId = 91007;
            var link = $"BUK:{employeeId}:2020-01-01";
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var writer = new VacationFractionationAttributionService(new TestDbContextFactory(options), new AllowAllWriteGuard(), clock);
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = employeeId, CompanyId = 2, FullName = "Atomic test",
                    Email = "atomic-test@ibr.test", DocumentType = "DNI", DocumentNumber = "91007001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(employeeId, "2026-2027", new DateOnly(2026, 12, 5), new DateOnly(2027, 12, 4)));
                setup.VacationFractionationPolicies.Add(Policy(employeeId, "2026-2027"));
                await setup.SaveChangesAsync();
            }

            var failedPlan = new Ibr.Domain.Entities.VacationPlan
            {
                EmployeeId = employeeId, FechaInicioPropuesta = new DateOnly(2026, 12, 10),
                FechaFinPropuesta = new DateOnly(2026, 12, 15), DiasPropuestos = 6m
            };
            await using (var db = new IbrDbContext(options))
            {
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync();
                    db.VacationPlans.Add(failedPlan);
                    await db.SaveChangesAsync();
                    var discontinuous = new VacationPlanningAllocationLeg("2026-2027", link, "2026-2027",
                        VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Fixed7, 7,
                        failedPlan.FechaInicioPropuesta, failedPlan.FechaInicioPropuesta.AddDays(6));
                    await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ReplacePlanDistributionAsync(
                        db, failedPlan, [discontinuous], 9001, "sql-test@ibr.test"));
                    await tx.RollbackAsync();
                });
            }
            await using (var independent = new IbrDbContext(options))
            {
                Assert.Empty(await independent.VacationPlans.AsNoTracking().ToListAsync());
                Assert.Empty(await independent.VacationFractionationAttributions.AsNoTracking().ToListAsync());
            }

            var plan = new Ibr.Domain.Entities.VacationPlan
            {
                EmployeeId = employeeId, FechaInicioPropuesta = new DateOnly(2026, 12, 10),
                FechaFinPropuesta = new DateOnly(2026, 12, 24), DiasPropuestos = 15m
            };
            var fixedLegs = new[]
            {
                new VacationPlanningAllocationLeg("2026-2027", link, "2026-2027", VacationFractionationPolicy.FixedFlexible7815,
                    VacationFractionationBlock.Fixed7, 7, plan.FechaInicioPropuesta, plan.FechaInicioPropuesta.AddDays(6)),
                new VacationPlanningAllocationLeg("2026-2027", link, "2026-2027", VacationFractionationPolicy.FixedFlexible7815,
                    VacationFractionationBlock.Fixed8, 8, plan.FechaInicioPropuesta.AddDays(7), plan.FechaFinPropuesta)
            };
            await using (var db = new IbrDbContext(options))
            {
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync();
                    db.VacationPlans.Add(plan);
                    await db.SaveChangesAsync();
                    await writer.ReplacePlanDistributionAsync(db, plan, fixedLegs, 9001, "sql-test@ibr.test");
                    await tx.CommitAsync();
                });
            }

            plan.FechaInicioPropuesta = new DateOnly(2027, 1, 10);
            plan.FechaFinPropuesta = new DateOnly(2027, 1, 24);
            var flexible = new[] { new VacationPlanningAllocationLeg("2026-2027", link, "2026-2027",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Flexible, 15,
                plan.FechaInicioPropuesta, plan.FechaFinPropuesta) };
            await using (var db = new IbrDbContext(options))
            {
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync();
                    var tracked = await db.VacationPlans.SingleAsync();
                    tracked.FechaInicioPropuesta = plan.FechaInicioPropuesta;
                    tracked.FechaFinPropuesta = plan.FechaFinPropuesta;
                    await db.SaveChangesAsync();
                    await writer.ReplacePlanDistributionAsync(db, tracked, flexible, 9001, "sql-test@ibr.test");
                    await tx.CommitAsync();
                });
            }

            await using (var db = new IbrDbContext(options))
            {
                var request = new Ibr.Domain.Entities.VacationRequest
                {
                    VacationId = 910071, EmployeeId = employeeId,
                    StartDate = plan.FechaInicioPropuesta, EndDate = plan.FechaFinPropuesta,
                    CalendarDays = 15m, WorkingDays = 15m, Status = "approved",
                    CreatedAt = clock.UtcStamp()
                };
                db.VacationRequests.Add(request);
                await db.SaveChangesAsync();
                await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock);
                await VacationPlanReconciler.ReconcileAsync(db, [employeeId], clock);
            }

            await using var verify = new IbrDbContext(options);
            var savedPlan = await verify.VacationPlans.AsNoTracking().SingleAsync();
            var savedRows = await verify.VacationFractionationAttributions.AsNoTracking().ToListAsync();
            var savedRequest = await verify.VacationRequests.SingleAsync(row => row.VacationId == 910071);
            Assert.Equal(new DateOnly(2027, 1, 10), savedPlan.FechaInicioPropuesta);
            Assert.Equal(2, savedRows.Count);
            Assert.Single(savedRows, row => row.OriginType == VacationFractionationOriginType.Plan);
            var requestAllocation = Assert.Single(savedRows, row => row.OriginType == VacationFractionationOriginType.Request);
            Assert.Equal("Flexible", requestAllocation.Block);
            Assert.Equal(15m, requestAllocation.Days);
            Assert.Equal(910071, savedPlan.SolicitudId);
            var diagnostics = await new VacationFractionationService(new TestDbContextFactory(options), clock)
                .BuildAsync([employeeId], new DateOnly(2026, 12, 7));
            var diagnostic = Assert.Single(diagnostics, row => row.EarningPeriodId == "2026-2027");
            Assert.Equal(15m, diagnostic.Flexible.Reserved);

            var changedBukRequest = new Ibr.Domain.Entities.VacationRequest
            {
                VacationId = savedRequest.VacationId, EmployeeId = savedRequest.EmployeeId,
                StartDate = savedRequest.StartDate.AddDays(1), EndDate = savedRequest.EndDate.AddDays(1),
                CalendarDays = savedRequest.CalendarDays, Status = "approved"
            };
            Assert.False(await VacationFractionationAttributionLifecycle.CopyPlanToRequestAsync(
                verify, savedPlan, changedBukRequest, clock.UtcStamp()));
            savedRequest.Status = "cancelled";
            await verify.SaveChangesAsync();
            var afterCancellation = Assert.Single(await new VacationFractionationService(
                    new TestDbContextFactory(options), clock)
                .BuildAsync([employeeId], new DateOnly(2026, 12, 7)), row => row.EarningPeriodId == "2026-2027");
            Assert.Equal(0m, afterCancellation.Flexible.Reserved);
            Assert.Equal(15m, afterCancellation.Flexible.Planned);

            savedRequest.Status = "approved";
            var goce = new Ibr.Domain.Entities.VacationMovement
            {
                EmployeeId = employeeId, Type = Ibr.Domain.Entities.VacationMovementType.Goce,
                Bag = Ibr.Domain.Entities.VacationMovementBag.Legales, Period = "2026-2027",
                EarningPeriodId = "2026-2027", VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
                Date = savedRequest.StartDate, Days = -15m, PostingKey = "Fractionation:SQL:approved-goce",
                State = Ibr.Domain.Entities.VacationMovementState.Vigente, CreatedAt = clock.UtcStamp(),
                ReferenceType = Ibr.Domain.Entities.VacationMovementReference.Solicitud, ReferenceId = savedRequest.VacationId
            };
            verify.VacationMovements.Add(goce);
            await verify.SaveChangesAsync();
            verify.VacationRequestAssignments.Add(new Ibr.Domain.Entities.VacationRequestAssignment
            {
                VacationId = savedRequest.VacationId, MovementId = goce.Id,
                Bag = Ibr.Domain.Entities.VacationMovementBag.Legales, Period = "2026-2027",
                EarningPeriodId = "2026-2027", Days = 15m,
                VinculoLaboralId = $"BUK:{employeeId}:2020-01-01", CreatedAt = clock.UtcStamp()
            });
            await verify.SaveChangesAsync();
            var afterGoce = Assert.Single(await new VacationFractionationService(
                    new TestDbContextFactory(options), clock)
                .BuildAsync([employeeId], new DateOnly(2027, 2, 1)), row => row.EarningPeriodId == "2026-2027");
            Assert.Equal(15m, afterGoce.Flexible.Taken);
            Assert.Equal(0m, afterGoce.Flexible.Reserved);
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    private static Ibr.Domain.Entities.VacationRequest Request(int id, int employeeId, DateOnly start) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = start,
        EndDate = start.AddDays(6),
        CalendarDays = 7,
        WorkingDays = 7,
        Status = "approved",
        CreatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static VacationTeamService CreateTeamService(
        IDbContextFactory<IbrDbContext> factory,
        TimeProvider clock,
        VacationFractionationAttributionService attributionWriter,
        IExpiredDaysPolicyService? expiredDaysPolicy = null)
    {
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new VacationTeamService(
            factory, new TestSettings(), new TestAdmin(), clock,
            new MemoryCache(new MemoryCacheOptions()), scopes,
            NullLogger<VacationTeamService>.Instance,
            writeGuard: new AllowAllWriteGuard(),
            policyService: expiredDaysPolicy,
            fractionationService: new VacationFractionationService(factory, clock, expiredDaysPolicy),
            attributionService: attributionWriter);
    }

    // OpenCode's Ledger V2 certification used a uniquely named disposable database and the
    // focused SQL schema fixture. Preserve that workflow while allowing a local default instance
    // when no explicit isolated test connection was supplied.
    private static string BaseConnectionString() =>
        Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")
        ?? "Server=localhost;Database=master;Integrated Security=True;Encrypt=False;TrustServerCertificate=True;Connect Timeout=5";

    private sealed class TestSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);
        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class FixedExpiredDaysPolicy(ExpiredDaysPolicy policy) : IExpiredDaysPolicyService
    {
        public ExpiredDaysPolicy GetForMonth(Ibr.Application.Vacations.Indicators.YearMonth month) => policy;
        public void Invalidate() { }
    }

    private sealed class TestAdmin : IVacationAdminService
    {
        public Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationKpisDto(0, 0, 0, 0));
        public Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(VacationRequestFilterDto filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationRequestDto>>([]);
        public Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSearchDto>>([]);
        public Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmployeeVacationDto?>(null);
        public Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationAuditDto>>([]);
    }

    private static Ibr.Domain.Entities.VacationLedgerFinal Ledger(
        int employeeId,
        string period = "2025-2026",
        DateOnly? periodStart = null,
        DateOnly? periodEnd = null) => new()
    {
        EmployeeId = employeeId,
        Period = period,
        PeriodStartDate = periodStart ?? new DateOnly(2025, 12, 5),
        PeriodEndDate = periodEnd ?? new DateOnly(2026, 12, 4),
        MaxUseDate = (periodEnd ?? new DateOnly(2026, 12, 4)).AddYears(1),
        BagType = Ibr.Domain.Entities.VacationLedgerCategory.Legales,
        EarnedDays = 30m,
        PendingBalance = 30m,
        IsCurrent = true,
        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = period,
        CalculatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static Ibr.Domain.Entities.VacationFractionationPolicyRecord Policy(int employeeId, string earning) => new()
    {
        EmployeeId = employeeId,
        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = earning,
        Policy = nameof(VacationFractionationPolicy.FixedFlexible7815),
        PolicyVersion = "test-v1",
        AdoptedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc),
        Reason = "Semilla de prueba de concurrencia",
        Origin = VacationFractionationPolicyOrigin.Confirmed,
        ResponsibleEmployeeId = 9001,
        ResponsibleEmail = "sql-test@ibr.test",
        CreatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static async Task<bool> TrySaveAsync(VacationFractionationAttributionService service, int requestId)
    {
        try
        {
            await service.SaveAsync(new VacationFractionationAttributionWriteRequest(
                91003, "BUK:91003:2020-01-01", "2026-2027",
                VacationFractionationOriginType.Request, requestId,
                VacationFractionationBlock.Fixed7, 7m,
                VacationFractionationAttribution.Confirmed, null, 9001, "sql-test@ibr.test"));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static DbContextOptions<IbrDbContext> CreateRetryingSqlServerOptions(
        string connectionString,
        IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3));
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return builder.Options;
    }

    private sealed class FailOnceOnPlanningInsertInterceptor : DbCommandInterceptor
    {
        private int failures;
        public int Failures => Volatile.Read(ref failures);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("Planificacion_Vacaciones", StringComparison.OrdinalIgnoreCase)
                && Interlocked.CompareExchange(ref failures, 1, 0) == 0)
                throw new TimeoutException("Fallo transitorio de prueba antes de insertar el plan.");

            return ValueTask.FromResult(result);
        }
    }

    private sealed class FailOnSecondAttributionInsertInterceptor : DbCommandInterceptor
    {
        private int armed;
        private int inserts;

        public void Arm() => Interlocked.Exchange(ref armed, 1);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref armed) == 1
                && command.CommandText.Contains("INSERT", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("Vacaciones_Fraccionamiento_Atribucion", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Increment(ref inserts) == 2)
                throw new InvalidOperationException("Fallo aislado al persistir la atribución del segundo descanso.");

            return ValueTask.FromResult(result);
        }
    }

    private sealed class NoopMailService : IMailService
    {
        public Task SendAsync(MailRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

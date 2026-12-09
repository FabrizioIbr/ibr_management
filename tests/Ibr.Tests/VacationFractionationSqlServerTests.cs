using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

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
    public async Task Planificaciones_concurrentes_guardan_plan_y_atribucion_atomicos_y_solo_una_compite_por_bloque()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_plans_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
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
    public async Task Fallo_de_atribucion_revierte_plan_y_sustitucion_atomica_se_verifica_en_contexto_independiente()
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_fractionation_atomic_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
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
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                db.VacationPlans.Add(failedPlan);
                await db.SaveChangesAsync();
                var discontinuous = new VacationPlanningAllocationLeg("2026-2027", link, "2026-2027",
                    VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Fixed7, 7,
                    failedPlan.FechaInicioPropuesta, failedPlan.FechaInicioPropuesta.AddDays(6));
                await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ReplacePlanDistributionAsync(
                    db, failedPlan, [discontinuous], 9001, "sql-test@ibr.test"));
                await tx.RollbackAsync();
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
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                db.VacationPlans.Add(plan);
                await db.SaveChangesAsync();
                await writer.ReplacePlanDistributionAsync(db, plan, fixedLegs, 9001, "sql-test@ibr.test");
                await tx.CommitAsync();
            }

            plan.FechaInicioPropuesta = new DateOnly(2027, 1, 10);
            plan.FechaFinPropuesta = new DateOnly(2027, 1, 24);
            var flexible = new[] { new VacationPlanningAllocationLeg("2026-2027", link, "2026-2027",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Flexible, 15,
                plan.FechaInicioPropuesta, plan.FechaFinPropuesta) };
            await using (var db = new IbrDbContext(options))
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                var tracked = await db.VacationPlans.SingleAsync();
                tracked.FechaInicioPropuesta = plan.FechaInicioPropuesta;
                tracked.FechaFinPropuesta = plan.FechaFinPropuesta;
                await db.SaveChangesAsync();
                await writer.ReplacePlanDistributionAsync(db, tracked, flexible, 9001, "sql-test@ibr.test");
                await tx.CommitAsync();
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
        VacationFractionationAttributionService attributionWriter)
    {
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new VacationTeamService(
            factory, new TestSettings(), new TestAdmin(), clock,
            new MemoryCache(new MemoryCacheOptions()), scopes,
            NullLogger<VacationTeamService>.Instance,
            writeGuard: new AllowAllWriteGuard(),
            fractionationService: new VacationFractionationService(factory, clock),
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
}

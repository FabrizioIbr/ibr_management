using System.Text.Json;
using Ibr.Application.Auth;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Buk;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class BukSyncServiceTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private FakeBukApiClient _client = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        // Usuarios_Roles.AssignedAt y UserPortals.AssignedAt tienen DEFAULT (getdate()).
        _connection.CreateFunction("getdate", () => DateTime.Now);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(_connection)
            .Options;

        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now });
        await db.SaveChangesAsync();

        _client = new FakeBukApiClient();
    }

    public async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task SyncAsync_upserts_areas_cargos_and_links()
    {
        var service = CreateService();

        var result = await service.SyncAsync(connectionId: 1);

        Assert.Equal(3, result.Areas);
        Assert.Equal(2, result.Cargos);
        Assert.Equal(3, result.CargoAreas);
        Assert.Equal(2, result.EmployeesRead);
        Assert.Equal(1, result.EmployeesSaved);
        Assert.Equal(1, result.NewUsers);

        await using var db = new IbrDbContext(_options);
        var areas = await db.Areas.OrderBy(area => area.AreaId).ToListAsync();
        Assert.Equal("División", areas[0].Name);
        Assert.Null(areas[0].ParentAreaId);
        Assert.Equal(1, areas[1].ParentAreaId);
        Assert.Equal("Gerencia", areas[1].DepartmentName);
        Assert.Equal(2, areas[2].ParentAreaId);

        var cargo = await db.Cargos.SingleAsync(item => item.CargoId == 10);
        Assert.Equal("Desarrollador", cargo.Name);
        Assert.Equal("Tecnología", cargo.RoleFamilyName);
        Assert.Equal(3, (await db.Employees.SingleAsync()).AreaId);

        var links = await db.Set<Dictionary<string, object>>("CargoArea").ToListAsync();
        Assert.Equal(3, links.Count);
    }

    [Fact]
    public async Task SyncAsync_no_sobrescribe_el_derecho_anual_resuelto_por_la_politica_vacacional()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                Status = "activo",
                HireDate = new DateOnly(2021, 11, 9),
                DiasVacacionesAnuales = 6m,
                LastSyncAt = DateTime.Now,
            });
            await seed.SaveChangesAsync();
        }

        // El régimen contractual es General, pero la política ya fue resuelta desde Buk (6 días).
        _client.Employees[0].CurrentJob!.EmploymentRegimen = "general";

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(candidate => candidate.EmployeeId == 100);
        Assert.Equal(6m, employee.DiasVacacionesAnuales);
        Assert.Equal("general", employee.RegimenLaboral);
    }

    [Fact]
    public async Task SyncAsync_is_idempotent_and_updates_existing_rows()
    {
        var service = CreateService();
        await service.SyncAsync(connectionId: 1);

        _client.Areas[1].Name = "Gerencia Nueva";
        _client.Cargos[0].Name = "Desarrollador Senior";
        _client.Employees[0].FullName = "Boris Abad Actualizado";

        var second = await service.SyncAsync(connectionId: 1);

        Assert.Equal(3, second.Areas);
        Assert.Equal(2, second.Cargos);
        Assert.Equal(1, second.EmployeesSaved);
        Assert.Equal(0, second.NewUsers);
        await using var db = new IbrDbContext(_options);
        Assert.Equal("Gerencia Nueva", (await db.Areas.SingleAsync(area => area.AreaId == 2)).Name);
        Assert.Equal("Desarrollador Senior", (await db.Cargos.SingleAsync(cargo => cargo.CargoId == 10)).Name);
        Assert.Equal("Boris Abad Actualizado", (await db.Employees.SingleAsync()).FullName);
        Assert.Equal(3, await db.Areas.CountAsync());
        Assert.Equal(2, await db.Cargos.CountAsync());
        Assert.Equal(3, await db.Set<Dictionary<string, object>>("CargoArea").CountAsync());
        Assert.Equal(1, await db.AppUsers.CountAsync());
    }

    [Fact]
    public async Task SyncAsync_passes_the_connection_of_the_endpoint_to_the_api_client()
    {
        var service = CreateService();

        await service.SyncAsync(connectionId: 42);

        // El cliente nunca ve un token: recibe la conexión y la fábrica resuelve su credencial.
        Assert.Equal(42, _client.ReceivedConnectionId);
    }

    [Fact]
    public async Task SyncAsync_marks_a_missing_employee_without_buk_link_as_warning_without_cessation()
    {
        // Adriana: activa en la BD pero ya no aparece en employees/active de Buk y su detalle es 404.
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 15336,
                CompanyId = 2,
                FullName = "Adriana Rengifo Mera",
                Email = "adriana@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.InexistentInBuk);
        Assert.Equal(1, result.EmployeesDeactivated);
        Assert.Equal(0, result.DetectedInactive);
        Assert.Equal(0, result.ConfirmedCessations);

        await using var db = new IbrDbContext(_options);
        var adriana = await db.Employees.SingleAsync(employee => employee.EmployeeId == 15336);
        Assert.Equal("inactivo", adriana.Status);
        Assert.Equal("Inexistente en Buk - Advertencia", adriana.MotivoCese);
        Assert.Null(adriana.FechaCese);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Contains("inexistente en Buk", log.Detail);
        Assert.Contains("primera detección", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_resets_the_missing_counter_when_the_link_reappears()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                Status = "activo",
                MissingSyncs = 2,
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var boris = await db.Employees.SingleAsync(employee => employee.EmployeeId == 100);
        Assert.Equal(0, boris.MissingSyncs);
        Assert.Equal("active", boris.Status);
    }

    [Fact]
    public async Task SyncAsync_updates_an_employee_absent_from_the_active_list_when_buk_reports_it_active()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 15339,
                CompanyId = 2,
                FullName = "Nombre Antiguo",
                Email = "reactivado@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Details[15339] = new BukEmployee
        {
            Id = 15339,
            FullName = "Nombre Actualizado",
            Email = "reactivado@example.test",
            ActiveSince = "2020-01-01",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        };

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.ActiveUpdated);
        Assert.Equal(0, result.DetectedInactive);
        Assert.Equal(0, result.EmployeesDeactivated);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 15339);
        Assert.Equal("active", employee.Status);
        Assert.Equal("Nombre Actualizado", employee.FullName);
        Assert.Equal(0, employee.MissingSyncs);
        Assert.Null(employee.MotivoCese);
    }

    [Fact]
    public async Task SyncAsync_reconciles_a_404_by_document_with_the_current_active_link()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 904,
                PersonId = 5001,
                CompanyId = 2,
                DocumentType = "dni",
                DocumentNumber = "11112222",
                FullName = "Vínculo Anterior",
                Email = "anterior@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        // El vínculo actual (905) existe en Buk pero no en el feed de activos de esta corrida.
        _client.History =
        [
            new BukEmployee
            {
                Id = 905,
                PersonId = 5001,
                DocumentType = "dni",
                DocumentNumber = "11112222",
                FullName = "Vínculo Actual",
                Status = "active",
                CurrentJob = new BukEmployeeJob { CompanyId = 2 }
            }
        ];

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.ReplacedLinks);
        Assert.Equal(0, result.InexistentInBuk);

        await using var db = new IbrDbContext(_options);
        var previous = await db.Employees.SingleAsync(item => item.EmployeeId == 904);
        Assert.Equal("inactivo", previous.Status);
        Assert.Equal("Inactivo detectado por Buk", previous.MotivoCese);
        Assert.Null(previous.FechaCese);
    }

    [Fact]
    public async Task SyncAsync_does_not_treat_a_historical_ceased_link_as_the_current_one()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 906,
                PersonId = 5002,
                CompanyId = 2,
                DocumentType = "dni",
                DocumentNumber = "33334444",
                FullName = "Vínculo Sin Correspondencia",
                Email = "sinlink@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        // Solo existe un vínculo histórico cesado del mismo documento: no confirma el cese del actual.
        _client.History =
        [
            new BukEmployee
            {
                Id = 907,
                PersonId = 5002,
                DocumentType = "dni",
                DocumentNumber = "33334444",
                FullName = "Vínculo Histórico",
                Status = "inactive",
                ActiveUntil = "2024-01-01",
                CurrentJob = new BukEmployeeJob { CompanyId = 2 }
            }
        ];

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(0, result.DetectedInactive);
        Assert.Equal(0, result.ReplacedLinks);
        Assert.Equal(1, result.InexistentInBuk);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 906);
        Assert.Equal("inactivo", employee.Status);
        Assert.Equal("Inexistente en Buk - Advertencia", employee.MotivoCese);
        Assert.Null(employee.FechaCese);
    }

    [Fact]
    public async Task SyncAsync_does_not_inactivate_on_a_technical_error()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 907,
                CompanyId = 2,
                FullName = "Error Técnico",
                Email = "error@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Errors.Add(907);

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.TechnicalErrors);
        Assert.Equal("907", result.TechnicalErrorIds);
        Assert.Equal(0, result.EmployeesDeactivated);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 907);
        Assert.Equal("activo", employee.Status);
        Assert.Null(employee.MotivoCese);
        Assert.Null(employee.FechaCese);
    }

    [Fact]
    public async Task SyncAsync_recovers_a_detection_marker_when_the_employee_reappears_active()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 908,
                CompanyId = 2,
                FullName = "Recuperado",
                Email = "recuperado@example.test",
                HireDate = new DateOnly(2020, 1, 1),
                Status = "inactivo",
                MotivoCese = "Inexistente en Buk - Advertencia",
                MissingSyncs = 3,
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees.Add(new BukEmployee
        {
            Id = 908,
            FullName = "Recuperado",
            Email = "recuperado@example.test",
            ActiveSince = "2020-01-01",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 908);
        Assert.Equal("active", employee.Status);
        Assert.Null(employee.MotivoCese);
        Assert.Null(employee.FechaCese);
        Assert.Equal(0, employee.MissingSyncs);
        Assert.Equal(0, await db.EmployeePeriods.CountAsync(period => period.EmployeeId == 908));
    }

    [Fact]
    public async Task SyncAsync_does_not_overwrite_a_confirmed_cessation()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 909,
                CompanyId = 2,
                FullName = "Cese Confirmado",
                Email = "confirmado@example.test",
                HireDate = new DateOnly(2020, 1, 1),
                Status = "inactivo",
                FechaCese = new DateOnly(2026, 1, 1),
                MotivoCese = "Renuncia",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.History =
        [
            new BukEmployee
            {
                Id = 909,
                FullName = "Cese Confirmado",
                Email = "confirmado@example.test",
                ActiveSince = "2020-01-01",
                Status = "inactive",
                ActiveUntil = "2026-01-01",
                TerminationReason = "Renuncia",
                CurrentJob = new BukEmployeeJob { CompanyId = 2 }
            }
        ];

        await CreateService(maxMissingRatio: 1.0).SyncHistoryAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 909);
        Assert.Equal(new DateOnly(2026, 1, 1), employee.FechaCese);
        Assert.Equal("Renuncia", employee.MotivoCese);
        Assert.Equal("inactive", employee.Status);
    }

    [Fact]
    public async Task SyncAsync_reconciles_a_new_link_of_the_same_person_and_inactivates_the_previous_one()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 900,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        // El mismo PersonID (200) llega con un EmployeeID nuevo.
        _client.Employees[0].Id = 901;
        _client.Employees[0].CurrentJob!.Boss = null;

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.PersonLinksReconciled);

        await using var db = new IbrDbContext(_options);
        var previous = await db.Employees.SingleAsync(employee => employee.EmployeeId == 900);
        Assert.Equal("inactivo", previous.Status);
        Assert.Null(previous.FechaCese);

        var current = await db.Employees.SingleAsync(employee => employee.EmployeeId == 901);
        Assert.Equal("active", current.Status);
        Assert.Equal(200, current.PersonId);
    }

    [Fact]
    public async Task SyncAsync_does_not_change_more_than_the_missing_ratio()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            for (var id = 1000; id < 1040; id++)
            {
                seed.Employees.Add(new Employee
                {
                    EmployeeId = id,
                    CompanyId = 2,
                    FullName = $"Empleado {id}",
                    Email = $"empleado{id}@example.test",
                    Status = "activo",
                    LastSyncAt = DateTime.Now
                });
            }

            await seed.SaveChangesAsync();
        }

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.True(result.MissingDeactivationSkipped);
        Assert.Equal(0, result.EmployeesDeactivated);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(40, await db.Employees.CountAsync(employee =>
            employee.EmployeeId >= 1000 && employee.Status == "activo"));
        Assert.Equal(0, await db.Employees.CountAsync(employee =>
            employee.EmployeeId >= 1000 && employee.MissingSyncs > 0));

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Equal(SyncBukStatus.Aborted, log.Status);
        Assert.Contains("Circuit breaker", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_keeps_the_local_hire_date_and_alerts_when_buk_changes_it()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                HireDate = new DateOnly(2021, 11, 9),
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].ActiveSince = "2024-01-01";

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.HireDateAnomalies);

        await using var db = new IbrDbContext(_options);
        var boris = await db.Employees.SingleAsync(employee => employee.EmployeeId == 100);
        Assert.Equal(new DateOnly(2021, 11, 9), boris.HireDate);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Equal(SyncBukStatus.Completed, log.Status);
        Assert.Contains("HireDate", log.Detail);
        Assert.Equal(1, log.Alerts);
        Assert.NotNull(log.FinishedAt);
    }

    [Fact]
    public async Task SyncAsync_rehire_archives_the_previous_period_and_updates_hire_date()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                HireDate = new DateOnly(2026, 10, 21),
                Status = "inactivo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].ActiveSince = "2029-01-01";
        _client.Employees[0].Status = "active";

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var boris = await db.Employees.SingleAsync(employee => employee.EmployeeId == 100);
        Assert.Equal(new DateOnly(2029, 1, 1), boris.HireDate);
        Assert.Equal("active", boris.Status);
        Assert.Equal(0, result.HireDateAnomalies);

        var period = await db.EmployeePeriods.SingleAsync(item => item.EmployeeId == 100);
        Assert.Equal(new DateOnly(2026, 10, 21), period.PreviousHireDate);
        Assert.NotNull(period.TerminationDate);
    }

    [Fact]
    public async Task SyncAsync_keeps_hire_date_without_changes_when_values_match()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                HireDate = new DateOnly(2026, 10, 21),
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].ActiveSince = "2026-10-21";
        _client.Employees[0].Status = "active";

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var boris = await db.Employees.SingleAsync(employee => employee.EmployeeId == 100);
        Assert.Equal(new DateOnly(2026, 10, 21), boris.HireDate);
        Assert.Equal(0, result.HireDateAnomalies);
        Assert.Empty(db.EmployeePeriods);
    }

    [Fact]
    public async Task SyncAsync_aborted_run_does_not_increment_missing_syncs()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            for (var id = 2000; id < 2020; id++)
            {
                seed.Employees.Add(new Employee
                {
                    EmployeeId = id,
                    CompanyId = 2,
                    FullName = $"Empleado {id}",
                    Email = $"empleado{id}@example.test",
                    Status = "activo",
                    MissingSyncs = 1,
                    LastSyncAt = DateTime.Now
                });
            }

            await seed.SaveChangesAsync();
        }

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.True(result.MissingDeactivationSkipped);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(20, await db.Employees.CountAsync(employee =>
            employee.EmployeeId >= 2000 && employee.MissingSyncs == 1 && employee.Status == "activo"));
    }

    [Fact]
    public async Task SyncAsync_resolves_a_boss_that_arrives_later_in_the_same_payload()
    {
        _client.Employees.Add(new BukEmployee
        {
            Id = 300,
            PersonId = 3000,
            FullName = "Jefe Tardío",
            Email = "jefe300@example.test",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2, Boss = new BukEmployeeBoss { Id = 301 } }
        });
        _client.Employees.Add(new BukEmployee
        {
            Id = 301,
            PersonId = 3010,
            FullName = "Jefe Final",
            Email = "jefe301@example.test",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(0, result.BossUnresolved);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(301, (await db.Employees.SingleAsync(employee => employee.EmployeeId == 300)).BossId);
    }

    [Fact]
    public async Task SyncAsync_leaves_boss_null_and_reports_it_when_it_does_not_exist_locally()
    {
        _client.Employees.Add(new BukEmployee
        {
            Id = 400,
            PersonId = 4000,
            FullName = "Sin Jefe Local",
            Email = "sinjefe@example.test",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2, Boss = new BukEmployeeBoss { Id = 999 } }
        });

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(1, result.BossUnresolved);

        await using var db = new IbrDbContext(_options);
        Assert.Null((await db.Employees.SingleAsync(employee => employee.EmployeeId == 400)).BossId);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Equal(1, log.BossUnresolved);
        Assert.Contains("Jefe 999", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_does_not_inactivate_anything_when_both_links_of_the_person_are_present()
    {
        _client.Employees.Add(new BukEmployee
        {
            Id = 501, PersonId = 7000, FullName = "Persona Doble A", Email = "doble.a@example.test",
            Status = "active", CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });
        _client.Employees.Add(new BukEmployee
        {
            Id = 502, PersonId = 7000, FullName = "Persona Doble B", Email = "doble.b@example.test",
            Status = "active", CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });

        var result = await CreateService().SyncAsync(connectionId: 1);

        Assert.Equal(0, result.PersonLinksReconciled);

        await using var db = new IbrDbContext(_options);
        Assert.Equal("active", (await db.Employees.SingleAsync(employee => employee.EmployeeId == 501)).Status);
        Assert.Equal("active", (await db.Employees.SingleAsync(employee => employee.EmployeeId == 502)).Status);
    }

    [Fact]
    public async Task SyncAsync_moves_the_account_to_the_new_link_during_reconciliation()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 900,
                PersonId = 200,
                CompanyId = 2,
                FullName = "Boris Abad",
                Email = "boris@example.test",
                DocumentType = "DNI",
                DocumentNumber = "12345678",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            seed.AppUsers.Add(new AppUser
            {
                UserId = 1,
                EmployeeId = 900,
                EmailCorporativo = "boris@example.test",
                IsActive = true,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].Id = 901;
        _client.Employees[0].DocumentType = "DNI";
        _client.Employees[0].DocumentNumber = "12345678";
        _client.Employees[0].CurrentJob!.Boss = null;

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.PersonLinksReconciled);

        await using var db = new IbrDbContext(_options);
        var account = await db.AppUsers.SingleAsync(user => user.UserId == 1);
        Assert.Equal(901, account.EmployeeId);

        var resolved = await new AppUserDirectory(new TestDbContextFactory(_options)).ResolveByEmployeeAsync(901);
        Assert.NotNull(resolved);
        Assert.Equal(AppUserResolution.Exact, resolved.Resolution);
        Assert.True(resolved.IsActive);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Contains("EmployeeID 900 -> 901", log.Detail);
        Assert.Contains("UserID [1]", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_keeps_roles_and_portals_when_reconciliation_moves_the_account()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            var role = new Role { RoleId = 3, RoleName = "Collaborator" };
            var portal = new Portal
            {
                PortalId = 1, Name = "Control de vacaciones", ColorHex = "#123456",
                Status = "Disponible", CreatedAt = DateTime.Now
            };

            seed.Employees.Add(new Employee
            {
                EmployeeId = 900, PersonId = 200, CompanyId = 2, FullName = "Boris Abad",
                Email = "boris@example.test", DocumentType = "DNI", DocumentNumber = "12345678",
                Status = "activo", LastSyncAt = DateTime.Now
            });
            var user = new AppUser
            {
                UserId = 1, EmployeeId = 900, EmailCorporativo = "boris@example.test",
                IsActive = true, CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now, Roles = [role]
            };
            portal.Users.Add(user);
            seed.Portals.Add(portal);
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].Id = 901;
        _client.Employees[0].DocumentType = "DNI";
        _client.Employees[0].DocumentNumber = "12345678";
        _client.Employees[0].CurrentJob!.Boss = null;

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var account = await db.AppUsers
            .Include(user => user.Roles)
            .SingleAsync(user => user.UserId == 1);
        Assert.Equal(901, account.EmployeeId);
        Assert.Single(account.Roles);
        Assert.Equal(1, await db.Set<Dictionary<string, object>>("UserPortal").CountAsync());
    }

    [Fact]
    public async Task SyncAsync_does_not_move_the_account_when_the_documents_differ()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 900, PersonId = 200, CompanyId = 2, FullName = "Boris Abad",
                Email = "boris@example.test", DocumentType = "DNI", DocumentNumber = "11111111",
                Status = "activo", LastSyncAt = DateTime.Now
            });
            seed.AppUsers.Add(new AppUser
            {
                UserId = 1, EmployeeId = 900, EmailCorporativo = "boris@example.test",
                IsActive = true, CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].Id = 901;
        _client.Employees[0].DocumentType = "DNI";
        _client.Employees[0].DocumentNumber = "22222222";
        _client.Employees[0].CurrentJob!.Boss = null;

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.PersonLinksReconciled);

        await using var db = new IbrDbContext(_options);
        var account = await db.AppUsers.SingleAsync(user => user.UserId == 1);
        Assert.Equal(900, account.EmployeeId);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Contains("NO movida", log.Detail);
        Assert.Contains("revisión manual", log.Detail);
        Assert.Contains("UserID [1]", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_does_not_deactivate_when_buk_returns_no_active_employees()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 15336,
                CompanyId = 2,
                FullName = "Adriana Rengifo Mera",
                Email = "adriana@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        var service = CreateService();
        _client.Employees.Clear();

        var result = await service.SyncAsync(connectionId: 1);

        Assert.Equal(0, result.EmployeesDeactivated);

        await using var db = new IbrDbContext(_options);
        Assert.Equal("activo", (await db.Employees.SingleAsync(employee => employee.EmployeeId == 15336)).Status);
    }

    [Fact]
    public async Task SyncAsync_creates_new_users_without_corporate_email_by_default()
    {
        // El sync crea las cuentas, pero el correo corporativo queda para asignación manual.
        _client.Employees.Add(new BukEmployee
        {
            Id = 102,
            PersonId = 202,
            FullName = "Ana Torres",
            Email = "ana@example.test",
            ActiveSince = "2022-01-01",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(2, result.NewUsers);

        await using var db = new IbrDbContext(_options);
        Assert.Null((await db.AppUsers.SingleAsync(user => user.EmployeeId == 100)).EmailCorporativo);
        Assert.Null((await db.AppUsers.SingleAsync(user => user.EmployeeId == 102)).EmailCorporativo);
    }

    [Fact]
    public async Task SyncAsync_detects_an_inactive_buk_employee_without_cessation_or_access_revocation()
    {
        await SeedCeasedCandidateAsync();

        _client.Details[15336] = new BukEmployee
        {
            Id = 15336,
            Status = "inactive",
            ActiveUntil = "2026-06-10",
            TerminationReason = "Renuncia"
        };

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.DetectedInactive);
        Assert.Equal(1, result.EmployeesDeactivated);
        Assert.Equal(0, result.ConfirmedCessations);
        Assert.False(result.MissingDeactivationSkipped);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 15336);
        Assert.Equal("inactivo", employee.Status);
        Assert.Equal("Inactivo detectado por Buk", employee.MotivoCese);
        Assert.Null(employee.FechaCese);

        // La detección no revoca accesos ni cancela notificaciones.
        var account = await db.AppUsers.SingleAsync(user => user.EmployeeId == 15336);
        Assert.True(account.IsActive);
        Assert.Equal(1, await db.Set<Dictionary<string, object>>("UserPortal").CountAsync());

        var notification = await db.VacationAlertNotifications.SingleAsync();
        Assert.Equal(VacationAlertNotificationState.Pendiente, notification.Estado);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Contains("EmployeeID 15336", log.Detail);
        Assert.Contains("detección de inactivo", log.Detail);
        Assert.Contains("Sin cese definitivo ni revocación de accesos", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_does_not_delete_the_mirror_account_during_detection()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 15337,
                CompanyId = 2,
                FullName = "Sin Referencias",
                Email = "sinref@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            seed.AppUsers.Add(new AppUser
            {
                UserId = 2,
                EmployeeId = 15337,
                EmailCorporativo = "sinref@example.test",
                IsActive = true,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Details[15337] = new BukEmployee { Id = 15337, Status = "inactive", ActiveUntil = "2026-06-01" };

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        Assert.True(await db.AppUsers.AnyAsync(user => user.EmployeeId == 15337));
        Assert.True((await db.AppUsers.SingleAsync(user => user.EmployeeId == 15337)).IsActive);

        var log = await db.SyncBukLogs.OrderByDescending(item => item.SyncBukLogId).FirstAsync();
        Assert.Contains("detección de inactivo", log.Detail);
    }

    [Fact]
    public async Task SyncAsync_treats_a_404_without_document_match_as_inexistent_warning()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 15338,
                CompanyId = 2,
                FullName = "Aún Sin Confirmar",
                Email = "sinconfirmar@example.test",
                Status = "activo",
                LastSyncAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        // Sin entrada en Details ni documento: GetEmployeeAsync devuelve 404, sin vínculo alternativo.
        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        Assert.Equal(1, result.InexistentInBuk);
        Assert.Equal(1, result.EmployeesDeactivated);
        Assert.Equal(0, result.DetectedInactive);
        Assert.Equal(0, result.ConfirmedCessations);
        Assert.Equal(0, result.EmployeesMissingPending);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 15338);
        Assert.Equal("inactivo", employee.Status);
        Assert.Equal("Inexistente en Buk - Advertencia", employee.MotivoCese);
        Assert.Null(employee.FechaCese);
    }

    [Fact]
    public async Task SyncAsync_rehire_archives_the_previous_period_without_reactivating_the_account()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 903,
                PersonId = 9030,
                CompanyId = 2,
                FullName = "Reingreso Prueba",
                Email = "rehire@example.test",
                HireDate = new DateOnly(2026, 1, 1),
                FechaCese = new DateOnly(2026, 3, 1),
                MotivoCese = "Renuncia",
                Status = "inactivo",
                LastSyncAt = DateTime.Now
            });
            seed.AppUsers.Add(new AppUser
            {
                UserId = 3,
                EmployeeId = 903,
                EmailCorporativo = "rehire@example.test",
                IsActive = false,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees.Add(new BukEmployee
        {
            Id = 903,
            PersonId = 9030,
            FullName = "Reingreso Prueba",
            Email = "rehire@example.test",
            ActiveSince = "2029-01-01",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });

        var result = await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 903);
        Assert.Equal("active", employee.Status);
        Assert.Equal(new DateOnly(2029, 1, 1), employee.HireDate);
        Assert.Null(employee.FechaCese);
        Assert.Null(employee.MotivoCese);

        var period = await db.EmployeePeriods.SingleAsync(item => item.EmployeeId == 903);
        Assert.Equal(new DateOnly(2026, 1, 1), period.PreviousHireDate);
        Assert.Equal(new DateOnly(2026, 3, 1), period.TerminationDate);

        var account = await db.AppUsers.SingleAsync(user => user.UserId == 3);
        Assert.False(account.IsActive);
        Assert.Equal(903, account.EmployeeId);
        Assert.Equal(0, result.ConfirmedCessations);
    }

    [Fact]
    public async Task SyncAsync_detection_is_idempotent()
    {
        await SeedCeasedCandidateAsync();
        _client.Details[15336] = new BukEmployee { Id = 15336, Status = "inactive", ActiveUntil = "2026-06-10" };

        var service = CreateService(maxMissingRatio: 1.0);
        var first = await service.SyncAsync(connectionId: 1);
        var second = await service.SyncAsync(connectionId: 1);

        Assert.Equal(1, first.DetectedInactive);
        Assert.Equal(0, second.DetectedInactive);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 15336);
        Assert.Equal("inactivo", employee.Status);
        Assert.Equal("Inactivo detectado por Buk", employee.MotivoCese);
        Assert.Null(employee.FechaCese);
        Assert.True((await db.AppUsers.SingleAsync(user => user.EmployeeId == 15336)).IsActive);
        Assert.Equal(1, await db.Set<Dictionary<string, object>>("UserPortal").CountAsync());
    }

    [Fact]
    public async Task SyncAsync_does_not_create_an_account_for_an_inactive_buk_employee()
    {
        _client.Employees.Add(new BukEmployee
        {
            Id = 950,
            FullName = "Inactivo Buk",
            Email = "inactive@example.test",
            Status = "inactive",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        });

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        Assert.False(await db.AppUsers.AnyAsync(user => user.EmailCorporativo == "inactive@example.test"));
    }

    [Fact]
    public async Task SyncAsync_maps_departamento_from_custom_attributes_dpto()
    {
        using var json = JsonDocument.Parse("""{"DPTO":"Tecnología"}""");
        _client.Employees[0].CustomAttributes = json.RootElement.Clone();

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 100);
        Assert.Equal("Tecnología", employee.Departamento);
    }

    [Fact]
    public async Task SyncAsync_does_not_assign_corporate_email_from_custom_attribute_by_default()
    {
        using var json = JsonDocument.Parse("""{"Correo Corporativo Empleado":"  Boris.Abad@IBR.com.pe  "}""");
        _client.Employees[0].CustomAttributes = json.RootElement.Clone();
        _client.Employees[0].PersonalEmail = "boris.personal@personal.test";
        _client.Employees[0].Email = "boris.personal@personal.test";

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 100);
        var user = await db.AppUsers.SingleAsync(item => item.EmployeeId == 100);
        Assert.Equal("boris.personal@personal.test", employee.Email);
        Assert.Null(user.EmailCorporativo);
    }

    [Fact]
    public async Task SyncAsync_does_not_replace_a_valid_corporate_email_with_an_invalid_or_empty_value()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100, CompanyId = 2, FullName = "Boris Abad", Email = "boris@example.test", Status = "active"
            });
            seed.AppUsers.Add(new AppUser
            {
                UserId = 10,
                EmployeeId = 100,
                EmailCorporativo = "valido@ibr.com.pe",
                IsActive = false,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        using var json = JsonDocument.Parse("""{"Correo Corporativo Empleado":""}""");
        _client.Employees[0].CustomAttributes = json.RootElement.Clone();
        _client.Employees[0].PersonalEmail = "boris.personal@personal.test";
        _client.Employees[0].Email = "boris.personal@personal.test";

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        var user = await db.AppUsers.SingleAsync(item => item.EmployeeId == 100);
        Assert.Equal("valido@ibr.com.pe", user.EmailCorporativo);
        Assert.False(user.IsActive == true);
    }

    [Fact]
    public async Task SyncAsync_does_not_link_a_corporate_email_owned_by_another_employee()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 999, CompanyId = 2, FullName = "Otro Empleado", Email = "otro@example.test", Status = "active"
            });
            seed.AppUsers.Add(new AppUser
            {
                UserId = 11,
                EmployeeId = 999,
                EmailCorporativo = "compartido@ibr.com.pe",
                IsActive = true,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        using var json = JsonDocument.Parse("""{"Correo Corporativo Empleado":"compartido@ibr.com.pe"}""");
        _client.Employees[0].CustomAttributes = json.RootElement.Clone();
        _client.Employees[0].PersonalEmail = "boris.personal@example.test";

        await CreateService(maxMissingRatio: 1.0).SyncAsync(connectionId: 1);

        await using var db = new IbrDbContext(_options);
        Assert.False(await db.AppUsers.AnyAsync(user => user.EmployeeId == 100));
        Assert.Equal(999, (await db.AppUsers.SingleAsync(user => user.UserId == 11)).EmployeeId);
    }

    [Fact]
    public async Task SyncHistoryAsync_detects_ceased_links_without_cessation_or_access_revocation()
    {
        await SeedCeasedCandidateAsync();

        var ceased = new BukEmployee
        {
            Id = 15336,
            FullName = "Adriana Rengifo Mera",
            Email = "adriana@example.test",
            Status = "inactive",
            ActiveUntil = "2026-06-10",
            TerminationReason = "Renuncia",
            CurrentJob = new BukEmployeeJob { CompanyId = 2 }
        };
        _client.History = [_client.Employees[0], ceased];

        var service = CreateService(maxMissingRatio: 1.0);
        var first = await service.SyncHistoryAsync(connectionId: 1);

        Assert.Equal("employees", _client.ReceivedHistoryPath);
        Assert.Equal(1, first.DetectedInactive);
        Assert.Equal(1, first.EmployeesDeactivated);
        Assert.Equal(0, first.ConfirmedCessations);

        await using (var db = new IbrDbContext(_options))
        {
            var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 15336);
            Assert.Equal("inactivo", employee.Status);
            Assert.Equal("Inactivo detectado por Buk", employee.MotivoCese);
            Assert.Null(employee.FechaCese);
            Assert.True((await db.AppUsers.SingleAsync(user => user.EmployeeId == 15336)).IsActive);
            Assert.Equal(1, await db.Set<Dictionary<string, object>>("UserPortal").CountAsync());
            Assert.Equal("active", (await db.Employees.SingleAsync(item => item.EmployeeId == 100)).Status);
        }

        var second = await service.SyncHistoryAsync(connectionId: 1);
        Assert.Equal(0, second.DetectedInactive);
    }

    private async Task SeedCeasedCandidateAsync()
    {
        await using var seed = new IbrDbContext(_options);
        var role = new Role { RoleId = 7, RoleName = "Collaborator" };
        var portal = new Portal
        {
            PortalId = 2, Name = "Control de vacaciones", ColorHex = "#123456",
            Status = "Disponible", CreatedAt = DateTime.Now
        };

        var employee = new Employee
        {
            EmployeeId = 15336,
            CompanyId = 2,
            FullName = "Adriana Rengifo Mera",
            Email = "adriana@example.test",
            Status = "activo",
            LastSyncAt = DateTime.Now
        };
        var user = new AppUser
        {
            UserId = 1, EmployeeId = 15336, EmailCorporativo = "adriana@example.test",
            IsActive = true, CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now, Roles = [role]
        };
        portal.Users.Add(user);
        seed.Portals.Add(portal);
        seed.Employees.Add(employee);

        var alert = new VacationAlert
        {
            Periodo = new DateOnly(2026, 6, 1),
            Tipo = VacationAlertType.Riesgo,
            AprobadorEmployeeId = 15336,
            AprobadorEmail = "adriana@example.test",
            AprobadorDesdeEl = DateTime.Now,
            Etapa = VacationAlertStage.Planificacion,
            Estado = VacationAlertState.Abierta,
            FechaInicio = new DateOnly(2026, 6, 1),
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now
        };
        seed.VacationAlerts.Add(alert);
        await seed.SaveChangesAsync();

        seed.VacationAlertNotifications.Add(new VacationAlertNotification
        {
            AlertId = alert.AlertId,
            TipoEvento = VacationAlertNotificationEvent.Inicial,
            Destinatario = "adriana@example.test",
            Asunto = "Alerta de vacaciones",
            CuerpoHtml = "<p>Alerta</p>",
            Estado = VacationAlertNotificationState.Pendiente,
            ProgramadaEl = DateTime.Now,
            ClaveIdempotencia = "cese-15336",
            CreatedAt = DateTime.Now
        });
        await seed.SaveChangesAsync();
    }

    [Fact]
    public async Task FindLinksByDocumentAsync_returns_active_and_historical_links()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                CompanyId = 2,
                DocumentNumber = "12345678",
                FullName = "Boris Abad",
                Email = "boris@example.test",
                HireDate = new DateOnly(2021, 11, 9),
                Status = "active"
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].DocumentNumber = "12345678";
        _client.History =
        [
            _client.Employees[0],
            new BukEmployee
            {
                Id = 102,
                DocumentNumber = "12345678",
                FullName = "Boris Histórico",
                Status = "inactive",
                ActiveSince = "2019-01-01",
                ActiveUntil = "2020-01-01",
                CurrentJob = new BukEmployeeJob { CompanyId = 2 }
            }
        ];

        var links = await CreateService().FindLinksByDocumentAsync(1, "12345678");

        Assert.Equal(2, links.Count);
        Assert.Contains(links, link => link.Activo && link.ExisteLocalmente);
        Assert.Contains(links, link => link.Cesado && link.EmployeeID == 102);
        Assert.All(links, link => Assert.Equal("IBR Perú", link.CompanyName));
    }

    [Fact]
    public async Task RefreshEmployeeAsync_applies_cessation_and_reentry()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                CompanyId = 2,
                DocumentNumber = "12345678",
                FullName = "Boris Abad",
                Email = "boris@example.test",
                HireDate = new DateOnly(2021, 11, 9),
                Status = "active"
            });
            await seed.SaveChangesAsync();
        }

        _client.Employees[0].DocumentNumber = "12345678";
        _client.Details[100] = new BukEmployee
        {
            Id = 100,
            PersonId = 200,
            DocumentNumber = "12345678",
            FullName = "Boris Abad",
            Email = "boris@example.test",
            ActiveSince = "2021-11-09",
            Status = "inactive",
            ActiveUntil = "2026-11-30",
            TerminationReason = "Renuncia",
            CurrentJob = new BukEmployeeJob { CompanyId = 2, MainAreaId = 3, Role = new BukEmployeeRole { Id = 10 } }
        };

        var service = CreateService();
        var cese = await service.RefreshEmployeeAsync(1, 100);

        Assert.True(cese.Encontrado);
        Assert.Equal("inactive", cese.Status);
        Assert.NotNull(cese.FechaCese);
        await using (var db = new IbrDbContext(_options))
        {
            var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 100);
            Assert.Equal("inactivo", employee.Status);
            Assert.Equal(new DateOnly(2026, 11, 30), employee.FechaCese);
        }
        Assert.True(cese.CeseAplicado);

        _client.Details[100] = new BukEmployee
        {
            Id = 100,
            PersonId = 200,
            DocumentNumber = "12345678",
            FullName = "Boris Abad",
            Email = "boris@example.test",
            ActiveSince = "2026-12-15",
            Status = "active",
            CurrentJob = new BukEmployeeJob { CompanyId = 2, MainAreaId = 3, Role = new BukEmployeeRole { Id = 10 } }
        };
        var reingreso = await service.RefreshEmployeeAsync(1, 100);

        Assert.True(reingreso.ContinuabaActivo);
        await using (var db = new IbrDbContext(_options))
        {
            var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 100);
            Assert.Equal("active", employee.Status);
            Assert.Null(employee.FechaCese);
            Assert.Equal(new DateOnly(2026, 12, 15), employee.HireDate);
            Assert.Equal(1, await db.EmployeePeriods.CountAsync(period => period.EmployeeId == 100));
        }
    }

    [Fact]
    public async Task RefreshEmployeeAsync_preserves_corporate_email_and_does_not_reactivate_the_user()
    {
        await using (var seed = new IbrDbContext(_options))
        {
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100, CompanyId = 2, FullName = "Boris Abad", Email = "boris.personal@personal.test",
                HireDate = new DateOnly(2021, 11, 9), Status = "active"
            });
            seed.AppUsers.Add(new AppUser
            {
                UserId = 20, EmployeeId = 100, EmailCorporativo = "boris.antiguo@ibr.com.pe",
                IsActive = false, CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now
            });
            await seed.SaveChangesAsync();
        }

        using var json = JsonDocument.Parse("""{"Correo Corporativo Empleado":"Boris.Nuevo@IBR.com.pe"}""");
        _client.Details[100] = new BukEmployee
        {
            Id = 100,
            PersonId = 200,
            DocumentNumber = "12345678",
            DocumentType = "dni",
            FullName = "Boris Abad",
            Email = "boris.personal@personal.test",
            ActiveSince = "2021-11-09",
            Status = "active",
            CustomAttributes = json.RootElement.Clone(),
            CurrentJob = new BukEmployeeJob { CompanyId = 2, MainAreaId = 3, Role = new BukEmployeeRole { Id = 10 } }
        };

        await CreateService(maxMissingRatio: 1.0).RefreshEmployeeAsync(1, 100);

        await using var db = new IbrDbContext(_options);
        var user = await db.AppUsers.SingleAsync(item => item.EmployeeId == 100);
        Assert.Equal("boris.antiguo@ibr.com.pe", user.EmailCorporativo);
        Assert.False(user.IsActive == true);
    }

    [Fact]
    public async Task RefreshEmployeeAsync_incorpora_sin_crear_expediente()
    {
        _client.Details[18816] = new BukEmployee
        {
            Id = 18816,
            DocumentNumber = "70000001",
            DocumentType = "dni",
            FullName = "Colaborador Antiguo",
            Email = "antiguo@example.test",
            ActiveSince = "2019-01-01",
            Status = "inactive",
            ActiveUntil = "2026-10-31",
            TerminationReason = "Renuncia",
            CurrentJob = new BukEmployeeJob { CompanyId = 2, MainAreaId = 3, Role = new BukEmployeeRole { Id = 10 } }
        };

        var service = CreateService();
        var result = await service.RefreshEmployeeAsync(1, 18816);

        Assert.True(result.Encontrado);
        await using var db = new IbrDbContext(_options);
        var employee = await db.Employees.SingleAsync(item => item.EmployeeId == 18816);
        Assert.Equal("inactivo", employee.Status);
        Assert.Equal(new DateOnly(2026, 10, 31), employee.FechaCese);
        Assert.Equal(0, await db.CesadoProcesos.CountAsync());
    }

    private BukSyncService CreateService(
        DbContextOptions<IbrDbContext>? options = null,
        double maxMissingRatio = 0.05) => new(
        new TestDbContextFactory(options ?? _options),
        _client,
        Options.Create(new BukOptions { CompanyId = 2, MaxMissingRatio = maxMissingRatio, CorporateEmailDomains = ["ibr.com.pe", "example.test"] }),
        NullLogger<BukSyncService>.Instance,
        new FixedClock(new DateTimeOffset(2026, 6, 15, 17, 0, 0, TimeSpan.Zero)));

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FakeBukApiClient : IBukApiClient
    {
        public int? ReceivedConnectionId { get; private set; }

        /// <summary>Detalle individual (GET employees/{id}). Permite simular ceses que ya no salen en employees/active.</summary>
        public Dictionary<int, BukEmployee> Details { get; } = [];

        public List<BukArea> Areas { get; } =
        [
            new() { Id = 1, Name = "División", Status = "active" },
            new() { Id = 2, Name = "Gerencia", Status = "active", ParentArea = new BukAreaParent { Id = 1 }, FirstLevelId = 1, FirstLevelName = "División", SecondLevelId = 2, SecondLevelName = "Gerencia" },
            new() { Id = 3, Name = "Equipo", Status = "active", ParentArea = new BukAreaParent { Id = 2 }, FirstLevelId = 1, FirstLevelName = "División", SecondLevelId = 2, SecondLevelName = "Gerencia" }
        ];

        public List<BukCargo> Cargos { get; } =
        [
            new() { Id = 10, Code = "dev", Name = "Desarrollador", RoleFamily = new BukRoleFamily { Id = 5, Name = "Tecnología" }, AreaIds = [2, 3] },
            new() { Id = 11, Code = "pm", Name = "Project Manager", RoleFamily = new BukRoleFamily { Id = 5, Name = "Tecnología" }, AreaIds = [3] }
        ];

        public List<BukEmployee> Employees { get; } =
        [
            new()
            {
                Id = 100,
                PersonId = 200,
                FirstName = "Boris",
                Surname = "Abad",
                FullName = "Boris Abad",
                Email = "boris@example.test",
                ActiveSince = "2021-11-09",
                Status = "active",
                CurrentJob = new BukEmployeeJob
                {
                    CompanyId = 2,
                    AreaId = 2,
                    MainAreaId = 3,
                    Role = new BukEmployeeRole { Id = 10 },
                    Boss = new BukEmployeeBoss { Id = 100 }
                }
            },
            new()
            {
                Id = 101,
                FullName = "Fuera de IBR",
                Email = "otro@example.test",
                CurrentJob = new BukEmployeeJob { CompanyId = 3 }
            }
        ];

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult<IReadOnlyList<BukArea>>(Areas);
        }

        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult<IReadOnlyList<BukCargo>>(Cargos);
        }

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult<IReadOnlyList<BukEmployee>>(Employees);
        }

        /// <summary>Respuesta de GET employees (historial); si es null se reutiliza la lista activa.</summary>
        public List<BukEmployee>? History { get; set; }

        public string? ReceivedHistoryPath { get; private set; }

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(
            int connectionId, string path, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            ReceivedHistoryPath = path;
            return Task.FromResult<IReadOnlyList<BukEmployee>>(History ?? Employees);
        }

        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(
            int connectionId, string documentNumber, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            return Task.FromResult<IReadOnlyList<BukEmployee>>(
                (History ?? Employees).Where(employee => employee.DocumentNumber == documentNumber).ToList());
        }

        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            if (Details.TryGetValue(employeeId, out var detail))
            {
                return Task.FromResult<BukEmployee?>(detail);
            }

            return Task.FromResult(Employees.SingleOrDefault(employee => employee.Id == employeeId));
        }

        /// <summary>EmployeeIDs que simulan un error técnico al consultar el detalle.</summary>
        public HashSet<int> Errors { get; } = [];

        public Task<BukEmployeeLookup> LookupEmployeeAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken)
        {
            ReceivedConnectionId = connectionId;
            if (Errors.Contains(employeeId))
            {
                return Task.FromResult(new BukEmployeeLookup(
                    BukEmployeeLookupStatus.Error, Error: "Error técnico simulado."));
            }

            if (Details.TryGetValue(employeeId, out var detail))
            {
                return Task.FromResult(new BukEmployeeLookup(BukEmployeeLookupStatus.Found, detail));
            }

            var active = Employees.SingleOrDefault(employee => employee.Id == employeeId);
            return Task.FromResult(active is null
                ? new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound)
                : new BukEmployeeLookup(BukEmployeeLookupStatus.Found, active));
        }

        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukEarnedVacation>>([]);

        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(
            int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationRequest>>([]);

        public Task<BukVacationRequest?> GetRequestedVacationAsync(int connectionId, int vacationId, CancellationToken cancellationToken) =>
            Task.FromResult<BukVacationRequest?>(null);

        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukCompany>>([]);

        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            Task.FromResult<BukVacationsAvailable?>(null);

        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
    }
}


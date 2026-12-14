using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class OfficialV2PlanningLedgerReaderTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 4);

    [Fact]
    public async Task Ingreso_sin_historico_con_feed_vacio_completo_se_evalua_sin_bloqueo()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => new DateTime(2026, 12, 4));
        connection.CreateFunction("sysutcdatetime", () => new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc));
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        const int employeeId = 8800;
        db.Employees.Add(Employee(employeeId, new DateOnly(2026, 1, 1)));
        db.VacationConsolidationEvidences.Add(new VacationConsolidationEvidence
        {
            EmployeeId = employeeId,
            VinculoLaboralId = "BUK:8800:2026-01-01",
            EarningPeriodId = "2026-2027",
            QueriedAt = new DateTime(2026, 12, 5, 4, 0, 0, DateTimeKind.Utc),
            QueryResult = VacationConsolidationEvidenceResult.Empty,
            IsComplete = true,
            Evaluation = VacationConsolidationEvidenceEvaluation.NoEvidence,
        });
        await db.SaveChangesAsync();

        var snapshot = await new OfficialV2PlanningLedgerReader(TimeProvider.System)
            .LoadAsync(db, [employeeId], AsOf);

        Assert.Empty(snapshot.BlockedEmployees);
        Assert.Contains(employeeId, snapshot.NoCurrentNeedEmployees);
        Assert.Empty(snapshot.Rows);
        Assert.Empty(snapshot.Holds);
    }

    [Fact]
    public async Task Ingreso_sin_historico_con_observacion_vacia_previa_y_saldos_cero_sincronizados_hoy_no_se_bloquea()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => new DateTime(2026, 12, 4));
        connection.CreateFunction("sysutcdatetime", () => new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc));
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        const int employeeId = 8803;
        var employee = Employee(employeeId, new DateOnly(2026, 1, 1));
        employee.SaldoActualBuk = 0m;
        employee.SaldoLegalesBuk = 0m;
        employee.SaldoLegalesVencidasBuk = 0m;
        employee.SaldosBukSyncAt = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        db.Employees.Add(employee);
        db.VacationConsolidationEvidences.Add(new VacationConsolidationEvidence
        {
            EmployeeId = employeeId,
            VinculoLaboralId = "BUK:8803:2026-01-01",
            EarningPeriodId = "2026-2027",
            QueriedAt = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc),
            QueryResult = VacationConsolidationEvidenceResult.Empty,
            IsComplete = true,
            Evaluation = VacationConsolidationEvidenceEvaluation.NoEvidence,
        });
        await db.SaveChangesAsync();

        var snapshot = await new OfficialV2PlanningLedgerReader(TimeProvider.System)
            .LoadAsync(db, [employeeId], AsOf);

        Assert.Empty(snapshot.BlockedEmployees);
        Assert.Contains(employeeId, snapshot.NoCurrentNeedEmployees);
    }

    [Fact]
    public async Task Filas_vacias_de_baja_confianza_no_bloquean_al_colaborador()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => new DateTime(2026, 12, 4));
        connection.CreateFunction("sysutcdatetime", () => new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc));
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        const int employeeId = 8804;
        db.Employees.Add(Employee(employeeId, new DateOnly(2026, 12, 1)));
        db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = employeeId, Period = "2025-2026", BagType = VacationLedgerCategory.Legales,
                IsCurrent = true, Confidence = VacationOpeningReviewPolicy.LowConfidence,
                VinculoLaboralId = "BUK:8804:2026-12-01", EarningPeriodId = "2025-2026",
                CalculatedAt = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
            },
            new VacationLedgerFinal
            {
                EmployeeId = employeeId, Period = "2026-2027", BagType = VacationLedgerCategory.Legales,
                IsCurrent = true, Confidence = VacationOpeningReviewPolicy.LowConfidence,
                VinculoLaboralId = "BUK:8804:2026-12-01", EarningPeriodId = "2026-2027",
                CalculatedAt = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
            });
        await db.SaveChangesAsync();

        var snapshot = await new OfficialV2PlanningLedgerReader(TimeProvider.System)
            .LoadAsync(db, [employeeId], AsOf);

        Assert.Empty(snapshot.BlockedEmployees);
    }

    [Fact]
    public async Task Clasificacion_ACVN_prefiere_la_fila_con_datos_sobre_un_placeholder_vacio()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        const int employeeId = 8805;
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(employeeId, new DateOnly(2019, 2, 4)));
        db.VacationMovements.AddRange(
            OpeningAdjustment(employeeId, "2024-2025", VacationOpeningComponent.Derechos, 30m),
            OpeningAdjustment(employeeId, "2024-2025", VacationOpeningComponent.Goce, -29m));
        db.LedgerFinales.Add(Ledger(employeeId, "2024-2025", VacationLedgerCategory.Legales,
            earned: 30m, taken: 29m, pending: 1m, accumulated: 1m, maxUse: new DateOnly(2026, 2, 3)));
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = employeeId, Period = "2024-2025", BagType = VacationLedgerCategory.LegalesVencidas,
            IsCurrent = true, OpeningRunId = 847, MaxUseDate = new DateOnly(2026, 2, 3),
            CalculatedAt = now.AddDays(1),
        });
        await db.SaveChangesAsync();

        var snapshot = await new OfficialV2PlanningLedgerReader(TimeProvider.System)
            .LoadAsync(db, [employeeId], AsOf);

        var row = Assert.Single(snapshot.Rows, item => item.EmployeeId == employeeId
            && item.Period == "2024-2025" && item.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(30m, row.EarnedDays);
        Assert.Equal(29m, row.TakenDays);
        Assert.Equal(1m, row.AccumulatedDays);
    }

    [Fact]
    public async Task Ingreso_sin_historico_con_error_o_sin_sincronizacion_sigue_bloqueado()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => new DateTime(2026, 12, 4));
        connection.CreateFunction("sysutcdatetime", () => new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc));
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        const int employeeId = 8801;
        db.Employees.Add(Employee(employeeId, new DateOnly(2026, 1, 1)));
        db.VacationConsolidationEvidences.Add(new VacationConsolidationEvidence
        {
            EmployeeId = employeeId,
            VinculoLaboralId = "BUK:8801:2026-01-01",
            EarningPeriodId = "2026-2027",
            QueriedAt = new DateTime(2026, 12, 5, 4, 0, 0, DateTimeKind.Utc),
            QueryResult = VacationConsolidationEvidenceResult.QueryError,
            IsComplete = false,
            Evaluation = VacationConsolidationEvidenceEvaluation.Error,
        });
        await db.SaveChangesAsync();

        var snapshot = await new OfficialV2PlanningLedgerReader(TimeProvider.System)
            .LoadAsync(db, [employeeId, 8802], AsOf);

        Assert.Contains(employeeId, snapshot.BlockedEmployees);
        Assert.Contains(8802, snapshot.BlockedEmployees);
        Assert.Empty(snapshot.NoCurrentNeedEmployees);
    }

    [Fact]
    public async Task Recupera_de_c4_la_bolsa_vencida_y_el_derecho_ac_vn_de_la_apertura()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.AddRange(
            Employee(7147, new DateOnly(2021, 2, 1)),
            Employee(6761, new DateOnly(2019, 2, 4)));

        db.VacationMovements.AddRange(
            OpeningAdjustment(7147, "2024-2025", VacationOpeningComponent.Derechos, 30m),
            OpeningAdjustment(7147, "2024-2025", VacationOpeningComponent.Goce, -29m),
            OpeningAdjustment(6761, "2024-2025", VacationOpeningComponent.Derechos, 4m),
            OpeningAdjustment(6761, "2024-2025", VacationOpeningComponent.Goce, -3m));

        db.LedgerFinales.AddRange(
            Ledger(7147, "2024-2025", VacationLedgerCategory.LegalesVencidas,
                earned: 30m, taken: 29m, pending: 1m, accumulated: 0m, maxUse: new DateOnly(2026, 1, 31)),
            Ledger(6761, "2024-2025", VacationLedgerCategory.LegalesVencidas,
                earned: 4m, taken: 3m, pending: 1m, accumulated: 1m, maxUse: new DateOnly(2026, 2, 3)));
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [7147, 6761], AsOf);

        var angel = Assert.Single(snapshot.Rows, row => row.EmployeeId == 7147);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, angel.BagType);
        Assert.Equal(1m, angel.PendingBalance);
        Assert.Equal(0m, angel.AccumulatedDays);

        var jenni = Assert.Single(snapshot.Rows, row => row.EmployeeId == 6761);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, jenni.BagType);
        Assert.Equal(1m, jenni.PendingBalance);
        Assert.Equal(1m, jenni.AccumulatedDays);

        var angelBags = VacationBagFifo.FromLedger([angel]);
        Assert.Equal(1m, angelBags.Vencida);
        Assert.Equal(0m, angelBags.Acumulada);
        Assert.Equal(0m, angelBags.Disponible);

        var jenniBags = VacationBagFifo.FromLedger([jenni]);
        Assert.Equal(0m, jenniBags.Vencida);
        Assert.Equal(1m, jenniBags.Acumulada);
        Assert.Equal(0m, jenniBags.Disponible);

        var angelBuckets = VacationPlanningDataSource.Classify(
            [LedgerRow(angel)], ExpiredDaysPolicy.Carry);
        Assert.Equal(0m, PlanningCents.ToDays(angelBuckets.LegalCurrentCents));
        Assert.Equal(1m, PlanningCents.ToDays(angelBuckets.LegalExpiredCents));

        var jenniBuckets = VacationPlanningDataSource.Classify(
            [LedgerRow(jenni)], ExpiredDaysPolicy.Carry);
        Assert.Equal(0m, PlanningCents.ToDays(jenniBuckets.LegalExpiredCents));
        Assert.Equal(1m, PlanningCents.ToDays(jenniBuckets.AcumuladasExpiredCents));
    }

    [Fact]
    public async Task Reclasifica_tambien_el_goce_de_solicitud_publicado_por_la_apertura()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(6761, new DateOnly(2019, 2, 4)));

        var rights = OpeningAdjustment(6761, "2024-2025", VacationOpeningComponent.Derechos, 4m);
        var goce = new VacationMovement
        {
            EmployeeId = 6761,
            Type = VacationMovementType.Goce,
            Bag = null,
            Period = null,
            Date = new DateOnly(2026, 11, 30),
            Days = -3m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 9001,
            State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = VacationOpeningComponent.GoceSolicitud,
            OpeningRunId = 847,
            VinculoLaboralId = "BUK:6761:2020-01-01",
            PostingKey = "Opening847:Goce:9001",
            CreatedAt = now,
        };
        db.VacationMovements.AddRange(rights, goce);
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 9001,
            EmployeeId = 6761,
            StartDate = new DateOnly(2024, 7, 1),
            EndDate = new DateOnly(2024, 7, 3),
            CalendarDays = 3m,
            WorkingDays = 3m,
            Status = "approved",
            CreatedAt = now,
        });
        db.LedgerFinales.Add(Ledger(6761, "2024-2025", VacationLedgerCategory.LegalesVencidas,
            earned: 4m, taken: 3m, pending: 1m, accumulated: 1m, maxUse: new DateOnly(2026, 2, 3)));
        await db.SaveChangesAsync();

        db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = 9001,
            MovementId = goce.Id,
            Bag = VacationMovementBag.Legales,
            Period = "2024-2025",
            Days = 3m,
            VinculoLaboralId = "BUK:6761:2020-01-01",
            CreatedAt = now,
        });
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [6761], AsOf);

        var row = Assert.Single(snapshot.Rows, item => item.Period == "2024-2025");
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, row.BagType);
        Assert.Equal(4m, row.EarnedDays);
        Assert.Equal(3m, row.TakenDays);
        Assert.Equal(1m, row.AccumulatedDays);
        Assert.Equal(1m, row.PendingBalance);
        Assert.Equal("BUK:6761:2020-01-01", row.VinculoLaboralId);
        Assert.Equal("2024-2025", row.EarningPeriodId);
    }

    [Fact]
    public async Task Proyecta_la_evidencia_C4_vigente_cuando_todavia_no_hay_movimientos_V2()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(6761, new DateOnly(2019, 2, 4)));
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 6761,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 2, 4),
            PeriodEndDate = new DateOnly(2025, 2, 3),
            MaxUseDate = new DateOnly(2026, 2, 3),
            BagType = VacationLedgerCategory.LegalesVencidas,
            EarnedDays = 30m,
            TakenDays = 25m,
            TruncatedDays = 2m,
            AccumulatedDays = 3m,
            PendingBalance = 5m,
            Confidence = "Media",
            IsCurrent = true,
            OpeningRunId = 847,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [6761], AsOf);

        var row = Assert.Single(snapshot.Rows);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, row.BagType);
        Assert.Equal(new DateOnly(2024, 2, 4), row.PeriodStartDate);
        Assert.Equal(new DateOnly(2025, 2, 3), row.PeriodEndDate);
        Assert.Equal(new DateOnly(2026, 2, 3), row.MaxUseDate);
        Assert.Equal(30m, row.EarnedDays);
        Assert.Equal(25m, row.TakenDays);
        Assert.Equal(2m, row.TruncatedDays);
        Assert.Equal(3m, row.AccumulatedDays);
        Assert.Equal(5m, row.PendingBalance);
        Assert.Equal("Media", row.Confidence);
        Assert.True(row.IsCurrent);
        Assert.Empty(snapshot.BlockedEmployees);
    }

    [Fact]
    public async Task No_recupera_evidencia_C4_desactivada_sin_movimientos_V2()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(6761, new DateOnly(2019, 2, 4)));
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 6761,
            Period = "2024-2025",
            BagType = VacationLedgerCategory.LegalesVencidas,
            EarnedDays = 30m,
            TakenDays = 25m,
            PendingBalance = 5m,
            IsCurrent = false,
            OpeningRunId = 847,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [6761], AsOf);

        Assert.Empty(snapshot.Rows);
        Assert.Contains(6761, snapshot.BlockedEmployees);
    }

    [Fact]
    public async Task Proyecta_truncas_en_cero_cuando_el_reverso_neutraliza_el_movimiento_original()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(13553, new DateOnly(2022, 12, 5)));

        var original = new VacationMovement
        {
            EmployeeId = 13553,
            Type = VacationMovementType.Truncas,
            Bag = VacationMovementBag.Truncas,
            Period = "2025-2026",
            EarningPeriodId = "2025-2026",
            VinculoLaboralId = "BUK:13553:2022-12-05",
            Date = new DateOnly(2026, 12, 4),
            Days = -29.67m,
            ReferenceType = VacationMovementReference.Manual,
            State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Buk,
            SourceRecordKey = "BukTruncas:2025-2026:0",
            PostingKey = "BukTruncas:13553:2025-2026:0",
            CreatedAt = now,
        };
        var rights = OpeningAdjustment(13553, "2025-2026", VacationOpeningComponent.Derechos, 30m);
        rights.VinculoLaboralId = "BUK:13553:2022-12-05";
        db.VacationMovements.AddRange(
            original,
            rights,
            new VacationMovement
            {
                EmployeeId = 13553,
                Type = VacationMovementType.Goce,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                EarningPeriodId = "2025-2026",
                VinculoLaboralId = "BUK:13553:2022-12-05",
                Date = new DateOnly(2026, 11, 9),
                Days = -1m,
                ReferenceType = VacationMovementReference.Solicitud,
                State = VacationMovementState.Vigente,
                PostingKey = "Goce:13553:33890",
                CreatedAt = now,
            });
        await db.SaveChangesAsync();

        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = 13553,
            Type = VacationMovementType.Truncas,
            Bag = VacationMovementBag.Truncas,
            Period = "2025-2026",
            EarningPeriodId = "2025-2026",
            VinculoLaboralId = "BUK:13553:2022-12-05",
            Date = new DateOnly(2026, 12, 4),
            Days = 29.67m,
            ReferenceType = VacationMovementReference.Manual,
            State = VacationMovementState.Vigente,
            ReversalOfMovementId = original.Id,
            PostingKey = $"RecoveryTruncas:{original.Id}:v1",
            CreatedAt = now,
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 13553,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 1m,
            TruncatedDays = -29.67m,
            PendingBalance = 29m,
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [13553], AsOf);

        var row = Assert.Single(snapshot.Rows, candidate => candidate.Period == "2025-2026");
        Assert.Equal(0m, row.TruncatedDays);
        Assert.Equal(1m, row.TakenDays);
        Assert.Equal(30m, row.EarnedDays);
    }

    [Fact]
    public async Task Reingreso_mismo_anio_no_mezcla_derechos_ni_hereda_fechas_anteriores()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        const int employeeId = 23106;
        const string oldVinculo = "BUK:23106:2026-09-09";
        const string newVinculo = "BUK:23106:2026-12-02";

        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(new Employee
        {
            EmployeeId = employeeId,
            CompanyId = 2,
            FullName = "Raúl Tello",
            Email = "raul@ibr.test",
            HireDate = new DateOnly(2026, 12, 2),
            Status = "activo",
        });
        db.EmployeePeriods.Add(new EmployeePeriod
        {
            PeriodId = 1,
            EmployeeId = employeeId,
            PreviousHireDate = new DateOnly(2026, 9, 9),
            TerminationDate = new DateOnly(2026, 11, 30),
            VinculoLaboralId = oldVinculo,
            CreadoEl = now,
        });

        db.VacationMovements.AddRange(
            MovementFor(employeeId, oldVinculo, 30m),
            GoceFor(employeeId, oldVinculo, -20m),
            MovementFor(employeeId, newVinculo, 30m),
            GoceFor(employeeId, newVinculo, -5m));

        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = employeeId,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 12, 2),
            PeriodEndDate = new DateOnly(2027, 12, 1),
            MaxUseDate = new DateOnly(2028, 12, 1),
            BagType = VacationLedgerCategory.Legales,
            TruncatedDays = 0.42m,
            PendingBalance = 0.42m,
            IsCurrent = true,
            VinculoLaboralId = newVinculo,
            EarningPeriodId = "2026-2027",
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [employeeId], AsOf);

        var row = Assert.Single(snapshot.Rows, item => item.Period == "2026-2027");
        Assert.Equal(newVinculo, row.VinculoLaboralId);
        Assert.Equal(5m, row.TakenDays);
        Assert.Equal(new DateOnly(2026, 12, 2), row.PeriodStartDate);
        Assert.Equal(new DateOnly(2027, 12, 1), row.PeriodEndDate);
        Assert.Contains(employeeId, snapshot.BlockedEmployees);
        Assert.DoesNotContain(snapshot.Rows, item =>
            string.Equals(item.VinculoLaboralId, oldVinculo, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Reverso_exacto_de_c4_sin_periodo_no_bloquea_lector_ni_duplica_compensacion_atribuida()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var now = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        const int employeeId = 94101;
        const string link = "BUK:94101:2020-01-01";
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(Employee(employeeId, new DateOnly(2020, 1, 1)));
        db.VacationMovements.AddRange(
            OpeningAdjustment(employeeId, "2024-2025", VacationOpeningComponent.Derechos, 30m),
            new VacationMovement
            {
                EmployeeId = employeeId, Type = VacationMovementType.Ajuste, Bag = VacationMovementBag.Legales,
                Period = " ", EarningPeriodId = null, Date = new DateOnly(2024, 6, 1), Days = -3m,
                ReferenceType = VacationMovementReference.Apertura, State = VacationMovementState.Vigente,
                SourceSystem = VacationMovementSource.Opening, SourceRecordKey = "C4Evidence:Neto",
                VinculoLaboralId = link, PostingKey = "Test:C4:SinPeriodo", CreatedBy = "test", CreatedAt = now
            },
            new VacationMovement
            {
                EmployeeId = employeeId, Type = VacationMovementType.Compensacion, Bag = VacationMovementBag.Legales,
                Period = "2024-2025", EarningPeriodId = "2024-2025", Date = new DateOnly(2026, 12, 4),
                Days = -3m, ReferenceType = "Regularizacion", State = VacationMovementState.Vigente,
                SourceSystem = VacationMovementSource.Ibr, SourceRecordKey = "Regularizacion:Suspense:original",
                VinculoLaboralId = link, PostingKey = "Test:Compensacion:Atribuida", CreatedBy = "test", CreatedAt = now
            });
        await db.SaveChangesAsync();
        var c4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "Test:C4:SinPeriodo");
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = employeeId, Type = c4.Type, Bag = c4.Bag, Period = c4.Period,
            EarningPeriodId = c4.EarningPeriodId, Date = new DateOnly(2026, 12, 4), Days = 3m,
            ReferenceType = c4.ReferenceType, State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Ibr, SourceRecordKey = c4.SourceRecordKey,
            VinculoLaboralId = c4.VinculoLaboralId, PostingKey = "Test:C4:Reverso",
            ReversalOfMovementId = c4.Id, CreatedBy = "test", CreatedAt = now
        });
        await db.SaveChangesAsync();

        var snapshot = await new OfficialV2PlanningLedgerReader(TimeProvider.System)
            .LoadAsync(db, [employeeId], AsOf);

        Assert.DoesNotContain(employeeId, snapshot.BlockedEmployees);
        var row = Assert.Single(snapshot.Rows, item => item.EmployeeId == employeeId
            && item.Period == "2024-2025" && item.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(27m, row.PendingBalance);
        Assert.Equal(3m, row.CompensatedDays);
    }

    private static VacationMovement MovementFor(int employeeId, string vinculo, decimal days) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = "2026-2027",
            EarningPeriodId = "2026-2027",
            Date = new DateOnly(2026, 12, 2),
            Days = days,
            ReferenceType = VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = VacationOpeningComponent.Derechos,
            OpeningRunId = 847,
            VinculoLaboralId = vinculo,
            PostingKey = $"Test:{employeeId}:{vinculo}:Derechos",
            CreatedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
        };

    private static VacationMovement GoceFor(int employeeId, string vinculo, decimal days) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales,
            Period = "2026-2027",
            EarningPeriodId = "2026-2027",
            Date = new DateOnly(2026, 12, 3),
            Days = days,
            ReferenceType = VacationMovementReference.Manual,
            State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Ibr,
            VinculoLaboralId = vinculo,
            PostingKey = $"Test:{employeeId}:{vinculo}:Goce:{Guid.NewGuid():N}",
            CreatedAt = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
        };

    private static Employee Employee(int id, DateOnly hireDate) =>
        new()
        {
            EmployeeId = id,
            CompanyId = 2,
            FullName = $"Empleado {id}",
            Email = $"empleado{id}@ibr.test",
            HireDate = hireDate,
            Status = "Activo",
            LastSyncAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        };

    private static VacationMovement OpeningAdjustment(
        int employeeId,
        string period,
        string component,
        decimal days) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = period,
            Date = new DateOnly(2026, 11, 30),
            Days = days,
            ReferenceType = VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = component,
            OpeningRunId = 847,
            VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
            EarningPeriodId = period,
            PostingKey = $"Opening:847:{employeeId}:{period}:{component}",
            CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        };

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string period,
        string bagType,
        decimal earned,
        decimal taken,
        decimal pending,
        decimal accumulated,
        DateOnly maxUse) =>
        new()
        {
            EmployeeId = employeeId,
            Period = period,
            BagType = bagType,
            EarnedDays = earned,
            TakenDays = taken,
            AccumulatedDays = accumulated,
            PendingBalance = pending,
            MaxUseDate = maxUse,
            IsCurrent = true,
            OpeningRunId = 847,
            CalculatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        };

    private static LedgerBalanceRow LedgerRow(VacationLedgerFinal row) =>
        new(row.BagType, row.PendingBalance, row.TruncatedDays, row.AccumulatedDays);
}

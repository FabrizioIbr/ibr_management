using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationOpeningSimulationServiceTests : IAsyncLifetime
{
    private const int EmployeeId = 700;
    private const string Vinculo = "BUK:700:2024-01-01";
    private const string Period = "2026-2027";

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationOpeningSimulationService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        _db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Apertura Histórica",
            Email = "apertura@example.test",
            DocumentType = "DNI",
            DocumentNumber = "70000001",
            HireDate = new DateOnly(2024, 1, 1),
            Status = "activo",
            SaldoActualBuk = 10m,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _service = new VacationOpeningSimulationService(new TestDbContextFactory(_options));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Sin_candidatos_reporta_los_archivos_requeridos()
    {
        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            1, new DateOnly(2026, 11, 30), [], SourceRoot: "C:\\no-existe"));

        Assert.True(result.Blocked);
        Assert.NotEmpty(result.MissingFiles);
        Assert.Contains(result.MissingFiles, path => path.Contains("empleados.csv"));
        Assert.Contains(result.MissingFiles, path => path.Contains("escenarioB846_por_empleado_periodo.csv"));
        Assert.Contains(result.MissingFiles, path => path.Contains("solicitudes_escenarioB_detalle.csv"));
        Assert.Contains(result.MissingFiles, path => path.Contains("reservas_escenarioB_detalle.csv"));
    }

    [Fact]
    public async Task Simula_candidato_valido_con_hash_y_posting_key()
    {
        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            10,
            new DateOnly(2026, 11, 30),
            [Candidate()]));

        Assert.False(result.Blocked);
        var item = Assert.Single(result.Items);
        Assert.False(item.RequiresReview);
        Assert.Equal("Aceptado", item.Status);
        Assert.StartsWith("Opening:10:", item.PostingKey);
        Assert.Equal(64, item.SourceHash.Length);
        Assert.Equal(20m, item.Neto);
        Assert.Equal(10m, item.BukBalance);
        Assert.Equal(10m, item.BukDifference);
    }

    [Fact]
    public async Task Confianza_baja_y_componentes_negativos_van_a_revision()
    {
        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            11,
            new DateOnly(2026, 11, 30),
            [Candidate(confidence: VacationOpeningConfidence.Baja, goce: -1m)]));

        var item = Assert.Single(result.Items);
        Assert.True(item.RequiresReview);
        Assert.Equal("Revision", item.Status);
        Assert.Contains("Confianza baja", item.Reason);
        Assert.Contains("Componentes negativos", item.Reason);
    }

    [Fact]
    public async Task Compensacion_sin_periodo_va_a_suspense_y_no_al_neto()
    {
        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            12,
            new DateOnly(2026, 11, 30),
            [Candidate(compensaciones: 3m, compensationWithoutPeriod: true)]));

        var item = Assert.Single(result.Items);
        Assert.True(item.IsSuspense);
        Assert.Equal(3m, item.Suspense);
        Assert.Equal(0m, item.Compensaciones);
        Assert.Equal(20m, item.Neto);
        Assert.Equal(1, result.Suspense);
    }

    [Fact]
    public async Task Corrida_de_apertura_ya_publicada_bloquea_la_simulacion()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            Date = new DateOnly(2026, 1, 1),
            Days = 10m,
            ReferenceType = VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            OpeningRunId = 13,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            13, new DateOnly(2026, 11, 30), [Candidate()]));

        Assert.True(result.Blocked);
        Assert.Contains("ya tiene movimientos", result.BlockReason);
    }

    [Fact]
    public async Task Movimientos_oficiales_existentes_marcan_revision_por_aislamiento()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            Date = new DateOnly(2026, 1, 1),
            Days = 5m,
            State = VacationMovementState.Vigente,
            VinculoLaboralId = Vinculo,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            14, new DateOnly(2026, 11, 30), [Candidate()]));

        var item = Assert.Single(result.Items);
        Assert.True(item.RequiresReview);
        Assert.Contains("validar aislamiento", item.Reason);
    }

    [Fact]
    public async Task Un_movimiento_oficial_legacy_sin_vinculo_se_marca_para_revision()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = EmployeeId,
            Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales,
            Period = Period,
            Date = new DateOnly(2026, 1, 1),
            Days = 5m,
            State = VacationMovementState.Vigente,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            16, new DateOnly(2026, 11, 30), [Candidate()]));

        var item = Assert.Single(result.Items);
        Assert.True(item.RequiresReview);
        Assert.Contains("legacy sin VinculoLaboralId", item.Reason);
    }

    [Fact]
    public async Task Fuentes_incompletas_bloquean_aprobacion_y_staging()
    {
        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            17,
            new DateOnly(2026, 11, 30),
            [Candidate()],
            SourceIntegrityOk: false));

        Assert.True(result.Blocked);
        Assert.Contains("Fuentes incompletas", result.BlockReason);
        Assert.False(result.PromotionAllowed);
    }

    [Fact]
    public async Task La_simulacion_nunca_habilita_promocion_definitiva()
    {
        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            18, new DateOnly(2026, 11, 30), [Candidate()]));

        Assert.False(result.PromotionAllowed);
    }

    [Fact]
    public async Task Agrupa_totales_por_empleado_vinculo_periodo_y_bolsa()
    {
        var result = await _service.SimulateAsync(new VacationOpeningSimulationRequest(
            15,
            new DateOnly(2026, 11, 30),
            [
                Candidate(derechos: 20m, truncas: 2m),
                Candidate(derechos: 5m, truncas: 0m, sourceRowKey: "row-2"),
            ]));

        var total = Assert.Single(result.Totals);
        Assert.Equal(EmployeeId, total.EmployeeId);
        Assert.Equal(Vinculo, total.VinculoLaboralId);
        Assert.Equal(Period, total.Period);
        Assert.Equal(25m, total.DerechosGenerados);
        Assert.Equal(2m, total.TruncasGeneradas);
    }

    private static VacationOpeningCandidate Candidate(
        decimal derechos = 20m,
        decimal truncas = 5m,
        decimal goce = 5m,
        decimal compensaciones = 0m,
        string confidence = VacationOpeningConfidence.Alta,
        bool compensationWithoutPeriod = false,
        string sourceRowKey = "row-1") =>
        new(
            EmployeeId,
            Vinculo,
            Period,
            VacationMovementBag.Legales,
            derechos,
            truncas,
            goce,
            compensaciones,
            ReservasAprobadas: 2m,
            confidence,
            sourceRowKey,
            SourceFile: "escenarioB846_por_empleado_periodo.csv",
            CompensationWithoutPeriod: compensationWithoutPeriod);
}

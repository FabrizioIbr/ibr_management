using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Persistencia segura del histórico: sin movimientos, idempotente, transaccional y sin reutilizar
/// reconocimientos contables. Los registros nuevos conservan las reglas actuales.
/// </summary>
public sealed class VacationHistoricalIncorporationTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTime CreatedAt = Now.UtcDateTime;

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(_options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 1, Name = "IBR", IsActive = true });
        _db.Employees.AddRange(
            new Employee
            {
                EmployeeId = 11, CompanyId = 1, FullName = "Ana Histórica", Email = "ana@test",
                DocumentType = "DNI", DocumentNumber = "12345678", HireDate = new DateOnly(2020, 1, 1)
            },
            new Employee
            {
                EmployeeId = 12, CompanyId = 1, FullName = "Luis Nuevo", Email = "luis@test",
                DocumentType = "DNI", DocumentNumber = "87654321", HireDate = new DateOnly(2020, 1, 1)
            });
        _db.LedgerFinales.AddRange(
            Ledger(11, "2025-2026", compensated: 15m, pending: 30m),
            Ledger(12, "2025-2026", compensated: 0m, pending: 30m));
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Incorporacion_de_compra_historica_no_genera_movimientos()
    {
        var candidate = Purchase(11, "2025-2026", 15m, "sin-movimiento");
        var before = await _db.VacationMovements.CountAsync();

        var result = await Write([candidate]);

        Assert.True(result.Ejecutada);
        Assert.Equal(1, result.ComprasInsertadas);
        Assert.Equal(0, result.ConveniosInsertados);
        var agreement = await _db.AcuerdosCompra.SingleAsync();
        Assert.True(agreement.EsHistorico);
        Assert.Equal(EstadoContableHistorico.YaContabilizado, agreement.EstadoContable);
        Assert.Null(agreement.FechaDocumento);
        Assert.Null(agreement.NumeroDocumentoLegal);
        Assert.Null(agreement.MovementId);
        Assert.Equal(before, await _db.VacationMovements.CountAsync());
    }

    [Fact]
    public async Task Incorporacion_repetida_no_duplica_registros()
    {
        var candidate = Purchase(11, "2025-2026", 15m, "repetida");

        var first = await Write([candidate]);
        var second = await Write([candidate]);

        Assert.True(first.Ejecutada);
        Assert.Equal(1, first.ComprasInsertadas);
        Assert.True(second.Ejecutada);
        Assert.Equal(0, second.ComprasInsertadas);
        Assert.Equal(1, second.Omitidos);
        Assert.Equal(1, await _db.AcuerdosCompra.CountAsync());
    }

    [Fact]
    public async Task Compra_historica_documentada_no_genera_segundo_descuento()
    {
        var candidate = Purchase(11, "2025-2026", 15m, "documentar");
        await Write([candidate]);
        var agreement = await _db.AcuerdosCompra.SingleAsync();
        var before = await _db.VacationMovements.CountAsync();

        var document = await VacationHistoricalIncorporationWriter.DocumentAsync(
            _db,
            new ConciliacionHistoricaDocumentoInput(
                agreement.Id, ConciliacionHistoricaTipo.Compra,
                new DateOnly(2026, 12, 1), "ACTA-001", true, true, "auditor"),
            "auditor", CreatedAt);

        Assert.True(document.Ejecutada);
        await _db.Entry(agreement).ReloadAsync();
        Assert.True(agreement.DocumentoFirmado);
        Assert.Equal(new DateOnly(2026, 12, 1), agreement.FechaDocumento);
        Assert.Equal(before, await _db.VacationMovements.CountAsync());

        var repeat = await Write([candidate]);
        Assert.Equal(0, repeat.ComprasInsertadas);
        Assert.Equal(before, await _db.VacationMovements.CountAsync());
    }

    [Fact]
    public async Task Acumulacion_historica_no_acreditada_no_otorga_proteccion()
    {
        var candidate = Accumulation(11, "2024-2025", 4m, "acumulacion-sin-doc");

        var result = await Write([candidate]);

        Assert.True(result.Ejecutada);
        Assert.Equal(1, result.ConveniosInsertados);
        var convention = await _db.ConveniosAcumulacion.SingleAsync();
        Assert.True(convention.EsHistorico);
        Assert.False(convention.DocumentoFirmado);
        Assert.False(convention.DocumentoSubidoBuk);
        Assert.Null(convention.FechaDocumento);
        Assert.Equal(EstadoContableHistorico.SinImpacto, convention.EstadoContable);
        Assert.Empty(await _db.VacationMovements.ToListAsync());
    }

    [Fact]
    public async Task Rechaza_identidad_laboral_ambigua()
    {
        var candidate = Purchase(11, "2025-2026", 15m, "vinculo-invalido",
            vinculo: "BUK:11:1999-01-01");

        var result = await Write([candidate]);

        Assert.False(result.Ejecutada);
        Assert.Contains(result.Errores, error => error.Contains("vínculo"));
        Assert.Empty(await _db.AcuerdosCompra.ToListAsync());
    }

    [Fact]
    public async Task Compras_del_mismo_periodo_no_reutilizan_el_mismo_reconocimiento()
    {
        var first = Purchase(11, "2025-2026", 10m, "reuso-1");
        var second = Purchase(11, "2025-2026", 10m, "reuso-2");

        var result = await Write([first, second]);

        Assert.False(result.Ejecutada);
        Assert.Contains(result.Errores, error => error.Contains("reconocimiento disponible"));
        Assert.Empty(await _db.AcuerdosCompra.ToListAsync());
    }

    [Fact]
    public async Task Compra_reconocida_solo_en_ledger_admite_movimiento_nulo()
    {
        var candidate = Purchase(11, "2025-2026", 15m, "ledger-only", movementId: null);

        var result = await Write([candidate]);

        Assert.True(result.Ejecutada);
        Assert.Null((await _db.AcuerdosCompra.SingleAsync()).MovementId);
    }

    [Fact]
    public async Task Fallo_durante_incorporacion_revierte_toda_la_transaccion()
    {
        _db.LedgerFinales.Add(Ledger(12, "2024-2025", compensated: 15m, pending: 0m));
        await _db.SaveChangesAsync();
        await _db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER trg_fail_hist BEFORE INSERT ON Acuerdos_Compra " +
            "WHEN NEW.EmployeeID = 12 BEGIN SELECT RAISE(ABORT, 'forced'); END;");

        var result = await Write(
        [
            Purchase(11, "2025-2026", 15m, "transaccion-11"),
            Purchase(12, "2024-2025", 15m, "transaccion-12", vinculo: "BUK:12:2020-01-01")
        ]);

        Assert.False(result.Ejecutada);
        Assert.Contains("revertida", result.Mensaje, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await _db.AcuerdosCompra.ToListAsync());
        Assert.Empty(await _db.HistoricalIncorporationAudits.ToListAsync());
    }

    [Fact]
    public async Task Acuerdos_nuevos_conservan_sus_reglas_actuales()
    {
        var service = new RemuneracionesService(
            new TestDbContextFactory(_options), new AllowAllWriteGuard(), new FixedClock(Now));

        var result = await service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 12, "2025-2026", 10m, null, new DateOnly(2026, 12, 1), false, true, "Aprobado"));

        Assert.True(result.Succeeded);
        var agreement = await _db.AcuerdosCompra.SingleAsync();
        Assert.False(agreement.EsHistorico);
        Assert.NotNull(agreement.FechaDocumento);
        Assert.True(await _db.VacationMovements.AnyAsync(movement =>
            movement.ReferenceType == "Compra" && movement.ReferenceId == agreement.Id));
    }

    [Fact]
    public async Task Saldos_movimientos_y_derechos_permanecen_intactos()
    {
        var ledgerBefore = await _db.LedgerFinales.AsNoTracking()
            .OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.PendingBalance, row.CompensatedDays, row.EarnedDays })
            .ToListAsync();
        var movementsBefore = await _db.VacationMovements.CountAsync();

        var result = await Write(
        [
            Purchase(11, "2025-2026", 15m, "saldos"),
            Accumulation(11, "2024-2025", 4m, "saldos-acum")
        ]);

        Assert.True(result.Ejecutada);
        var ledgerAfter = await _db.LedgerFinales.AsNoTracking()
            .OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.PendingBalance, row.CompensatedDays, row.EarnedDays })
            .ToListAsync();
        Assert.Equal(ledgerBefore, ledgerAfter);
        Assert.Equal(movementsBefore, await _db.VacationMovements.CountAsync());
    }

    [Fact]
    public async Task Sincronizacion_posterior_no_altera_el_impacto_historico()
    {
        await Write([Purchase(11, "2025-2026", 15m, "sync-protegido")]);
        var historical = await _db.AcuerdosCompra.SingleAsync();
        var service = new RemuneracionesService(
            new TestDbContextFactory(_options), new AllowAllWriteGuard(), new FixedClock(Now));

        // Un acuerdo nuevo dispara la sincronización del período; el histórico no debe procesarse.
        var result = await service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 12, "2025-2026", 5m, null, new DateOnly(2026, 12, 1), false, false, "Aprobado"));

        Assert.True(result.Succeeded);
        await _db.Entry(historical).ReloadAsync();
        Assert.True(historical.EsHistorico);
        Assert.Equal(EstadoContableHistorico.YaContabilizado, historical.EstadoContable);
        Assert.False(await _db.VacationMovements.AnyAsync(movement =>
            movement.ReferenceType == "Compra" && movement.ReferenceId == historical.Id));
    }

    [Fact]
    public async Task El_inventario_conserva_la_trazabilidad_del_origen()
    {
        var candidate = Purchase(11, "2025-2026", 15m, "trazabilidad");

        var result = await Write([candidate]);

        Assert.True(result.Ejecutada);
        var agreement = await _db.AcuerdosCompra.SingleAsync();
        Assert.Equal(candidate.SourceRecordKey, agreement.SourceRecordKey);
        Assert.Equal("BUK:11:2020-01-01", agreement.VinculoLaboralId);
        Assert.Equal("2025-2026", agreement.EarningPeriodId);
        var audit = await _db.HistoricalIncorporationAudits.SingleAsync();
        Assert.Equal(candidate.SourceRecordKey, audit.SourceRecordKey);
        Assert.Equal(HistoricalIncorporationAction.Incorporar, audit.Action);
        Assert.Equal("auditor", audit.Actor);
    }

    [Fact]
    public async Task Incorporaciones_concurrentes_no_reutilizan_el_mismo_reconocimiento()
    {
        var dataSource = $"file:ibr-historico-{Guid.NewGuid():N}?mode=memory&cache=shared";
        var anchor = new SqliteConnection($"Data Source={dataSource}");
        await anchor.OpenAsync();
        RegisterFunctions(anchor);
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(anchor).Options;
            await using (var seed = new IbrDbContext(options))
            {
                await seed.Database.EnsureCreatedAsync();
                seed.Companies.Add(new Company { CompanyId = 1, Name = "IBR", IsActive = true });
                seed.Employees.Add(new Employee
                {
                    EmployeeId = 11, CompanyId = 1, FullName = "Ana Concurrente", Email = "ana@test",
                    DocumentType = "DNI", DocumentNumber = "12345678", HireDate = new DateOnly(2020, 1, 1)
                });
                seed.LedgerFinales.Add(Ledger(11, "2025-2026", compensated: 15m, pending: 30m));
                await seed.SaveChangesAsync();
            }

            async Task<ConciliacionHistoricaIncorporacionResultDto> Run(
                ConciliacionHistoricaRegistroDto candidate)
            {
                var connection = new SqliteConnection($"Data Source={dataSource}");
                await connection.OpenAsync();
                RegisterFunctions(connection);
                try
                {
                    var connectionOptions = new DbContextOptionsBuilder<IbrDbContext>()
                        .UseSqlite(connection).Options;
                    await using var db = new IbrDbContext(connectionOptions);
                    return await VacationHistoricalIncorporationWriter.WriteAsync(
                        db, [candidate], "auditor", "concurrencia", CreatedAt);
                }
                finally
                {
                    await connection.DisposeAsync();
                }
            }

            var first = Purchase(11, "2025-2026", 15m, "concurrente-a");
            var second = Purchase(11, "2025-2026", 15m, "concurrente-b");
            var results = await Task.WhenAll(Run(first), Run(second));

            Assert.Equal(1, results.Count(result => result.Ejecutada));
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.AcuerdosCompra.CountAsync());
        }
        finally
        {
            await anchor.DisposeAsync();
            SqliteConnection.ClearAllPools();
        }
    }

    private async Task<ConciliacionHistoricaIncorporacionResultDto> Write(
        IReadOnlyList<ConciliacionHistoricaRegistroDto> candidates) =>
        await VacationHistoricalIncorporationWriter.WriteAsync(
            _db, candidates, "auditor", "prueba", CreatedAt);

    private static ConciliacionHistoricaRegistroDto Purchase(
        int employeeId,
        string period,
        decimal days,
        string key,
        int? movementId = null,
        string? vinculo = "BUK:11:2020-01-01",
        decimal ledgerDays = -1m) =>
        Candidate(ConciliacionHistoricaTipo.Compra, employeeId, period, days, key, movementId, vinculo,
            ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento,
            ledgerDays < 0 ? days : ledgerDays);

    private static ConciliacionHistoricaRegistroDto Accumulation(
        int employeeId,
        string period,
        decimal days,
        string key,
        string? vinculo = "BUK:11:2020-01-01") =>
        Candidate(ConciliacionHistoricaTipo.Acumulacion, employeeId, period, days, key, null, vinculo,
            ConciliacionHistoricaClasificacion.ProteccionPendienteAcreditar, 0m);

    private static ConciliacionHistoricaRegistroDto Candidate(
        string tipo,
        int employeeId,
        string period,
        decimal days,
        string key,
        int? movementId,
        string? vinculo,
        string classification,
        decimal ledgerDays)
    {
        var start = new DateOnly(2025, 1, 5);
        var sourceRecordKey = $"{tipo}|{employeeId}|{period}|{key}";
        return new ConciliacionHistoricaRegistroDto(
            Id: $"{tipo}:prueba:{key}",
            Tipo: tipo,
            EmployeeId: employeeId,
            Documento: employeeId == 11 ? "12345678" : "87654321",
            Colaborador: "Colaborador",
            EstadoLaboral: "activo",
            VinculoLaboralId: vinculo,
            Periodo: period,
            CategoriaOriginal: tipo == ConciliacionHistoricaTipo.Compra ? "COMPRA" : "ACUMULACIÓN",
            CategoriaNormalizada: tipo,
            Dias: days,
            Archivo: "prueba.xlsx",
            Hoja: "Hoja1",
            Fila: 2,
            FechaInicio: start,
            FechaFin: start.AddDays((int)days - 1),
            FechaDocumento: null,
            DocumentoLegal: null,
            MovimientoContableId: movementId,
            DiasReconocidosLedger: ledgerDays,
            EvidenciaBuk: null,
            NivelConfianza: "Media",
            Clasificacion: classification,
            TablaDestino: tipo == ConciliacionHistoricaTipo.Compra
                ? ConciliacionHistoricaDestino.AcuerdosCompra
                : ConciliacionHistoricaDestino.ConveniosAcumulacion,
            AccionPropuesta: ConciliacionHistoricaAccion.VincularDocumento,
            ImpactoContable: 0m,
            SaldoActual: null,
            SaldoProyectado: null,
            Motivo: "Prueba",
            EvidenciaPendiente: null,
            CoincideCon: null,
            DuplicadoDe: null,
            SourceRecordKey: sourceRecordKey);
    }

    private static void RegisterFunctions(SqliteConnection connection)
    {
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
    }

    private static VacationLedgerFinal Ledger(
        int employeeId, string period, decimal compensated, decimal pending) =>
        new()
        {
            EmployeeId = employeeId,
            Period = period,
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            CompensatedDays = compensated,
            PendingBalance = pending,
            VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
            EarningPeriodId = period,
            IsCurrent = true,
            CalculatedAt = CreatedAt
        };
}

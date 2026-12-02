using Ibr.Application.Buk;
using Ibr.Application.Ceses;
using Ibr.Application.External.Ceses;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Ceses;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class CesesFase3Tests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);
    private const string Documento = "12345678";

    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private TestDbContextFactory _factory = null!;
    private FixedClock _clock = null!;
    private FakeZohoKardexReader _zoho = null!;
    private ZohoKardexSyncService _kardexSync = null!;
    private ZohoTrasladoSyncService _trasladoSync = null!;
    private ActivoVerificacionService _verificacion = null!;
    private LiberacionService _liberacion = null!;
    private CesadoService _cesados = null!;
    private CesesDiagnosticoService _diagnostico = null!;
    private FakeBukEmployeeIndividualService _buk = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using (var seed = new IbrDbContext(_options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
            seed.Employees.Add(new Employee
            {
                EmployeeId = 100,
                CompanyId = 2,
                DocumentType = "dni",
                DocumentNumber = Documento,
                FullName = "Cesado de Prueba",
                Email = "cesado@example.test",
                HireDate = new DateOnly(2024, 1, 1),
                FechaCese = new DateOnly(2025, 1, 1),
                Status = "inactivo"
            });
            seed.Employees.Add(new Employee
            {
                EmployeeId = 101,
                CompanyId = 2,
                DocumentType = "dni",
                DocumentNumber = "87654321",
                FullName = "Activo de Prueba",
                Email = "activo@example.test",
                HireDate = new DateOnly(2025, 1, 1),
                Status = "activo"
            });
            await seed.SaveChangesAsync();
        }

        _factory = new TestDbContextFactory(_options);
        _clock = new FixedClock(Now);
        _zoho = new FakeZohoKardexReader();
        _kardexSync = new ZohoKardexSyncService(_factory, _zoho, _clock, null, NullLogger<ZohoKardexSyncService>.Instance);
        _trasladoSync = new ZohoTrasladoSyncService(_factory, _zoho, _clock, null, NullLogger<ZohoTrasladoSyncService>.Instance);
        _verificacion = new ActivoVerificacionService(_factory, _kardexSync, _trasladoSync, _clock, null);
        _liberacion = new LiberacionService(_factory);
        _cesados = new CesadoService(_factory, _liberacion, _clock, null);
        _buk = new FakeBukEmployeeIndividualService();
        _diagnostico = new CesesDiagnosticoService(_factory, _buk, _zoho, _clock);
    }

    public async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Empleado_activo_sin_cese_no_permite_expediente()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _cesados.CreateAsync(new CrearCesadoRequest
            {
                EmployeeID = 101,
                FechaIngreso = new DateOnly(2025, 1, 1),
                Actor = "tester"
            }));

        Assert.Contains("continúa activo", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Crea_expediente_historico_y_evita_duplicado()
    {
        var first = await CrearExpedienteAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _cesados.CreateAsync(new CrearCesadoRequest
            {
                EmployeeID = 100,
                FechaIngreso = new DateOnly(2024, 1, 1),
                FechaCese = new DateOnly(2025, 1, 1),
                Actor = "tester"
            }));
        Assert.Contains("Ya existe", exception.Message);

        Assert.Equal(CesadoProcesoEstado.Abierto, first.EstadoGeneral);
        Assert.NotNull(first.ExpedienteClave);
        Assert.NotNull(first.VinculoLaboralId);
    }

    [Fact]
    public async Task Reingreso_permite_dos_expedientes_del_mismo_empleado()
    {
        var first = await CrearExpedienteAsync();
        var second = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2025, 2, 1),
            FechaCese = new DateOnly(2026, 1, 1),
            Actor = "tester"
        });

        Assert.NotEqual(first.CesadoProcesoID, second.CesadoProcesoID);
        Assert.NotEqual(first.ExpedienteClave, second.ExpedienteClave);
    }

    [Fact]
    public async Task Kardex_inexistente_sin_solicitudes_confirma_ausencia_de_activos()
    {
        var cesado = await CrearExpedienteAsync();

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, result.EstadoVerificacion);
        Assert.False(result.TieneActivoVerificado);
        Assert.Contains(result.Observaciones, item => item.Contains("No requiere devolución", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Kardex_vacio_sin_solicitudes_confirma_ausencia_de_activos()
    {
        _zoho.Kardex.Add(new ZohoKardexDto
        {
            ZohoRecordId = "K1",
            DocumentNumber = Documento,
            EstatusGeneralTrabajador = "INACTIVO",
            Detalles = []
        });
        var cesado = await CrearExpedienteAsync();

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, result.EstadoVerificacion);
        Assert.Equal(0, result.ActivosTotal);
        Assert.False(result.TieneActivoVerificado);
    }

    [Fact]
    public async Task Solo_registros_historicos_resueltos_no_bloquean_la_liquidacion()
    {
        _zoho.Kardex.Add(new ZohoKardexDto
        {
            ZohoRecordId = "HK1",
            DocumentNumber = Documento,
            EstatusGeneralTrabajador = "INACTIVO",
            Detalles =
            [
                new ZohoKardexDetalleDto
                {
                    ZohoDetalleRecordId = "HD1",
                    TipoActivo = "LAPTOP",
                    IdentificadorActivo = "AF-OLD",
                    EstatusActivo = ZohoKardexEstado.Desasignado,
                    FechaAsignacion = new DateOnly(2020, 1, 1),
                    FechaDesasignacion = new DateOnly(2021, 1, 1)
                }
            ]
        });
        var cesado = await CrearExpedienteAsync();

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, result.EstadoVerificacion);
        Assert.Equal(0, result.ActivosTotal);
        Assert.Contains(result.Observaciones, item => item.Contains("periodos anteriores", StringComparison.OrdinalIgnoreCase));

        var liberacion = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);
        Assert.True(liberacion.NoRequiereLiberacionPorActivos);
        Assert.False(liberacion.PuedeProponerLiberacion);
    }

    [Fact]
    public async Task Equipo_antiguo_todavia_asignado_requiere_revision()
    {
        _zoho.Kardex.Add(new ZohoKardexDto
        {
            ZohoRecordId = "AK1",
            DocumentNumber = Documento,
            EstatusGeneralTrabajador = "INACTIVO",
            Detalles =
            [
                new ZohoKardexDetalleDto
                {
                    ZohoDetalleRecordId = "AD1",
                    TipoActivo = "LAPTOP",
                    IdentificadorActivo = "AF-ANTIGUO",
                    EstatusActivo = ZohoKardexEstado.Asignado,
                    FechaAsignacion = new DateOnly(2020, 1, 1)
                }
            ]
        });
        var cesado = await CrearExpedienteAsync();

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.ConActivos, result.EstadoVerificacion);
        Assert.Equal(1, result.ActivosPendientes);
        Assert.Contains(result.Observaciones, item => item.Contains("Tiene equipos pendientes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Declaracion_con_activos_no_prevalece_sobre_zoho_sin_registros()
    {
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            TieneActivoEmpresa = true,
            Actor = "tester"
        });

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, result.EstadoVerificacion);
        Assert.False(result.TieneActivoVerificado);

        var detail = await _cesados.GetAsync(cesado.CesadoProcesoID);
        Assert.True(detail!.TieneActivoEmpresa);
        Assert.False(detail.TieneActivoVerificado);
    }

    [Fact]
    public async Task Error_de_consulta_no_confirma_ausencia_ni_inventa_fecha()
    {
        var cesado = await CrearExpedienteAsync();
        _zoho.Throw = true;

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.SinVerificar, result.EstadoVerificacion);
        Assert.False(result.TieneActivoVerificado);

        var detail = await _cesados.GetAsync(cesado.CesadoProcesoID);
        Assert.Equal(CesadoProcesoEstado.SinVerificar, detail!.EstadoVerificacionActivos);
        Assert.Null(detail.FechaVerificacionActivos);
    }

    [Fact]
    public async Task Solicitudes_resueltas_sin_kardex_confirman_ausencia()
    {
        var cesado = await CrearExpedienteAsync();
        await AgregarSolicitudAsync(cesado.CesadoProcesoID, SolicitudEstadoCatalogo.CargoRegistrado, "SOLICITUD DE DESASIGNACION");

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, result.EstadoVerificacion);
        Assert.Equal(0, result.ActivosTotal);

        var liberacion = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);
        Assert.True(liberacion.NoRequiereLiberacionPorActivos);
    }

    [Fact]
    public async Task Solicitud_abierta_sin_kardex_requiere_seguimiento()
    {
        var cesado = await CrearExpedienteAsync();
        await AgregarSolicitudAsync(cesado.CesadoProcesoID, SolicitudEstadoCatalogo.Pendiente, "SOLICITUD DE DESASIGNACION");

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.EnDevolucion, result.EstadoVerificacion);

        var liberacion = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);
        Assert.False(liberacion.NoRequiereLiberacionPorActivos);
        Assert.False(liberacion.PuedeProponerLiberacion);
    }

    [Fact]
    public async Task Expediente_sin_activos_no_es_pendiente_de_liberacion_ni_de_verificacion()
    {
        var cesado = await CrearExpedienteAsync();
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        var liberacion = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);
        Assert.True(liberacion.NoRequiereLiberacionPorActivos);

        var page = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            PageSize = 20
        });
        Assert.Equal(0, page.Indicadores.PendientesVerificacion);
        Assert.Equal(0, page.Indicadores.ConActivosPendientes);
        Assert.Equal(0, page.Indicadores.PendientesLiberacion);

        var detail = await _cesados.GetAsync(cesado.CesadoProcesoID);
        var publicDto = CeseSeguimientoPublicoMapper.Map(detail!, liberacion);
        Assert.Equal(CeseSeguimientoPublicoCatalogo.SinActivos, publicDto.EstadoActual);
        Assert.Equal("No requiere liberación por activos", publicDto.Liquidacion.EstadoLiberacion);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _cesados.ConfirmarLiberacionAsync(cesado.CesadoProcesoID, new ConfirmarLiberacionRequest
            {
                FechaConfirmacion = new DateOnly(2026, 11, 30),
                Actor = "admin"
            }));
    }

    [Fact]
    public async Task Kardex_con_asignado_es_con_activos()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Asignado));
        var cesado = await CrearExpedienteAsync();

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.ConActivos, result.EstadoVerificacion);
        Assert.Equal(1, result.ActivosPendientes);
        Assert.True(result.TieneActivoVerificado);
    }

    [Fact]
    public async Task Kardex_con_desasignado_es_sin_activos_confirmados()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await CrearExpedienteAsync();

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, result.EstadoVerificacion);
        Assert.Equal(1, result.ActivosDesasignados);
    }

    [Fact]
    public async Task Verificacion_sin_cambios_no_duplica_eventos_operativos()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await CrearExpedienteAsync();

        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(1, await db.CesadoProcesoHistoriales.CountAsync(item =>
            item.CesadoProcesoID == cesado.CesadoProcesoID
            && item.TipoEvento == TipoEventoCatalogo.VerificacionActivos));
        Assert.NotNull((await db.CesadoProcesos.AsNoTracking()
            .SingleAsync(item => item.CesadoProcesoID == cesado.CesadoProcesoID)).FechaVerificacionActivos);
    }

    [Fact]
    public async Task Kardex_con_desasignado_temporal_es_discrepancia()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.DesasignadoTemporal));
        var cesado = await CrearExpedienteAsync();

        var result = await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        Assert.Equal(CesadoProcesoEstado.Discrepancia, result.EstadoVerificacion);
    }

    [Fact]
    public async Task Kardex_sync_es_idempotente_y_solo_registra_cambios_reales()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var first = await _kardexSync.SyncByDocumentAsync(Documento);
        var second = await _kardexSync.SyncByDocumentAsync(Documento);

        Assert.True(first.Exito);
        Assert.True(second.Exito);
        Assert.Equal(0, second.Insertados);
        Assert.Equal(1, second.Omitidos);

        await using var db = new IbrDbContext(_options);
        Assert.Equal(1, await db.ZohoKardexes.CountAsync());
        Assert.Equal(1, await db.ZohoKardexDetalles.CountAsync());
        var history = await db.ZohoKardexHistoriales.CountAsync();
        Assert.Equal(1, history);
    }

    [Fact]
    public async Task Reasignacion_posterior_genera_nuevo_evento_y_no_se_suprime()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        await _kardexSync.SyncByDocumentAsync(Documento);

        _zoho.Kardex[0] = Kardex("K1", ZohoKardexEstado.Asignado, modified: Now.UtcDateTime.AddDays(1));
        await _kardexSync.SyncByDocumentAsync(Documento);

        await using var db = new IbrDbContext(_options);
        var detail = await db.ZohoKardexDetalles.SingleAsync();
        Assert.Equal(ZohoKardexEstado.Asignado, detail.EstatusActivo);
        Assert.True(await db.ZohoKardexHistoriales.CountAsync() >= 2);
    }

    [Fact]
    public async Task Error_de_zoho_no_borra_evidencia_previa()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        await _kardexSync.SyncByDocumentAsync(Documento);

        _zoho.Throw = true;
        var result = await _kardexSync.SyncByDocumentAsync(Documento);

        Assert.False(result.Exito);
        await using var db = new IbrDbContext(_options);
        Assert.Equal(1, await db.ZohoKardexes.CountAsync());
    }

    [Fact]
    public async Task Liberacion_no_se_propone_con_activos_pendientes()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Asignado));
        var cesado = await CrearExpedienteAsync();
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        var result = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);

        Assert.False(result.PuedeProponerLiberacion);
        Assert.True(result.ActivosPendientes > 0);
    }

    [Fact]
    public async Task Liberacion_se_propone_sin_activos_confirmados()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await CrearExpedienteAsync();
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        var result = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);

        Assert.True(result.PuedeProponerLiberacion);
        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, result.EstadoPropuesto);
    }

    [Fact]
    public async Task Liberacion_no_se_propone_con_solicitud_relevante_abierta()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await CrearExpedienteAsync();
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);
        await AgregarSolicitudAsync(cesado.CesadoProcesoID, "PENDIENTE", "SOLICITUD DE DESASIGNACION POR CESE");

        var result = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);

        Assert.False(result.PuedeProponerLiberacion);
        Assert.Contains(result.Pendientes, item => item.Contains("PENDIENTE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Sin_contabilizar_no_bloquea_la_liberacion()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await CrearExpedienteAsync();
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);
        await AgregarSolicitudAsync(cesado.CesadoProcesoID, SolicitudEstadoCatalogo.SinContabilizar, "SOLICITUD DE DESASIGNACION");

        var result = await _liberacion.EvaluateAsync(cesado.CesadoProcesoID);

        Assert.True(result.PuedeProponerLiberacion);
    }

    [Fact]
    public async Task Asociacion_inequivoca_por_fecha_marca_cesado()
    {
        var cesado = await CrearExpedienteAsync();
        _zoho.Solicitudes.Add(new TrasladoZohoDto
        {
            ZohoRecordId = "S1",
            DocumentNumber = Documento,
            EstadoGeneral = SolicitudEstadoCatalogo.Pendiente,
            FechaHoraSolicitud = new DateTime(2024, 12, 15, 10, 0, 0, DateTimeKind.Utc),
            FechaCese = new DateOnly(2025, 1, 1),
            DetalleSolicitud = "SOLICITUD DE DESASIGNACION POR CESE",
            TipoSolicitud = "DESASIGNACION"
        });

        await _trasladoSync.SyncByDocumentAsync(Documento);

        await using var db = new IbrDbContext(_options);
        var solicitud = await db.TrasladosActivos.SingleAsync();
        Assert.Equal(cesado.CesadoProcesoID, solicitud.CesadoID);
    }

    [Fact]
    public async Task Asociacion_ambigua_deja_cesado_null()
    {
        await CrearExpedienteAsync();
        await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2025, 2, 1),
            FechaCese = new DateOnly(2026, 1, 1),
            Actor = "tester"
        });
        _zoho.Solicitudes.Add(new TrasladoZohoDto
        {
            ZohoRecordId = "S1",
            DocumentNumber = Documento,
            EstadoGeneral = SolicitudEstadoCatalogo.Pendiente,
            FechaHoraSolicitud = new DateTime(2025, 2, 15, 10, 0, 0, DateTimeKind.Utc),
            FechaCese = null,
            DetalleSolicitud = "SOLICITUD DE DESASIGNACION"
        });

        await _trasladoSync.SyncByDocumentAsync(Documento);

        await using var db = new IbrDbContext(_options);
        var solicitud = await db.TrasladosActivos.SingleAsync();
        Assert.Null(solicitud.CesadoID);
    }

    [Fact]
    public async Task Auditoria_registra_creacion_y_verificacion()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await CrearExpedienteAsync();
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        await using var db = new IbrDbContext(_options);
        var eventos = await db.CesadoProcesoHistoriales
            .Where(item => item.CesadoProcesoID == cesado.CesadoProcesoID)
            .Select(item => item.TipoEvento)
            .ToListAsync();

        Assert.Contains(TipoEventoCatalogo.Creacion, eventos);
        Assert.Contains(TipoEventoCatalogo.VerificacionActivos, eventos);
    }

    [Fact]
    public async Task Diagnostico_de_expediente_es_solo_lectura_y_no_persiste()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Asignado));
        _zoho.Solicitudes.Add(new TrasladoZohoDto
        {
            ZohoRecordId = "S1",
            DocumentNumber = Documento,
            EstadoGeneral = SolicitudEstadoCatalogo.Pendiente,
            FechaHoraSolicitud = new DateTime(2024, 12, 15, 10, 0, 0, DateTimeKind.Utc),
            DetalleSolicitud = "SOLICITUD DE DESASIGNACION POR CESE",
            TipoSolicitud = "DESASIGNACION"
        });
        _buk.Links.Add(new BukVinculoDto
        {
            EmployeeID = 100,
            CompanyID = 2,
            Documento = Documento,
            Nombre = "Cesado de Prueba",
            Status = "inactivo",
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            Cesado = true,
            ExisteLocalmente = true
        });
        var cesado = await CrearExpedienteAsync();

        int expedientes;
        int activos;
        int historial;
        int kardex;
        int kardexHistorial;
        int solicitudes;
        int solicitudHistorial;
        int logs;
        await using (var db = new IbrDbContext(_options))
        {
            expedientes = await db.CesadoProcesos.CountAsync();
            activos = await db.CesadoProcesoActivos.CountAsync();
            historial = await db.CesadoProcesoHistoriales.CountAsync();
            kardex = await db.ZohoKardexes.CountAsync();
            kardexHistorial = await db.ZohoKardexHistoriales.CountAsync();
            solicitudes = await db.TrasladosActivos.CountAsync();
            solicitudHistorial = await db.TrasladoActivosHistoriales.CountAsync();
            logs = await db.ZohoSyncLogs.CountAsync();
        }

        var result = await _diagnostico.DiagnoseExpedienteAsync(cesado.CesadoProcesoID, 1);

        await using (var db = new IbrDbContext(_options))
        {
            Assert.Equal(expedientes, await db.CesadoProcesos.CountAsync());
            Assert.Equal(activos, await db.CesadoProcesoActivos.CountAsync());
            Assert.Equal(historial, await db.CesadoProcesoHistoriales.CountAsync());
            Assert.Equal(kardex, await db.ZohoKardexes.CountAsync());
            Assert.Equal(kardexHistorial, await db.ZohoKardexHistoriales.CountAsync());
            Assert.Equal(solicitudes, await db.TrasladosActivos.CountAsync());
            Assert.Equal(solicitudHistorial, await db.TrasladoActivosHistoriales.CountAsync());
            Assert.Equal(logs, await db.ZohoSyncLogs.CountAsync());
        }

        var item = Assert.Single(result.Expedientes);
        Assert.True(result.SoloLectura);
        Assert.Equal(CesadoProcesoEstado.EnDevolucion, item.Verificacion!.EstadoVerificacion);
        Assert.NotNull(item.Liberacion);
        Assert.Single(item.Equipos);
        Assert.Contains(item.Equipos, equipo => equipo.Incluido);
    }

    [Fact]
    public async Task Diagnostico_por_documento_reporta_ambiguedad_por_reingreso()
    {
        await CrearExpedienteAsync();
        await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2025, 2, 1),
            FechaCese = new DateOnly(2026, 1, 1),
            Actor = "tester"
        });
        _buk.Links.Add(new BukVinculoDto
        {
            EmployeeID = 100,
            CompanyID = 2,
            Documento = Documento,
            Status = "inactivo",
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            Cesado = true
        });
        _buk.Links.Add(new BukVinculoDto
        {
            EmployeeID = 100,
            CompanyID = 2,
            Documento = Documento,
            Status = "inactivo",
            FechaIngreso = new DateOnly(2025, 2, 1),
            FechaCese = new DateOnly(2026, 1, 1),
            Cesado = true
        });

        var result = await _diagnostico.DiagnoseDocumentoAsync(Documento, 1);

        Assert.Equal(2, result.Expedientes.Count);
        Assert.Contains(result.AsociacionesAmbiguas, item => item.Contains("reingreso", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.AsociacionesAmbiguas, item => item.Contains("vínculos", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Diagnostico_no_confunde_error_de_zoho_con_ausencia()
    {
        var cesado = await CrearExpedienteAsync();
        _zoho.Throw = true;

        var result = await _diagnostico.DiagnoseExpedienteAsync(cesado.CesadoProcesoID, 1);

        var item = Assert.Single(result.Expedientes);
        Assert.Contains(result.Errores, error => error.Contains("Kardex", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(CesadoProcesoEstado.SinActivosConfirmados, item.Verificacion!.EstadoVerificacion);
        Assert.False(item.Verificacion.TieneActivoVerificado);
    }

    [Fact]
    public async Task Solicitudes_sync_es_idempotente_y_no_duplica_eventos()
    {
        _zoho.Solicitudes.Add(new TrasladoZohoDto
        {
            ZohoRecordId = "S1",
            DocumentNumber = Documento,
            EstadoGeneral = SolicitudEstadoCatalogo.Pendiente,
            FechaHoraSolicitud = new DateTime(2024, 12, 15, 10, 0, 0, DateTimeKind.Utc),
            DetalleSolicitud = "SOLICITUD DE DESASIGNACION POR CESE",
            TipoSolicitud = "DESASIGNACION"
        });
        await CrearExpedienteAsync();

        var first = await _trasladoSync.SyncByDocumentAsync(Documento);
        var second = await _trasladoSync.SyncByDocumentAsync(Documento);

        Assert.True(first.Exito);
        Assert.True(second.Exito);
        Assert.Equal(0, second.Insertados);
        Assert.Equal(1, second.Omitidos);
        await using var db = new IbrDbContext(_options);
        Assert.Equal(1, await db.TrasladosActivos.CountAsync());
        Assert.Equal(1, await db.TrasladoActivosHistoriales.CountAsync());
    }
    [Fact]
    public async Task Diagnostico_marca_discrepancia_cuando_excel_declara_activos_y_zoho_desasigna()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            TieneActivoEmpresa = true,
            Actor = "tester"
        });

        var result = await _diagnostico.DiagnoseExpedienteAsync(cesado.CesadoProcesoID, 1);

        var item = Assert.Single(result.Expedientes);
        Assert.Contains(item.Discrepancias, discrepancy => discrepancy.Contains("declaró activos", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, item.Verificacion!.EstadoVerificacion);
    }

    [Fact]
    public async Task Diagnostico_marca_discrepancia_cuando_excel_declara_sin_activos_y_zoho_asigna()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Asignado));
        var cesado = await CrearExpedienteAsync();

        var result = await _diagnostico.DiagnoseExpedienteAsync(cesado.CesadoProcesoID, 1);

        var item = Assert.Single(result.Expedientes);
        Assert.Contains(item.Discrepancias, discrepancy => discrepancy.Contains("declaró sin activos", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CesadoProcesoEstado.ConActivos, item.Verificacion!.EstadoVerificacion);
    }

    [Fact]
    public async Task Diagnostico_expone_multiples_equipos_y_solicitudes()
    {
        _zoho.Kardex.Add(new ZohoKardexDto
        {
            ZohoRecordId = "K1",
            DocumentNumber = Documento,
            EstatusGeneralTrabajador = "INACTIVO",
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            Detalles =
            [
                new ZohoKardexDetalleDto
                {
                    ZohoDetalleRecordId = "D1",
                    TipoActivo = "LAPTOP",
                    IdentificadorActivo = "AF-ET0001",
                    EstatusActivo = ZohoKardexEstado.Asignado,
                    FechaAsignacion = new DateOnly(2024, 1, 5)
                },
                new ZohoKardexDetalleDto
                {
                    ZohoDetalleRecordId = "D2",
                    TipoActivo = "CELULAR",
                    IdentificadorActivo = "AF-ET0002",
                    EstatusActivo = ZohoKardexEstado.Desasignado,
                    FechaAsignacion = new DateOnly(2024, 1, 5),
                    FechaDesasignacion = new DateOnly(2025, 1, 5)
                }
            ]
        });
        _zoho.Solicitudes.Add(new TrasladoZohoDto
        {
            ZohoRecordId = "S1",
            DocumentNumber = Documento,
            EstadoGeneral = SolicitudEstadoCatalogo.Pendiente,
            FechaHoraSolicitud = new DateTime(2024, 12, 15, 10, 0, 0, DateTimeKind.Utc),
            DetalleSolicitud = "SOLICITUD DE DESASIGNACION POR CESE",
            TipoSolicitud = "DESASIGNACION"
        });
        _zoho.Solicitudes.Add(new TrasladoZohoDto
        {
            ZohoRecordId = "S2",
            DocumentNumber = Documento,
            EstadoGeneral = SolicitudEstadoCatalogo.CargoRegistrado,
            FechaHoraSolicitud = new DateTime(2024, 12, 20, 10, 0, 0, DateTimeKind.Utc),
            DetalleSolicitud = "ENTREGA DE EQUIPO",
            TipoSolicitud = "DESASIGNACION"
        });
        var cesado = await CrearExpedienteAsync();

        var result = await _diagnostico.DiagnoseExpedienteAsync(cesado.CesadoProcesoID, 1);

        var item = Assert.Single(result.Expedientes);
        Assert.Equal(2, item.Equipos.Count);
        Assert.Equal(1, item.Verificacion!.ActivosPendientes);
        Assert.Equal(2, item.SolicitudesRelevantes.Count);
        Assert.Contains(item.Liberacion!.Pendientes, pending => pending.Contains("S1", StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public async Task Busqueda_paginada_filtra_liquidacion_nullable_sin_convertirla_en_false()
    {
        var pendiente = await CrearExpedienteAsync();
        var conLiquidacion = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2025, 2, 1),
            FechaCese = new DateOnly(2026, 1, 1),
            Liquidacion = true,
            Actor = "tester"
        });
        var sinLiquidacion = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2026, 2, 1),
            FechaCese = new DateOnly(2027, 1, 1),
            Liquidacion = false,
            Actor = "tester"
        });

        var page = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            Page = 1,
            PageSize = 2,
            SortBy = "fechacese",
            SortDescending = true
        });
        Assert.Equal(3, page.Total);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(3, page.Indicadores.Total);

        var nullPage = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            Liquidacion = "pendiente",
            PageSize = 20
        });
        Assert.Equal(1, nullPage.Total);
        Assert.Equal(pendiente.CesadoProcesoID, Assert.Single(nullPage.Items).CesadoProcesoID);

        var noPage = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            Liquidacion = "no",
            PageSize = 20
        });
        Assert.Equal(sinLiquidacion.CesadoProcesoID, Assert.Single(noPage.Items).CesadoProcesoID);

        var siPage = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            Liquidacion = "si",
            PageSize = 20
        });
        Assert.Equal(conLiquidacion.CesadoProcesoID, Assert.Single(siPage.Items).CesadoProcesoID);

        var pendingLiberation = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            Liberacion = "pendiente",
            PageSize = 20
        });
        Assert.Equal(3, pendingLiberation.Total);
    }

    [Fact]
    public async Task Indicador_de_activos_pendientes_no_cuenta_la_declaracion_del_excel()
    {
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            TieneActivoEmpresa = true,
            Actor = "tester"
        });

        var declared = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            PageSize = 20
        });
        Assert.Equal(0, declared.Indicadores.ConActivosPendientes);
        Assert.Equal(1, declared.Indicadores.PendientesVerificacion);

        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Asignado));
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        var verified = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            PageSize = 20
        });
        Assert.Equal(1, verified.Indicadores.ConActivosPendientes);

        var filtered = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            ConActivosPendientes = true,
            PageSize = 20
        });
        Assert.Equal(cesado.CesadoProcesoID, Assert.Single(filtered.Items).CesadoProcesoID);
    }
    [Fact]
    public async Task Busqueda_local_por_nombre_y_documento_respeta_tipo()
    {
        var service = new BukEmployeeIndividualService(_factory, new FakeBukSyncService());
        var byName = await service.SearchLocalAsync("Cesado", null, null);
        Assert.Single(byName);
        Assert.Equal("12345678", byName[0].Documento);
        Assert.Equal("dni", byName[0].TipoDocumento);

        var byDocument = await service.SearchLocalAsync(null, "dni", "12345678");
        Assert.Single(byDocument);
        Assert.Equal(100, byDocument[0].EmployeeID);

        var wrongType = await service.SearchLocalAsync(null, "carnet_ext", "12345678");
        Assert.Empty(wrongType);
    }

    [Fact]
    public async Task Lista_solo_conexiones_buk_habilitadas()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.IntegrationConnections.Add(new IntegrationConnection
            {
                ConnectionId = 1,
                ConnectionName = "BukPeru",
                Provider = IntegrationProvider.Buk,
                BaseUrl = "https://example.test",
                SecretKey = "Integrations:Buk:Main:Token",
                IsEnabled = true
            });
            db.IntegrationConnections.Add(new IntegrationConnection
            {
                ConnectionId = 2,
                ConnectionName = "BukDeshabilitada",
                Provider = IntegrationProvider.Buk,
                BaseUrl = "https://example.test",
                SecretKey = "Integrations:Buk:Other:Token",
                IsEnabled = false
            });
            await db.SaveChangesAsync();
        }

        var service = new BukEmployeeIndividualService(_factory, new FakeBukSyncService());
        var connections = await service.ListBukConnectionsAsync();

        var only = Assert.Single(connections);
        Assert.Equal(1, only.ConnectionId);
        Assert.Equal("BukPeru", only.ConnectionName);
    }

    [Fact]
    public async Task Duplicado_historico_sin_clave_se_detecta_por_fechas_y_empresa()
    {
        await using (var db = new IbrDbContext(_options))
        {
            db.CesadoProcesos.Add(new CesadoProceso
            {
                EmployeeID = 100,
                CompanyID = 2,
                FechaIngreso = new DateOnly(2024, 1, 1),
                FechaCese = new DateOnly(2025, 1, 1),
                EstadoGeneral = CesadoProcesoEstado.Abierto,
                EstadoVerificacionBUK = CesadoProcesoEstado.SinVerificar,
                EstadoVerificacionActivos = CesadoProcesoEstado.SinVerificar,
                Origen = "Excel",
                SeguimientoActivo = true,
                CreadoEl = Now.UtcDateTime
            });
            await db.SaveChangesAsync();
        }

        var duplicate = await _cesados.CheckDuplicateAsync(
            100, new DateOnly(2024, 1, 1), new DateOnly(2025, 1, 1), 2);

        Assert.True(duplicate.ExisteExacto);
        Assert.NotNull(duplicate.CesadoProcesoID);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CrearExpedienteAsync());
        Assert.Contains("Ya existe", exception.Message);
    }
    [Fact]
    public async Task Creacion_desde_buk_revalida_actualiza_y_audita()
    {
        using var cts = new CancellationTokenSource();
        await using (var db = new IbrDbContext(_options))
        {
            db.IntegrationConnections.Add(new IntegrationConnection
            {
                ConnectionId = 1,
                ConnectionName = "BukPeru",
                Provider = IntegrationProvider.Buk,
                BaseUrl = "https://example.test",
                SecretKey = "Integrations:Buk:Main:Token",
                IsEnabled = true
            });
            await db.SaveChangesAsync();
        }

        var buk = new FakeBukEmployeeIndividualService();
        buk.Links.Add(new BukVinculoDto
        {
            EmployeeID = 100,
            CompanyID = 2,
            CompanyName = "IBR PERU S.A.",
            TipoDocumento = "dni",
            Documento = Documento,
            Nombre = "Cesado de Prueba",
            Status = "inactivo",
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            Cesado = true,
            Activo = false
        });
        buk.RefreshResult = new BukRefrescoResultDto
        {
            EmployeeID = 100,
            Encontrado = true,
            Actualizado = true,
            Status = "inactivo",
            FechaCese = new DateOnly(2025, 1, 1)
        };
        var service = new CesadoService(_factory, _liberacion, _clock, null, buk);

        var created = await service.CreateFromBukAsync(new CrearCesadoDesdeBukRequest
        {
            ConnectionId = 1,
            EmployeeID = 100,
            CompanyID = 2,
            TipoDocumento = "dni",
            Documento = Documento,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            MotivoCese = "terminacion_de_la_obra",
            Periodo = "ENERO",
            Liquidacion = null,
            TieneActivoEmpresa = true,
            Actor = "tester"
        }, cts.Token);

        Assert.True(created.CesadoProcesoID > 0);
        Assert.Null(created.Liquidacion);
        Assert.Contains(created.Historial, item => item.TipoEvento == TipoEventoCatalogo.Creacion);
        Assert.Contains(created.Historial, item => item.Usuario == "tester");
    }
    [Fact]
    public async Task Indicadores_de_activos_diferencian_devolucion_y_liberacion()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Asignado));
        var cesado = await CrearExpedienteAsync();
        await AgregarSolicitudAsync(cesado.CesadoProcesoID, "PENDIENTE", "SOLICITUD DE DESASIGNACION");
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);

        var page = await _cesados.SearchAsync(new CesadoExpedienteQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            PageSize = 20
        });

        Assert.Equal(1, page.Indicadores.EnDevolucion);
        Assert.Equal(1, page.Indicadores.ConActivosPendientes);
        Assert.Equal(0, page.Indicadores.PendientesLiberacion);
    }

    [Fact]
    public async Task Confirmacion_manual_de_ausencia_preserva_declaracion_y_audita()
    {
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            TieneActivoEmpresa = true,
            Actor = "tester"
        });

        var updated = await _cesados.ConfirmarAusenciaActivosAsync(cesado.CesadoProcesoID,
            new ConfirmarAusenciaActivosRequest { Motivo = "Revisión administrativa", Actor = "admin" });

        Assert.True(updated.TieneActivoEmpresa);
        Assert.True(updated.TieneActivoVerificado);
        Assert.Equal(CesadoProcesoEstado.SinActivosConfirmados, updated.EstadoVerificacionActivos);
        Assert.Contains(updated.Historial, item =>
            item.TipoEvento == TipoEventoCatalogo.VerificacionActivos
            && item.Origen == CesadoProcesoHistorialOrigen.Manual
            && item.Usuario == "admin"
            && !item.EsPublico);
    }
    [Fact]
    public async Task Liquidacion_y_pago_preservan_null_cero_y_auditan_cambios()
    {
        var cesado = await CrearExpedienteAsync();

        var withZero = await _cesados.ActualizarLiquidacionAsync(cesado.CesadoProcesoID, new ActualizarLiquidacionRequest
        {
            Liquidacion = null,
            NetoLbs = 0m,
            TieneDescuentoEquipo = true,
            ComentariosRemuneraciones = "Importe cero informado",
            RowVersion = cesado.RowVersion,
            Actor = "finance"
        });
        Assert.Null(withZero.Liquidacion);
        Assert.Equal(0m, withZero.NetoLbs);
        Assert.True(withZero.TieneDescuentoEquipo);

        var paid = await _cesados.RegistrarPagoAsync(cesado.CesadoProcesoID, new RegistrarPagoRequest
        {
            FechaPago = new DateOnly(2026, 11, 30),
            RowVersion = withZero.RowVersion,
            Actor = "finance"
        });
        Assert.Equal(new DateOnly(2026, 11, 30), paid.FechaPago);

        var future = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _cesados.RegistrarPagoAsync(cesado.CesadoProcesoID, new RegistrarPagoRequest
            {
                FechaPago = new DateOnly(2026, 12, 1),
                RowVersion = paid.RowVersion,
                Actor = "finance"
            }));
        Assert.Contains("futura", future.Message, StringComparison.OrdinalIgnoreCase);

        var corrected = await _cesados.CorregirPagoAsync(cesado.CesadoProcesoID, new CorregirPagoRequest
        {
            FechaPago = new DateOnly(2026, 11, 29),
            Motivo = "Ajuste de fecha informada por Finanzas",
            RowVersion = paid.RowVersion,
            Actor = "finance"
        });
        Assert.Equal(new DateOnly(2026, 11, 29), corrected.FechaPago);
        Assert.Contains(corrected.Historial, eventItem =>
            eventItem.TipoEvento == TipoEventoCatalogo.Actualizacion
            && eventItem.Campo == "FechaPago"
            && eventItem.Motivo!.Contains("Corrección", StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public async Task Conciliacion_no_marca_conciliado_sin_evidencia_y_respeta_redaccion_financiera()
    {
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            TieneActivoEmpresa = true,
            Actor = "tester"
        });

        var sinEvidencia = await _cesados.SearchConciliacionAsync(new CesesConciliacionQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            IncludeFinancial = false,
            PageSize = 20
        });
        var pendingItem = Assert.Single(sinEvidencia.Items);
        Assert.NotEqual("Conciliado", pendingItem.EstadoConciliacion);

        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);
        await _cesados.ActualizarLiquidacionAsync(cesado.CesadoProcesoID, new ActualizarLiquidacionRequest
        {
            Liquidacion = false,
            NetoLbs = 0m,
            RowVersion = (await _cesados.GetAsync(cesado.CesadoProcesoID))!.RowVersion,
            Actor = "finance"
        });

        var withoutFinance = await _cesados.SearchConciliacionAsync(new CesesConciliacionQuery
        {
            CompanyID = 2,
            IncludeFinancial = false,
            PageSize = 20
        });
        Assert.DoesNotContain(withoutFinance.Items[0].TiposDiscrepancia, value => value.Contains("Liquidación", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Discrepancia", withoutFinance.Items[0].EstadoConciliacion);

        var withFinance = await _cesados.SearchConciliacionAsync(new CesesConciliacionQuery
        {
            CompanyID = 2,
            IncludeFinancial = true,
            PageSize = 20
        });
        Assert.Contains(withFinance.Items[0].TiposDiscrepancia, value => value.Contains("Liquidación", StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public async Task Dashboard_calcula_indicadores_y_respeta_permiso_financiero()
    {
        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        var cesado = await CrearExpedienteAsync();
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);
        var detail = await _cesados.GetAsync(cesado.CesadoProcesoID);
        await _cesados.ActualizarLiquidacionAsync(cesado.CesadoProcesoID, new ActualizarLiquidacionRequest
        {
            Liquidacion = true,
            NetoLbs = 0m,
            RowVersion = detail!.RowVersion,
            Actor = "finance"
        });

        var withoutFinance = await _cesados.GetDashboardAsync(new CesesDashboardQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            IncludeFinancial = false
        });
        Assert.Equal(1, withoutFinance.Indicadores.EnSeguimiento);
        Assert.Equal(0, withoutFinance.Indicadores.LiquidacionesSinPago);
        Assert.Empty(withoutFinance.Financiero);

        var withFinance = await _cesados.GetDashboardAsync(new CesesDashboardQuery
        {
            CompanyID = 2,
            SeguimientoActivo = true,
            IncludeFinancial = true
        });
        Assert.Equal(1, withFinance.Indicadores.LiquidacionesSinPago);
        Assert.Contains(withFinance.Financiero, item => item.Label == "Corresponde sin pago");
        Assert.NotEmpty(withFinance.CesesPorMes);
    }
    [Fact]
    public async Task Auditoria_filtra_finanzas_y_conserva_movimientos_del_expediente()
    {
        var cesado = await CrearExpedienteAsync();
        var detail = await _cesados.GetAsync(cesado.CesadoProcesoID);
        await _cesados.ActualizarLiquidacionAsync(cesado.CesadoProcesoID, new ActualizarLiquidacionRequest
        {
            Liquidacion = true,
            NetoLbs = 100m,
            RowVersion = detail!.RowVersion,
            Actor = "finance"
        });

        var withoutFinance = await _cesados.SearchAuditoriaAsync(new CesesAuditoriaQuery
        {
            CesadoProcesoID = cesado.CesadoProcesoID,
            IncludeFinancial = false,
            CompanyID = 2,
            PageSize = 50
        });
        Assert.Contains(withoutFinance.Items, item => item.Categoria == "Registro de expedientes");
        Assert.DoesNotContain(withoutFinance.Items, item => item.Categoria == "Información de liquidación");
        Assert.True(withoutFinance.Indicadores.Movimientos > 0);

        var withFinance = await _cesados.SearchAuditoriaAsync(new CesesAuditoriaQuery
        {
            CesadoProcesoID = cesado.CesadoProcesoID,
            IncludeFinancial = true,
            CompanyID = 2,
            PageSize = 50
        });
        Assert.Contains(withFinance.Items, item => item.Categoria == "Información de liquidación");
        Assert.True(withFinance.Indicadores.Movimientos >= withoutFinance.Indicadores.Movimientos);
    }
    [Fact]
    public async Task Gestion_finanzas_registra_fecha_macros_y_conserva_historico()
    {
        var cesado = await CrearExpedienteAsync();
        var detail = await _cesados.GetAsync(cesado.CesadoProcesoID);

        var updated = await _cesados.RegistrarGestionFinanzasAsync(cesado.CesadoProcesoID, new RegistrarGestionFinanzasRequest
        {
            FechaEnvioMacrosFinanzas = new DateOnly(2026, 11, 20),
            MacrosEnviadasFinanzas = false,
            RowVersion = detail!.RowVersion,
            Actor = "finance"
        });

        Assert.True(updated.MacrosEnviadasFinanzas);
        Assert.Equal(new DateOnly(2026, 11, 20), updated.FechaEnvioMacrosFinanzas);
        Assert.Contains(updated.Historial, item => item.Campo == "FechaEnvioMacrosFinanzas");

        var historical = await _cesados.GetAsync(cesado.CesadoProcesoID);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _cesados.RegistrarGestionFinanzasAsync(cesado.CesadoProcesoID, new RegistrarGestionFinanzasRequest
            {
                MacrosEnviadasFinanzas = false,
                RowVersion = historical!.RowVersion,
                Actor = "finance"
            }));
        Assert.Contains("fecha de envío", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public async Task Auto_sync_selecciona_pendientes_y_excluye_resueltos()
    {
        var sync = new CesesAutoSyncService(_factory, _verificacion, Options.Create(new CesesAutoSyncOptions()));
        var cesado = await CrearExpedienteAsync();
        var pending = await sync.SelectEligibleAsync(20);
        Assert.Contains(cesado.CesadoProcesoID, pending);

        _zoho.Kardex.Add(Kardex("K1", ZohoKardexEstado.Desasignado));
        await _verificacion.VerifyAsync(cesado.CesadoProcesoID);
        var resolved = await sync.SelectEligibleAsync(20);
        Assert.DoesNotContain(cesado.CesadoProcesoID, resolved);

        var disabled = await sync.RunAsync();
        Assert.Contains("deshabilitada", disabled.Detalle, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public void Catalogo_de_estados_expone_mensajes_publicos_y_estados_excepcionales()
    {
        Assert.Contains("registrado tu solicitud", SolicitudEstadoCatalogo.MensajePublico(SolicitudEstadoCatalogo.Pendiente));
        Assert.Contains("gestión administrativa", SolicitudEstadoCatalogo.MensajePublico(SolicitudEstadoCatalogo.CargoRegistrado));
        Assert.True(SolicitudEstadoCatalogo.EsExcepcional(SolicitudEstadoCatalogo.Rechazado));
        Assert.True(SolicitudEstadoCatalogo.EsExcepcionResuelta(SolicitudEstadoCatalogo.Desistido));
        Assert.True(SolicitudEstadoCatalogo.EsHuerfana(SolicitudEstadoCatalogo.SinContabilizar));
        Assert.Contains("revisando", SolicitudEstadoCatalogo.MensajePublico("ESTADO NUEVO NO VALIDADO"));
    }

    [Fact]
    public void Claves_son_deterministas_y_distinguen_estados()
    {
        var first = CesesClaves.EventoClave("KardexDetalle", "D1", "CambioEstado", Now.UtcDateTime, "ASIGNADO", "DESASIGNADO");
        var same = CesesClaves.EventoClave("KardexDetalle", "D1", "CambioEstado", Now.UtcDateTime, "ASIGNADO", "DESASIGNADO");
        var different = CesesClaves.EventoClave("KardexDetalle", "D1", "CambioEstado", Now.UtcDateTime, "DESASIGNADO", "ASIGNADO");

        Assert.Equal(first, same);
        Assert.NotEqual(first, different);
        Assert.NotEqual(CesesClaves.ExpedienteClave(100, new DateOnly(2024, 1, 1), new DateOnly(2025, 1, 1), 2),
            CesesClaves.ExpedienteClave(100, new DateOnly(2024, 1, 1), new DateOnly(2025, 1, 2), 2));
    }

    private async Task<CesadoExpedienteDetalleDto> CrearExpedienteAsync() =>
        await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            TieneActivoEmpresa = false,
            Actor = "tester"
        });

    private static ZohoKardexDto Kardex(string id, string estado, DateTime? modified = null) => new()
    {
        ZohoRecordId = id,
        DocumentNumber = Documento,
        EstatusGeneralTrabajador = "INACTIVO",
        EstatusAtencion = "CARGO REGISTRADO",
        ValidacionFinanzas = "LIBERADO",
        FechaIngreso = new DateOnly(2024, 1, 1),
        FechaCese = new DateOnly(2025, 1, 1),
        Detalles =
        [
            new ZohoKardexDetalleDto
            {
                ZohoDetalleRecordId = "D1",
                TipoActivo = "LAPTOP",
                IdentificadorActivo = "AF-ET0001",
                NumeroSerie = "1",
                EstatusActivo = estado,
                FechaAsignacion = new DateOnly(2024, 1, 5),
                FechaDesasignacion = estado == ZohoKardexEstado.Asignado ? null : new DateOnly(2025, 1, 5),
                AsignacionEn = "HOMEOFFICE",
                ModifiedTime = modified
            }
        ]
    };

    private async Task AgregarSolicitudAsync(int cesadoId, string estado, string detalle)
    {
        await using var db = new IbrDbContext(_options);
        db.TrasladosActivos.Add(new TrasladoActivos
        {
            ZohoRecordId = $"S-{Guid.NewGuid():N}",
            NumeroDocumento = Documento,
            TipoDocumento = "DNI",
            EstadoGeneral = estado,
            DetalleSolicitud = detalle,
            TipoSolicitud = "DESASIGNACION",
            FechaHoraSolicitud = new DateTime(2025, 1, 10, 10, 0, 0, DateTimeKind.Utc),
            CesadoID = cesadoId,
            CreadoEl = Now.UtcDateTime
        });
        await db.SaveChangesAsync();
    }

    private sealed class FakeBukEmployeeIndividualService : IBukEmployeeIndividualService
    {
        public List<BukVinculoDto> Links { get; } = [];
        public BukRefrescoResultDto RefreshResult { get; set; } = new() { Encontrado = false };

        public Task<IReadOnlyList<BukEmpleadoLocalDto>> SearchLocalAsync(string term, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukEmpleadoLocalDto>>([]);

        public Task<IReadOnlyList<BukEmpleadoLocalDto>> SearchLocalAsync(
            string? term,
            string? documentType,
            string? documentNumber,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukEmpleadoLocalDto>>([]);

        public Task<IReadOnlyList<BukConnectionDto>> ListBukConnectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukConnectionDto>>([new BukConnectionDto { ConnectionId = 1, ConnectionName = "BukPeru" }]);

        public Task<IReadOnlyList<BukVinculoDto>> FindLinksAsync(
            int connectionId,
            string documentNumber,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukVinculoDto>>(Links
                .Where(item => item.Documento == documentNumber)
                .ToList());

        public Task<IReadOnlyList<BukVinculoDto>> FindLinksAsync(
            int connectionId,
            string documentType,
            string documentNumber,
            CancellationToken cancellationToken = default) =>
            FindLinksAsync(connectionId, documentNumber, cancellationToken);

        public Task<BukRefrescoResultDto> RefreshAsync(
            int connectionId,
            int employeeId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(RefreshResult);
    }
    private sealed class FakeBukSyncService : IBukSyncService
    {
        public Task<BukSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BukSyncResult(0, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));

        public Task<BukSyncResult> SyncHistoryAsync(int connectionId, CancellationToken cancellationToken = default, string? path = null) =>
            Task.FromResult(new BukSyncResult(0, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));

        public Task<BukSyncResult> SyncHistoryByDocumentsAsync(
            int connectionId,
            IReadOnlyCollection<string> documentNumbers,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BukSyncResult(0, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));

        public Task<IReadOnlyList<BukVinculoDto>> FindLinksByDocumentAsync(
            int connectionId,
            string documentNumber,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukVinculoDto>>([]);

        public Task<IReadOnlyList<BukVinculoDto>> FindLinksByDocumentAsync(
            int connectionId,
            string? documentType,
            string documentNumber,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukVinculoDto>>([]);

        public Task<BukRefrescoResultDto> RefreshEmployeeAsync(
            int connectionId,
            int employeeId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BukRefrescoResultDto { EmployeeID = employeeId, Encontrado = false });
    }
    private sealed class FakeZohoKardexReader : IZohoKardexReader
    {
        public List<ZohoKardexDto> Kardex { get; } = [];
        public List<TrasladoZohoDto> Solicitudes { get; } = [];
        public bool Throw { get; set; }

        public Task<IReadOnlyList<ZohoKardexDto>> SearchKardexAsync(string documentNumber, CancellationToken cancellationToken = default)
        {
            if (Throw) throw new InvalidOperationException("Zoho no disponible");
            IReadOnlyList<ZohoKardexDto> result = Kardex
                .Where(item => item.DocumentNumber == documentNumber)
                .ToList();
            return Task.FromResult(result);
        }

        public Task<ZohoKardexDto?> GetKardexAsync(string zohoRecordId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Kardex.FirstOrDefault(item => item.ZohoRecordId == zohoRecordId));

        public Task<IReadOnlyList<TrasladoZohoDto>> SearchSolicitudesAsync(string documentNumber, CancellationToken cancellationToken = default)
        {
            if (Throw) throw new InvalidOperationException("Zoho no disponible");
            IReadOnlyList<TrasladoZohoDto> result = Solicitudes
                .Where(item => item.DocumentNumber == documentNumber)
                .ToList();
            return Task.FromResult(result);
        }
    }
}

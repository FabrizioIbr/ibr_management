using System.Text.RegularExpressions;
using Ibr.Application.Ceses;
using Ibr.Application.External;
using Ibr.Application.External.Ceses;
using Ibr.Application.Mail;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Ceses;
using Ibr.Infrastructure.External.Ceses;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class ExternalCesesAccessServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private TestDbContextFactory _factory = null!;
    private FixedClock _clock = null!;
    private FakeMail _mail = null!;
    private CesadoService _cesados = null!;
    private ExternalCesesAccessService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using (var db = new IbrDbContext(_options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = 100, CompanyId = 2, DocumentType = "dni", DocumentNumber = "12345678",
                FullName = "Extrabajador Prueba", Email = "personal@example.test",
                HireDate = new DateOnly(2024, 1, 1), FechaCese = new DateOnly(2025, 1, 1), Status = "inactivo"
            });
            await db.SaveChangesAsync();
        }
        _factory = new TestDbContextFactory(_options);
        _clock = new FixedClock(Now);
        _mail = new FakeMail();
        var liberacion = new LiberacionService(_factory);
        _cesados = new CesadoService(_factory, liberacion, _clock, null);
        _service = new ExternalCesesAccessService(
            _factory, _cesados, _mail,
            Options.Create(new ExternalCesesOptions
            {
                OtpMinutes = 5,
                OtpMaxAttempts = 5,
                OtpResendSeconds = 60,
                AccessDays = 7,
                SessionMinutes = 30
            }),
            Options.Create(new PublicPortalOptions { BaseUrl = "http://localhost:5231" }),
            _clock);
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Flujo_token_otp_sesion_y_revocacion()
    {
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100, FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1), Actor = "tester"
        });

        var issued = await _service.GenerateAsync(cesado.CesadoProcesoID, "Persona@Example.Test", "rrhh");
        Assert.StartsWith("http://localhost:5231/externo/ceses/acceso?t=", issued.Link);
        Assert.Contains("/externo/ceses/acceso?t=", issued.Link);
        var token = issued.Link.Split("t=", StringSplitOptions.None)[1];
        Assert.NotNull(await _service.DescribeTokenAsync(token));

        await _service.RequestOtpAsync(token);
        var code = Regex.Match(_mail.LastBody, @"\b\d{6}\b").Value;
        Assert.Equal(6, code.Length);

        var session = await _service.VerifyOtpAsync(token, code);
        Assert.NotNull(session);
        Assert.Equal(cesado.CesadoProcesoID, session!.CesadoProcesoID);
        Assert.Equal("Extrabajador Prueba", session.Seguimiento.NombreExtrabajador);

        await Assert.ThrowsAsync<ExternalCesesAccessException>(() => _service.VerifyOtpAsync(token, code));

        await _service.RevokeAsync(cesado.CesadoProcesoID, "Prueba de revocación", "rrhh");
        Assert.Null(await _service.GetAuthorizedAsync(issued.Estado.AccesoID));
    }

    [Fact]
    public async Task Invitacion_usa_plantilla_compartida_y_enlace_seguro()
    {
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100,
            FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1),
            Actor = "tester"
        });

        var issued = await _service.SendInvitationAsync(cesado.CesadoProcesoID, "persona@example.test", "rrhh");

        Assert.Equal(CesesInvitacionEmail.Subject, _mail.LastSubject);
        Assert.Contains("Consultar mi seguimiento", _mail.LastBody);
        Assert.Contains("Si el botón no funciona", _mail.LastBody);
        Assert.Contains(issued.Link, _mail.LastBody);
        Assert.Contains("iBr Perú", _mail.LastBody);
    }

    [Fact]
    public async Task Otp_bloquea_intentos_y_token_vencido()
    {
        var cesado = await _cesados.CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = 100, FechaIngreso = new DateOnly(2024, 1, 1),
            FechaCese = new DateOnly(2025, 1, 1), Actor = "tester"
        });
        var issued = await _service.GenerateAsync(cesado.CesadoProcesoID, "persona@example.test", "rrhh");
        var token = issued.Link.Split("t=", StringSplitOptions.None)[1];
        await _service.RequestOtpAsync(token);

        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<ExternalCesesAccessException>(() => _service.VerifyOtpAsync(token, "000000"));
        }
        var blocked = await Assert.ThrowsAsync<ExternalCesesAccessException>(() => _service.VerifyOtpAsync(token, "000000"));
        Assert.Equal("too_many_attempts", blocked.Code);

        _clock.Advance(TimeSpan.FromDays(8));
        var expired = await Assert.ThrowsAsync<ExternalCesesAccessException>(() => _service.RequestOtpAsync(token));
        Assert.Equal("invalid_token", expired.Code);
    }
    [Fact]
    public async Task Token_invalido_no_revela_informacion()
    {
        Assert.Null(await _service.DescribeTokenAsync("token-invalido"));
        await Assert.ThrowsAsync<ExternalCesesAccessException>(() => _service.RequestOtpAsync("token-invalido"));
    }

    private sealed class FakeMail : IMailService
    {
        public string LastBody { get; private set; } = string.Empty;
        public string LastSubject { get; private set; } = string.Empty;
        public Task SendAsync(MailRequest request, CancellationToken cancellationToken = default)
        {
            LastBody = request.Body;
            LastSubject = request.Subject;
            return Task.CompletedTask;
        }
    }
}

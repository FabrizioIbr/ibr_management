using Ibr.Api.Controllers;
using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

public sealed class VacationHistoryReprojectionServiceTests
{
    [Fact]
    public async Task Reproyecta_solo_la_lista_explicita_y_registra_actor_y_resultados()
    {
        var history = new FakeHistoryService(id => id == 2
            ? throw new InvalidOperationException("Sin movimientos vigentes.")
            : Task.FromResult(Result(id)));
        var service = Create(history);

        var result = await service.ReprojectAsync([11, 2, 33], "admin@ibr.com.pe");

        Assert.Equal("admin@ibr.com.pe", result.Actor);
        Assert.Equal([11, 2, 33], history.Calls.Select(call => call.EmployeeId));
        Assert.All(history.Calls, call => Assert.Equal("admin@ibr.com.pe", call.Actor));
        Assert.Collection(result.Employees,
            item => Assert.True(item.Succeeded),
            item => { Assert.False(item.Succeeded); Assert.Equal("Sin movimientos vigentes.", item.Error); },
            item => Assert.True(item.Succeeded));
    }

    [Fact]
    public async Task Rechaza_lista_vacia_duplicada_y_actor_vacio()
    {
        var service = Create(new FakeHistoryService(_ => Task.FromResult(Result(1))));

        await Assert.ThrowsAsync<ArgumentException>(() => service.ReprojectAsync([], "admin@ibr.com.pe"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReprojectAsync([1, 1], "admin@ibr.com.pe"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReprojectAsync([1], " "));
    }

    [Fact]
    public async Task Impide_reproyecciones_focalizadas_concurrentes()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var history = new FakeHistoryService(async id =>
        {
            entered.TrySetResult();
            await release.Task;
            return Result(id);
        });
        var service = Create(history);
        var first = service.ReprojectAsync([71001], "admin@ibr.com.pe");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReprojectAsync([71002], "admin@ibr.com.pe"));
        release.TrySetResult();
        await first;
    }

    [Fact]
    public void Endpoint_requiere_politica_administrativa_estricta()
    {
        var authorization = Assert.Single(typeof(VacationHistoryReprojectionController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).Cast<AuthorizeAttribute>());
        Assert.Equal(PortalPolicies.RemuneracionesAdmin, authorization.Policy);
    }

    private static VacationHistoryReprojectionService Create(FakeHistoryService history)
    {
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        return new(new TestDbContextFactory(options), history, TimeProvider.System,
            NullLogger<VacationHistoryReprojectionService>.Instance);
    }

    private static VacationHistorySuperpositionDto Result(int employeeId) =>
        new(employeeId, 0, 1, 0, 20m, "ok");

    private sealed class FakeHistoryService(Func<int, Task<VacationHistorySuperpositionDto>> run)
        : IVacationHistoryService
    {
        public List<(int EmployeeId, string Actor)> Calls { get; } = [];

        public Task<VacationHistorySuperpositionDto> SuperponerAsync(
            int employeeId, string actor, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((employeeId, actor));
            return run(employeeId);
        }
    }
}

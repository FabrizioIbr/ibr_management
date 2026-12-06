using Ibr.Application.Buk;
using Ibr.Application.Ceses;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Xunit;

namespace Ibr.Tests;

public sealed class BukEmployeesJobMetricsTests
{
    [Fact]
    public async Task RunAsync_reports_technical_errors_as_failures()
    {
        var sync = new FakeBukSyncService(new BukSyncResult(
            Areas: 1,
            Cargos: 1,
            CargoAreas: 0,
            EmployeesRead: 10,
            EmployeesSaved: 8,
            EmployeesDeactivated: 0,
            NewUsers: 0,
            SyncedAt: DateTimeOffset.UtcNow,
            TechnicalErrors: 2,
            TechnicalErrorIds: "10, 20"));

        var result = await new BukEmployeesJob(sync).RunAsync(Context(), default);

        Assert.Equal(2, result.Failed);
        Assert.Contains("Errores técnicos al verificar en Buk: 2", result.Notes);
        Assert.Contains("IDs: 10, 20", result.Notes);
        Assert.Contains("No se inactivó", result.Notes);
    }

    [Fact]
    public async Task RunAsync_reports_confirmed_inexistents_as_business_warnings()
    {
        var sync = new FakeBukSyncService(new BukSyncResult(
            Areas: 1,
            Cargos: 1,
            CargoAreas: 0,
            EmployeesRead: 10,
            EmployeesSaved: 8,
            EmployeesDeactivated: 1,
            NewUsers: 0,
            SyncedAt: DateTimeOffset.UtcNow,
            DetectedInactive: 1,
            InexistentInBuk: 1,
            InexistentInBukIds: "26213"));

        var result = await new BukEmployeesJob(sync).RunAsync(Context(), default);

        Assert.Equal(0, result.Failed);
        Assert.Contains("Inactivos detectados por Buk: 1", result.Notes);
        Assert.Contains("Advertencia: 1 colaborador(es) inexistente(s) en Buk", result.Notes);
        Assert.Contains("IDs: 26213", result.Notes);
        Assert.Contains("Requieren revisión humana", result.Notes);
    }

    [Fact]
    public async Task RunAsync_reports_the_circuit_breaker_explicitly()
    {
        var sync = new FakeBukSyncService(new BukSyncResult(
            Areas: 1,
            Cargos: 1,
            CargoAreas: 0,
            EmployeesRead: 10,
            EmployeesSaved: 8,
            EmployeesDeactivated: 0,
            NewUsers: 0,
            SyncedAt: DateTimeOffset.UtcNow,
            MissingDeactivationSkipped: true));

        var result = await new BukEmployeesJob(sync).RunAsync(Context(), default);

        Assert.Contains("Circuit breaker", result.Notes);
        Assert.Contains("no se clasificaron los inexistentes", result.Notes);
    }

    private static IntegrationJobContext Context() => new(
        ConnectionId: 1,
        EndpointId: 1,
        Provider: IntegrationProvider.Buk,
        Code: "employees",
        Path: "employees/active",
        PageSize: 100,
        SettingsJson: null);

    private sealed class FakeBukSyncService(BukSyncResult result) : IBukSyncService
    {
        public Task<BukSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<BukSyncResult> SyncHistoryAsync(
            int connectionId, CancellationToken cancellationToken = default, string? path = null) =>
            Task.FromResult(result);

        public Task<BukSyncResult> SyncHistoryByDocumentsAsync(
            int connectionId, IReadOnlyCollection<string> documentNumbers, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<IReadOnlyList<BukVinculoDto>> FindLinksByDocumentAsync(
            int connectionId, string documentNumber, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukVinculoDto>>([]);

        public Task<IReadOnlyList<BukVinculoDto>> FindLinksByDocumentAsync(
            int connectionId, string? documentType, string documentNumber, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BukVinculoDto>>([]);

        public Task<BukRefrescoResultDto> RefreshEmployeeAsync(
            int connectionId, int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BukRefrescoResultDto());
    }
}

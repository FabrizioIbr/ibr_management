using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Xunit;

namespace Ibr.Tests;

public sealed class BukVacationsJobMetricsTests
{
    [Fact]
    public async Task RunAsync_reports_balance_failures_even_without_earned_failures()
    {
        var sync = new FakeVacationSyncService(new VacationSyncResult(
            Periods: 10,
            Requests: 5,
            Failed: 0,
            BalancesProcessed: 2,
            BalancesUpdated: 0,
            BalancesFailed: 2,
            BalancesFailedIds: "10, 20"));

        var result = await new BukVacationsJob(sync).RunAsync(Context(), default);

        Assert.Equal(2, result.Failed);
        Assert.Contains("Fallidos saldos Buk: 2", result.Notes);
        Assert.DoesNotContain("Fallidos earned_vacations", result.Notes);
        Assert.Contains("Colaboradores únicos con incidencia: 2", result.Notes);
    }

    [Fact]
    public async Task RunAsync_counts_a_collaborator_once_when_both_stages_fail()
    {
        var sync = new FakeVacationSyncService(new VacationSyncResult(
            Periods: 10,
            Requests: 5,
            Failed: 1,
            FailedIds: "26213",
            EmployeesFailed: 1,
            EmployeeFailedIds: "26213",
            BalancesProcessed: 1,
            BalancesUpdated: 0,
            BalancesFailed: 1,
            BalancesFailedIds: "26213"));

        var result = await new BukVacationsJob(sync).RunAsync(Context(), default);

        Assert.Equal(1, result.Failed);
        Assert.Contains("Fallos al procesar earned_vacations: 1", result.Notes);
        Assert.Contains("Fallidos saldos Buk: 1", result.Notes);
        Assert.Contains("Colaboradores únicos con incidencia: 1", result.Notes);
    }

    [Fact]
    public async Task RunAsync_keeps_success_when_no_stage_fails()
    {
        var sync = new FakeVacationSyncService(new VacationSyncResult(
            Periods: 10,
            Requests: 5,
            Failed: 0,
            BalancesProcessed: 2,
            BalancesUpdated: 2,
            BalancesFailed: 0));

        var result = await new BukVacationsJob(sync).RunAsync(Context(), default);

        Assert.Equal(0, result.Failed);
        Assert.DoesNotContain("Colaboradores únicos con incidencia", result.Notes);
    }

    [Fact]
    public async Task RunAsync_surfaces_ambiguity_as_review_while_counting_safe_updates()
    {
        var sync = new FakeVacationSyncService(new VacationSyncResult(
            Periods: 2,
            Requests: 0,
            AmbiguousEmployees: 1,
            AmbiguousEmployeeIds: "6706",
            AmbiguousGroupsPreserved: 1,
            NewAmbiguousGroups: 1,
            IndependentGroupsUpdated: 2));

        var result = await new BukVacationsJob(sync).RunAsync(Context(), default);

        Assert.Equal(1, result.Failed); // El runner evita marcar Success genérico; la nota aclara que requiere revisión.
        Assert.Equal(2, result.Updated);
        Assert.Contains("Revisión requerida", result.Notes);
        Assert.Contains("se actualizaron 2 grupos independientes", result.Notes);
        Assert.DoesNotContain("Fallos al procesar earned_vacations", result.Notes);
    }

    [Fact]
    public async Task RunAsync_classifies_projection_holds_and_keeps_all_ids_under_run_note_limit()
    {
        var ids = Enumerable.Range(15000, 53).ToArray();
        var idList = string.Join(", ", ids);
        var sync = new FakeVacationSyncService(new VacationSyncResult(
            Periods: 0,
            Requests: 0,
            Failed: ids.Length,
            FailedIds: idList,
            ProjectionBlocked: ids.Length,
            ProjectionBlockedIds: idList));

        var result = await new BukVacationsJob(sync).RunAsync(Context(), default);

        Assert.Equal(ids.Length, result.Failed);
        Assert.Contains("Ledger V2 bloqueado por evidencia/identidad/confianza: 53", result.Notes);
        Assert.Contains($"IDs: {ids[0]}", result.Notes);
        Assert.Contains(ids[^1].ToString(), result.Notes);
        Assert.DoesNotContain("Fallidos earned_vacations", result.Notes);
        Assert.True(result.Notes!.Length <= 1000, $"Run note exceeds IntegrationRuns.ErrorMessage capacity: {result.Notes.Length}");
    }

    private static IntegrationJobContext Context() => new(
        ConnectionId: 1,
        EndpointId: 1,
        Provider: IntegrationProvider.Buk,
        Code: "vacations",
        Path: "vacations",
        PageSize: 100,
        SettingsJson: null);

    private sealed class FakeVacationSyncService(VacationSyncResult result) : IVacationSyncService
    {
        public Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<VacationSyncResult> SyncEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<int> SyncDefinitionsAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}

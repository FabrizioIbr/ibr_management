using Ibr.Application.Integrations;
using Ibr.Infrastructure.Buk;
using Microsoft.Extensions.Options;
using System.Net;

namespace Ibr.Tests;

public sealed class BukApiClientPaginationTests
{
    [Fact]
    public async Task GetEarnedVacationsAsync_reads_every_page()
    {
        var client = CreateClient((request, _) =>
        {
            var page = ParsePage(request);
            var payload = page == 1
                ? """{"data":[{"vacation_definition_id":8,"period_start_date":"2025-01-01","earned_days":29.75}],"pagination":{"total_pages":2}}"""
                : """{"data":[{"vacation_definition_id":8,"period_start_date":"2026-01-01","earned_days":30}],"pagination":{"total_pages":2}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
        });

        var rows = await client.GetEarnedVacationsAsync(1, 13552, default);

        Assert.Equal(2, rows.Count);
        Assert.Equal(29.75m, rows[0].EarnedDays);
        Assert.Equal(30m, rows[1].EarnedDays);
    }

    [Fact]
    public async Task GetEarnedVacationsAsync_fails_when_any_page_returns_http_error()
    {
        var client = CreateClient((request, _) => Task.FromResult(
            ParsePage(request) == 1
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[],"pagination":{"total_pages":2}}""") }
                : new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetEarnedVacationsAsync(1, 13552, default));
    }

    [Fact]
    public async Task GetEarnedVacationsAsync_rejects_missing_data_and_unsafe_page_count()
    {
        var missingData = CreateClient((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"pagination":{"total_pages":1}}""") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => missingData.GetEarnedVacationsAsync(1, 13552, default));

        var nullData = CreateClient((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":null,"pagination":{"total_pages":0}}""") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => nullData.GetEarnedVacationsAsync(1, 13552, default));

        var tooManyPages = CreateClient((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[],"pagination":{"total_pages":1001}}""") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tooManyPages.GetEarnedVacationsAsync(1, 13552, default));

        var missingPagination = CreateClient((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[]}""") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => missingPagination.GetEarnedVacationsAsync(1, 13552, default));

        var negativePages = CreateClient((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[],"pagination":{"total_pages":-1}}""") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => negativePages.GetEarnedVacationsAsync(1, 13552, default));

        var nonEmptyZeroPages = CreateClient((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"earned_days":1}],"pagination":{"total_pages":0}}""") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => nonEmptyZeroPages.GetEarnedVacationsAsync(1, 13552, default));
    }

    [Fact]
    public async Task GetEarnedVacationsAsync_accepts_explicit_empty_zero_page_feed()
    {
        var client = CreateClient((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[],"pagination":{"total_pages":0}}""")
            }));

        var rows = await client.GetEarnedVacationsAsync(1, 13552, default);
        var definitions = await client.GetVacationDefinitionsAsync(1, default);

        Assert.Empty(rows);
        Assert.Empty(definitions); // GetAllAsync es compartido; un consumidor de catálogo conserva su contrato de lista.
    }

    [Fact]
    public async Task GetEarnedVacationsAsync_rejects_inconsistent_total_between_pages()
    {
        var client = CreateClient((request, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ParsePage(request) == 1
                    ? """{"data":[{"earned_days":1}],"pagination":{"total_pages":2}}"""
                    : """{"data":[{"earned_days":2}],"pagination":{"total_pages":3}}""")
            }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetEarnedVacationsAsync(1, 13552, default));
    }

    [Fact]
    public async Task GetEarnedVacationsAsync_rejects_page_without_pagination_metadata()
    {
        var client = CreateClient((request, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ParsePage(request) == 1
                    ? """{"data":[{"earned_days":1}],"pagination":{"total_pages":2}}"""
                    : """{"data":[{"earned_days":2}]}""")
            }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetEarnedVacationsAsync(1, 13552, default));
    }

    private static int ParsePage(HttpRequestMessage request)
    {
        var query = request.RequestUri!.Query;
        var marker = query.IndexOf("page=", StringComparison.Ordinal);
        if (marker < 0) throw new InvalidOperationException($"Request URI no contiene page=: {request.RequestUri}");
        var digits = new string(query[(marker + 5)..].TakeWhile(char.IsDigit).ToArray());
        return int.Parse(digits);
    }

    private static BukApiClient CreateClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        var handler = new TestHandler(respond);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://buk.test/") };
        return new BukApiClient(new SingleClientFactory(http), Options.Create(new BukOptions()));
    }

    private sealed class TestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class SingleClientFactory(HttpClient client) : IIntegrationClientFactory
    {
        public Task<HttpClient> CreateAsync(int connectionId, CancellationToken cancellationToken = default) => Task.FromResult(client);
    }
}

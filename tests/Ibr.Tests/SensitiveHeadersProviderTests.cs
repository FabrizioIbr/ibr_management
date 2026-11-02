using System.Diagnostics;
using Ibr.Infrastructure.Integrations;

namespace Ibr.Tests;

/// <summary>
/// El pipeline de <c>HttpClient</c> escribe los headers en nivel Trace y solo redacta lo que este
/// predicado marque. <c>AuthHeaderName</c> es dato de BD, así que la cobertura no puede depender
/// de una lista fija.
/// </summary>
public sealed class SensitiveHeadersProviderTests
{
    [Theory]
    // Headers arbitrarios que un proveedor futuro podría traer en su fila de BD.
    [InlineData("X-Custom-Token")]
    [InlineData("X-Session-Key")]
    // Defaults y variantes por forma del nombre.
    [InlineData("Authorization")]
    [InlineData("auth_token")]
    [InlineData("Cookie")]
    [InlineData("X-Api-Key")]
    [InlineData("x-client-secret")]
    [InlineData("My-Password-Header")]
    [InlineData("PROXY-AUTHORIZATION")]
    public void Redacts_credential_headers_without_registering_them(string header)
    {
        var headers = new SensitiveHeadersProvider();

        Assert.True(headers.IsSensitive(header), $"El header «{header}» debería redactarse y no lo hace.");
    }

    [Theory]
    [InlineData("Accept")]
    [InlineData("Content-Type")]
    [InlineData("User-Agent")]
    [InlineData("X-Request-Id")]
    public void Leaves_harmless_headers_visible(string header)
    {
        var headers = new SensitiveHeadersProvider();

        Assert.False(headers.IsSensitive(header), $"El header «{header}» no es una credencial y no debería redactarse.");
    }

    [Fact]
    public void Register_covers_a_name_that_no_rule_would_catch()
    {
        var headers = new SensitiveHeadersProvider();
        Assert.False(headers.IsSensitive("X-Ibr-Firma"));

        headers.Register("X-Ibr-Firma");

        Assert.True(headers.IsSensitive("X-Ibr-Firma"));
        // El nombre del header no distingue mayúsculas.
        Assert.True(headers.IsSensitive("x-ibr-firma"));
    }

    [Fact]
    public async Task Register_and_IsSensitive_tolerate_concurrent_use()
    {
        // Register llega desde el guardado de conexiones y desde la fábrica, mientras el logger
        // pregunta IsSensitive por cada header de cada request.
        var headers = new SensitiveHeadersProvider();
        var clock = Stopwatch.StartNew();
        const int Workers = 16;
        var deadline = TimeSpan.FromMilliseconds(100);

        var writers = Enumerable.Range(0, Workers).Select(index => Task.Run(() =>
        {
            // Al menos un registro antes del bucle: con 32 tareas girando, el thread pool puede no
            // llegar a arrancarlas todas dentro del plazo y la aserción final sería indeterminista.
            var name = $"X-H-{index}";
            do
            {
                headers.Register(name);
                Thread.Yield();
            }
            while (clock.Elapsed < deadline);
        }));

        var readers = Enumerable.Range(0, Workers).Select(_ => Task.Run(() =>
        {
            do
            {
                // Un default no puede volverse invisible por culpa de una escritura concurrente.
                Assert.True(headers.IsSensitive("Authorization"));
                Thread.Yield();
            }
            while (clock.Elapsed < deadline);
        }));

        // Si alguna tarea lanzara (p. ej. por mutación concurrente), WhenAll lo propaga.
        await Task.WhenAll(writers.Concat(readers));

        for (var index = 0; index < Workers; index++)
        {
            Assert.True(headers.IsSensitive($"X-H-{index}"), $"El header «X-H-{index}» se registró y no es visible.");
        }
    }

    [Fact]
    public void Register_ignores_null_and_blank_without_marking_everything()
    {
        var headers = new SensitiveHeadersProvider();

        headers.Register(null);
        headers.Register("   ");

        Assert.False(headers.IsSensitive("Accept"));
        Assert.False(headers.IsSensitive(string.Empty));
    }
}

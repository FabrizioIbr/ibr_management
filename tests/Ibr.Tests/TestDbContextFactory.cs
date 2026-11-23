using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Implementa la fábrica de contexto que reciben los servicios en producción: cada
/// CreateDbContext devuelve una instancia nueva sobre las mismas options (la misma conexión
/// SQLite in-memory de la prueba), de modo que los datos sembrados por el test se ven.
/// </summary>
internal sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);

    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new IbrDbContext(options));
}

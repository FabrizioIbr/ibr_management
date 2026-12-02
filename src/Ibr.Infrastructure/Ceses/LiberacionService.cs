using Ibr.Application.Ceses;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Ceses;

/// <summary>
/// Evalúa si el expediente puede proponerse para liberación administrativa. No confirma nada por sí
/// sola ni inventa fechas: la confirmación es una acción explícita y auditada.
/// </summary>
internal sealed class LiberacionService(IDbContextFactory<IbrDbContext> dbContextFactory) : ILiberacionService
{
    public async Task<LiberacionEvaluacionDto> EvaluateAsync(
        int cesadoProcesoId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var cesado = await db.CesadoProcesos.AsNoTracking()
            .Include(item => item.Activos)
            .Include(item => item.Traslados)
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");

        return CesesEvaluador.EvaluarLiberacion(cesado);
    }
}

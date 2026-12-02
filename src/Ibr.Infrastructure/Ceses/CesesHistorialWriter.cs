using Ibr.Application.Ceses;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Ceses;

/// <summary>Escribe eventos del expediente de forma idempotente (EventoClave único).</summary>
internal static class CesesHistorialWriter
{
    public static async Task AddAsync(
        IbrDbContext db,
        int cesadoProcesoId,
        string tipoEvento,
        string? campo,
        string? valorAnterior,
        string? valorNuevo,
        string? estadoAnterior,
        string? estadoNuevo,
        string? motivo,
        string origen,
        string? usuario,
        DateTime fechaEvento,
        string? mensajePublico,
        bool esPublico,
        CancellationToken cancellationToken)
    {
        var eventKey = CesesClaves.EventoClave(
            "CesadoProceso", cesadoProcesoId.ToString(), tipoEvento, fechaEvento,
            campo, valorAnterior, valorNuevo, estadoAnterior, estadoNuevo, origen);

        var exists = await db.CesadoProcesoHistoriales
            .AnyAsync(item => item.EventoClave == eventKey, cancellationToken);
        if (exists) return;

        db.CesadoProcesoHistoriales.Add(new CesadoProcesoHistorial
        {
            CesadoProcesoID = cesadoProcesoId,
            EventoClave = eventKey,
            TipoEvento = tipoEvento,
            Campo = campo,
            ValorAnterior = valorAnterior,
            ValorNuevo = valorNuevo,
            EstadoAnterior = estadoAnterior,
            EstadoNuevo = estadoNuevo,
            Motivo = motivo,
            Origen = origen,
            Usuario = usuario,
            FechaEvento = fechaEvento,
            MensajePublico = mensajePublico,
            EsPublico = esPublico
        });
    }
}

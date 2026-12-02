using Ibr.Application.Ceses;
using Ibr.Application.External.Ceses;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class CeseSeguimientoPublicoTests
{
    [Fact]
    public void Contrato_publico_no_expone_campos_internos_ni_importes()
    {
        var forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EmployeeID", "Documento", "VinculoLaboralId", "CompanyID", "ExpedienteClave",
            "RowVersion", "NetoLbs", "ComentariosRemuneraciones",
            "ObservacionVerificacion", "ZohoRecordId", "ZohoDetalleRecordId",
            "TrasladoID", "CesadoProcesoID", "AccesoID", "TokenHash", "CodigoHash"
        };
        var types = new[]
        {
            typeof(CeseSeguimientoPublicoDto), typeof(EtapaPublicaDto),
            typeof(SolicitudPublicaDto), typeof(EquipoPublicoDto), typeof(LiquidacionPublicaDto)
        };

        foreach (var type in types)
        {
            foreach (var property in type.GetProperties())
            {
                Assert.DoesNotContain(property.Name, forbidden);
            }
        }
    }

    [Fact]
    public void Mapper_traduce_estados_y_no_expone_seriales_ni_ids()
    {
        var detail = new CesadoExpedienteDetalleDto
        {
            EmpleadoNombre = "Persona de prueba",
            CompanyName = "IBR",
            FechaCese = new DateOnly(2026, 10, 31),
            EstadoVerificacionActivos = CesadoProcesoEstado.ConActivos,
            Liquidacion = true,
            FechaPago = new DateOnly(2026, 11, 30),
            Activos =
            [
                new CesadoProcesoActivoDto
                {
                    TipoActivo = "LAPTOP",
                    NumeroSerie = "SERIAL-INTERNO",
                    EstadoActivo = ZohoKardexEstado.Asignado,
                    FechaAsignacion = new DateOnly(2026, 1, 1)
                }
            ]
        };

        var publico = CeseSeguimientoPublicoMapper.Map(detail);

        Assert.Equal(CeseSeguimientoPublicoCatalogo.ActivosPendientes, publico.EstadoActual);
        Assert.Equal("Pendiente de devolución", Assert.Single(publico.Equipos).Estado);
        Assert.Equal("Pago registrado", publico.Liquidacion.EstadoPago);
        Assert.DoesNotContain("SERIAL-INTERNO", System.Text.Json.JsonSerializer.Serialize(publico));
    }

    [Fact]
    public void Estados_desconocidos_tienen_mensaje_publico_neutral()
    {
        Assert.Equal(CeseSeguimientoPublicoCatalogo.Verificando, CeseSeguimientoPublicoCatalogo.EstadoActual("desconocido"));
        Assert.Equal("Pendiente de verificación", CeseSeguimientoPublicoCatalogo.EstadoEquipo("desconocido"));
        Assert.Contains("revisando", CeseSeguimientoPublicoCatalogo.MensajeSolicitud("ESTADO NUEVO NO VALIDADO"));
    }
}

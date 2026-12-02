namespace Ibr.Application.Ceses;

/// <summary>
/// Motor de expedientes de cese/liquidación. Toda escritura exige el guard de suplantación.
/// Un expediente corresponde a una relación laboral concreta y conserva su fotografía.
/// </summary>
public interface ICesadoService
{
    Task<IReadOnlyList<CesadoExpedienteResumenDto>> ListAsync(
        string? term,
        string? estado,
        bool incluirInactivos,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedientePageDto> SearchAsync(
        CesadoExpedienteQuery query,
        CancellationToken cancellationToken = default);

    Task<CesesAuditoriaPageDto> SearchAuditoriaAsync(
        CesesAuditoriaQuery query,
        CancellationToken cancellationToken = default);

    Task<CesesDashboardDto> GetDashboardAsync(
        CesesDashboardQuery query,
        CancellationToken cancellationToken = default);

    Task<CesesConciliacionPageDto> SearchConciliacionAsync(
        CesesConciliacionQuery query,
        CancellationToken cancellationToken = default);

    Task<CesadoDuplicadoDto> CheckDuplicateAsync(
        int employeeId,
        DateOnly fechaIngreso,
        DateOnly fechaCese,
        int? companyId,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto?> GetAsync(int cesadoProcesoId, CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto?> GetAsync(
        int cesadoProcesoId,
        bool includeFinancial,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> CreateAsync(CrearCesadoRequest request, CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> CreateFromBukAsync(
        CrearCesadoDesdeBukRequest request,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> UpdateAsync(int cesadoProcesoId, ActualizarCesadoRequest request, CancellationToken cancellationToken = default);

    Task DeactivateAsync(int cesadoProcesoId, DesactivarCesadoRequest request, CancellationToken cancellationToken = default);

    Task<DiagnosticoExpedientesDto> DiagnoseAsync(CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> ConfirmarLiberacionAsync(
        int cesadoProcesoId,
        ConfirmarLiberacionRequest request,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> ConfirmarAusenciaActivosAsync(
        int cesadoProcesoId,
        ConfirmarAusenciaActivosRequest request,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> ActualizarLiquidacionAsync(
        int cesadoProcesoId,
        ActualizarLiquidacionRequest request,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> RegistrarGestionFinanzasAsync(
        int cesadoProcesoId,
        RegistrarGestionFinanzasRequest request,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> RegistrarPagoAsync(
        int cesadoProcesoId,
        RegistrarPagoRequest request,
        CancellationToken cancellationToken = default);

    Task<CesadoExpedienteDetalleDto> CorregirPagoAsync(
        int cesadoProcesoId,
        CorregirPagoRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Búsqueda y refresco individual desde BUK. No escribe en BUK ni dispara sincronizaciones generales.
/// </summary>
public interface IBukEmployeeIndividualService
{
    Task<IReadOnlyList<BukEmpleadoLocalDto>> SearchLocalAsync(string term, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BukEmpleadoLocalDto>> SearchLocalAsync(
        string? term,
        string? documentType,
        string? documentNumber,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BukConnectionDto>> ListBukConnectionsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BukVinculoDto>> FindLinksAsync(
        int connectionId,
        string documentNumber,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BukVinculoDto>> FindLinksAsync(
        int connectionId,
        string documentType,
        string documentNumber,
        CancellationToken cancellationToken = default);

    Task<BukRefrescoResultDto> RefreshAsync(
        int connectionId,
        int employeeId,
        CancellationToken cancellationToken = default);
}

/// <summary>Cliente de solo lectura de Zoho CRM v8 para el Kardex y las solicitudes.</summary>
public interface IZohoKardexReader
{
    Task<IReadOnlyList<ZohoKardexDto>> SearchKardexAsync(string documentNumber, CancellationToken cancellationToken = default);

    Task<ZohoKardexDto?> GetKardexAsync(string zohoRecordId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TrasladoZohoDto>> SearchSolicitudesAsync(string documentNumber, CancellationToken cancellationToken = default);
}

public interface IZohoKardexSyncService
{
    Task<SincronizacionResultDto> SyncByDocumentAsync(string documentNumber, CancellationToken cancellationToken = default);
}

public interface IZohoTrasladoSyncService
{
    Task<SincronizacionResultDto> SyncByDocumentAsync(string documentNumber, CancellationToken cancellationToken = default);
}

public interface IActivoVerificacionService
{
    Task<VerificacionActivosResultDto> VerifyAsync(int cesadoProcesoId, CancellationToken cancellationToken = default);
}

public interface ILiberacionService
{
    Task<LiberacionEvaluacionDto> EvaluateAsync(int cesadoProcesoId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Diagnóstico puntual de solo lectura. Consulta BUK y Zoho en vivo, pero no escribe en ninguna
/// base ni modifica expedientes, Kardex o solicitudes.
/// </summary>
public interface ICesesDiagnosticoService
{
    Task<DiagnosticoCeseDto> DiagnoseExpedienteAsync(
        int cesadoProcesoId,
        int? connectionId = null,
        CancellationToken cancellationToken = default);

    Task<DiagnosticoCeseDto> DiagnoseDocumentoAsync(
        string documentNumber,
        int? connectionId = null,
        CancellationToken cancellationToken = default);
}

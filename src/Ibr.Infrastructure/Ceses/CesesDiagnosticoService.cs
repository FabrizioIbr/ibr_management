using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Ceses;

/// <summary>
/// Diagnóstico puntual de solo lectura. Usa los lectores de BUK/Zoho y las mismas reglas del
/// verificador y del evaluador de liberación; no sincroniza, no persiste y no modifica expedientes.
/// </summary>
internal sealed class CesesDiagnosticoService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IBukEmployeeIndividualService buk,
    IZohoKardexReader reader,
    TimeProvider clock) : ICesesDiagnosticoService
{
    public async Task<DiagnosticoCeseDto> DiagnoseExpedienteAsync(
        int cesadoProcesoId,
        int? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var expediente = await ExpedientesQuery(db)
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");

        return await BuildAsync(db, "Expediente", [expediente], null, connectionId, cancellationToken);
    }

    public async Task<DiagnosticoCeseDto> DiagnoseDocumentoAsync(
        string documentNumber,
        int? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = CesesEvaluador.NormalizeDocument(documentNumber);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new InvalidOperationException("Indica un documento válido.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var expedientes = await ExpedientesQuery(db)
            .Where(item => item.Employee.DocumentNumber == normalized)
            .OrderByDescending(item => item.FechaCese)
            .ThenByDescending(item => item.CesadoProcesoID)
            .ToListAsync(cancellationToken);

        return await BuildAsync(db, "Documento", expedientes, normalized, connectionId, cancellationToken);
    }

    private static IQueryable<CesadoProceso> ExpedientesQuery(IbrDbContext db) =>
        db.CesadoProcesos.AsNoTracking()
            .Include(item => item.Employee)
            .Include(item => item.Company)
            .Include(item => item.Activos)
            .Include(item => item.Traslados)
            .AsSplitQuery();

    private async Task<DiagnosticoCeseDto> BuildAsync(
        IbrDbContext db,
        string modo,
        IReadOnlyList<CesadoProceso> expedientes,
        string? requestedDocument,
        int? connectionId,
        CancellationToken cancellationToken)
    {
        var primary = expedientes.FirstOrDefault();
        var document = CesesEvaluador.NormalizeDocument(primary?.Employee.DocumentNumber ?? requestedDocument);
        var errors = new List<string>();
        var ambiguities = new List<string>();

        var employees = string.IsNullOrWhiteSpace(document)
            ? []
            : await db.Employees.AsNoTracking()
                .Where(item => item.DocumentNumber == document)
                .ToListAsync(cancellationToken);
        var employee = primary?.Employee ?? employees.FirstOrDefault();
        var companyName = primary?.Company?.Name;
        if (companyName is null && employee?.CompanyId is { } companyId)
        {
            companyName = await db.Companies.AsNoTracking()
                .Where(item => item.CompanyId == companyId)
                .Select(item => item.Name)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var localKardex = string.IsNullOrWhiteSpace(document)
            ? []
            : await db.ZohoKardexes.AsNoTracking()
                .Include(item => item.Detalles)
                .Where(item => item.DocumentNumber == document)
                .ToListAsync(cancellationToken);
        var localSolicitudes = string.IsNullOrWhiteSpace(document)
            ? []
            : await db.TrasladosActivos.AsNoTracking()
                .Where(item => item.NumeroDocumento == document)
                .ToListAsync(cancellationToken);

        var resolvedConnectionId = await ResolveConnectionIdAsync(db, connectionId, cancellationToken);
        var bukLinks = new List<BukVinculoDto>();
        if (string.IsNullOrWhiteSpace(document))
        {
            errors.Add("No hay documento local para consultar BUK ni Zoho.");
        }
        else if (resolvedConnectionId is null)
        {
            errors.Add("No hay una conexión BUK habilitada. Indica connectionId o configura la integración.");
        }
        else
        {
            try
            {
                bukLinks = (await buk.FindLinksAsync(resolvedConnectionId.Value, document, cancellationToken)).ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                errors.Add($"No se pudo consultar BUK: {exception.Message}");
            }
        }

        IReadOnlyList<ZohoKardexDto>? liveKardex = null;
        string? kardexError = null;
        if (!string.IsNullOrWhiteSpace(document))
        {
            try
            {
                liveKardex = await reader.SearchKardexAsync(document, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                kardexError = exception.Message;
                errors.Add($"No se pudo consultar el Kardex de Zoho: {exception.Message}");
            }
        }

        IReadOnlyList<TrasladoZohoDto>? liveSolicitudes = null;
        string? solicitudError = null;
        if (!string.IsNullOrWhiteSpace(document))
        {
            try
            {
                liveSolicitudes = await reader.SearchSolicitudesAsync(document, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                solicitudError = exception.Message;
                errors.Add($"No se pudieron consultar las solicitudes de Zoho: {exception.Message}");
            }
        }

        var kardexSource = liveKardex is not null
            ? liveKardex.Select(MapKardex).ToList()
            : localKardex;
        var solicitudSource = liveSolicitudes is not null
            ? liveSolicitudes.Select(MapSolicitud).ToList()
            : localSolicitudes;

        if (liveKardex is null && localKardex.Count > 0)
        {
            errors.Add("Se evaluó el Kardex con el snapshot local porque Zoho no respondió.");
        }

        if (liveSolicitudes is null && localSolicitudes.Count > 0)
        {
            errors.Add("Se evaluaron las solicitudes con el snapshot local porque Zoho no respondió.");
        }

        var bukItems = bukLinks.Select(link => MapBuk(link, null)).ToList();
        if (bukLinks.Count > 1)
        {
            ambiguities.Add($"BUK devolvió {bukLinks.Count} vínculos para el documento; revisa cuál corresponde al expediente.");
        }

        if (expedientes.Count > 1)
        {
            ambiguities.Add($"Existen {expedientes.Count} expedientes para el documento (posible reingreso o duplicado).");
            if (solicitudSource.Any(item => item.CesadoID is null))
            {
                ambiguities.Add("Hay solicitudes sin asociación inequívoca a un expediente.");
            }
        }

        var expedienteItems = new List<DiagnosticoExpedienteDto>(expedientes.Count);
        foreach (var expediente in expedientes)
        {
            var verification = CesesEvaluador.EvaluarActivos(
                expediente,
                kardexSource,
                solicitudSource,
                kardexError is not null,
                kardexError,
                solicitudError is not null,
                solicitudError,
                expediente.EstadoVerificacionActivos,
                expediente.TieneActivoVerificado == true);

            var relation = FindRelation(bukItems, expediente);
            if (relation is null && bukLinks.Count > 0 && expediente.FechaIngreso is not null)
            {
                ambiguities.Add($"El expediente {expediente.CesadoProcesoID} no tiene un vínculo BUK con la misma fecha de ingreso.");
            }

            var equipos = BuildEquipos(kardexSource, verification);
            var relevantes = verification.SolicitudesRelevantes.Select(item => MapSolicitud(item, "Evaluación", true)).ToList();
            var descartadas = solicitudSource
                .Where(item => !verification.SolicitudesRelevantes.Contains(item))
                .Select(item => new DiagnosticoSolicitudDescartadaDto
                {
                    ZohoRecordId = item.ZohoRecordId,
                    NroSolicitud = item.NroSolicitud,
                    EstadoGeneral = item.EstadoGeneral,
                    Motivo = MotivoDescarteSolicitud(expediente, item)
                })
                .ToList();

            var evaluationCesado = BuildEvaluationCesado(expediente, verification, solicitudSource);
            var liberacion = CesesEvaluador.EvaluarLiberacion(evaluationCesado);

            var discrepancies = verification.Discrepancias.ToList();
            AddDeclaredDiscrepancies(discrepancies, expediente, verification);
            AddBukDiscrepancies(discrepancies, expediente, relation, bukLinks);
            AddSnapshotDiscrepancies(discrepancies, liveKardex, liveSolicitudes, localKardex, localSolicitudes);

            var observations = verification.Observaciones.ToList();
            var motivos = new List<string>
            {
                $"Kardex considerados: {verification.KardexTotal}; equipos relevantes: {verification.ActivosTotal}.",
                $"Solicitudes relevantes: {verification.SolicitudesTotal}; resueltas: {liberacion.SolicitudesResueltas}.",
                $"Estado de activos: {verification.Estado}.",
                $"Liberación administrativa: {(liberacion.NoRequiereLiberacionPorActivos ? "no requerida" : liberacion.PuedeProponerLiberacion ? "propuesta viable" : "no propuesta")}."
            };
            if (liberacion.Pendientes.Count > 0)
            {
                motivos.Add($"Pendientes: {string.Join("; ", liberacion.Pendientes)}.");
            }

            expedienteItems.Add(new DiagnosticoExpedienteDto
            {
                CesadoProcesoID = expediente.CesadoProcesoID,
                EmployeeID = expediente.EmployeeID,
                Documento = document,
                FechaIngreso = expediente.FechaIngreso,
                FechaCese = expediente.FechaCese,
                CompanyID = expediente.CompanyID,
                CompanyName = expediente.Company?.Name ?? companyName,
                EstadoGeneral = expediente.EstadoGeneral,
                EstadoVerificacionBUK = expediente.EstadoVerificacionBUK,
                EstadoVerificacionActivos = expediente.EstadoVerificacionActivos,
                TieneActivoEmpresa = expediente.TieneActivoEmpresa,
                TieneActivoVerificado = expediente.TieneActivoVerificado,
                SeguimientoActivo = expediente.SeguimientoActivo,
                Origen = expediente.Origen,
                ObservacionVerificacion = expediente.ObservacionVerificacion,
                RelacionIdentificada = relation,
                Verificacion = new VerificacionActivosResultDto
                {
                    CesadoProcesoID = expediente.CesadoProcesoID,
                    EstadoVerificacion = verification.Estado,
                    TieneActivoVerificado = verification.TieneActivoVerificado,
                    TieneActivoEmpresa = verification.TieneActivoEmpresa,
                    ActivosTotal = verification.ActivosTotal,
                    ActivosPendientes = verification.ActivosPendientes,
                    ActivosDesasignados = verification.ActivosDesasignados,
                    KardexTotal = verification.KardexTotal,
                    SolicitudesTotal = verification.SolicitudesTotal,
                    Discrepancias = verification.Discrepancias,
                    Observaciones = verification.Observaciones
                },
                Liberacion = liberacion,
                Equipos = equipos,
                SolicitudesRelevantes = relevantes,
                SolicitudesDescartadas = descartadas,
                Discrepancias = discrepancies,
                Observaciones = observations,
                MotivosResultado = motivos
            });
        }

        return new DiagnosticoCeseDto
        {
            Modo = modo,
            Documento = string.IsNullOrWhiteSpace(document) ? null : document,
            CesadoProcesoID = expedientes.Count == 1 ? expedientes[0].CesadoProcesoID : null,
            GeneradoEl = clock.UtcStamp(),
            Empleado = employee is null
                ? null
                : new DiagnosticoEmpleadoDto
                {
                    EmployeeID = employee.EmployeeId,
                    Documento = employee.DocumentNumber,
                    Nombre = employee.FullName,
                    Status = employee.Status,
                    HireDate = employee.HireDate,
                    FechaCese = employee.FechaCese,
                    MotivoCese = employee.MotivoCese,
                    CompanyID = employee.CompanyId,
                    CompanyName = companyName,
                    Expedientes = expedientes.Count
                },
            Expedientes = expedienteItems,
            Buk = bukItems,
            KardexZoho = (liveKardex ?? []).Select(item => MapKardexInfo(item, "Zoho")).ToList(),
            KardexLocal = localKardex.Select(item => MapKardexInfo(item, "Local")).ToList(),
            SolicitudesZoho = (liveSolicitudes ?? []).Select(item => MapSolicitud(item, "Zoho", null)).ToList(),
            SolicitudesLocales = localSolicitudes.Select(MapSolicitudLocal).ToList(),
            AsociacionesAmbiguas = ambiguities.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Errores = errors.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    private static async Task<int?> ResolveConnectionIdAsync(
        IbrDbContext db,
        int? connectionId,
        CancellationToken cancellationToken)
    {
        if (connectionId is > 0) return connectionId;
        return await db.IntegrationConnections.AsNoTracking()
            .Where(item => item.Provider == IntegrationProvider.Buk && item.IsEnabled)
            .OrderBy(item => item.ConnectionId)
            .Select(item => (int?)item.ConnectionId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static DiagnosticoBukItemDto? FindRelation(
        IReadOnlyList<DiagnosticoBukItemDto> links,
        CesadoProceso expediente)
    {
        if (expediente.FechaIngreso is null) return null;
        var matches = links
            .Where(link => link.FechaIngreso == expediente.FechaIngreso
                           && (expediente.FechaCese is null || link.FechaCese == expediente.FechaCese))
            .ToList();
        if (matches.Count != 1) return null;
        return new DiagnosticoBukItemDto
        {
            EmployeeID = matches[0].EmployeeID,
            CompanyID = matches[0].CompanyID,
            Documento = matches[0].Documento,
            Nombre = matches[0].Nombre,
            Status = matches[0].Status,
            FechaIngreso = matches[0].FechaIngreso,
            FechaCese = matches[0].FechaCese,
            MotivoCese = matches[0].MotivoCese,
            Activo = matches[0].Activo,
            Cesado = matches[0].Cesado,
            ExisteLocalmente = matches[0].ExisteLocalmente,
            CoincideConExpediente = true
        };
    }

    private static DiagnosticoBukItemDto MapBuk(BukVinculoDto link, bool? coincide) => new()
    {
        EmployeeID = link.EmployeeID,
        CompanyID = link.CompanyID,
        Documento = link.Documento,
        Nombre = link.Nombre,
        Status = link.Status,
        FechaIngreso = link.FechaIngreso,
        FechaCese = link.FechaCese,
        MotivoCese = link.MotivoCese,
        Activo = link.Activo,
        Cesado = link.Cesado,
        ExisteLocalmente = link.ExisteLocalmente,
        CoincideConExpediente = coincide
    };

    private static IReadOnlyList<DiagnosticoEquipoDto> BuildEquipos(
        IReadOnlyList<ZohoKardex> kardexes,
        EvaluacionActivos verification) =>
        kardexes.SelectMany(kardex => kardex.Detalles.Select(detail =>
        {
            var included = verification.DetallesRelevantes.Contains(detail);
            return new DiagnosticoEquipoDto
            {
                KardexRecordId = kardex.ZohoRecordId,
                DetalleRecordId = detail.ZohoDetalleRecordId,
                TipoActivo = detail.TipoActivo,
                IdentificadorActivo = detail.IdentificadorActivo,
                NumeroSerie = detail.NumeroSerie,
                EstatusActivo = detail.EstatusActivo,
                FechaAsignacion = detail.FechaAsignacion,
                FechaDesasignacion = detail.FechaDesasignacion,
                AsignacionEn = detail.AsignacionEn,
                Observaciones = detail.Observaciones,
                Incluido = included,
                MotivoDescarte = included ? null : "Fuera de la relación laboral o sin fechas compatibles."
            };
        })).ToList();

    private static CesadoProceso BuildEvaluationCesado(
        CesadoProceso expediente,
        EvaluacionActivos verification,
        IReadOnlyList<TrasladoActivos> solicitudes) => new()
    {
        CesadoProcesoID = expediente.CesadoProcesoID,
        EmployeeID = expediente.EmployeeID,
        FechaIngreso = expediente.FechaIngreso,
        FechaCese = expediente.FechaCese,
        CompanyID = expediente.CompanyID,
        TieneActivoEmpresa = expediente.TieneActivoEmpresa,
        EstadoVerificacionActivos = verification.Estado,
        TieneActivoVerificado = verification.TieneActivoVerificado,
        Activos = verification.DetallesRelevantes.Select(detail => new CesadoProcesoActivo
        {
            CesadoProcesoID = expediente.CesadoProcesoID,
            TipoActivo = detail.TipoActivo,
            IdentificadorActivo = detail.IdentificadorActivo,
            NumeroSerie = detail.NumeroSerie,
            EstadoActivo = detail.EstatusActivo,
            FechaAsignacion = detail.FechaAsignacion,
            FechaDesasignacion = detail.FechaDesasignacion,
            EstadoVerificacion = CesesEvaluador.EstadoVerificacionActivo(detail.EstatusActivo, verification.Estado)
        }).ToList(),
        Traslados = solicitudes.ToList()
    };

    private static void AddDeclaredDiscrepancies(
        ICollection<string> discrepancies,
        CesadoProceso expediente,
        EvaluacionActivos verification)
    {
        if (expediente.TieneActivoEmpresa && verification.Estado == CesadoProcesoEstado.SinActivosConfirmados)
        {
            discrepancies.Add("El Excel declaró activos, pero Zoho no registra activos para este vínculo; se conserva la declaración solo para trazabilidad.");
        }
        else if (!expediente.TieneActivoEmpresa
                 && verification.Estado is CesadoProcesoEstado.ConActivos or CesadoProcesoEstado.EnDevolucion)
        {
            discrepancies.Add("El Excel declaró sin activos, pero Zoho muestra equipos asignados o en devolución.");
        }
        else if (expediente.TieneActivoEmpresa && verification.Estado == CesadoProcesoEstado.SinEvidencia)
        {
            discrepancies.Add("El Excel declaró activos y Zoho no tiene evidencia suficiente; no se asume ausencia.");
        }
        else if (!expediente.TieneActivoEmpresa && verification.Estado == CesadoProcesoEstado.SinEvidencia)
        {
            discrepancies.Add("El Excel declaró sin activos; Zoho no tiene evidencia suficiente para confirmarlo.");
        }
    }

    private static void AddBukDiscrepancies(
        ICollection<string> discrepancies,
        CesadoProceso expediente,
        DiagnosticoBukItemDto? relation,
        IReadOnlyList<BukVinculoDto> links)
    {
        if (relation?.Activo == true)
        {
            discrepancies.Add("BUK reporta el vínculo como activo; no corresponde un expediente de cese oficial.");
        }

        if (relation is null && links.Count > 0 && expediente.FechaIngreso is not null)
        {
            discrepancies.Add("Ningún vínculo de BUK coincide con la fecha de ingreso del expediente.");
        }
    }

    private static void AddSnapshotDiscrepancies(
        ICollection<string> discrepancies,
        IReadOnlyList<ZohoKardexDto>? liveKardex,
        IReadOnlyList<TrasladoZohoDto>? liveSolicitudes,
        IReadOnlyList<ZohoKardex> localKardex,
        IReadOnlyList<TrasladoActivos> localSolicitudes)
    {
        if (liveKardex is not null && liveKardex.Count != localKardex.Count)
        {
            discrepancies.Add($"Kardex local: {localKardex.Count}; Kardex Zoho: {liveKardex.Count}. Puede requerir sincronización.");
        }

        if (liveSolicitudes is not null && liveSolicitudes.Count != localSolicitudes.Count)
        {
            discrepancies.Add($"Solicitudes locales: {localSolicitudes.Count}; solicitudes Zoho: {liveSolicitudes.Count}. Puede requerir sincronización.");
        }
    }

    private static string MotivoDescarteSolicitud(CesadoProceso expediente, TrasladoActivos solicitud)
    {
        if (SolicitudEstadoCatalogo.EsHuerfana(solicitud.EstadoGeneral)) return "SIN CONTABILIZAR: huérfana, no bloquea.";
        if (!SolicitudEstadoCatalogo.EsRelevante(solicitud.EstadoGeneral)) return "Estado no relevante para el flujo de liberación.";
        if (solicitud.CesadoID is not null && solicitud.CesadoID != expediente.CesadoProcesoID)
        {
            return $"Asociada al expediente {solicitud.CesadoID}.";
        }

        if (expediente.FechaIngreso is null || expediente.FechaCese is null) return "Sin fechas del expediente para asociar.";
        var stamp = solicitud.FechaHoraSolicitud ?? solicitud.FechaHoraAtencion;
        if (stamp is null) return "Sin fecha de solicitud/atención.";
        var fecha = PeruTime.PeruDate(stamp.Value);
        var from = expediente.FechaIngreso.Value.AddDays(-CesesEvaluador.DiasMargenAntesIngreso);
        var to = expediente.FechaCese.Value.AddDays(CesesEvaluador.DiasMargenDespuesCese);
        return fecha < from || fecha > to
            ? $"Fecha {fecha:yyyy-MM-dd} fuera de la relación laboral ({from:yyyy-MM-dd} a {to:yyyy-MM-dd})."
            : "No relevante.";
    }

    private static DiagnosticoKardexDto MapKardexInfo(ZohoKardexDto source, string origin) => new()
    {
        ZohoRecordId = source.ZohoRecordId,
        Documento = source.DocumentNumber,
        NombreCompleto = source.NombreCompleto,
        EstatusTrabajador = source.EstatusTrabajador,
        EstatusAtencion = source.EstatusAtencion,
        EstatusGeneralTrabajador = source.EstatusGeneralTrabajador,
        ValidacionFinanzas = source.ValidacionFinanzas,
        FechaIngreso = source.FechaIngreso,
        FechaCese = source.FechaCese,
        FechaLiberacionLiquidacion = source.FechaLiberacionLiquidacion,
        UltimaActividadZoho = source.ZohoLastActivityTime,
        EquiposTotal = source.Detalles.Count,
        Origen = origin
    };

    private static DiagnosticoKardexDto MapKardexInfo(ZohoKardex source, string origin) => new()
    {
        ZohoRecordId = source.ZohoRecordId,
        Documento = source.DocumentNumber,
        NombreCompleto = source.NombreCompleto,
        EstatusTrabajador = source.EstatusTrabajador,
        EstatusAtencion = source.EstatusAtencion,
        EstatusGeneralTrabajador = source.EstatusGeneralTrabajador,
        ValidacionFinanzas = source.ValidacionFinanzas,
        FechaIngreso = source.FechaIngreso,
        FechaCese = source.FechaCese,
        FechaLiberacionLiquidacion = source.FechaLiberacionLiquidacion,
        UltimaActividadZoho = source.ZohoLastActivityTime,
        EquiposTotal = source.Detalles.Count,
        Origen = origin
    };

    private static DiagnosticoSolicitudDto MapSolicitud(TrasladoZohoDto source, string origin, bool? relevant) => new()
    {
        ZohoRecordId = source.ZohoRecordId,
        NroSolicitud = source.NroSolicitud,
        TipoSolicitud = source.TipoSolicitud,
        DetalleSolicitud = source.DetalleSolicitud,
        EstadoGeneral = SolicitudEstadoCatalogo.Normalize(source.EstadoGeneral),
        FechaHoraSolicitud = source.FechaHoraSolicitud,
        FechaHoraAtencion = source.FechaHoraAtencion,
        Relevante = relevant ?? SolicitudEstadoCatalogo.EsRelevante(source.EstadoGeneral),
        Huerfana = SolicitudEstadoCatalogo.EsHuerfana(source.EstadoGeneral),
        MensajePublico = SolicitudEstadoCatalogo.MensajePublico(source.EstadoGeneral),
        Origen = origin
    };

    private static DiagnosticoSolicitudDto MapSolicitudLocal(TrasladoActivos source) => new()
    {
        ZohoRecordId = source.ZohoRecordId,
        NroSolicitud = source.NroSolicitud,
        TipoSolicitud = source.TipoSolicitud,
        DetalleSolicitud = source.DetalleSolicitud,
        EstadoGeneral = source.EstadoGeneral,
        FechaHoraSolicitud = source.FechaHoraSolicitud,
        FechaHoraAtencion = source.FechaHoraAtencion,
        CesadoID = source.CesadoID,
        Relevante = SolicitudEstadoCatalogo.EsRelevante(source.EstadoGeneral),
        Huerfana = SolicitudEstadoCatalogo.EsHuerfana(source.EstadoGeneral),
        MensajePublico = SolicitudEstadoCatalogo.MensajePublico(source.EstadoGeneral),
        Origen = "Local"
    };

    private static DiagnosticoSolicitudDto MapSolicitud(TrasladoActivos source, string origin, bool? relevant) => new()
    {
        ZohoRecordId = source.ZohoRecordId,
        NroSolicitud = source.NroSolicitud,
        TipoSolicitud = source.TipoSolicitud,
        DetalleSolicitud = source.DetalleSolicitud,
        EstadoGeneral = source.EstadoGeneral,
        FechaHoraSolicitud = source.FechaHoraSolicitud,
        FechaHoraAtencion = source.FechaHoraAtencion,
        CesadoID = source.CesadoID,
        Relevante = relevant ?? SolicitudEstadoCatalogo.EsRelevante(source.EstadoGeneral),
        Huerfana = SolicitudEstadoCatalogo.EsHuerfana(source.EstadoGeneral),
        MensajePublico = SolicitudEstadoCatalogo.MensajePublico(source.EstadoGeneral),
        Origen = origin
    };

    private static ZohoKardex MapKardex(ZohoKardexDto source) => new()
    {
        ZohoRecordId = source.ZohoRecordId,
        DocumentNumber = CesesEvaluador.NormalizeDocument(source.DocumentNumber),
        DocumentType = source.DocumentType,
        NombreCompleto = source.NombreCompleto,
        EstatusTrabajador = source.EstatusTrabajador,
        EstatusAtencion = source.EstatusAtencion,
        EstatusGeneralTrabajador = source.EstatusGeneralTrabajador,
        ValidacionFinanzas = source.ValidacionFinanzas,
        AsignadoEn = source.AsignadoEn,
        AsignadoEnSede = source.AsignadoEnSede,
        AsignadoEnDomicilio = source.AsignadoEnDomicilio,
        Sede = source.Sede,
        Linea = source.Linea,
        Departamento = source.Departamento,
        DetalleSolicitud = source.DetalleSolicitud,
        EstadoTI = source.EstadoTI,
        FechaIngreso = source.FechaIngreso,
        FechaCese = source.FechaCese,
        FechaLiberacionLiquidacion = source.FechaLiberacionLiquidacion,
        FechaRecepcionDocumento = source.FechaRecepcionDocumento,
        FechaRegistro = source.FechaRegistro,
        FechaNuevaSolicitud = source.FechaNuevaSolicitud,
        Correlativo = source.Correlativo,
        SolicitudReferencia = source.SolicitudReferencia,
        ValorActivoSoles = source.ValorActivoSoles,
        ZohoLastActivityTime = source.ZohoLastActivityTime,
        Detalles = source.Detalles.Select(detail => new ZohoKardexDetalle
        {
            ZohoDetalleRecordId = detail.ZohoDetalleRecordId,
            TipoActivo = detail.TipoActivo,
            IdentificadorActivo = detail.IdentificadorActivo,
            NumeroSerie = detail.NumeroSerie,
            EstatusActivo = detail.EstatusActivo,
            FechaAsignacion = detail.FechaAsignacion,
            FechaDesasignacion = detail.FechaDesasignacion,
            AsignacionEn = detail.AsignacionEn,
            Observaciones = detail.Observaciones,
            CreatedTime = detail.CreatedTime,
            ModifiedTime = detail.ModifiedTime
        }).ToList()
    };

    private TrasladoActivos MapSolicitud(TrasladoZohoDto source) => new()
    {
        ZohoRecordId = source.ZohoRecordId,
        Ticket = source.Ticket,
        NroSolicitud = source.NroSolicitud,
        Correlativo = source.Correlativo,
        TipoSolicitud = source.TipoSolicitud,
        DetalleSolicitud = source.DetalleSolicitud,
        FechaHoraSolicitud = source.FechaHoraSolicitud,
        FechaEstimadaAtencion = source.FechaEstimadaAtencion,
        SolicitanteNombre = source.SolicitanteNombre ?? source.NombreCompleto,
        SolicitanteCorreo = source.SolicitanteCorreo,
        TipoDocumento = source.DocumentType,
        NumeroDocumento = CesesEvaluador.NormalizeDocument(source.DocumentNumber),
        NombreCompleto = source.NombreCompleto,
        EstadoGeneral = SolicitudEstadoCatalogo.Normalize(source.EstadoGeneral),
        EstadoFecha = source.FechaHoraAtencion ?? source.FechaHoraSolicitud ?? source.ZohoLastActivityTime,
        SubtipoSolicitud = source.SubtipoSolicitud,
        TipoSolicitudSede = source.TipoSolicitudSede,
        EstadoRevision = source.EstadoRevision,
        EstadoTI = source.EstadoTI,
        ConfirmacionTI = source.ConfirmacionTI,
        CasoResuelto = source.CasoResuelto,
        MotivoCambio = source.MotivoCambio,
        MotivoDesestimiento = source.MotivoDesestimiento,
        SedeAsignacion = source.SedeAsignacion,
        ParaSerAsignadoEn = source.ParaSerAsignadoEn,
        CondicionActivo = source.CondicionActivo,
        EquipoAEntregarORecoger = source.EquipoAEntregarORecoger,
        OrigenTraslado = source.OrigenTraslado,
        DestinoTraslado = source.DestinoTraslado,
        BienATrasladar = source.BienATrasladar,
        Cantidad = source.Cantidad,
        ZohoKardexRecordId = source.ZohoKardexRecordId,
        ZohoNumeroSolicitudRecordId = source.ZohoNumeroSolicitudRecordId,
        ZohoControlActivoRecordId = source.ZohoControlActivoRecordId,
        FechaHoraAtencion = source.FechaHoraAtencion,
        FechaHoraDesestimiento = source.FechaHoraDesestimiento,
        FechaRechazo = source.FechaRechazo,
        FechaCargosATI = source.FechaCargosATI,
        FechaCargosAFinanzas = source.FechaCargosAFinanzas,
        FechaLiberacionFinanzas = source.FechaLiberacionFinanzas,
        FechaCese = source.FechaCese,
        FechaIngreso = source.FechaIngreso,
        FechaReporteRemuneraciones = source.FechaReporteRemuneraciones,
        FechaEnvioMacroRemuneraciones = source.FechaEnvioMacroRemuneraciones,
        FechaPagoLiquidacion = source.FechaPagoLiquidacion,
        FechaVerificacionInventario = source.FechaVerificacionInventario,
        FechaInicialVerificacionKardex = source.FechaInicialVerificacionKardex,
        VerificacionInicialKardex = source.VerificacionInicialKardex,
        VerificacionInventario = source.VerificacionInventario,
        CoordinacionColaborador = source.CoordinacionColaborador,
        ZohoLastActivityTime = source.ZohoLastActivityTime,
        CreadoEl = clock.UtcStamp()
    };
}

using System.Globalization;
using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Ceses;

internal sealed class CesadoService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    ILiberacionService liberacion,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard,
    IBukEmployeeIndividualService? buk = null) : ICesadoService
{
    private const int IbrCompanyId = 2;
    public async Task<IReadOnlyList<CesadoExpedienteResumenDto>> ListAsync(
        string? term,
        string? estado,
        bool incluirInactivos,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.CesadoProcesos.AsNoTracking()
            .Include(item => item.Employee)
            .Include(item => item.Company)
            .Include(item => item.Activos)
            .Include(item => item.Traslados)
            .AsSplitQuery()
            .AsQueryable();
        if (!incluirInactivos) query = query.Where(item => item.SeguimientoActivo);
        if (!string.IsNullOrWhiteSpace(estado))
        {
            query = query.Where(item => item.EstadoGeneral == estado);
        }

        var items = await query
            .OrderByDescending(item => item.FechaCese)
            .ThenByDescending(item => item.CesadoProcesoID)
            .Take(500)
            .ToListAsync(cancellationToken);

        var normalizedTerm = term?.Trim();
        return items
            .Where(item => string.IsNullOrWhiteSpace(normalizedTerm)
                           || (item.Employee.FullName ?? string.Empty).Contains(normalizedTerm, StringComparison.OrdinalIgnoreCase)
                           || (item.Employee.DocumentNumber ?? string.Empty).Contains(normalizedTerm, StringComparison.OrdinalIgnoreCase)
                           || item.EmployeeID.ToString() == normalizedTerm)
            .Select(MapResumen)
            .ToList();
    }

    public async Task<CesesDashboardDto> GetDashboardAsync(
        CesesDashboardQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var filtered = db.CesadoProcesos.AsNoTracking().AsQueryable();
        if (query.CompanyID is { } companyId) filtered = filtered.Where(item => item.CompanyID == companyId);
        if (query.SeguimientoActivo is { } seguimiento) filtered = filtered.Where(item => item.SeguimientoActivo == seguimiento);
        if (!string.IsNullOrWhiteSpace(query.Periodo))
        {
            var periodo = query.Periodo.Trim();
            filtered = filtered.Where(item => item.Periodo != null && item.Periodo.Contains(periodo));
        }
        if (query.FechaCeseDesde is { } desde) filtered = filtered.Where(item => item.FechaCese != null && item.FechaCese >= desde);
        if (query.FechaCeseHasta is { } hasta) filtered = filtered.Where(item => item.FechaCese != null && item.FechaCese <= hasta);
        if (!string.IsNullOrWhiteSpace(query.Origen))
        {
            var origen = query.Origen.Trim();
            filtered = filtered.Where(item => item.Origen == origen);
        }

        var rows = await filtered.Select(item => new
        {
            item.FechaCese,
            item.EstadoGeneral,
            item.EstadoVerificacionActivos,
            item.TieneActivoEmpresa,
            item.TieneActivoVerificado,
            item.Liquidacion,
            item.FechaPago,
            item.FechaLiberacionAdmin,
            ActivosTotal = item.Activos.Count,
            ActivosPendientes = item.Activos.Count(activo =>
                activo.EstadoActivo == ZohoKardexEstado.Asignado
                || activo.EstadoActivo == ZohoKardexEstado.AsignadoTemporal)
        }).ToListAsync(cancellationToken);

        var pendingVerification = rows.Count(row => string.Equals(row.EstadoVerificacionActivos, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase));
        var withAssets = rows.Where(row => row.TieneActivoVerificado == true && row.ActivosPendientes > 0).ToList();
        var liberations = rows.Count(row => string.Equals(row.EstadoVerificacionActivos, CesadoProcesoEstado.SinActivosConfirmados, StringComparison.OrdinalIgnoreCase)
                                             && row.FechaLiberacionAdmin is null
                                             && row.ActivosTotal > 0);
        var liquidationsWithoutPayment = query.IncludeFinancial
            ? rows.Count(row => row.Liquidacion == true && row.FechaPago is null)
            : 0;
        var payments = query.IncludeFinancial ? rows.Count(row => row.FechaPago is not null) : 0;

        var culture = CultureInfo.GetCultureInfo("es-PE");
        var monthly = rows
            .Where(row => row.FechaCese is not null)
            .GroupBy(row => new { row.FechaCese!.Value.Year, row.FechaCese.Value.Month })
            .OrderBy(group => group.Key.Year).ThenBy(group => group.Key.Month)
            .Select(group => new CesesDashboardSeriesItem
            {
                Label = new DateOnly(group.Key.Year, group.Key.Month, 1).ToString("MMM yyyy", culture),
                Total = group.Count()
            }).ToList();

        var states = rows
            .GroupBy(row => row.EstadoGeneral)
            .Select(group => new CesesDashboardSeriesItem
            {
                Label = group.Key switch
                {
                    "EnVerificacion" => "En verificación",
                    "Verificado" => "Verificado",
                    _ => group.Key
                },
                Total = group.Count()
            })
            .OrderByDescending(item => item.Total).ToList();

        var assetGroups = rows.GroupBy(row => row.EstadoVerificacionActivos switch
        {
            var state when string.Equals(state, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase) => "Pendiente de verificar",
            var state when string.Equals(state, CesadoProcesoEstado.ConActivos, StringComparison.OrdinalIgnoreCase) => "Activos pendientes",
            var state when string.Equals(state, CesadoProcesoEstado.EnDevolucion, StringComparison.OrdinalIgnoreCase) => "Devolución registrada",
            var state when string.Equals(state, CesadoProcesoEstado.SinActivosConfirmados, StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, CesadoProcesoEstado.Liberado, StringComparison.OrdinalIgnoreCase) => "Sin activos confirmados",
            var state when string.Equals(state, CesadoProcesoEstado.Discrepancia, StringComparison.OrdinalIgnoreCase) => "Requiere revisión",
            _ => "Sin evidencia suficiente"
        }).Select(group => new CesesDashboardSeriesItem { Label = group.Key, Total = group.Count() }).ToList();

        var financial = !query.IncludeFinancial ? [] : rows.GroupBy(row => row.FechaPago is not null ? "Pago registrado"
            : row.Liquidacion == null ? "Pendiente de evaluación"
            : row.Liquidacion == true ? "Corresponde sin pago"
            : "No corresponde").Select(group => new CesesDashboardSeriesItem { Label = group.Key, Total = group.Count() }).ToList();

        return new CesesDashboardDto
        {
            IncluyeFinanzas = query.IncludeFinancial,
            Indicadores = new CesesDashboardIndicadoresDto
            {
                EnSeguimiento = rows.Count,
                PendientesVerificacion = pendingVerification,
                ExtrabajadoresConActivos = withAssets.Count,
                EquiposPendientes = withAssets.Sum(row => row.ActivosPendientes),
                LiberacionesPendientes = liberations,
                LiquidacionesSinPago = liquidationsWithoutPayment,
                PagosRegistrados = payments
            },
            CesesPorMes = monthly,
            Estados = states,
            Activos = assetGroups,
            Financiero = financial,
            Atencion = new CesesDashboardAtencionDto
            {
                PendientesVerificacion = pendingVerification,
                Discrepancias = rows.Count(row => string.Equals(row.EstadoVerificacionActivos, CesadoProcesoEstado.Discrepancia, StringComparison.OrdinalIgnoreCase)),
                ActivosPendientes = withAssets.Count,
                LiberacionesPendientes = liberations,
                LiquidacionesSinPago = liquidationsWithoutPayment
            }
        };
    }
    public async Task<CesesConciliacionPageDto> SearchConciliacionAsync(
        CesesConciliacionQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var filtered = db.CesadoProcesos.AsNoTracking()
            .Include(item => item.Employee)
            .Include(item => item.Activos)
            .Include(item => item.Traslados)
            .AsSplitQuery()
            .AsQueryable();
        if (query.CompanyID is { } companyId) filtered = filtered.Where(item => item.CompanyID == companyId);
        if (query.SeguimientoActivo is { } seguimiento) filtered = filtered.Where(item => item.SeguimientoActivo == seguimiento);
        if (!string.IsNullOrWhiteSpace(query.Term))
        {
            var term = query.Term.Trim();
            filtered = filtered.Where(item => item.Employee.FullName.Contains(term)
                                             || (item.Employee.DocumentNumber != null && item.Employee.DocumentNumber.Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(query.TipoDocumento))
        {
            var tipo = query.TipoDocumento.Trim();
            filtered = filtered.Where(item => item.Employee.DocumentType == tipo);
        }
        if (!string.IsNullOrWhiteSpace(query.Periodo))
        {
            var periodo = query.Periodo.Trim();
            filtered = filtered.Where(item => item.Periodo != null && item.Periodo.Contains(periodo));
        }
        if (!string.IsNullOrWhiteSpace(query.Origen))
        {
            var origen = query.Origen.Trim();
            filtered = filtered.Where(item => item.Origen == origen);
        }
        if (!string.IsNullOrWhiteSpace(query.EstadoVerificacionBUK))
        {
            var estado = query.EstadoVerificacionBUK.Trim();
            filtered = filtered.Where(item => item.EstadoVerificacionBUK == estado);
        }
        if (!string.IsNullOrWhiteSpace(query.EstadoVerificacionActivos))
        {
            var estado = query.EstadoVerificacionActivos.Trim();
            filtered = filtered.Where(item => item.EstadoVerificacionActivos == estado);
        }

        var candidates = await filtered
            .OrderByDescending(item => item.FechaCese)
            .ThenByDescending(item => item.CesadoProcesoID)
            .ToListAsync(cancellationToken);

        var documents = candidates.Select(item => item.Employee.DocumentNumber)
            .Where(document => !string.IsNullOrWhiteSpace(document))
            .Distinct()
            .ToList();
        var unassociated = documents.Count == 0
            ? new Dictionary<string, int>()
            : await db.TrasladosActivos.AsNoTracking()
                .Where(item => item.NumeroDocumento != null
                               && documents.Contains(item.NumeroDocumento)
                               && item.CesadoID == null)
                .GroupBy(item => item.NumeroDocumento!)
                .Select(group => new { Documento = group.Key, Total = group.Count() })
                .ToDictionaryAsync(item => item.Documento, item => item.Total, cancellationToken);

        var duplicateKeys = candidates
            .Where(item => item.FechaIngreso is not null && item.FechaCese is not null)
            .GroupBy(item => (item.EmployeeID, item.FechaIngreso, item.FechaCese))
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();

        var classified = candidates.Select(item =>
        {
            var unassociatedCount = item.Employee.DocumentNumber is { } document
                && unassociated.TryGetValue(document, out var count) ? count : 0;
            var isDuplicate = item.FechaIngreso is not null && item.FechaCese is not null
                              && duplicateKeys.Contains((item.EmployeeID, item.FechaIngreso, item.FechaCese));
            return ClasificarConciliacion(item, unassociatedCount, isDuplicate, query.IncludeFinancial);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(query.EstadoConciliacion))
        {
            classified = classified.Where(item => string.Equals(item.EstadoConciliacion, query.EstadoConciliacion.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (!string.IsNullOrWhiteSpace(query.TipoDiscrepancia))
        {
            var tipo = query.TipoDiscrepancia.Trim();
            classified = classified.Where(item => item.TiposDiscrepancia.Any(value => value.Contains(tipo, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var indicators = new CesesConciliacionIndicadoresDto
        {
            PendientesVerificar = classified.Count(item => item.EstadoConciliacion == "Pendiente"),
            Discrepancias = classified.Count(item => item.EstadoConciliacion == "Discrepancia"),
            SinEvidencia = classified.Count(item => item.EstadoConciliacion == "Sin evidencia"),
            Conciliados = classified.Count(item => item.EstadoConciliacion == "Conciliado")
        };

        var sorted = (query.SortBy?.Trim().ToLowerInvariant(), query.SortDescending) switch
        {
            ("colaborador", false) => classified.OrderBy(item => item.EmpleadoNombre),
            ("colaborador", true) => classified.OrderByDescending(item => item.EmpleadoNombre),
            ("fechacese", false) => classified.OrderBy(item => item.FechaCese),
            ("fechacese", true) => classified.OrderByDescending(item => item.FechaCese),
            ("origen", false) => classified.OrderBy(item => item.Origen),
            ("origen", true) => classified.OrderByDescending(item => item.Origen),
            ("activos", false) => classified.OrderBy(item => item.EstadoVerificacionActivos),
            ("activos", true) => classified.OrderByDescending(item => item.EstadoVerificacionActivos),
            ("estado", false) => classified.OrderBy(item => item.EstadoConciliacion),
            ("estado", true) => classified.OrderByDescending(item => item.EstadoConciliacion),
            _ => classified.OrderByDescending(item => item.FechaCese)
        };
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        return new CesesConciliacionPageDto
        {
            Total = classified.Count,
            Page = page,
            PageSize = pageSize,
            Indicadores = indicators,
            Items = sorted.Skip((page - 1) * pageSize).Take(pageSize).ToList()
        };
    }
    public async Task<CesesAuditoriaPageDto> SearchAuditoriaAsync(
        CesesAuditoriaQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var financialFields = new[]
        {
            "Liquidacion", "NetoLbs", "TieneDescuentoEquipo", "ComentariosRemuneraciones",
            "FechaEnvioListaFinanzas", "MacrosEnviadasFinanzas", "FechaEnvioMacrosFinanzas", "FechaPago", "EnviadoPorPlataforma"
        };

        var eventsQuery = db.CesadoProcesoHistoriales.AsNoTracking()
            .Where(item => query.IncludeFinancial
                           || (item.TipoEvento != TipoEventoCatalogo.Pago
                               && (item.Campo == null || !financialFields.Contains(item.Campo))));
        if (query.CesadoProcesoID is { } cesadoId) eventsQuery = eventsQuery.Where(item => item.CesadoProcesoID == cesadoId);
        if (query.CompanyID is { } companyId) eventsQuery = eventsQuery.Where(item => item.CesadoProceso.CompanyID == companyId);
        if (!string.IsNullOrWhiteSpace(query.Term))
        {
            var term = query.Term.Trim();
            eventsQuery = eventsQuery.Where(item => item.CesadoProceso.Employee.FullName.Contains(term)
                                                    || (item.CesadoProceso.Employee.DocumentNumber != null
                                                        && item.CesadoProceso.Employee.DocumentNumber.Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(query.TipoDocumento))
        {
            var tipo = query.TipoDocumento.Trim();
            eventsQuery = eventsQuery.Where(item => item.CesadoProceso.Employee.DocumentType == tipo);
        }
        if (!string.IsNullOrWhiteSpace(query.Documento))
        {
            var documento = query.Documento.Trim();
            eventsQuery = eventsQuery.Where(item => item.CesadoProceso.Employee.DocumentNumber == documento);
        }
        if (!string.IsNullOrWhiteSpace(query.Periodo))
        {
            var periodo = query.Periodo.Trim();
            eventsQuery = eventsQuery.Where(item => item.CesadoProceso.Periodo != null
                                                    && item.CesadoProceso.Periodo.Contains(periodo));
        }
        if (query.FechaDesde is { } desde) eventsQuery = eventsQuery.Where(item => item.FechaEvento >= desde);
        if (query.FechaHasta is { } hasta) eventsQuery = eventsQuery.Where(item => item.FechaEvento <= hasta);
        if (!string.IsNullOrWhiteSpace(query.Usuario))
        {
            var usuario = query.Usuario.Trim();
            eventsQuery = eventsQuery.Where(item => item.Usuario != null && item.Usuario.Contains(usuario));
        }
        if (!string.IsNullOrWhiteSpace(query.Origen))
        {
            var origen = query.Origen.Trim();
            eventsQuery = eventsQuery.Where(item => item.Origen == origen);
        }

        var source = await eventsQuery
            .OrderByDescending(item => item.FechaEvento)
            .ThenByDescending(item => item.CesadoProcesoHistorialID)
            .Select(item => new
            {
                item.EventoClave,
                item.CesadoProcesoID,
                item.CesadoProceso.EmployeeID,
                item.CesadoProceso.Employee.FullName,
                item.CesadoProceso.Employee.DocumentType,
                item.CesadoProceso.Employee.DocumentNumber,
                item.TipoEvento,
                item.Campo,
                item.ValorAnterior,
                item.ValorNuevo,
                item.Usuario,
                item.Origen,
                item.Motivo,
                item.FechaEvento,
                item.EsPublico
            })
            .ToListAsync(cancellationToken);

        var items = source.Select(item => new CesesAuditoriaItemDto
        {
            Id = item.EventoClave,
            CesadoProcesoID = item.CesadoProcesoID,
            EmployeeID = item.EmployeeID,
            EmpleadoNombre = item.FullName,
            TipoDocumento = item.DocumentType,
            Documento = item.DocumentNumber,
            FechaEvento = item.FechaEvento,
            Categoria = AuditoriaCategoria(item.TipoEvento, item.Campo, item.Origen, item.Motivo),
            Descripcion = AuditoriaDescripcion(item.TipoEvento, item.Campo, item.Motivo),
            CampoEtiqueta = AuditoriaCampoEtiqueta(item.Campo),
            ValorAnterior = AuditoriaValor(item.ValorAnterior),
            ValorNuevo = AuditoriaValor(item.ValorNuevo),
            Usuario = item.Usuario,
            Origen = item.Origen,
            Motivo = item.Motivo,
            EsPublico = item.EsPublico,
            Fuente = "Expediente"
        }).ToList();

        if (!string.IsNullOrWhiteSpace(query.Categoria))
        {
            items = items.Where(item => string.Equals(item.Categoria, query.Categoria.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var indicators = new CesesAuditoriaIndicadoresDto
        {
            Movimientos = items.Count,
            Actualizaciones = items.Count(item => item.Categoria is "Actualización del expediente" or "Información laboral" or "Información de liquidación" or "Envíos a Finanzas" or "Correcciones"),
            Verificaciones = items.Count(item => item.Categoria is "Verificación BUK" or "Verificación Zoho")
        };

        var sorted = (query.SortBy?.Trim().ToLowerInvariant(), query.SortDescending) switch
        {
            ("fecha", false) => items.OrderBy(item => item.FechaEvento).ThenBy(item => item.Id),
            ("colaborador", false) => items.OrderBy(item => item.EmpleadoNombre).ThenBy(item => item.FechaEvento),
            ("colaborador", true) => items.OrderByDescending(item => item.EmpleadoNombre).ThenByDescending(item => item.FechaEvento),
            ("categoria", false) => items.OrderBy(item => item.Categoria).ThenByDescending(item => item.FechaEvento),
            ("categoria", true) => items.OrderByDescending(item => item.Categoria).ThenByDescending(item => item.FechaEvento),
            _ => items.OrderByDescending(item => item.FechaEvento).ThenByDescending(item => item.Id)
        };
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        return new CesesAuditoriaPageDto
        {
            Total = items.Count,
            Page = page,
            PageSize = pageSize,
            Items = sorted.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            Indicadores = indicators
        };
    }
    public async Task<CesadoDuplicadoDto> CheckDuplicateAsync(
        int employeeId,
        DateOnly fechaIngreso,
        DateOnly fechaCese,
        int? companyId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var exact = await db.CesadoProcesos.AsNoTracking()
            .Where(item => item.EmployeeID == employeeId
                           && item.FechaIngreso == fechaIngreso
                           && item.FechaCese == fechaCese
                           && (companyId == null ? item.CompanyID == null : item.CompanyID == companyId))
            .OrderByDescending(item => item.SeguimientoActivo)
            .ThenBy(item => item.CesadoProcesoID)
            .Select(item => new { item.CesadoProcesoID })
            .FirstOrDefaultAsync(cancellationToken);
        if (exact is not null)
        {
            return new CesadoDuplicadoDto
            {
                ExisteExacto = true,
                ExistePotencial = true,
                CesadoProcesoID = exact.CesadoProcesoID,
                Mensaje = "Ya existe un expediente para esta relación laboral."
            };
        }

        var potential = await db.CesadoProcesos.AsNoTracking()
            .Where(item => item.EmployeeID == employeeId
                           && item.FechaIngreso != null
                           && item.FechaCese != null
                           && item.FechaIngreso <= fechaCese
                           && item.FechaCese >= fechaIngreso)
            .OrderByDescending(item => item.SeguimientoActivo)
            .ThenByDescending(item => item.FechaCese)
            .Select(item => new { item.CesadoProcesoID })
            .FirstOrDefaultAsync(cancellationToken);
        return new CesadoDuplicadoDto
        {
            ExistePotencial = potential is not null,
            CesadoProcesoID = potential?.CesadoProcesoID,
            Mensaje = potential is null
                ? null
                : "Existe un expediente con fechas superpuestas. Revisa si corresponde al mismo vínculo antes de crear otro."
        };
    }
    public async Task<CesadoExpedientePageDto> SearchAsync(
        CesadoExpedienteQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var baseQuery = db.CesadoProcesos.AsNoTracking();
        if (query.CompanyID is { } companyId)
        {
            baseQuery = baseQuery.Where(item => item.CompanyID == companyId);
        }

        var indicatorsBase = baseQuery.Where(item => item.SeguimientoActivo);
        var indicadores = new CesadoIndicadoresDto
        {
            Total = await indicatorsBase.CountAsync(cancellationToken),
            PendientesVerificacion = await indicatorsBase.CountAsync(
                item => item.EstadoVerificacionActivos == CesadoProcesoEstado.SinVerificar, cancellationToken),
            ConActivosPendientes = await indicatorsBase.CountAsync(
                item => item.TieneActivoVerificado == true
                        && item.Activos.Any(activo =>
                            activo.EstadoActivo == ZohoKardexEstado.Asignado
                            || activo.EstadoActivo == ZohoKardexEstado.AsignadoTemporal), cancellationToken),
            ConPagoRegistrado = query.IncludeFinancial
                ? await indicatorsBase.CountAsync(item => item.FechaPago != null, cancellationToken)
                : 0,
            EnDevolucion = await indicatorsBase.CountAsync(
                item => item.EstadoVerificacionActivos == CesadoProcesoEstado.EnDevolucion, cancellationToken),
            PendientesLiberacion = await indicatorsBase.CountAsync(
                item => item.EstadoVerificacionActivos == CesadoProcesoEstado.SinActivosConfirmados
                        && item.FechaLiberacionAdmin == null
                        && item.Activos.Any()
                        && !item.Traslados.Any(solicitud =>
                            solicitud.EstadoGeneral != SolicitudEstadoCatalogo.SinContabilizar
                            && solicitud.EstadoGeneral != "-None-"
                            && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.CargoRegistrado
                            && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.Rechazado
                            && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.Desistido), cancellationToken),
            ConDiscrepancias = await indicatorsBase.CountAsync(
                item => item.EstadoVerificacionActivos == CesadoProcesoEstado.Discrepancia, cancellationToken),
            PendientesEvaluacionLiquidacion = query.IncludeFinancial
                ? await indicatorsBase.CountAsync(item => item.Liquidacion == null, cancellationToken)
                : 0,
            ListosParaGestionPago = query.IncludeFinancial
                ? await indicatorsBase.CountAsync(
                    item => item.Liquidacion == true
                            && item.FechaPago == null
                            && (item.EstadoVerificacionActivos == CesadoProcesoEstado.SinActivosConfirmados
                                || item.EstadoVerificacionActivos == CesadoProcesoEstado.Liberado), cancellationToken)
                : 0
        };

        var filtered = baseQuery;
        if (query.SeguimientoActivo is { } seguimiento)
        {
            filtered = filtered.Where(item => item.SeguimientoActivo == seguimiento);
        }

        var term = query.Term?.Trim();
        if (!string.IsNullOrWhiteSpace(term))
        {
            filtered = filtered.Where(item =>
                (item.Employee.FullName != null && item.Employee.FullName.Contains(term))
                || (item.Employee.DocumentNumber != null && item.Employee.DocumentNumber.Contains(term))
                || item.EmployeeID.ToString() == term
                || item.CesadoProcesoID.ToString() == term);
        }

        if (!string.IsNullOrWhiteSpace(query.TipoDocumento))
        {
            var tipoDocumento = query.TipoDocumento.Trim();
            filtered = filtered.Where(item => item.Employee.DocumentType == tipoDocumento);
        }
        if (!string.IsNullOrWhiteSpace(query.Periodo))
        {
            var periodo = query.Periodo.Trim();
            filtered = filtered.Where(item => item.Periodo != null && item.Periodo.Contains(periodo));
        }

        if (!string.IsNullOrWhiteSpace(query.EstadoGeneral))
        {
            var estado = query.EstadoGeneral.Trim();
            filtered = filtered.Where(item => item.EstadoGeneral == estado);
        }

        if (!string.IsNullOrWhiteSpace(query.EstadoVerificacionBUK))
        {
            var estado = query.EstadoVerificacionBUK.Trim();
            filtered = filtered.Where(item => item.EstadoVerificacionBUK == estado);
        }

        if (!string.IsNullOrWhiteSpace(query.EstadoVerificacionActivos))
        {
            var estado = query.EstadoVerificacionActivos.Trim();
            filtered = filtered.Where(item => item.EstadoVerificacionActivos == estado);
        }

        if (!string.IsNullOrWhiteSpace(query.Liberacion))
        {
            filtered = query.Liberacion.Trim().ToLowerInvariant() switch
            {
                "confirmada" => filtered.Where(item => item.EstadoVerificacionActivos == CesadoProcesoEstado.Liberado),
                "historica" => filtered.Where(item => item.EstadoVerificacionActivos != CesadoProcesoEstado.Liberado
                                                      && (item.FechaLiberacionAdmin != null || item.AdministracionPunto == "Liberado")),
                "propuesta" => filtered.Where(item => item.FechaLiberacionAdmin == null
                                                      && (item.AdministracionPunto == null || item.AdministracionPunto != "Liberado")
                                                      && item.EstadoVerificacionActivos == CesadoProcesoEstado.SinActivosConfirmados
                                                      && item.Activos.Any()),
                "revision" => filtered.Where(item => item.EstadoVerificacionActivos == CesadoProcesoEstado.Discrepancia
                                                     || item.EstadoVerificacionActivos == CesadoProcesoEstado.SinEvidencia),
                _ => filtered.Where(item => item.FechaLiberacionAdmin == null
                                            && (item.AdministracionPunto == null || item.AdministracionPunto != "Liberado")
                                            && item.EstadoVerificacionActivos != CesadoProcesoEstado.Liberado
                                            && item.EstadoVerificacionActivos != CesadoProcesoEstado.SinActivosConfirmados
                                            && item.EstadoVerificacionActivos != CesadoProcesoEstado.Discrepancia
                                            && item.EstadoVerificacionActivos != CesadoProcesoEstado.SinEvidencia)
            };
        }

        if (!string.IsNullOrWhiteSpace(query.Liquidacion))
        {
            filtered = query.Liquidacion.Trim().ToLowerInvariant() switch
            {
                "si" => filtered.Where(item => item.Liquidacion == true),
                "no" => filtered.Where(item => item.Liquidacion == false),
                _ => filtered.Where(item => item.Liquidacion == null)
            };
        }

        if (!string.IsNullOrWhiteSpace(query.Pago))
        {
            filtered = query.Pago.Trim().ToLowerInvariant() switch
            {
                "registrado" => filtered.Where(item => item.FechaPago != null),
                _ => filtered.Where(item => item.FechaPago == null)
            };
        }

        if (!string.IsNullOrWhiteSpace(query.Origen))
        {
            var origen = query.Origen.Trim();
            filtered = filtered.Where(item => item.Origen == origen);
        }

        if (query.ConActivosPendientes == true)
        {
            filtered = filtered.Where(item => item.TieneActivoVerificado == true
                                              && item.Activos.Any(activo =>
                                                  activo.EstadoActivo == ZohoKardexEstado.Asignado
                                                  || activo.EstadoActivo == ZohoKardexEstado.AsignadoTemporal));
        }

        if (query.EnDevolucion is { } enDevolucion)
        {
            filtered = enDevolucion
                ? filtered.Where(item => item.EstadoVerificacionActivos == CesadoProcesoEstado.EnDevolucion)
                : filtered.Where(item => item.EstadoVerificacionActivos != CesadoProcesoEstado.EnDevolucion);
        }

        if (query.PendientesLiberacion is { } pendienteLiberacion)
        {
            filtered = pendienteLiberacion
                ? filtered.Where(item => item.EstadoVerificacionActivos == CesadoProcesoEstado.SinActivosConfirmados
                                         && item.FechaLiberacionAdmin == null
                                         && item.Activos.Any()
                                         && !item.Traslados.Any(solicitud =>
                                             solicitud.EstadoGeneral != SolicitudEstadoCatalogo.SinContabilizar
                                             && solicitud.EstadoGeneral != "-None-"
                                             && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.CargoRegistrado
                                             && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.Rechazado
                                             && solicitud.EstadoGeneral != SolicitudEstadoCatalogo.Desistido))
                : filtered.Where(item => item.EstadoVerificacionActivos != CesadoProcesoEstado.SinActivosConfirmados
                                         || item.FechaLiberacionAdmin != null);
        }

        if (query.ConDiscrepancias is { } conDiscrepancias)
        {
            filtered = conDiscrepancias
                ? filtered.Where(item => item.EstadoVerificacionActivos == CesadoProcesoEstado.Discrepancia)
                : filtered.Where(item => item.EstadoVerificacionActivos != CesadoProcesoEstado.Discrepancia);
        }

        if (query.PendientesEvaluacionLiquidacion is { } pendienteLiquidacion)
        {
            filtered = pendienteLiquidacion
                ? filtered.Where(item => item.Liquidacion == null)
                : filtered.Where(item => item.Liquidacion != null);
        }

        if (query.ListosParaGestionPago is { } listoPago)
        {
            filtered = listoPago
                ? filtered.Where(item => item.Liquidacion == true
                                        && item.FechaPago == null
                                        && (item.EstadoVerificacionActivos == CesadoProcesoEstado.SinActivosConfirmados
                                            || item.EstadoVerificacionActivos == CesadoProcesoEstado.Liberado))
                : filtered.Where(item => item.Liquidacion != true
                                        || item.FechaPago != null
                                        || (item.EstadoVerificacionActivos != CesadoProcesoEstado.SinActivosConfirmados
                                            && item.EstadoVerificacionActivos != CesadoProcesoEstado.Liberado));
        }

        if (query.MacrosEnviadas is { } macros)
        {
            filtered = filtered.Where(item => item.MacrosEnviadasFinanzas == macros);
        }

        if (query.DescuentoEquipo is { } descuento)
        {
            filtered = filtered.Where(item => item.TieneDescuentoEquipo == descuento);
        }

        if (query.FechaCeseDesde is { } desde)
        {
            filtered = filtered.Where(item => item.FechaCese != null && item.FechaCese >= desde);
        }

        if (query.FechaCeseHasta is { } hasta)
        {
            filtered = filtered.Where(item => item.FechaCese != null && item.FechaCese <= hasta);
        }

        var total = await filtered.CountAsync(cancellationToken);
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var sorted = (query.SortBy?.Trim().ToLowerInvariant(), query.SortDescending) switch
        {
            ("colaborador", false) => filtered.OrderBy(item => item.Employee.FullName),
            ("colaborador", true) => filtered.OrderByDescending(item => item.Employee.FullName),
            ("fechacese", false) => filtered.OrderBy(item => item.FechaCese),
            ("fechacese", true) => filtered.OrderByDescending(item => item.FechaCese),
            ("buk", false) => filtered.OrderBy(item => item.EstadoVerificacionBUK),
            ("buk", true) => filtered.OrderByDescending(item => item.EstadoVerificacionBUK),
            ("activos", false) => filtered.OrderBy(item => item.EstadoVerificacionActivos),
            ("activos", true) => filtered.OrderByDescending(item => item.EstadoVerificacionActivos),
            ("administracion", false) => filtered.OrderBy(item => item.FechaLiberacionAdmin),
            ("administracion", true) => filtered.OrderByDescending(item => item.FechaLiberacionAdmin),
            ("liquidacion", false) => filtered.OrderBy(item => item.Liquidacion),
            ("liquidacion", true) => filtered.OrderByDescending(item => item.Liquidacion),
            ("pago", false) => filtered.OrderBy(item => item.FechaPago),
            ("pago", true) => filtered.OrderByDescending(item => item.FechaPago),
            ("estado", false) => filtered.OrderBy(item => item.EstadoGeneral),
            ("estado", true) => filtered.OrderByDescending(item => item.EstadoGeneral),
            ("verificacion", false) => filtered.OrderBy(item => item.FechaVerificacionActivos),
            ("verificacion", true) => filtered.OrderByDescending(item => item.FechaVerificacionActivos),
            (_, true) => filtered.OrderByDescending(item => item.FechaCese).ThenByDescending(item => item.CesadoProcesoID),
            _ => filtered.OrderBy(item => item.FechaCese).ThenBy(item => item.CesadoProcesoID)
        };

        var items = await sorted
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new CesadoExpedienteResumenDto
            {
                CesadoProcesoID = item.CesadoProcesoID,
                EmployeeID = item.EmployeeID,
                EmpleadoNombre = item.Employee.FullName,
                TipoDocumento = item.Employee.DocumentType,
                Documento = item.Employee.DocumentNumber,
                CompanyID = item.CompanyID,
                CompanyName = item.Company != null ? item.Company.Name : null,
                Periodo = item.Periodo,
                FechaIngreso = item.FechaIngreso,
                FechaCese = item.FechaCese,
                MotivoCese = item.MotivoCese,
                VinculoLaboralId = item.VinculoLaboralId,
                EstadoGeneral = item.EstadoGeneral,
                EstadoVerificacionBUK = item.EstadoVerificacionBUK,
                EstadoVerificacionActivos = item.EstadoVerificacionActivos,
                TieneActivoEmpresa = item.TieneActivoEmpresa,
                TieneActivoVerificado = item.TieneActivoVerificado,
                Liquidacion = query.IncludeFinancial ? item.Liquidacion : null,
                NetoLbs = query.IncludeFinancial ? item.NetoLbs : null,
                AdministracionPunto = item.AdministracionPunto,
                FechaLiberacionAdmin = item.FechaLiberacionAdmin,
                FechaEnvioListaFinanzas = query.IncludeFinancial ? item.FechaEnvioListaFinanzas : null,
                MacrosEnviadasFinanzas = query.IncludeFinancial && item.MacrosEnviadasFinanzas,
                FechaEnvioMacrosFinanzas = query.IncludeFinancial ? item.FechaEnvioMacrosFinanzas : null,
                TieneDescuentoEquipo = query.IncludeFinancial && item.TieneDescuentoEquipo,
                FechaPago = query.IncludeFinancial ? item.FechaPago : null,
                SeguimientoActivo = item.SeguimientoActivo,
                Origen = item.Origen,
                ActualizadoEl = item.ActualizadoEl,
                ActivosTotal = item.Activos.Count,
                ActivosPendientes = item.Activos.Count(activo =>
                    activo.EstadoActivo == ZohoKardexEstado.Asignado
                    || activo.EstadoActivo == ZohoKardexEstado.AsignadoTemporal),
                SolicitudesTotal = item.Traslados.Count,
                FechaVerificacionActivos = item.FechaVerificacionActivos,
                EmpleadoStatusActual = item.Employee.Status,
                ObservacionVerificacion = item.ObservacionVerificacion
            })
            .ToListAsync(cancellationToken);

        return new CesadoExpedientePageDto
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Items = items,
            Indicadores = indicadores
        };
    }
    public Task<CesadoExpedienteDetalleDto?> GetAsync(
        int cesadoProcesoId,
        CancellationToken cancellationToken = default) =>
        GetAsync(cesadoProcesoId, false, cancellationToken);

    public async Task<CesadoExpedienteDetalleDto?> GetAsync(
        int cesadoProcesoId,
        bool includeFinancial,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var item = await db.CesadoProcesos.AsNoTracking()
            .Include(cesado => cesado.Employee)
            .Include(cesado => cesado.Company)
            .Include(cesado => cesado.Activos)
            .Include(cesado => cesado.Historial)
            .Include(cesado => cesado.Traslados)
                .ThenInclude(traslado => traslado.Historial)
            .AsSplitQuery()
            .FirstOrDefaultAsync(cesado => cesado.CesadoProcesoID == cesadoProcesoId, cancellationToken);
        if (item is null) return null;
        var document = item.Employee?.DocumentNumber;
        var kardexes = string.IsNullOrWhiteSpace(document)
            ? []
            : await db.ZohoKardexes.AsNoTracking()
                .Include(kardex => kardex.Detalles)
                .Where(kardex => kardex.DocumentNumber == document)
                .OrderByDescending(kardex => kardex.ZohoLastActivityTime)
                .ToListAsync(cancellationToken);
        var solicitudes = string.IsNullOrWhiteSpace(document)
            ? []
            : await db.TrasladosActivos.AsNoTracking()
                .Include(solicitud => solicitud.Historial)
                .Where(solicitud => solicitud.NumeroDocumento == document)
                .OrderByDescending(solicitud => solicitud.FechaHoraSolicitud)
                .ToListAsync(cancellationToken);
        return MapDetalle(item, kardexes, solicitudes, includeFinancial);
    }

    public async Task<CesadoExpedienteDetalleDto> CreateFromBukAsync(
        CrearCesadoDesdeBukRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (buk is null) throw new InvalidOperationException("La integración BUK no está disponible.");
        if (request.ConnectionId <= 0) throw new InvalidOperationException("La conexión BUK no es válida.");
        if (request.EmployeeID <= 0) throw new InvalidOperationException("El vínculo BUK no es válido.");
        if (string.IsNullOrWhiteSpace(request.Documento)) throw new InvalidOperationException("El documento es obligatorio.");
        if (request.FechaIngreso == default || request.FechaCese == default)
        {
            throw new InvalidOperationException("El vínculo debe tener fecha de ingreso y cese.");
        }
        if (request.FechaCese < request.FechaIngreso)
        {
            throw new InvalidOperationException("La fecha de cese no puede ser anterior a la fecha de ingreso.");
        }
        var periodo = request.Periodo?.Trim() ?? string.Empty;
        if (periodo.Length is 0 or > 20) throw new InvalidOperationException("El periodo no es válido.");
        if ((request.ComentariosRemuneraciones?.Length ?? 0) > 1000)
        {
            throw new InvalidOperationException("Los comentarios superan el máximo de 1000 caracteres.");
        }

        var companyId = request.CompanyID ?? IbrCompanyId;
        if (companyId != IbrCompanyId)
        {
            throw new InvalidOperationException("El vínculo no pertenece a la empresa IBR.");
        }

        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            var validConnection = await db.IntegrationConnections.AsNoTracking()
                .AnyAsync(connection => connection.ConnectionId == request.ConnectionId
                                        && connection.Provider == IntegrationProvider.Buk
                                        && connection.IsEnabled, cancellationToken);
            if (!validConnection)
            {
                throw new InvalidOperationException("La conexión BUK no está habilitada o no está autorizada.");
            }
        }
        var links = await buk.FindLinksAsync(
            request.ConnectionId, request.TipoDocumento ?? string.Empty, request.Documento, cancellationToken);
        var selected = links
            .Where(link => link.EmployeeID == request.EmployeeID
                           && link.CompanyID == IbrCompanyId
                           && link.FechaIngreso == request.FechaIngreso
                           && link.FechaCese == request.FechaCese
                           && link.Cesado
                           && !link.Activo)
            .ToList();
        if (selected.Count == 0)
        {
            throw new InvalidOperationException(
                "El vínculo seleccionado ya no está cesado en BUK o no pertenece a la empresa IBR.");
        }
        if (selected.Count > 1)
        {
            throw new InvalidOperationException("El vínculo seleccionado es ambiguo. Vuelve a consultar BUK.");
        }

        var duplicate = await CheckDuplicateAsync(
            request.EmployeeID, request.FechaIngreso, request.FechaCese, IbrCompanyId, cancellationToken);
        if (duplicate.ExisteExacto)
        {
            throw new InvalidOperationException(
                $"Ya existe el expediente #{duplicate.CesadoProcesoID} para esta relación laboral.");
        }
        if (duplicate.ExistePotencial)
        {
            throw new InvalidOperationException(
                $"Existe un expediente con fechas superpuestas (#{duplicate.CesadoProcesoID}). Revisa antes de crear otro.");
        }

        var refreshed = await buk.RefreshAsync(request.ConnectionId, request.EmployeeID, cancellationToken);
        if (!refreshed.Encontrado)
        {
            throw new InvalidOperationException("BUK no devolvió el vínculo al revalidar. No se creó el expediente.");
        }
        if (!string.IsNullOrWhiteSpace(refreshed.Motivo)
            && refreshed.Motivo.Contains("no pertenece", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(refreshed.Motivo);
        }
        if (refreshed.Status is not null
            && (refreshed.Status.Equals("activo", StringComparison.OrdinalIgnoreCase)
                || refreshed.Status.Equals("active", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("BUK devolvió el vínculo como activo al revalidar. No se creó el expediente.");
        }
        if (refreshed.FechaCese is not null && refreshed.FechaCese != request.FechaCese)
        {
            throw new InvalidOperationException(
                "La fecha de cese devuelta por BUK no coincide con el vínculo seleccionado. No se creó el expediente.");
        }

        return await CreateAsync(new CrearCesadoRequest
        {
            EmployeeID = request.EmployeeID,
            CompanyID = IbrCompanyId,
            FechaIngreso = request.FechaIngreso,
            FechaCese = request.FechaCese,
            MotivoCese = request.MotivoCese ?? selected[0].MotivoCese,
            Periodo = periodo,
            Liquidacion = request.Liquidacion,
            ComentariosRemuneraciones = request.ComentariosRemuneraciones,
            TieneActivoEmpresa = request.TieneActivoEmpresa,
            TieneDescuentoEquipo = false,
            Actor = request.Actor
        }, cancellationToken);
    }
    public async Task<CesadoExpedienteDetalleDto> CreateAsync(
        CrearCesadoRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (request.EmployeeID <= 0) throw new InvalidOperationException("Selecciona un empleado.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employee = await db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == request.EmployeeID, cancellationToken)
            ?? throw new InvalidOperationException("El empleado no existe.");

        var fechaIngreso = request.FechaIngreso ?? employee.HireDate;
        var fechaCese = request.FechaCese ?? employee.FechaCese;
        var continuaActivo = string.Equals(employee.Status, "activo", StringComparison.OrdinalIgnoreCase)
                             && employee.FechaCese is null;
        if (continuaActivo
            && (request.FechaIngreso is null || request.FechaIngreso == employee.HireDate))
        {
            throw new InvalidOperationException(
                "El vínculo continúa activo en BUK. Primero registra el cese en BUK y refresca el empleado.");
        }

        if (fechaIngreso is null) throw new InvalidOperationException("El expediente exige fecha de ingreso.");
        if (fechaCese is null) throw new InvalidOperationException("El expediente exige fecha de cese.");

        var companyId = request.CompanyID ?? employee.CompanyId;
        var expedienteClave = CesesClaves.ExpedienteClave(employee.EmployeeId, fechaIngreso, fechaCese, companyId);
        var historicalDuplicate = await db.CesadoProcesos.AnyAsync(item =>
                item.EmployeeID == employee.EmployeeId
                && item.FechaIngreso == fechaIngreso
                && item.FechaCese == fechaCese
                && item.CompanyID == companyId,
            cancellationToken);
        if (historicalDuplicate)
        {
            throw new InvalidOperationException("Ya existe un expediente para esta relación laboral.");
        }
        var exists = await db.CesadoProcesos.AnyAsync(item =>
                item.ExpedienteClave == expedienteClave
                && item.SeguimientoActivo,
            cancellationToken);
        if (exists)
        {
            throw new InvalidOperationException("Ya existe un expediente para esta relación laboral.");
        }

        var now = clock.UtcStamp();
        var actor = request.Actor?.Trim();
        var strategy = db.Database.CreateExecutionStrategy();
        var createdId = 0;

        await strategy.ExecuteAsync(async () =>
        {
            await using var attemptDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = new CesadoProceso
            {
                EmployeeID = employee.EmployeeId,
                CompanyID = companyId,
                FechaIngreso = fechaIngreso,
                FechaCese = fechaCese,
                VinculoLaboralId = CesesClaves.VinculoLaboralId(employee.EmployeeId, fechaIngreso),
                ExpedienteClave = expedienteClave,
                MotivoCese = request.MotivoCese ?? employee.MotivoCese,
                Periodo = request.Periodo,
                Liquidacion = request.Liquidacion,
                NetoLbs = request.NetoLbs,
                ComentariosRemuneraciones = request.ComentariosRemuneraciones,
                TieneActivoEmpresa = request.TieneActivoEmpresa,
                TieneDescuentoEquipo = request.TieneDescuentoEquipo,
                EstadoGeneral = CesadoProcesoEstado.Abierto,
                EstadoVerificacionBUK = CesadoProcesoEstado.SinVerificar,
                EstadoVerificacionActivos = CesadoProcesoEstado.SinVerificar,
                Origen = "Auto",
                SeguimientoActivo = true,
                CreadoEl = now,
                CreadoPor = actor,
                ActualizadoEl = now,
                ActualizadoPor = actor
            };

            await using var transaction = await attemptDb.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                attemptDb.CesadoProcesos.Add(entity);
                await attemptDb.SaveChangesAsync(cancellationToken);
                var entityId = entity.CesadoProcesoID;
                await CesesHistorialWriter.AddAsync(
                    attemptDb, entityId, TipoEventoCatalogo.Creacion, "Expediente", null, expedienteClave,
                    null, entity.EstadoGeneral, "Creación del expediente", CesadoProcesoHistorialOrigen.Manual, actor,
                    now, null, false, cancellationToken);
                await attemptDb.SaveChangesAsync(cancellationToken);

                try
                {
                    await transaction.CommitAsync(cancellationToken);
                    createdId = entityId;
                }
                catch (Exception commitException) when (commitException is not OperationCanceledException)
                {
                    await SafeRollbackAsync(transaction);
                    var persistedId = await FindPersistedExpedienteIdAsync(expedienteClave, cancellationToken);
                    if (persistedId is int existingId)
                    {
                        createdId = existingId;
                        return;
                    }

                    throw;
                }
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                await SafeRollbackAsync(transaction);
                throw new InvalidOperationException("Ya existe un expediente para esta relación laboral.", exception);
            }
            catch
            {
                await SafeRollbackAsync(transaction);
                throw;
            }
        });

        return (await GetAsync(createdId, cancellationToken))!;
    }

    private async Task<int?> FindPersistedExpedienteIdAsync(
        string expedienteClave,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.CesadoProcesos.AsNoTracking()
            .Where(item => item.ExpedienteClave == expedienteClave && item.SeguimientoActivo)
            .Select(item => (int?)item.CesadoProcesoID)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static async Task SafeRollbackAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // La transacción pudo haberse cerrado por la desconexión; el chequeo de persistencia decide el resultado.
        }
    }

    public async Task<CesadoExpedienteDetalleDto> UpdateAsync(
        int cesadoProcesoId,
        ActualizarCesadoRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");

        var now = clock.UtcStamp();
        var actor = request.Actor?.Trim();
        var previous = new Dictionary<string, string?>();

        SetString(previous, nameof(entity.Periodo), entity.Periodo, request.Periodo, value => entity.Periodo = value);
        SetNullable(previous, nameof(entity.Liquidacion), entity.Liquidacion, request.Liquidacion, value => entity.Liquidacion = value);
        SetNullable(previous, nameof(entity.NetoLbs), entity.NetoLbs, request.NetoLbs, value => entity.NetoLbs = value);
        SetString(previous, nameof(entity.ComentariosRemuneraciones), entity.ComentariosRemuneraciones, request.ComentariosRemuneraciones, value => entity.ComentariosRemuneraciones = value);
        SetNullable(previous, nameof(entity.FechaEnvioListaFinanzas), entity.FechaEnvioListaFinanzas, request.FechaEnvioListaFinanzas, value => entity.FechaEnvioListaFinanzas = value);
        SetString(previous, nameof(entity.AdministracionPunto), entity.AdministracionPunto, request.AdministracionPunto, value => entity.AdministracionPunto = value);
        SetNullable(previous, nameof(entity.FechaLiberacionAdmin), entity.FechaLiberacionAdmin, request.FechaLiberacionAdmin, value => entity.FechaLiberacionAdmin = value);
        SetStruct(previous, nameof(entity.MacrosEnviadasFinanzas), entity.MacrosEnviadasFinanzas, request.MacrosEnviadasFinanzas, value => entity.MacrosEnviadasFinanzas = value);
        SetNullable(previous, nameof(entity.FechaPago), entity.FechaPago, request.FechaPago, value => entity.FechaPago = value);
        SetStruct(previous, nameof(entity.EnviadoPorPlataforma), entity.EnviadoPorPlataforma, request.EnviadoPorPlataforma, value => entity.EnviadoPorPlataforma = value);
        SetStruct(previous, nameof(entity.TieneActivoEmpresa), entity.TieneActivoEmpresa, request.TieneActivoEmpresa, value => entity.TieneActivoEmpresa = value);
        SetStruct(previous, nameof(entity.TieneDescuentoEquipo), entity.TieneDescuentoEquipo, request.TieneDescuentoEquipo, value => entity.TieneDescuentoEquipo = value);
        SetNullable(previous, nameof(entity.TieneActivoVerificado), entity.TieneActivoVerificado, request.TieneActivoVerificado, value => entity.TieneActivoVerificado = value);
        SetString(previous, nameof(entity.ObservacionVerificacion), entity.ObservacionVerificacion, request.ObservacionVerificacion, value => entity.ObservacionVerificacion = value);
        SetString(previous, nameof(entity.MotivoCese), entity.MotivoCese, request.MotivoCese, value => entity.MotivoCese = value);
        SetNullable(previous, nameof(entity.CompanyID), entity.CompanyID, request.CompanyID, value => entity.CompanyID = value);
        SetNullable(previous, nameof(entity.FechaIngreso), entity.FechaIngreso, request.FechaIngreso, value => entity.FechaIngreso = value);
        SetNullable(previous, nameof(entity.FechaCese), entity.FechaCese, request.FechaCese, value => entity.FechaCese = value);
        if (!string.IsNullOrWhiteSpace(request.EstadoGeneral)
            && !string.Equals(entity.EstadoGeneral, request.EstadoGeneral, StringComparison.OrdinalIgnoreCase))
        {
            if (!CesadoProcesoEstado.GeneralAll.Contains(request.EstadoGeneral))
            {
                throw new InvalidOperationException("Estado de expediente no válido.");
            }

            previous[nameof(entity.EstadoGeneral)] = entity.EstadoGeneral;
            entity.EstadoGeneral = request.EstadoGeneral;
        }

        if (request.FechaIngreso is not null || request.FechaCese is not null || request.CompanyID is not null)
        {
            var clave = CesesClaves.ExpedienteClave(entity.EmployeeID, entity.FechaIngreso, entity.FechaCese, entity.CompanyID);
            if (!string.Equals(clave, entity.ExpedienteClave, StringComparison.OrdinalIgnoreCase))
            {
                var duplicate = await db.CesadoProcesos.AnyAsync(item =>
                        item.CesadoProcesoID != entity.CesadoProcesoID
                        && item.ExpedienteClave == clave
                        && item.SeguimientoActivo,
                    cancellationToken);
                if (duplicate) throw new InvalidOperationException("Ya existe otro expediente para esa relación laboral.");
                entity.ExpedienteClave = clave;
                entity.VinculoLaboralId = CesesClaves.VinculoLaboralId(entity.EmployeeID, entity.FechaIngreso);
            }
        }

        entity.ActualizadoEl = now;
        entity.ActualizadoPor = actor;

        foreach (var change in previous)
        {
            await CesesHistorialWriter.AddAsync(
                db, entity.CesadoProcesoID, TipoEventoCatalogo.Actualizacion, change.Key,
                change.Value, GetFieldValue(entity, change.Key), null, null,
                "Actualización administrativa", CesadoProcesoHistorialOrigen.Manual, actor, now,
                null, false, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return (await GetAsync(entity.CesadoProcesoID, cancellationToken))!;
    }

    public async Task DeactivateAsync(
        int cesadoProcesoId,
        DesactivarCesadoRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(request.Motivo)) throw new InvalidOperationException("Indica el motivo de desactivación.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");
        if (!entity.SeguimientoActivo) return;

        var now = clock.UtcStamp();
        var previous = entity.EstadoGeneral;
        entity.SeguimientoActivo = false;
        entity.DesactivadoEl = now;
        entity.DesactivadoPor = request.Actor?.Trim();
        entity.MotivoDesactivacion = request.Motivo.Trim();
        entity.ActualizadoEl = now;
        entity.ActualizadoPor = request.Actor?.Trim();
        if (!string.Equals(entity.EstadoGeneral, CesadoProcesoEstado.Cerrado, StringComparison.OrdinalIgnoreCase))
        {
            entity.EstadoGeneral = CesadoProcesoEstado.Anulado;
        }

        await CesesHistorialWriter.AddAsync(
            db, entity.CesadoProcesoID, TipoEventoCatalogo.Desactivacion, "SeguimientoActivo", "1", "0",
            previous, entity.EstadoGeneral, request.Motivo.Trim(), CesadoProcesoHistorialOrigen.Manual,
            request.Actor, now, null, false, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<DiagnosticoExpedientesDto> DiagnoseAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var items = await db.CesadoProcesos.AsNoTracking()
            .Select(item => new
            {
                item.CesadoProcesoID,
                item.EmployeeID,
                item.FechaIngreso,
                item.FechaCese,
                item.CompanyID,
                item.ExpedienteClave,
                item.VinculoLaboralId,
                item.EstadoVerificacionBUK,
                item.EstadoVerificacionActivos,
                item.Origen
            })
            .ToListAsync(cancellationToken);

        var duplicates = items
            .Where(item => item.FechaIngreso is not null && item.FechaCese is not null)
            .GroupBy(item => new { item.EmployeeID, item.FechaIngreso, item.FechaCese })
            .Count(group => group.Count() > 1);

        var samples = new List<string>();
        foreach (var item in items.Where(item => item.FechaIngreso is null || item.FechaCese is null
                                                       || item.CompanyID is null
                                                       || item.ExpedienteClave is null
                                                       || item.VinculoLaboralId is null)
                     .Take(20))
        {
            samples.Add($"CesadoProcesoID {item.CesadoProcesoID} · EmployeeID {item.EmployeeID} · " +
                        $"Ingreso {(item.FechaIngreso?.ToString("yyyy-MM-dd") ?? "—")} · " +
                        $"Cese {(item.FechaCese?.ToString("yyyy-MM-dd") ?? "—")} · Origen {item.Origen}");
        }

        return new DiagnosticoExpedientesDto
        {
            Total = items.Count,
            SinFechaIngreso = items.Count(item => item.FechaIngreso is null),
            SinFechaCese = items.Count(item => item.FechaCese is null),
            SinCompany = items.Count(item => item.CompanyID is null),
            SinExpedienteClave = items.Count(item => string.IsNullOrWhiteSpace(item.ExpedienteClave)),
            SinVinculoLaboralId = items.Count(item => string.IsNullOrWhiteSpace(item.VinculoLaboralId)),
            SinVerificacionBUK = items.Count(item => string.Equals(item.EstadoVerificacionBUK, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase)),
            SinVerificacionActivos = items.Count(item => string.Equals(item.EstadoVerificacionActivos, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase)),
            PosiblesDuplicados = duplicates,
            Muestras = samples
        };
    }

    public async Task<CesadoExpedienteDetalleDto> ActualizarLiquidacionAsync(
        int cesadoProcesoId,
        ActualizarLiquidacionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if ((request.ComentariosRemuneraciones?.Length ?? 0) > 1000)
        {
            throw new InvalidOperationException("Los comentarios superan el máximo de 1000 caracteres.");
        }
        if (request.NetoLbs is { } neto && decimal.Round(neto, 2) != neto)
        {
            throw new InvalidOperationException("El neto debe tener como máximo dos decimales.");
        }
        if (request.Liquidacion == false && !request.ConfirmarInconsistencia)
        {
            await using var checkDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var current = await checkDb.CesadoProcesos.AsNoTracking()
                .Where(item => item.CesadoProcesoID == cesadoProcesoId)
                .Select(item => new { item.NetoLbs, item.FechaPago })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("El expediente no existe.");
            if (current.NetoLbs is not null || current.FechaPago is not null)
            {
                throw new InvalidOperationException(
                    "Existe un importe o pago registrado. Confirma la revisión de la inconsistencia antes de marcar la liquidación como No.");
            }
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos.FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");
        EnsureRowVersion(entity, request.RowVersion);

        var now = clock.UtcStamp();
        var actor = request.Actor?.Trim();
        var previous = entity.Liquidacion;
        if (entity.Liquidacion != request.Liquidacion)
        {
            entity.Liquidacion = request.Liquidacion;
            await AddFinancialEventAsync(db, entity, "Liquidacion", previous?.ToString(), request.Liquidacion?.ToString(),
                request.Liquidacion == false && request.ConfirmarInconsistencia
                    ? "Actualización de liquidación con inconsistencia confirmada"
                    : "Actualización de liquidación", actor, now, cancellationToken);
        }
        if (entity.NetoLbs != request.NetoLbs)
        {
            var old = entity.NetoLbs;
            entity.NetoLbs = request.NetoLbs;
            await AddFinancialEventAsync(db, entity, "NetoLbs", old?.ToString(), request.NetoLbs?.ToString(),
                "Actualización de importe neto", actor, now, cancellationToken);
        }
        if (request.TieneDescuentoEquipo is { } descuento && entity.TieneDescuentoEquipo != descuento)
        {
            var old = entity.TieneDescuentoEquipo;
            entity.TieneDescuentoEquipo = descuento;
            await AddFinancialEventAsync(db, entity, "TieneDescuentoEquipo", old.ToString(), descuento.ToString(),
                "Declaración de descuento por equipos", actor, now, cancellationToken);
        }
        if (request.ComentariosRemuneraciones is { } comentarios
            && !string.Equals(entity.ComentariosRemuneraciones, comentarios, StringComparison.Ordinal))
        {
            var old = entity.ComentariosRemuneraciones;
            entity.ComentariosRemuneraciones = comentarios;
            await AddFinancialEventAsync(db, entity, "ComentariosRemuneraciones", old, comentarios,
                "Actualización de comentarios", actor, now, cancellationToken);
        }

        entity.ActualizadoEl = now;
        entity.ActualizadoPor = actor;
        await SaveFinancialAsync(db, cancellationToken);
        return (await GetAsync(cesadoProcesoId, true, cancellationToken))!;
    }

    public async Task<CesadoExpedienteDetalleDto> RegistrarGestionFinanzasAsync(
        int cesadoProcesoId,
        RegistrarGestionFinanzasRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos.FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");
        EnsureRowVersion(entity, request.RowVersion);
        var now = clock.UtcStamp();
        var actor = request.Actor?.Trim();

        if (request.FechaEnvioListaFinanzas is { } fecha && entity.FechaEnvioListaFinanzas != fecha)
        {
            var old = entity.FechaEnvioListaFinanzas;
            entity.FechaEnvioListaFinanzas = fecha;
            await AddFinancialEventAsync(db, entity, "FechaEnvioListaFinanzas", old?.ToString("yyyy-MM-dd"), fecha.ToString("yyyy-MM-dd"),
                "Envío de lista a Finanzas", actor, now, cancellationToken);
        }
        if (request.FechaEnvioMacrosFinanzas is { } fechaMacros)
        {
            var old = entity.FechaEnvioMacrosFinanzas;
            entity.FechaEnvioMacrosFinanzas = fechaMacros;
            await AddFinancialEventAsync(db, entity, "FechaEnvioMacrosFinanzas", old?.ToString("yyyy-MM-dd"), fechaMacros.ToString("yyyy-MM-dd"),
                "Fecha de envío de macros a Finanzas", actor, now, cancellationToken);
            if (!entity.MacrosEnviadasFinanzas)
            {
                entity.MacrosEnviadasFinanzas = true;
                await AddFinancialEventAsync(db, entity, "MacrosEnviadasFinanzas", "False", "True",
                    "Fecha de envío de macros registrada", actor, now, cancellationToken);
            }
        }

        if (request.MacrosEnviadasFinanzas is { } macros)
        {
            if (request.FechaEnvioMacrosFinanzas is not null && !macros) macros = true;
            if (!macros && request.FechaEnvioMacrosFinanzas is null && entity.FechaEnvioMacrosFinanzas is not null)
            {
                throw new InvalidOperationException(
                    "No se puede marcar macros como no enviadas mientras exista una fecha de envío registrada.");
            }
            if (entity.MacrosEnviadasFinanzas != macros)
            {
                var old = entity.MacrosEnviadasFinanzas;
                entity.MacrosEnviadasFinanzas = macros;
                await AddFinancialEventAsync(db, entity, "MacrosEnviadasFinanzas", old.ToString(), macros.ToString(),
                    "Confirmación de macros enviadas", actor, now, cancellationToken);
            }
        }
        if (request.TieneDescuentoEquipo is { } descuento && entity.TieneDescuentoEquipo != descuento)
        {
            var old = entity.TieneDescuentoEquipo;
            entity.TieneDescuentoEquipo = descuento;
            await AddFinancialEventAsync(db, entity, "TieneDescuentoEquipo", old.ToString(), descuento.ToString(),
                "Declaración de descuento por equipos", actor, now, cancellationToken);
        }

        entity.ActualizadoEl = now;
        entity.ActualizadoPor = actor;
        await SaveFinancialAsync(db, cancellationToken);
        return (await GetAsync(cesadoProcesoId, true, cancellationToken))!;
    }

    public async Task<CesadoExpedienteDetalleDto> RegistrarPagoAsync(
        int cesadoProcesoId,
        RegistrarPagoRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (request.FechaPago == default) throw new InvalidOperationException("Indica la fecha real de pago.");
        if (request.FechaPago > clock.PeruToday()) throw new InvalidOperationException("No se puede registrar un pago con fecha futura.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos.FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");
        EnsureRowVersion(entity, request.RowVersion);
        if (entity.FechaPago is not null)
        {
            throw new InvalidOperationException("El pago ya está registrado. Usa la corrección de pago con motivo.");
        }

        var now = clock.UtcStamp();
        var actor = request.Actor?.Trim();
        entity.FechaPago = request.FechaPago;
        entity.ActualizadoEl = now;
        entity.ActualizadoPor = actor;
        await AddFinancialEventAsync(db, entity, "FechaPago", null, request.FechaPago.ToString("yyyy-MM-dd"),
            "Registro de pago", actor, now, cancellationToken);
        await SaveFinancialAsync(db, cancellationToken);
        return (await GetAsync(cesadoProcesoId, true, cancellationToken))!;
    }

    public async Task<CesadoExpedienteDetalleDto> CorregirPagoAsync(
        int cesadoProcesoId,
        CorregirPagoRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (request.FechaPago == default) throw new InvalidOperationException("Indica la fecha real de pago.");
        if (request.FechaPago > clock.PeruToday()) throw new InvalidOperationException("No se puede registrar un pago con fecha futura.");
        if (string.IsNullOrWhiteSpace(request.Motivo)) throw new InvalidOperationException("Indica el motivo de la corrección.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos.FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");
        EnsureRowVersion(entity, request.RowVersion);
        if (entity.FechaPago is null) throw new InvalidOperationException("No hay un pago registrado para corregir.");
        if (entity.FechaPago == request.FechaPago) return (await GetAsync(cesadoProcesoId, true, cancellationToken))!;

        var now = clock.UtcStamp();
        var actor = request.Actor?.Trim();
        var old = entity.FechaPago;
        entity.FechaPago = request.FechaPago;
        entity.ActualizadoEl = now;
        entity.ActualizadoPor = actor;
        await AddFinancialEventAsync(db, entity, "FechaPago", old?.ToString("yyyy-MM-dd"), request.FechaPago.ToString("yyyy-MM-dd"),
            $"Corrección de pago: {request.Motivo.Trim()}", actor, now, cancellationToken);
        await SaveFinancialAsync(db, cancellationToken);
        return (await GetAsync(cesadoProcesoId, true, cancellationToken))!;
    }
    public async Task<CesadoExpedienteDetalleDto> ConfirmarAusenciaActivosAsync(
        int cesadoProcesoId,
        ConfirmarAusenciaActivosRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        var motivo = request.Motivo?.Trim();
        if (string.IsNullOrWhiteSpace(motivo))
        {
            throw new InvalidOperationException("Indica el motivo de la confirmación manual.");
        }
        if (motivo.Length > 1000)
        {
            throw new InvalidOperationException("El motivo supera el máximo de 1000 caracteres.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");
        if (!entity.SeguimientoActivo
            || string.Equals(entity.EstadoGeneral, CesadoProcesoEstado.Anulado, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("El expediente está desactivado o anulado.");
        }
        if (string.Equals(entity.EstadoVerificacionActivos, CesadoProcesoEstado.Liberado, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("El expediente ya está liberado.");
        }

        var now = clock.UtcStamp();
        var actor = request.Actor?.Trim();
        var previous = entity.EstadoVerificacionActivos;
        entity.EstadoVerificacionActivos = CesadoProcesoEstado.SinActivosConfirmados;
        entity.TieneActivoVerificado = true;
        entity.FechaVerificacionActivos = now;
        entity.VerificadoActivosPor = actor;
        entity.ObservacionVerificacion = $"Confirmación manual de ausencia de activos: {motivo}";
        if (string.Equals(previous, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase))
        {
            entity.EstadoGeneral = CesadoProcesoEstado.EnVerificacion;
        }
        entity.ActualizadoEl = now;
        entity.ActualizadoPor = actor;

        await CesesHistorialWriter.AddAsync(
            db, entity.CesadoProcesoID, TipoEventoCatalogo.VerificacionActivos, "EstadoVerificacionActivos",
            previous, CesadoProcesoEstado.SinActivosConfirmados, previous, CesadoProcesoEstado.SinActivosConfirmados,
            motivo, CesadoProcesoHistorialOrigen.Manual, actor, now,
            "La verificación de activos se completó por revisión administrativa.", false, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (await GetAsync(cesadoProcesoId, true, cancellationToken))!;
    }
    public async Task<CesadoExpedienteDetalleDto> ConfirmarLiberacionAsync(
        int cesadoProcesoId,
        ConfirmarLiberacionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (request.FechaConfirmacion == default)
        {
            throw new InvalidOperationException("Indica la fecha oficial de confirmación de liberación.");
        }

        var evaluation = await liberacion.EvaluateAsync(cesadoProcesoId, cancellationToken);
        if (evaluation.NoRequiereLiberacionPorActivos)
        {
            throw new InvalidOperationException("El expediente no requiere liberación por activos.");
        }
        if (!evaluation.PuedeProponerLiberacion)
        {
            var pendientes = evaluation.Pendientes.Count == 0 ? "sin detalle" : string.Join("; ", evaluation.Pendientes);
            throw new InvalidOperationException($"No se puede confirmar la liberación: {pendientes}.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.CesadoProcesos
            .FirstOrDefaultAsync(item => item.CesadoProcesoID == cesadoProcesoId, cancellationToken)
            ?? throw new InvalidOperationException("El expediente no existe.");

        var now = clock.UtcStamp();
        var previous = entity.EstadoVerificacionActivos;
        entity.FechaLiberacionAdmin = request.FechaConfirmacion;
        entity.EstadoVerificacionActivos = CesadoProcesoEstado.Liberado;
        entity.EstadoGeneral = CesadoProcesoEstado.Cerrado;
        entity.ObservacionVerificacion = string.IsNullOrWhiteSpace(request.Observacion)
            ? entity.ObservacionVerificacion
            : request.Observacion.Trim();
        entity.ActualizadoEl = now;
        entity.ActualizadoPor = request.Actor?.Trim();

        await CesesHistorialWriter.AddAsync(
            db, entity.CesadoProcesoID, TipoEventoCatalogo.Liberacion, "FechaLiberacionAdmin",
            null, request.FechaConfirmacion.ToString("yyyy-MM-dd"), previous, CesadoProcesoEstado.Liberado,
            request.Observacion, request.OrigenFecha ?? CesadoProcesoHistorialOrigen.Manual, request.Actor,
            now, "La gestión administrativa de tus equipos ha finalizado.", true, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (await GetAsync(cesadoProcesoId, true, cancellationToken))!;
    }

    private static string AuditoriaCategoria(string tipoEvento, string? campo, string origen, string? motivo)
    {
        if (string.Equals(tipoEvento, TipoEventoCatalogo.Creacion, StringComparison.OrdinalIgnoreCase)
            || string.Equals(tipoEvento, TipoEventoCatalogo.Importacion, StringComparison.OrdinalIgnoreCase)) return "Registro de expedientes";
        if (string.Equals(tipoEvento, TipoEventoCatalogo.VerificacionBUK, StringComparison.OrdinalIgnoreCase)) return "Verificación BUK";
        if (string.Equals(tipoEvento, TipoEventoCatalogo.VerificacionActivos, StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(origen, CesadoProcesoHistorialOrigen.Manual, StringComparison.OrdinalIgnoreCase)
                ? "Confirmaciones manuales" : "Verificación Zoho";
        }
        if (string.Equals(tipoEvento, TipoEventoCatalogo.Liberacion, StringComparison.OrdinalIgnoreCase)) return "Liberación administrativa";
        if (string.Equals(tipoEvento, TipoEventoCatalogo.Pago, StringComparison.OrdinalIgnoreCase)) return "Pagos registrados";
        if (string.Equals(tipoEvento, TipoEventoCatalogo.Asociacion, StringComparison.OrdinalIgnoreCase)
            || string.Equals(tipoEvento, TipoEventoCatalogo.Reasignacion, StringComparison.OrdinalIgnoreCase)
            || string.Equals(tipoEvento, TipoEventoCatalogo.Devolucion, StringComparison.OrdinalIgnoreCase)) return "Activos y devoluciones";
        if (string.Equals(tipoEvento, TipoEventoCatalogo.Desactivacion, StringComparison.OrdinalIgnoreCase)
            || string.Equals(tipoEvento, TipoEventoCatalogo.Reingreso, StringComparison.OrdinalIgnoreCase)) return "Seguimiento del expediente";
        if (string.Equals(tipoEvento, TipoEventoCatalogo.Actualizacion, StringComparison.OrdinalIgnoreCase))
        {
            if (campo is "FechaEnvioListaFinanzas" or "MacrosEnviadasFinanzas" or "FechaEnvioMacrosFinanzas") return "Envíos a Finanzas";
            if (campo is "FechaPago") return motivo?.Contains("corrección", StringComparison.OrdinalIgnoreCase) == true ? "Correcciones" : "Pagos registrados";
            if (campo is "Liquidacion" or "NetoLbs" or "TieneDescuentoEquipo" or "ComentariosRemuneraciones" or "EnviadoPorPlataforma" or "FechaPago") return "Información de liquidación";
            return "Actualización del expediente";
        }
        return "Otros movimientos";
    }

    private static string AuditoriaDescripcion(string tipoEvento, string? campo, string? motivo)
    {
        var label = AuditoriaCampoEtiqueta(campo);
        return tipoEvento switch
        {
            TipoEventoCatalogo.Creacion => "Se registró la creación del expediente.",
            TipoEventoCatalogo.Importacion => "Se incorporó información histórica del expediente.",
            TipoEventoCatalogo.VerificacionBUK => "Se registró una verificación de la relación laboral.",
            TipoEventoCatalogo.VerificacionActivos => "Se registró una verificación de activos.",
            TipoEventoCatalogo.Liberacion => "Se registró la liberación administrativa.",
            TipoEventoCatalogo.Pago => "Se registró un pago.",
            TipoEventoCatalogo.Desactivacion => "Se desactivó el seguimiento del expediente.",
            TipoEventoCatalogo.Reingreso => "Se registró un reingreso.",
            TipoEventoCatalogo.Asociacion or TipoEventoCatalogo.Reasignacion or TipoEventoCatalogo.Devolucion => "Se actualizó la gestión de activos.",
            TipoEventoCatalogo.Actualizacion when campo == "FechaPago" && motivo?.Contains("corrección", StringComparison.OrdinalIgnoreCase) == true => "Se corrigió la fecha de pago con motivo registrado.",
            TipoEventoCatalogo.Actualizacion => $"Se actualizó {label}.",
            _ => "Se registró un movimiento del expediente."
        };
    }

    private static string? AuditoriaCampoEtiqueta(string? campo) => campo switch
    {
        null or "" => null,
        "FechaPago" => "Fecha de pago",
        "FechaLiberacionAdmin" => "Fecha de liberación administrativa",
        "FechaEnvioListaFinanzas" => "Fecha de envío de lista de cesados a Finanzas",
        "MacrosEnviadasFinanzas" => "Envío de macros a Finanzas",
        "FechaEnvioMacrosFinanzas" => "Fecha de envío de macros a Finanzas",
        "TieneActivoEmpresa" => "Declaración inicial de activos",
        "TieneActivoVerificado" => "Resultado de verificación de activos",
        "NetoLbs" => "Importe neto de liquidación",
        "Liquidacion" => "Corresponde liquidación",
        "TieneDescuentoEquipo" => "Descuento por equipos",
        "ComentariosRemuneraciones" => "Comentarios de Remuneraciones",
        "EnviadoPorPlataforma" => "Envío por plataforma",
        "EstadoGeneral" => "Estado del expediente",
        "EstadoVerificacionBUK" => "Estado de verificación BUK",
        "EstadoVerificacionActivos" => "Estado de verificación de activos",
        "FechaIngreso" => "Fecha de ingreso",
        "FechaCese" => "Fecha de cese",
        "MotivoCese" => "Motivo de cese",
        "Periodo" => "Periodo",
        _ => "Campo del expediente"
    };

    private static string? AuditoriaValor(string? value) => value switch
    {
        null or "" => null,
        "True" => "Sí",
        "False" => "No",
        _ => value
    };
    private static CesesConciliacionItemDto ClasificarConciliacion(
        CesadoProceso item,
        int solicitudesSinAsociar,
        bool posibleDuplicado,
        bool includeFinancial)
    {
        var findings = new List<ConciliacionHallazgo>();

        void Add(string code, string message, string severity) =>
            findings.Add(new ConciliacionHallazgo(code, message, severity));

        if (string.Equals(item.EstadoVerificacionBUK, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase))
        {
            Add("BUK sin verificar", "La relación laboral aún no tiene verificación BUK.", "Posible");
        }
        else if (string.Equals(item.EstadoVerificacionBUK, CesadoProcesoEstado.Discrepancia, StringComparison.OrdinalIgnoreCase))
        {
            Add("Discrepancia BUK", "BUK reporta una discrepancia en la relación laboral.", "Confirmada");
        }
        else if (string.Equals(item.EstadoVerificacionBUK, CesadoProcesoEstado.NoEncontrado, StringComparison.OrdinalIgnoreCase))
        {
            Add("BUK no encontrado", "BUK no devolvió una relación inequívoca.", "Posible");
        }

        if (item.FechaIngreso is null || item.FechaCese is null)
        {
            Add("Fechas incompletas", "El expediente no tiene fecha de ingreso y cese completas.", "Posible");
        }
        if (string.IsNullOrWhiteSpace(item.ExpedienteClave))
        {
            Add("Clave histórica ausente", "El expediente no tiene ExpedienteClave; puede ser histórico.", "Posible");
        }
        if (posibleDuplicado)
        {
            Add("Posible duplicidad", "Existe más de un expediente con el mismo empleado y fechas.", "Confirmada");
        }

        var state = item.EstadoVerificacionActivos;
        if (string.Equals(state, CesadoProcesoEstado.SinVerificar, StringComparison.OrdinalIgnoreCase))
        {
            Add("Activos sin verificar", "La verificación de activos está pendiente.", "Posible");
        }
        else if (string.Equals(state, CesadoProcesoEstado.Discrepancia, StringComparison.OrdinalIgnoreCase))
        {
            Add("Discrepancia de activos", "La verificación reportó una discrepancia.", "Confirmada");
        }
        else if (string.Equals(state, CesadoProcesoEstado.SinEvidencia, StringComparison.OrdinalIgnoreCase))
        {
            Add("Sin evidencia suficiente", "No hay Kardex suficiente para confirmar ausencia de activos.", "SinEvidencia");
        }
        else if (item.TieneActivoEmpresa && string.Equals(state, CesadoProcesoEstado.SinActivosConfirmados, StringComparison.OrdinalIgnoreCase))
        {
            Add("Declara activos y ausencia confirmada", "El Excel declara activos, pero la verificación confirma ausencia.", "Confirmada");
        }
        else if (!item.TieneActivoEmpresa
                 && (string.Equals(state, CesadoProcesoEstado.ConActivos, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(state, CesadoProcesoEstado.EnDevolucion, StringComparison.OrdinalIgnoreCase)))
        {
            Add("Declara ausencia y Kardex con activos", "El Excel declara ausencia, pero el Kardex confirma activos.", "Confirmada");
        }

        var openRequests = item.Traslados.Count(solicitud => SolicitudEstadoCatalogo.EsRelevante(solicitud.EstadoGeneral)
                                                             && !SolicitudEstadoCatalogo.EsFinal(solicitud.EstadoGeneral));
        if (openRequests > 0)
        {
            Add("Solicitudes abiertas", $"{openRequests} solicitud(es) relevante(s) siguen abiertas.", "Posible");
        }
        if (solicitudesSinAsociar > 0)
        {
            Add("Asociación ambigua", $"{solicitudesSinAsociar} solicitud(es) no tienen asociación inequívoca.", "Posible");
        }
        if (item.FechaLiberacionAdmin is not null
            && !string.Equals(state, CesadoProcesoEstado.Liberado, StringComparison.OrdinalIgnoreCase))
        {
            Add("Liberación histórica sin evidencia", "Administración figura liberada en el Excel, sin verificación digital.", "Posible");
        }
        if (string.Equals(state, CesadoProcesoEstado.Liberado, StringComparison.OrdinalIgnoreCase)
            && item.Activos.Count(activo => CesesEvaluador.EsAsignado(activo.EstadoActivo)) > 0)
        {
            Add("Liberación con activos pendientes", "El expediente figura liberado, pero conserva activos asignados.", "Confirmada");
        }

        if (includeFinancial)
        {
            if (item.Liquidacion == false && (item.NetoLbs is not null || item.FechaPago is not null))
            {
                Add("Liquidación inconsistente", "Liquidación = No con importe o pago registrado.", "Confirmada");
            }
            if (item.Liquidacion == true && item.NetoLbs is null)
            {
                Add("Liquidación sin importe", "Liquidación = Sí, pero NetoLbs no está determinado.", "Posible");
            }
            if (item.FechaPago is not null
                && (item.Liquidacion != true || item.FechaLiberacionAdmin is null))
            {
                Add("Pago con información incompleta", "Hay pago registrado con liquidación o liberación administrativa incompleta.", "Posible");
            }
            if (item.MacrosEnviadasFinanzas && item.FechaEnvioMacrosFinanzas is null)
            {
                Add("Macros históricas sin fecha", "Las macros figuran enviadas, pero no existe fecha informada.", "Posible");
            }
            if (!item.MacrosEnviadasFinanzas && item.FechaEnvioMacrosFinanzas is not null)
            {
                Add("Envío de macros inconsistente", "Existe fecha de envío de macros, pero figuran como no enviadas.", "Confirmada");
            }
        }

        var confirmed = findings.Any(finding => finding.Severity == "Confirmada");
        var withoutEvidence = findings.Any(finding => finding.Severity == "SinEvidencia");
        var pending = findings.Any(finding => finding.Severity == "Posible");
        var stateConciliacion = confirmed ? "Discrepancia"
            : withoutEvidence ? "Sin evidencia"
            : pending ? "Pendiente"
            : "Conciliado";

        return new CesesConciliacionItemDto
        {
            CesadoProcesoID = item.CesadoProcesoID,
            EmployeeID = item.EmployeeID,
            EmpleadoNombre = item.Employee?.FullName,
            TipoDocumento = item.Employee?.DocumentType,
            Documento = item.Employee?.DocumentNumber,
            FechaCese = item.FechaCese,
            Periodo = item.Periodo,
            Origen = item.Origen,
            TieneActivoEmpresa = item.TieneActivoEmpresa,
            TieneActivoVerificado = item.TieneActivoVerificado,
            EstadoVerificacionBUK = item.EstadoVerificacionBUK,
            EstadoVerificacionActivos = item.EstadoVerificacionActivos,
            EstadoGeneral = item.EstadoGeneral,
            AdministracionPunto = item.AdministracionPunto,
            FechaLiberacionAdmin = item.FechaLiberacionAdmin,
            SeguimientoActivo = item.SeguimientoActivo,
            FechaVerificacionActivos = item.FechaVerificacionActivos,
            ActivosPendientes = item.Activos.Count(activo => CesesEvaluador.EsAsignado(activo.EstadoActivo)),
            SolicitudesSinAsociar = solicitudesSinAsociar,
            EstadoConciliacion = stateConciliacion,
            TiposDiscrepancia = findings.Select(finding => finding.Code).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Mensajes = findings.Select(finding => finding.Message).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            TieneDiscrepanciaConfirmada = confirmed,
            TieneInformacionSuficiente = !withoutEvidence
        };
    }

    private sealed record ConciliacionHallazgo(string Code, string Message, string Severity);
    private static bool EsCampoFinanciero(string? campo) =>
        campo is "Liquidacion" or "NetoLbs" or "TieneDescuentoEquipo"
            or "ComentariosRemuneraciones" or "FechaEnvioListaFinanzas"
            or "MacrosEnviadasFinanzas" or "FechaEnvioMacrosFinanzas" or "FechaPago" or "EnviadoPorPlataforma";
    private static void EnsureRowVersion(CesadoProceso entity, byte[]? rowVersion)
    {
        if (rowVersion is null)
        {
            if (entity.RowVersion is null) return;
            throw new InvalidOperationException("La versión del expediente es requerida. Recarga el detalle e inténtalo de nuevo.");
        }
        if (entity.RowVersion is not null && !entity.RowVersion.SequenceEqual(rowVersion))
        {
            throw new InvalidOperationException("El expediente fue modificado por otro usuario. Recarga el detalle antes de guardar.");
        }
    }

    private static async Task AddFinancialEventAsync(
        IbrDbContext db,
        CesadoProceso entity,
        string field,
        string? oldValue,
        string? newValue,
        string motivo,
        string? actor,
        DateTime now,
        CancellationToken cancellationToken)
    {
        await CesesHistorialWriter.AddAsync(
            db, entity.CesadoProcesoID, TipoEventoCatalogo.Actualizacion, field, oldValue, newValue,
            null, null, motivo, CesadoProcesoHistorialOrigen.Manual, actor, now, null, false, cancellationToken);
    }

    private static async Task SaveFinancialAsync(IbrDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new InvalidOperationException(
                "El expediente fue modificado por otro usuario. Recarga el detalle antes de guardar.", exception);
        }
    }
    private static void SetString(
        Dictionary<string, string?> previous,
        string field,
        string? current,
        string? incoming,
        Action<string?> apply)
    {
        if (incoming is null) return;
        if (string.Equals(current, incoming, StringComparison.Ordinal)) return;
        previous[field] = current;
        apply(incoming);
    }

    private static void SetStruct<T>(
        Dictionary<string, string?> previous,
        string field,
        T current,
        T? incoming,
        Action<T> apply) where T : struct
    {
        if (incoming is null) return;
        var value = incoming.Value;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        previous[field] = current.ToString();
        apply(value);
    }

    private static void SetNullable<T>(
        Dictionary<string, string?> previous,
        string field,
        T? current,
        T? incoming,
        Action<T?> apply) where T : struct
    {
        if (incoming is null) return;
        if (Nullable.Equals(current, incoming)) return;
        previous[field] = current?.ToString();
        apply(incoming);
    }

    private static string? GetFieldValue(CesadoProceso item, string field) => field switch
    {
        nameof(CesadoProceso.Periodo) => item.Periodo,
        nameof(CesadoProceso.Liquidacion) => item.Liquidacion?.ToString(),
        nameof(CesadoProceso.NetoLbs) => item.NetoLbs?.ToString(),
        nameof(CesadoProceso.ComentariosRemuneraciones) => item.ComentariosRemuneraciones,
        nameof(CesadoProceso.FechaEnvioListaFinanzas) => item.FechaEnvioListaFinanzas?.ToString("yyyy-MM-dd"),
        nameof(CesadoProceso.AdministracionPunto) => item.AdministracionPunto,
        nameof(CesadoProceso.FechaLiberacionAdmin) => item.FechaLiberacionAdmin?.ToString("yyyy-MM-dd"),
        nameof(CesadoProceso.MacrosEnviadasFinanzas) => item.MacrosEnviadasFinanzas.ToString(),
        nameof(CesadoProceso.FechaPago) => item.FechaPago?.ToString("yyyy-MM-dd"),
        nameof(CesadoProceso.EnviadoPorPlataforma) => item.EnviadoPorPlataforma.ToString(),
        nameof(CesadoProceso.TieneActivoEmpresa) => item.TieneActivoEmpresa.ToString(),
        nameof(CesadoProceso.TieneDescuentoEquipo) => item.TieneDescuentoEquipo.ToString(),
        nameof(CesadoProceso.TieneActivoVerificado) => item.TieneActivoVerificado?.ToString(),
        nameof(CesadoProceso.ObservacionVerificacion) => item.ObservacionVerificacion,
        nameof(CesadoProceso.MotivoCese) => item.MotivoCese,
        nameof(CesadoProceso.CompanyID) => item.CompanyID?.ToString(),
        nameof(CesadoProceso.FechaIngreso) => item.FechaIngreso?.ToString("yyyy-MM-dd"),
        nameof(CesadoProceso.FechaCese) => item.FechaCese?.ToString("yyyy-MM-dd"),
        nameof(CesadoProceso.EstadoGeneral) => item.EstadoGeneral,
        _ => null
    };

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException?.Message.Contains("UX_CesadoProceso_Expediente", StringComparison.OrdinalIgnoreCase) == true
        || exception.InnerException?.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) == true;

    private static CesadoExpedienteResumenDto MapResumen(CesadoProceso item) => new()
    {
        CesadoProcesoID = item.CesadoProcesoID,
        EmployeeID = item.EmployeeID,
        EmpleadoNombre = item.Employee?.FullName,
        TipoDocumento = item.Employee?.DocumentType,
        Documento = item.Employee?.DocumentNumber,
        CompanyID = item.CompanyID,
        CompanyName = item.Company?.Name,
        Periodo = item.Periodo,
        FechaIngreso = item.FechaIngreso,
        FechaCese = item.FechaCese,
        MotivoCese = item.MotivoCese,
        VinculoLaboralId = item.VinculoLaboralId,
        EstadoGeneral = item.EstadoGeneral,
        EstadoVerificacionBUK = item.EstadoVerificacionBUK,
        EstadoVerificacionActivos = item.EstadoVerificacionActivos,
        TieneActivoEmpresa = item.TieneActivoEmpresa,
        TieneActivoVerificado = item.TieneActivoVerificado,
        Liquidacion = item.Liquidacion,
        NetoLbs = item.NetoLbs,
        AdministracionPunto = item.AdministracionPunto,
        FechaLiberacionAdmin = item.FechaLiberacionAdmin,
        FechaEnvioListaFinanzas = item.FechaEnvioListaFinanzas,
        MacrosEnviadasFinanzas = item.MacrosEnviadasFinanzas,
        FechaEnvioMacrosFinanzas = item.FechaEnvioMacrosFinanzas,
        TieneDescuentoEquipo = item.TieneDescuentoEquipo,
        FechaPago = item.FechaPago,
        SeguimientoActivo = item.SeguimientoActivo,
        Origen = item.Origen,
        ActualizadoEl = item.ActualizadoEl,
        ActivosTotal = item.Activos.Count,
        ActivosPendientes = item.Activos.Count(activo =>
            string.Equals(activo.EstadoActivo, ZohoKardexEstado.Asignado, StringComparison.OrdinalIgnoreCase)
            || string.Equals(activo.EstadoActivo, ZohoKardexEstado.AsignadoTemporal, StringComparison.OrdinalIgnoreCase)),
        SolicitudesTotal = item.Traslados.Count,
        FechaVerificacionActivos = item.FechaVerificacionActivos,
        EmpleadoStatusActual = item.Employee?.Status,
        ObservacionVerificacion = item.ObservacionVerificacion
    };

    private static CesadoExpedienteDetalleDto MapDetalle(
        CesadoProceso item,
        IReadOnlyList<ZohoKardex> kardexes,
        IReadOnlyList<TrasladoActivos> solicitudes,
        bool includeFinancial) => new()
    {
        CesadoProcesoID = item.CesadoProcesoID,
        EmployeeID = item.EmployeeID,
        EmpleadoNombre = item.Employee?.FullName,
        TipoDocumento = item.Employee?.DocumentType,
        Documento = item.Employee?.DocumentNumber,
        CompanyID = item.CompanyID,
        CompanyName = item.Company?.Name,
        Periodo = item.Periodo,
        FechaIngreso = item.FechaIngreso,
        FechaCese = item.FechaCese,
        MotivoCese = item.MotivoCese,
        VinculoLaboralId = item.VinculoLaboralId,
        ExpedienteClave = item.ExpedienteClave,
        Origen = item.Origen,
        SeguimientoActivo = item.SeguimientoActivo,
        Liquidacion = includeFinancial ? item.Liquidacion : null,
        NetoLbs = includeFinancial ? item.NetoLbs : null,
        TieneActivoEmpresa = item.TieneActivoEmpresa,
        TieneActivoVerificado = item.TieneActivoVerificado,
        TieneDescuentoEquipo = includeFinancial && item.TieneDescuentoEquipo,
        ComentariosRemuneraciones = includeFinancial ? item.ComentariosRemuneraciones : null,
        FechaEnvioListaFinanzas = includeFinancial ? item.FechaEnvioListaFinanzas : null,
        AdministracionPunto = item.AdministracionPunto,
        FechaLiberacionAdmin = item.FechaLiberacionAdmin,
        MacrosEnviadasFinanzas = includeFinancial && item.MacrosEnviadasFinanzas,
        FechaEnvioMacrosFinanzas = includeFinancial ? item.FechaEnvioMacrosFinanzas : null,
        FechaPago = includeFinancial ? item.FechaPago : null,
        EnviadoPorPlataforma = includeFinancial && item.EnviadoPorPlataforma,
        EstadoGeneral = item.EstadoGeneral,
        EstadoVerificacionBUK = item.EstadoVerificacionBUK,
        EstadoVerificacionActivos = item.EstadoVerificacionActivos,
        FechaVerificacionBUK = item.FechaVerificacionBUK,
        FechaVerificacionActivos = item.FechaVerificacionActivos,
        RowVersion = item.RowVersion,
        VerificadoBUKPor = item.VerificadoBUKPor,
        VerificadoActivosPor = item.VerificadoActivosPor,
        ObservacionVerificacion = item.ObservacionVerificacion,
        EmpleadoStatusActual = item.Employee?.Status,
        EmpleadoHireDateActual = item.Employee?.HireDate,
        EmpleadoFechaCeseActual = item.Employee?.FechaCese,
        CreadoEl = item.CreadoEl,
        CreadoPor = item.CreadoPor,
        ActualizadoEl = item.ActualizadoEl,
        ActualizadoPor = item.ActualizadoPor,
        Activos = item.Activos.OrderByDescending(activo => activo.FechaAsignacion).Select(MapActivo).ToList(),
        Historial = item.Historial
            .Where(evento => includeFinancial || !EsCampoFinanciero(evento.Campo))
            .OrderByDescending(evento => evento.FechaEvento)
            .Select(MapHistorial)
            .ToList(),
        Solicitudes = solicitudes.Select(MapSolicitud).ToList(),
        Kardex = kardexes.Select(MapKardex).ToList()
    };

    private static CesadoProcesoActivoDto MapActivo(CesadoProcesoActivo item) => new()
    {
        CesadoProcesoActivoID = item.CesadoProcesoActivoID,
        TipoActivo = item.TipoActivo,
        IdentificadorActivo = item.IdentificadorActivo,
        NumeroSerie = item.NumeroSerie,
        EstadoActivo = item.EstadoActivo,
        FechaAsignacion = item.FechaAsignacion,
        FechaDesasignacion = item.FechaDesasignacion,
        OrigenEvidencia = item.OrigenEvidencia,
        EstadoVerificacion = item.EstadoVerificacion,
        RequiereDevolucion = item.RequiereDevolucion,
        ObservacionInterna = item.ObservacionInterna,
        MensajePublico = item.MensajePublico,
        EsPublico = item.EsPublico
    };

    private static CesadoProcesoHistorialDto MapHistorial(CesadoProcesoHistorial item) => new()
    {
        CesadoProcesoHistorialID = item.CesadoProcesoHistorialID,
        TipoEvento = item.TipoEvento,
        Campo = item.Campo,
        ValorAnterior = item.ValorAnterior,
        ValorNuevo = item.ValorNuevo,
        EstadoAnterior = item.EstadoAnterior,
        EstadoNuevo = item.EstadoNuevo,
        Motivo = item.Motivo,
        Origen = item.Origen,
        Usuario = item.Usuario,
        FechaEvento = item.FechaEvento,
        MensajePublico = item.MensajePublico,
        EsPublico = item.EsPublico
    };

    private static TrasladoActivoDto MapSolicitud(TrasladoActivos item) => new()
    {
        TrasladoID = item.TrasladoID,
        ZohoRecordId = item.ZohoRecordId,
        NroSolicitud = item.NroSolicitud,
        TipoSolicitud = item.TipoSolicitud,
        DetalleSolicitud = item.DetalleSolicitud,
        EstadoGeneral = item.EstadoGeneral,
        CesadoID = item.CesadoID,
        FechaHoraSolicitud = item.FechaHoraSolicitud,
        FechaHoraAtencion = item.FechaHoraAtencion,
        FechaCargosAFinanzas = item.FechaCargosAFinanzas,
        EquipoAEntregarORecoger = item.EquipoAEntregarORecoger,
        ZohoKardexRecordId = item.ZohoKardexRecordId,
        MensajePublico = SolicitudEstadoCatalogo.MensajePublico(item.EstadoGeneral),
        Relevante = SolicitudEstadoCatalogo.EsRelevante(item.EstadoGeneral),
        Huerfana = SolicitudEstadoCatalogo.EsHuerfana(item.EstadoGeneral),
        UltimaConsultaZohoEl = item.UltimaConsultaZohoEl,
        Historial = item.Historial.OrderBy(evento => evento.FechaEstado).Select(evento => new TrasladoActivoHistorialDto
        {
            HistorialID = evento.HistorialID,
            Estado = evento.Estado,
            FechaEstado = evento.FechaEstado,
            OrigenFecha = evento.OrigenFecha,
            MensajePublico = evento.MensajePublico,
            EsPublico = evento.EsPublico,
            MensajeEditado = evento.MensajeEditado,
            DetectadoEl = evento.DetectadoEl
        }).ToList()
    };

    private static ZohoKardexDto MapKardex(ZohoKardex item) => new()
    {
        ZohoRecordId = item.ZohoRecordId,
        DocumentNumber = item.DocumentNumber,
        DocumentType = item.DocumentType,
        NombreCompleto = item.NombreCompleto,
        EstatusTrabajador = item.EstatusTrabajador,
        EstatusAtencion = item.EstatusAtencion,
        EstatusGeneralTrabajador = item.EstatusGeneralTrabajador,
        ValidacionFinanzas = item.ValidacionFinanzas,
        AsignadoEn = item.AsignadoEn,
        AsignadoEnSede = item.AsignadoEnSede,
        AsignadoEnDomicilio = item.AsignadoEnDomicilio,
        Sede = item.Sede,
        Linea = item.Linea,
        Departamento = item.Departamento,
        DetalleSolicitud = item.DetalleSolicitud,
        EstadoTI = item.EstadoTI,
        FechaIngreso = item.FechaIngreso,
        FechaCese = item.FechaCese,
        FechaLiberacionLiquidacion = item.FechaLiberacionLiquidacion,
        FechaRecepcionDocumento = item.FechaRecepcionDocumento,
        FechaRegistro = item.FechaRegistro,
        FechaNuevaSolicitud = item.FechaNuevaSolicitud,
        Correlativo = item.Correlativo,
        SolicitudReferencia = item.SolicitudReferencia,
        ValorActivoSoles = item.ValorActivoSoles,
        ZohoLastActivityTime = item.ZohoLastActivityTime,
        Detalles = item.Detalles.Select(detalle => new ZohoKardexDetalleDto
        {
            ZohoDetalleRecordId = detalle.ZohoDetalleRecordId,
            TipoActivo = detalle.TipoActivo,
            IdentificadorActivo = detalle.IdentificadorActivo,
            NumeroSerie = detalle.NumeroSerie,
            EstatusActivo = detalle.EstatusActivo,
            FechaAsignacion = detalle.FechaAsignacion,
            FechaDesasignacion = detalle.FechaDesasignacion,
            AsignacionEn = detalle.AsignacionEn,
            Observaciones = detalle.Observaciones,
            CreatedTime = detalle.CreatedTime,
            ModifiedTime = detalle.ModifiedTime
        }).ToList()
    };
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.MasterData;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>
/// Paso 1 del asistente de importación: lee el Excel recibido, valida que tenga exactamente las 22
/// columnas del reporte, guarda las filas crudas en <c>Vacaciones_StgReporteExcel</c> bajo un nuevo
/// <c>Vacaciones_StgLote</c> (Borrador) y devuelve las diferencias contra la versión vigente
/// (<c>Vacaciones_LedgerFinal</c> o, si aún no existe, el último lote de <c>Vacaciones_ReporteExcel</c>).
/// </summary>
public sealed class RemuneracionesImportacionService : IRemuneracionesImportacionService
{
    /// <summary>Las 22 columnas obligatorias del Excel maestro (rótulos tal como vienen).</summary>
    private static readonly string[] ExpectedHeaders =
    [
        "TIPO DE DOCUMENTO", "NÚMERO DOCUMENTO", "CÓDIGO FICHA", "ESTADO", "NOMBRE", "CARGO", "AREA", "CENTRO DE COSTO",
        "FECHA DE INGRESO", "FECHA DE TÉRMINO", "PERIODO", "INICIO DE PERIODO", "FIN DE PERIODO", "MAXIMO GOCE", "TIPO",
        "GANADAS (+)", "TOMADAS (-)", "COMPENSADAS (-)", "ADELANTADAS (-)", "VENCIDAS (-)", "TRUNCAS (+)", "SALDO PENDIENTE",
    ];

    private static readonly HashSet<string> ExpectedHeaderKeys =
        ExpectedHeaders.Select(ReporteExcelImportService.NormalizeText).ToHashSet(StringComparer.Ordinal);

    private readonly IDbContextFactory<IbrDbContext> _dbContextFactory;
    private readonly TimeProvider _clock;
    private readonly IImpersonationWriteGuard? _writeGuard;

    public RemuneracionesImportacionService(
        IDbContextFactory<IbrDbContext> dbContextFactory,
        TimeProvider clock,
        IImpersonationWriteGuard? writeGuard = null)
    {
        _dbContextFactory = dbContextFactory;
        _clock = clock;
        _writeGuard = writeGuard;
    }

    public async Task<ImportacionPreviewDto> PrevisualizarAsync(
        ImportacionArchivo archivo,
        DateOnly fechaCorte,
        string importadoPor,
        CancellationToken cancellationToken = default)
    {
        if (_writeGuard is not null) await _writeGuard.EnsureCanWriteAsync(cancellationToken);

        var fileName = Path.GetFileName(archivo.NombreArchivo);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "importacion.xlsx";

        var bytes = await ReadAllBytesAsync(archivo.Contenido, cancellationToken);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));

        var rows = await Task.Run(() => ParseWorkbook(bytes, fileName, cancellationToken), cancellationToken);
        if (rows.Count == 0)
        {
            throw new InvalidDataException($"El archivo «{fileName}» no contiene filas con «NÚMERO DOCUMENTO».");
        }

        var employeeByDni = await LoadActiveEmployeesByDniAsync(cancellationToken);
        var resolved = rows
            .Select(row => row with { EmployeeId = employeeByDni.TryGetValue(row.DocumentCanonical, out var id) ? id : null })
            .ToList();

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = _clock.UtcStamp();

        var (loteId, diffs) = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // Reintento limpio: se descarta el tracking del intento anterior fallido.
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var lote = new VacationStgLote
            {
                FechaCorte = fechaCorte,
                NombreArchivo = fileName,
                HashArchivo = hash,
                ImportadoPor = string.IsNullOrWhiteSpace(importadoPor) ? "desconocido" : importadoPor,
                Estado = VacationStgLoteEstado.Borrador,
                ImportadoEl = now,
            };
            db.StgLotes.Add(lote);
            await db.SaveChangesAsync(cancellationToken);

            foreach (var row in resolved)
            {
                db.StgReporteExcels.Add(new VacationStgReporteExcel
                {
                    LoteId = lote.Id,
                    FilaExcel = row.ExcelRow,
                    EmployeeId = row.EmployeeId,
                    DocumentCanonical = row.DocumentCanonical,
                    DocumentType = row.DocumentType,
                    DocumentNumber = row.DocumentNumber,
                    FichaCode = row.FichaCode,
                    State = row.State,
                    FullName = row.FullName,
                    JobTitle = row.JobTitle,
                    Area = row.Area,
                    CostCenter = row.CostCenter,
                    HireDate = row.HireDate,
                    TerminationDate = row.TerminationDate,
                    Period = row.Period,
                    PeriodStartDate = row.PeriodStartDate,
                    PeriodEndDate = row.PeriodEndDate,
                    MaxUseDate = row.MaxUseDate,
                    BagType = row.BagType,
                    EarnedDays = row.EarnedDays,
                    TakenDays = row.TakenDays,
                    CompensatedDays = row.CompensatedDays,
                    AdvancedDays = row.AdvancedDays,
                    ExpiredDays = row.ExpiredDays,
                    TruncatedDays = row.TruncatedDays,
                    PendingBalance = row.PendingBalance,
                });
            }

            await db.SaveChangesAsync(cancellationToken);
            var diffs = await BuildDiffAsync(db, resolved, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (lote.Id, diffs);
        });

        var sinMatch = resolved
            .Where(row => row.EmployeeId is null)
            .Select(row => row.DocumentNumber)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new ImportacionPreviewDto(
            LoteId: loteId,
            NombreArchivo: fileName,
            HashArchivo: hash,
            FechaCorte: fechaCorte,
            FilasLeidas: resolved.Count,
            FilasSinEmpleado: resolved.Count(row => row.EmployeeId is null),
            Diferencias: diffs.Count,
            Cambios: diffs,
            DnisSinMatch: sinMatch);
    }

    public async Task<ImportacionMapeoDto> MapearSolicitudesAsync(int loteId, CancellationToken cancellationToken = default)
    {
        if (_writeGuard is not null) await _writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var loteExists = await db.StgLotes.AnyAsync(lote => lote.Id == loteId, cancellationToken);
            if (!loteExists)
            {
                throw new InvalidOperationException($"No existe el lote de staging {loteId}.");
            }

            var staging = await db.StgReporteExcels.AsNoTracking()
                .Where(row => row.LoteId == loteId)
                .ToListAsync(cancellationToken);
            if (staging.Count == 0)
            {
                throw new InvalidOperationException($"El lote de staging {loteId} no tiene filas.");
            }

            var employeeIds = staging
                .Where(row => row.EmployeeId is not null)
                .Select(row => row.EmployeeId!.Value)
                .Distinct()
                .ToList();

            var employees = await db.Employees.AsNoTracking()
                .Where(employee => employeeIds.Contains(employee.EmployeeId))
                .ToDictionaryAsync(employee => employee.EmployeeId, cancellationToken);

            var definitions = await db.VacationDefinitions.AsNoTracking()
                .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

            var requests = await db.VacationRequests
                .Where(request => employeeIds.Contains(request.EmployeeId)
                    && request.Status == "approved"
                    && request.RequiereAuditoria != true)
                .OrderBy(request => request.StartDate)
                .ThenBy(request => request.VacationId)
                .ToListAsync(cancellationToken);

            // Idempotencia del paso: se rehace el mapeo del lote desde cero.
            var existing = await db.StgMapeoSolicitudes
                .Where(mapping => mapping.LoteId == loteId)
                .ToListAsync(cancellationToken);
            db.StgMapeoSolicitudes.RemoveRange(existing);
            await db.SaveChangesAsync(cancellationToken);

            var now = _clock.UtcStamp();
            foreach (var request in requests) request.EstadoMapeo = VacationRequestMapeoEstado.Pendiente;

            var detail = new List<ImportacionMapeoEmpleadoDto>();
            foreach (var group in staging.Where(row => row.EmployeeId is not null).GroupBy(row => row.EmployeeId!.Value))
            {
                var employee = employees.GetValueOrDefault(group.Key);
                var hireDate = employee?.HireDate
                    ?? group.Select(row => row.HireDate).FirstOrDefault(date => date is not null);

                var buckets = group
                    .Select(row => new StagingBucket(
                        row,
                        VacationLedgerCategory.FromExcelTipo(row.BagType),
                        row.TakenDays))
                    .OrderBy(bucket => bucket.Row.PeriodStartDate ?? DateOnly.MinValue)
                    .ThenBy(bucket => bucket.Row.PeriodEndDate ?? DateOnly.MaxValue)
                    .ToList();

                var employeeRequests = requests.Where(request => request.EmployeeId == group.Key).ToList();
                int mapeadas = 0, pendientes = 0;
                decimal diasAdelantadas = 0m, diasLegales = 0m, diasPendientes = 0m;

                foreach (var request in employeeRequests)
                {
                    var dias = request.CalendarDays;
                    if (dias <= 0) continue; // devoluciones/ceros no se asignan a periodos

                    // Regla de oro: dentro del primer año desde el ingreso (antes del aniversario) = Adelantada.
                    var esAdelantada = hireDate is { } hireDateValue && request.StartDate < hireDateValue.AddYears(1);
                    var bolsa = VacationFifoEngine.IsVencidaRequest(request, definitions)
                        ? VacationLedgerCategory.LegalesVencidas
                        : VacationLedgerCategory.Legales;

                    var bucket = SelectBucket(buckets, request.StartDate, bolsa);
                    if (bucket is null || bucket.Remaining < dias)
                    {
                        // El periodo ya tiene sus Tomadas cubiertas: el sobrante queda para decisión manual.
                        pendientes++;
                        diasPendientes += dias;
                        continue;
                    }

                    bucket.Remaining -= dias;
                    mapeadas++;
                    if (esAdelantada) diasAdelantadas += dias;
                    else diasLegales += dias;

                    request.EstadoMapeo = VacationRequestMapeoEstado.Mapeada;
                    db.StgMapeoSolicitudes.Add(new VacationStgMapeoSolicitud
                    {
                        LoteId = loteId,
                        SolicitudId = request.VacationId,
                        EmployeeId = group.Key,
                        Period = bucket.Row.Period,
                        FilaExcel = bucket.Row.FilaExcel,
                        CreatedAt = now,
                    });
                }

                var diasTomadas = buckets.Sum(bucket => bucket.Row.TakenDays);
                var nombre = employee?.FullName
                    ?? group.Select(row => row.FullName).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
                    ?? $"Empleado {group.Key}";

                detail.Add(new ImportacionMapeoEmpleadoDto(
                    group.Key,
                    nombre,
                    diasTomadas,
                    mapeadas,
                    pendientes,
                    diasAdelantadas,
                    diasLegales,
                    diasPendientes,
                    BuildResumen(nombre, diasTomadas, mapeadas, diasAdelantadas, diasLegales, pendientes, diasPendientes)));
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var ordered = detail.OrderBy(row => row.Empleado, StringComparer.CurrentCultureIgnoreCase).ToList();
            return new ImportacionMapeoDto(
                loteId,
                ordered.Count,
                ordered.Sum(row => row.SolicitudesMapeadas),
                ordered.Sum(row => row.SolicitudesPendientes),
                ordered.Sum(row => row.DiasAdelantadas),
                ordered.Sum(row => row.DiasLegales),
                ordered.Sum(row => row.DiasPendientes),
                ordered);
        });
    }

    public async Task<ImportacionAsignacionDto> AsignarSolicitudAsync(
        int solicitudId,
        int loteId,
        string periodo,
        CancellationToken cancellationToken = default)
    {
        if (_writeGuard is not null) await _writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(periodo))
        {
            throw new InvalidOperationException("Indica el periodo del staging al que se asigna la solicitud.");
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var request = await db.VacationRequests
                .FirstOrDefaultAsync(item => item.VacationId == solicitudId, cancellationToken)
                ?? throw new InvalidOperationException($"No existe la solicitud {solicitudId}.");

            var trimmedPeriod = periodo.Trim();
            var stagingRow = await db.StgReporteExcels.AsNoTracking()
                .FirstOrDefaultAsync(row => row.LoteId == loteId
                    && row.EmployeeId == request.EmployeeId
                    && row.Period == trimmedPeriod, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"El periodo «{trimmedPeriod}» no existe en el staging del lote {loteId} para el empleado de la solicitud.");

            var mapping = await db.StgMapeoSolicitudes
                .FirstOrDefaultAsync(item => item.LoteId == loteId && item.SolicitudId == solicitudId, cancellationToken);
            if (mapping is null)
            {
                mapping = new VacationStgMapeoSolicitud { LoteId = loteId, SolicitudId = solicitudId };
                db.StgMapeoSolicitudes.Add(mapping);
            }

            mapping.EmployeeId = request.EmployeeId;
            mapping.Period = trimmedPeriod;
            mapping.FilaExcel = stagingRow.FilaExcel;
            mapping.CreatedAt = _clock.UtcStamp();
            request.EstadoMapeo = VacationRequestMapeoEstado.Mapeada;

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new ImportacionAsignacionDto(
                loteId,
                solicitudId,
                request.EmployeeId,
                trimmedPeriod,
                request.EstadoMapeo);
        });
    }

    public async Task<ImportacionValidacionComprasDto> ValidarComprasAsync(
        int loteId,
        CancellationToken cancellationToken = default)
    {
        if (_writeGuard is not null) await _writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var rows = await LoadStagingRowsAsync(db, loteId, cancellationToken);
            var employeeIds = rows
                .Where(row => row.EmployeeId is not null)
                .Select(row => row.EmployeeId!.Value)
                .Distinct()
                .ToList();
            var agreements = await db.AcuerdosCompra.AsNoTracking()
                .Where(acuerdo => employeeIds.Contains(acuerdo.EmployeeId))
                .ToListAsync(cancellationToken);

            var errores = new List<ImportacionErrorCompraDto>();
            int revisadas = 0, correctas = 0;

            foreach (var row in rows)
            {
                // Limpia el error de una corrida anterior antes de revalidar.
                if (row.ValidationStatus == VacationStgValidationStatus.ErrorCompra)
                {
                    row.ValidationStatus = VacationStgValidationStatus.Ok;
                    row.ValidationDetail = null;
                }

                if (row.CompensatedDays <= 0) continue;

                revisadas++;
                var diasAcuerdo = row.EmployeeId is { } employeeId
                    ? agreements
                        .Where(acuerdo => acuerdo.EmployeeId == employeeId
                            && string.Equals(acuerdo.PeriodoComprado?.Trim(), row.Period?.Trim(), StringComparison.OrdinalIgnoreCase))
                        .Sum(acuerdo => acuerdo.DiasComprados)
                    : 0m;

                if (row.EmployeeId is null || diasAcuerdo != row.CompensatedDays)
                {
                    var detalle = row.EmployeeId is null
                        ? $"La fila {row.FilaExcel} no tiene empleado resuelto; no se puede respaldar la compra."
                        : $"Compensadas {FormatDays(row.CompensatedDays)} vs acuerdo {FormatDays(diasAcuerdo)} para {row.Period}.";

                    row.ValidationStatus = VacationStgValidationStatus.ErrorCompra;
                    row.ValidationDetail = detalle;
                    errores.Add(new ImportacionErrorCompraDto(
                        row.Id,
                        row.EmployeeId,
                        row.FullName,
                        row.Period,
                        row.CompensatedDays,
                        diasAcuerdo,
                        detalle));
                }
                else
                {
                    correctas++;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new ImportacionValidacionComprasDto(
                loteId, revisadas, correctas, errores.Count, errores);
        });
    }

    public async Task<ImportacionAcumuladasDto> ProcesarAcumuladasAsync(
        int loteId,
        IReadOnlyList<int> filasStagingSeleccionadas,
        CancellationToken cancellationToken = default)
    {
        if (_writeGuard is not null) await _writeGuard.EnsureCanWriteAsync(cancellationToken);

        var selectedIds = (filasStagingSeleccionadas ?? []).Distinct().ToList();
        if (selectedIds.Count == 0)
        {
            throw new InvalidOperationException("Selecciona al menos una fila de staging para convertir a acumuladas.");
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var rows = await db.StgReporteExcels
                .Where(row => row.LoteId == loteId && selectedIds.Contains(row.Id))
                .ToListAsync(cancellationToken);

            if (rows.Count != selectedIds.Count)
            {
                throw new InvalidOperationException(
                    "Una o más filas seleccionadas no pertenecen al lote de staging indicado.");
            }

            var now = _clock.UtcStamp();
            var converted = new List<int>();
            decimal daysConverted = 0m;

            foreach (var row in rows)
            {
                if (row.IsAccumulatedConverted) continue;

                if (VacationLedgerCategory.FromExcelTipo(row.BagType) != VacationLedgerCategory.LegalesVencidas)
                {
                    throw new InvalidOperationException(
                        $"La fila {row.FilaExcel} del periodo {row.Period} no es de tipo «Legales vencidas».");
                }

                if (row.EmployeeId is not { } employeeId)
                {
                    throw new InvalidOperationException(
                        $"La fila {row.FilaExcel} del periodo {row.Period} no tiene empleado resuelto.");
                }

                if (row.ExpiredDays <= 0)
                {
                    throw new InvalidOperationException(
                        $"La fila {row.FilaExcel} del periodo {row.Period} no tiene días Vencidas para convertir.");
                }

                var dias = row.ExpiredDays;
                row.IsAccumulatedConverted = true;
                row.AccumulatedDays = dias;

                db.Conciliaciones.Add(new VacationConciliacion
                {
                    EmployeeId = employeeId,
                    LoteId = loteId,
                    Period = row.Period,
                    BagType = VacationLedgerCategory.LegalesVencidas,
                    Concept = "Acumuladas",
                    DaysC1 = dias,
                    DaysC3 = dias,
                    Delta = 0m,
                    Status = VacationConciliationStatus.Manual,
                    Detail = $"Conversión manual: {FormatDays(dias)} días de Legales vencidas a Legales_Acumuladas.",
                    Date = now,
                    EvidenceJson = JsonSerializer.Serialize(new
                    {
                        loteId,
                        filaStaging = row.Id,
                        filaExcel = row.FilaExcel,
                        employeeId,
                        periodo = row.Period,
                        bolsaAnterior = VacationLedgerCategory.LegalesVencidas,
                        bolsaNueva = VacationLedgerCategory.LegalesAcumuladas,
                        diasVencidasAnterior = dias,
                        diasAcumuladasNuevo = dias,
                    }),
                });

                converted.Add(row.Id);
                daysConverted += dias;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new ImportacionAcumuladasDto(loteId, converted.Count, daysConverted, converted);
        });
    }

    public async Task<ImportacionPublicacionDto> PublicarAsync(
        int loteId,
        CancellationToken cancellationToken = default)
    {
        if (_writeGuard is not null) await _writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var lote = await db.StgLotes.FirstOrDefaultAsync(item => item.Id == loteId, cancellationToken)
                ?? throw new InvalidOperationException($"No existe el lote de staging {loteId}.");

            if (string.Equals(lote.Estado, VacationStgLoteEstado.Publicado, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"El lote {loteId} ya fue publicado.");
            }

            var rows = await LoadStagingRowsAsync(db, loteId, cancellationToken);
            var blockers = rows
                .Where(row => !string.Equals(row.ValidationStatus, VacationStgValidationStatus.Ok, StringComparison.OrdinalIgnoreCase)
                    || row.EmployeeId is null)
                .ToList();
            if (blockers.Count > 0)
            {
                throw new InvalidOperationException(
                    $"El lote tiene {blockers.Count} fila(s) con validación pendiente (Error_Compra, Error_Solicitud o DNI sin empleado). Corrige antes de publicar.");
            }

            var now = _clock.UtcStamp();

            // La versión vigente anterior pasa al histórico.
            await db.LedgerFinales
                .Where(row => row.IsCurrent)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsCurrent, false), cancellationToken);

            var conciliaciones = 0;
            var groups = rows
                .GroupBy(row => new
                {
                    EmployeeId = row.EmployeeId!.Value,
                    row.Period,
                    BagType = row.IsAccumulatedConverted
                        ? VacationLedgerCategory.LegalesAcumuladas
                        : VacationLedgerCategory.FromExcelTipo(row.BagType),
                })
                .ToList();

            foreach (var group in groups)
            {
                var first = group.OrderBy(row => row.FilaExcel).First();
                var esAcumulada = group.Key.BagType == VacationLedgerCategory.LegalesAcumuladas;

                var ledger = new VacationLedgerFinal
                {
                    EmployeeId = group.Key.EmployeeId,
                    Period = group.Key.Period,
                    PeriodStartDate = first.PeriodStartDate,
                    PeriodEndDate = first.PeriodEndDate,
                    MaxUseDate = first.MaxUseDate
                        ?? VacationLedgerDates.DefaultMaxUseDate(first.PeriodEndDate, first.PeriodStartDate, group.Key.BagType),
                    BagType = group.Key.BagType,
                    EarnedDays = group.Sum(row => row.EarnedDays),
                    TakenDays = group.Sum(row => row.TakenDays),
                    CompensatedDays = group.Sum(row => row.CompensatedDays),
                    AdvancedDays = group.Sum(row => row.AdvancedDays),
                    ExpiredDays = esAcumulada ? 0m : group.Sum(row => row.ExpiredDays),
                    TruncatedDays = group.Sum(row => row.TruncatedDays),
                    AccumulatedDays = esAcumulada ? group.Sum(row => row.AccumulatedDays) : 0m,
                    SourceLoteId = loteId,
                    CalculatedAt = now,
                    IsCurrent = true,
                };

                if (esAcumulada)
                {
                    // Regla del dominio: Acumuladas conserva el saldo reportado (no se recalcula).
                    ledger.PendingBalance = group.Sum(row => row.PendingBalance);
                    ledger.AccumulatedDays = group.Sum(row => row.AccumulatedDays);
                }
                else
                {
                    VacationLedgerBalance.Recalculate(ledger);
                }

                db.LedgerFinales.Add(ledger);

                if (group.Count() > 1)
                {
                    db.Conciliaciones.Add(new VacationConciliacion
                    {
                        EmployeeId = group.Key.EmployeeId,
                        LoteId = loteId,
                        Period = group.Key.Period,
                        BagType = group.Key.BagType,
                        Concept = "Agregacion",
                        DaysC1 = group.Sum(row => row.PendingBalance),
                        DaysC3 = ledger.PendingBalance,
                        Status = VacationConciliationStatus.Manual,
                        Detail = $"Se agregaron {group.Count()} filas del staging en una sola fila del ledger.",
                        Date = now,
                        EvidenceJson = JsonSerializer.Serialize(new
                        {
                            loteId,
                            employeeId = group.Key.EmployeeId,
                            periodo = group.Key.Period,
                            bolsa = group.Key.BagType,
                            filasStaging = group.Select(row => row.Id).ToArray(),
                            saldoAnteriorSumado = group.Sum(row => row.PendingBalance),
                            saldoNuevo = ledger.PendingBalance,
                        }),
                    });
                    conciliaciones++;
                }
            }

            lote.Estado = VacationStgLoteEstado.Publicado;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new ImportacionPublicacionDto(
                loteId,
                groups.Select(group => group.Key.EmployeeId).Distinct().Count(),
                groups.Count,
                0,
                conciliaciones,
                now);
        });
    }

    private static async Task<List<VacationStgReporteExcel>> LoadStagingRowsAsync(
        IbrDbContext db, int loteId, CancellationToken cancellationToken)
    {
        var loteExists = await db.StgLotes.AnyAsync(lote => lote.Id == loteId, cancellationToken);
        if (!loteExists)
        {
            throw new InvalidOperationException($"No existe el lote de staging {loteId}.");
        }

        var rows = await db.StgReporteExcels
            .Where(row => row.LoteId == loteId)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            throw new InvalidOperationException($"El lote de staging {loteId} no tiene filas.");
        }

        return rows;
    }

    private static StagingBucket? SelectBucket(
        IReadOnlyList<StagingBucket> buckets,
        DateOnly startDate,
        string bag)
    {
        var candidates = buckets.Where(bucket => bucket.Bag == bag && bucket.Remaining > 0).ToList();
        if (candidates.Count == 0) return null;

        var containing = candidates.FirstOrDefault(bucket =>
            bucket.Row.PeriodStartDate is { } start
            && bucket.Row.PeriodEndDate is { } end
            && start <= startDate && startDate <= end);
        if (containing is not null) return containing;

        var previous = candidates
            .Where(bucket => bucket.Row.PeriodStartDate is { } start && start <= startDate)
            .OrderByDescending(bucket => bucket.Row.PeriodStartDate)
            .FirstOrDefault();
        if (previous is not null) return previous;

        return candidates.OrderBy(bucket => bucket.Row.PeriodStartDate ?? DateOnly.MinValue).First();
    }

    private static string BuildResumen(
        string nombre,
        decimal diasTomadas,
        int mapeadas,
        decimal diasAdelantadas,
        decimal diasLegales,
        int pendientes,
        decimal diasPendientes)
    {
        var builder = new StringBuilder();
        builder.Append(nombre)
            .Append(": ")
            .Append(FormatDays(diasTomadas))
            .Append(" días en Tomadas. Se mapearon ")
            .Append(mapeadas)
            .Append(mapeadas == 1 ? " solicitud" : " solicitudes");

        if (mapeadas > 0)
        {
            builder.Append(" (")
                .Append(FormatDays(diasAdelantadas)).Append(" días Adelantadas, ")
                .Append(FormatDays(diasLegales)).Append(" días Legales)");
        }

        builder.Append('.');
        if (pendientes > 0)
        {
            builder.Append(' ')
                .Append(pendientes)
                .Append(pendientes == 1 ? " solicitud pendiente" : " solicitudes pendientes")
                .Append(" por asignar (")
                .Append(FormatDays(diasPendientes))
                .Append(" días).");
        }

        return builder.ToString();
    }

    private static string FormatDays(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static async Task<byte[]> ReadAllBytesAsync(Stream source, CancellationToken cancellationToken)
    {
        if (source.CanSeek) source.Position = 0;
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private static List<StgRow> ParseWorkbook(byte[] bytes, string fileName, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheets.FirstOrDefault()
            ?? throw new InvalidDataException($"El archivo «{fileName}» no tiene hojas.");

        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        if (lastRow < 2 || lastColumn < 1)
        {
            throw new InvalidDataException($"El archivo «{fileName}» está vacío.");
        }

        var (headerRow, headers) = FindBestHeader(worksheet, lastRow, lastColumn);
        ValidateHeaders(headers, fileName, headerRow);

        int Col(string name) => headers.TryGetValue(ReporteExcelImportService.NormalizeText(name), out var column) ? column : 0;
        string? Text(int row, int column) => column > 0 ? CellText(worksheet.Cell(row, column)) : null;
        DateOnly? Date(int row, int column) => column > 0 ? CellDate(worksheet.Cell(row, column)) : null;
        decimal Number(int row, int column) => column > 0 ? CellDecimal(worksheet.Cell(row, column)) : 0m;

        var documentColumn = Col("NÚMERO DOCUMENTO");
        var rows = new List<StgRow>(lastRow - headerRow);

        for (var row = headerRow + 1; row <= lastRow; row++)
        {
            if ((row & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();

            var document = Text(row, documentColumn) ?? string.Empty;
            var canonical = ReporteExcelImportService.CanonicalDocument(document);
            if (canonical.Length == 0) continue; // sin DNI no se puede cruzar; no es una fila de data

            var bagType = Text(row, Col("TIPO")) ?? string.Empty;
            var compensated = Number(row, Col("COMPENSADAS (-)"));

            // Regla dura: la bolsa "Legales vencidas" solo permite Tomadas. Compensadas es un error.
            if (VacationLedgerCategory.FromExcelTipo(bagType) == VacationLedgerCategory.LegalesVencidas && compensated != 0m)
            {
                throw new InvalidDataException(
                    $"Fila {row}: la bolsa «Legales vencidas» no admite días Compensados (valor {compensated.ToString(CultureInfo.InvariantCulture)}).");
            }

            rows.Add(new StgRow(
                ExcelRow: row,
                EmployeeId: null,
                DocumentCanonical: canonical,
                DocumentNumber: document.Trim(),
                DocumentType: Text(row, Col("TIPO DE DOCUMENTO")),
                FichaCode: Text(row, Col("CÓDIGO FICHA")),
                State: Text(row, Col("ESTADO")),
                FullName: Text(row, Col("NOMBRE")),
                JobTitle: Text(row, Col("CARGO")),
                Area: Text(row, Col("AREA")),
                CostCenter: Text(row, Col("CENTRO DE COSTO")),
                HireDate: Date(row, Col("FECHA DE INGRESO")),
                TerminationDate: Date(row, Col("FECHA DE TÉRMINO")),
                Period: Text(row, Col("PERIODO")) ?? string.Empty,
                PeriodStartDate: Date(row, Col("INICIO DE PERIODO")),
                PeriodEndDate: Date(row, Col("FIN DE PERIODO")),
                MaxUseDate: Date(row, Col("MAXIMO GOCE")),
                BagType: bagType,
                EarnedDays: Number(row, Col("GANADAS (+)")),
                TakenDays: Number(row, Col("TOMADAS (-)")),
                CompensatedDays: compensated,
                AdvancedDays: Number(row, Col("ADELANTADAS (-)")),
                ExpiredDays: Number(row, Col("VENCIDAS (-)")),
                TruncatedDays: Number(row, Col("TRUNCAS (+)")),
                PendingBalance: Number(row, Col("SALDO PENDIENTE"))));
        }

        return rows;
    }

    private static (int HeaderRow, Dictionary<string, int> Headers) FindBestHeader(
        IXLWorksheet worksheet, int lastRow, int lastColumn)
    {
        var limit = Math.Min(10, lastRow);
        var bestRow = 0;
        var best = new Dictionary<string, int>(StringComparer.Ordinal);
        var bestMatches = 0;

        for (var row = 1; row <= limit; row++)
        {
            var headers = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var column = 1; column <= lastColumn; column++)
            {
                var header = ReporteExcelImportService.NormalizeText(CellText(worksheet.Cell(row, column)));
                if (header.Length > 0) headers.TryAdd(header, column);
            }

            var matches = ExpectedHeaderKeys.Count(headers.ContainsKey);
            if (matches > bestMatches)
            {
                bestRow = row;
                best = headers;
                bestMatches = matches;
            }
        }

        return (bestRow, best);
    }

    private static void ValidateHeaders(Dictionary<string, int> headers, string fileName, int headerRow)
    {
        if (headerRow == 0 || headers.Count == 0)
        {
            throw new InvalidDataException(
                $"El archivo «{fileName}» no tiene una fila de cabeceras reconocible. Se esperan {ExpectedHeaders.Length} columnas.");
        }

        var missing = ExpectedHeaderKeys.Where(key => !headers.ContainsKey(key)).ToList();
        var extra = headers.Keys.Where(key => !ExpectedHeaderKeys.Contains(key)).ToList();

        if (missing.Count > 0 || extra.Count > 0 || headers.Count != ExpectedHeaders.Length)
        {
            var detail = new StringBuilder(
                $"El archivo «{fileName}» debe tener exactamente {ExpectedHeaders.Length} columnas; se encontraron {headers.Count}.");
            if (missing.Count > 0) detail.Append(" Faltan: ").Append(string.Join(", ", missing)).Append('.');
            if (extra.Count > 0) detail.Append(" Sobran: ").Append(string.Join(", ", extra)).Append('.');
            throw new InvalidDataException(detail.ToString());
        }
    }

    private async Task<Dictionary<string, int>> LoadActiveEmployeesByDniAsync(CancellationToken cancellationToken)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.Status == "activo")
            .Select(employee => new { employee.EmployeeId, employee.DocumentNumber })
            .ToListAsync(cancellationToken);

        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var employee in employees)
        {
            var key = ReporteExcelImportService.CanonicalDocument(employee.DocumentNumber);
            if (key.Length == 0) continue;
            map.TryAdd(key, employee.EmployeeId); // primer activo con ese documento
        }

        return map;
    }

    private static async Task<IReadOnlyList<ImportacionDiferenciaDto>> BuildDiffAsync(
        IbrDbContext db,
        IReadOnlyList<StgRow> rows,
        CancellationToken cancellationToken)
    {
        var current = await LoadCurrentSnapshotAsync(db, cancellationToken);
        var diffs = new List<ImportacionDiferenciaDto>();

        foreach (var group in rows.Where(row => row.EmployeeId is not null).GroupBy(row => new
                 {
                     EmployeeId = row.EmployeeId!.Value,
                     row.Period,
                     BagType = VacationLedgerCategory.FromExcelTipo(row.BagType),
                 }))
        {
            var row = group.First();
            DayValue? actual = current.TryGetValue(
                new CurrentKey(group.Key.EmployeeId, group.Key.Period, group.Key.BagType), out var found)
                ? found
                : null;

            foreach (var (campo, nuevo) in DayValue.Pairs(row))
            {
                if (actual is null)
                {
                    // Fila nueva: solo se reportan los campos con días distintos de cero.
                    if (nuevo == 0m) continue;
                    diffs.Add(Diff(row, group.Key.Period, group.Key.BagType, campo, null, nuevo));
                }
                else
                {
                    var valorActual = actual.Value[campo];
                    if (valorActual != nuevo)
                    {
                        diffs.Add(Diff(row, group.Key.Period, group.Key.BagType, campo, valorActual, nuevo));
                    }
                }
            }
        }

        return diffs;
    }

    private static ImportacionDiferenciaDto Diff(
        StgRow row, string period, string bagType, string campo, decimal? actual, decimal? nuevo) =>
        new(row.EmployeeId, row.DocumentNumber, row.FullName, period, bagType, campo, actual, nuevo);

    private static async Task<Dictionary<CurrentKey, DayValue>> LoadCurrentSnapshotAsync(
        IbrDbContext db, CancellationToken cancellationToken)
    {
        var snapshot = new Dictionary<CurrentKey, DayValue>();

        var ledger = await db.LedgerFinales.AsNoTracking().ToListAsync(cancellationToken);
        if (ledger.Count > 0)
        {
            foreach (var row in ledger)
            {
                snapshot[new CurrentKey(row.EmployeeId, row.Period, row.BagType)] = DayValue.From(
                    row.EarnedDays, row.TakenDays, row.CompensatedDays, row.AdvancedDays,
                    row.ExpiredDays, row.TruncatedDays, row.PendingBalance);
            }

            return snapshot;
        }

        // Sin C4 todavía: se compara contra el último lote crudo de la Capa 1.
        var lastLote = await db.ReporteExcels
            .AsNoTracking()
            .OrderByDescending(row => row.LoteId)
            .Select(row => (int?)row.LoteId)
            .FirstOrDefaultAsync(cancellationToken);
        if (lastLote is null) return snapshot;

        var raw = await db.ReporteExcels.AsNoTracking()
            .Where(row => row.LoteId == lastLote)
            .ToListAsync(cancellationToken);
        foreach (var row in raw.Where(row => row.EmployeeId is not null))
        {
            snapshot[new CurrentKey(row.EmployeeId!.Value, row.Period, VacationLedgerCategory.FromExcelTipo(row.BagType))] =
                DayValue.From(
                    row.EarnedDays, row.TakenDays, row.CompensatedDays, row.AdvancedDays,
                    row.ExpiredDays, row.TruncatedDays, row.PendingBalance);
        }

        return snapshot;
    }

    private static string CellText(IXLCell cell)
    {
        if (cell.DataType == XLDataType.Number)
        {
            var number = cell.GetDouble();
            return number >= long.MinValue && number <= long.MaxValue && Math.Floor(number) == number
                ? ((long)number).ToString(CultureInfo.InvariantCulture)
                : number.ToString(CultureInfo.InvariantCulture);
        }

        return cell.GetString().Trim();
    }

    private static DateOnly? CellDate(IXLCell cell)
    {
        if (cell.DataType == XLDataType.DateTime) return DateOnly.FromDateTime(cell.GetDateTime());
        if (cell.DataType == XLDataType.Number)
        {
            var number = cell.GetDouble();
            return number > 0 ? DateOnly.FromDateTime(DateTime.FromOADate(number)) : null;
        }

        var text = cell.GetString().Trim();
        if (text.Length == 0) return null;
        return DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static decimal CellDecimal(IXLCell cell)
    {
        if (cell.DataType == XLDataType.Number) return (decimal)cell.GetDouble();
        var text = cell.GetString().Trim();
        return decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number) ? number : 0m;
    }

    private sealed class StagingBucket(VacationStgReporteExcel row, string bag, decimal capacity)
    {
        public VacationStgReporteExcel Row { get; } = row;
        public string Bag { get; } = bag;
        public decimal Remaining { get; set; } = capacity;
    }

    private sealed record StgRow(
        int ExcelRow,
        int? EmployeeId,
        string DocumentCanonical,
        string DocumentNumber,
        string? DocumentType,
        string? FichaCode,
        string? State,
        string? FullName,
        string? JobTitle,
        string? Area,
        string? CostCenter,
        DateOnly? HireDate,
        DateOnly? TerminationDate,
        string Period,
        DateOnly? PeriodStartDate,
        DateOnly? PeriodEndDate,
        DateOnly? MaxUseDate,
        string BagType,
        decimal EarnedDays,
        decimal TakenDays,
        decimal CompensatedDays,
        decimal AdvancedDays,
        decimal ExpiredDays,
        decimal TruncatedDays,
        decimal PendingBalance);

    private readonly record struct CurrentKey(int EmployeeId, string Period, string BagType);

    private readonly record struct DayValue(
        decimal Ganadas,
        decimal Tomadas,
        decimal Compensadas,
        decimal Adelantadas,
        decimal Vencidas,
        decimal Truncas,
        decimal SaldoPendiente)
    {
        public decimal this[string campo] => campo switch
        {
            DayField.Ganadas => Ganadas,
            DayField.Tomadas => Tomadas,
            DayField.Compensadas => Compensadas,
            DayField.Adelantadas => Adelantadas,
            DayField.Vencidas => Vencidas,
            DayField.Truncas => Truncas,
            DayField.SaldoPendiente => SaldoPendiente,
            _ => 0m,
        };

        public static DayValue From(
            decimal ganadas, decimal tomadas, decimal compensadas, decimal adelantadas,
            decimal vencidas, decimal truncas, decimal saldoPendiente) =>
            new(ganadas, tomadas, compensadas, adelantadas, vencidas, truncas, saldoPendiente);

        public static IEnumerable<(string Campo, decimal Valor)> Pairs(StgRow row)
        {
            yield return (DayField.Ganadas, row.EarnedDays);
            yield return (DayField.Tomadas, row.TakenDays);
            yield return (DayField.Compensadas, row.CompensatedDays);
            yield return (DayField.Adelantadas, row.AdvancedDays);
            yield return (DayField.Vencidas, row.ExpiredDays);
            yield return (DayField.Truncas, row.TruncatedDays);
            yield return (DayField.SaldoPendiente, row.PendingBalance);
        }
    }

    private static class DayField
    {
        public const string Ganadas = "Ganadas";
        public const string Tomadas = "Tomadas";
        public const string Compensadas = "Compensadas";
        public const string Adelantadas = "Adelantadas";
        public const string Vencidas = "Vencidas";
        public const string Truncas = "Truncas";
        public const string SaldoPendiente = "SaldoPendiente";
    }
}

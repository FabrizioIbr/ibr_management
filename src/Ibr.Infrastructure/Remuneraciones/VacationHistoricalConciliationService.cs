using System.Globalization;
using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>
/// Inventario histórico de compras y acumulaciones. Carga los Excel maestros y contrasta con la
/// base en una sola pasada de solo lectura. No ejecuta sincronizaciones ni escribe registros.
/// </summary>
public sealed class VacationHistoricalConciliationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    string? contentRootPath = null,
    IImpersonationWriteGuard? writeGuard = null) : IVacationHistoricalConciliationService
{
    public async Task<ConciliacionHistoricaInventarioDto> BuildAsync(
        bool simulation,
        CancellationToken cancellationToken = default)
    {
        var source = VacationHistoricalSourceReader.Read(contentRootPath);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employees = await db.Employees.AsNoTracking()
            .Where(employee => employee.DocumentNumber != null && employee.DocumentNumber != string.Empty)
            .Select(employee => new
            {
                employee.EmployeeId,
                employee.DocumentNumber,
                employee.FullName,
                employee.Status,
                employee.HireDate,
                employee.FechaCese
            })
            .ToListAsync(cancellationToken);
        var employeeIds = employees.Select(employee => employee.EmployeeId).ToArray();
        var periods = await db.EmployeePeriods.AsNoTracking()
            .Where(period => employeeIds.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);
        var periodsByEmployee = periods
            .GroupBy(period => period.EmployeeId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var employeeByDocument = new Dictionary<string, EmpleadoHistoricoDto>(StringComparer.Ordinal);
        foreach (var employee in employees.OrderBy(employee => employee.EmployeeId))
        {
            var document = CanonicalDocument(employee.DocumentNumber);
            if (document.Length == 0) continue;

            string? vinculo = null;
            try
            {
                var links = VacationLaborLinkResolver.Resolve(
                    employee.EmployeeId, employee.HireDate, employee.FechaCese,
                    periodsByEmployee.GetValueOrDefault(employee.EmployeeId));
                vinculo = VacationLaborLinkResolver.Current(links)?.VinculoLaboralId
                          ?? links.LastOrDefault()?.VinculoLaboralId;
            }
            catch (InvalidOperationException)
            {
                vinculo = null;
            }

            employeeByDocument.TryAdd(document, new EmpleadoHistoricoDto(
                employee.EmployeeId,
                document,
                employee.FullName,
                employee.Status,
                vinculo));
        }

        var movements = await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.Type == VacationMovementType.Compensacion
                               || movement.Type == VacationMovementType.Compensadas
                               || (movement.Type == VacationMovementType.Vencimiento
                                   && movement.ReferenceType == "Convenio"))
            .Select(movement => new MovimientoHistoricoDto(
                movement.Id,
                movement.EmployeeId,
                movement.Type,
                movement.Bag,
                movement.Period,
                movement.EarningPeriodId,
                movement.Days,
                movement.State,
                movement.ReferenceType,
                movement.ReferenceId,
                movement.ReversalOfMovementId,
                movement.SourceRecordKey,
                movement.SourceSystem))
            .ToListAsync(cancellationToken);

        var ledger = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.IsCurrent)
            .Select(row => new LedgerHistoricoDto(
                row.EmployeeId,
                row.Period,
                row.EarningPeriodId,
                row.VinculoLaboralId,
                row.BagType,
                row.CompensatedDays,
                row.AccumulatedDays,
                row.PendingBalance))
            .ToListAsync(cancellationToken);

        var acuerdos = await db.AcuerdosCompra.AsNoTracking()
            .Select(item => new AcuerdoHistoricoDto(
                item.Id, "Compra", item.EmployeeId, item.PeriodoComprado, item.DiasComprados,
                item.DocumentoFirmado, item.DocumentoSubidoBuk, item.Estado,
                item.EsHistorico, item.EstadoContable, item.SourceRecordKey, item.MovementId))
            .ToListAsync(cancellationToken);

        var convenios = await db.ConveniosAcumulacion.AsNoTracking()
            .Select(item => new AcuerdoHistoricoDto(
                item.Id, "Convenio", item.EmployeeId, item.PeriodoAcumulado, item.DiasAcumulados,
                item.DocumentoFirmado, item.DocumentoSubidoBuk, item.Estado,
                item.EsHistorico, item.EstadoContable, item.SourceRecordKey, item.MovementId))
            .ToListAsync(cancellationToken);

        var reference = new HistoricalReferenceData(
            employeeByDocument, movements, ledger, acuerdos, convenios);

        return VacationHistoricalReconciler.Build(source, reference, simulation);
    }

    public async Task<ConciliacionHistoricaIncorporacionResultDto> IncorporateAsync(
        ConciliacionHistoricaIncorporacionInput input,
        CancellationToken cancellationToken = default)
    {
        if (!input.Confirmar)
            return Failure("La incorporación requiere confirmación explícita.", ["Confirmar = false."]);
        if (string.IsNullOrWhiteSpace(input.AutorizadoPor))
            return Failure("La incorporación requiere un autorizador.", ["AutorizadoPor vacío."]);
        if (writeGuard is not null)
            await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var inventory = await BuildAsync(simulation: true, cancellationToken);
        var allCandidates = inventory.Registros.Where(IsIncorporable).ToList();

        if (input.SourceRecordKeys is { Count: > 0 } requested)
        {
            var wanted = requested.Where(key => !string.IsNullOrWhiteSpace(key))
                .Select(key => key.Trim()).ToHashSet(StringComparer.Ordinal);
            allCandidates = allCandidates
                .Where(record => record.SourceRecordKey is not null && wanted.Contains(record.SourceRecordKey))
                .ToList();

            await using var checkDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var existing = await ExistingSourceKeysAsync(checkDb, wanted, cancellationToken);
            var found = allCandidates.Select(record => record.SourceRecordKey!)
                .Concat(existing).ToHashSet(StringComparer.Ordinal);
            var missing = wanted.Except(found, StringComparer.Ordinal).ToList();
            if (missing.Count > 0)
            {
                return Failure(
                    "Una o más claves no corresponden a candidatos históricos válidos.",
                    missing.Select(key => $"SourceRecordKey no encontrada o no incorporable: {key}").ToList());
            }
        }

        if (allCandidates.Count == 0)
            return new ConciliacionHistoricaIncorporacionResultDto(
                true, "Sin cambios", "No hay nuevos candidatos incorporables en este momento.",
                0, 0m, 0, 0m, 0, [], []);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await VacationHistoricalIncorporationWriter.WriteAsync(
            db, allCandidates, input.AutorizadoPor.Trim(), input.Motivo,
            clock.UtcStamp(), cancellationToken);
    }

    public async Task<ConciliacionHistoricaIncorporacionResultDto> DocumentAsync(
        ConciliacionHistoricaDocumentoInput input,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(input.AutorizadoPor))
            return Failure("La actualización documental requiere un autorizador.", ["AutorizadoPor vacío."]);
        if (writeGuard is not null)
            await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await VacationHistoricalIncorporationWriter.DocumentAsync(
            db, input, input.AutorizadoPor.Trim(), clock.UtcStamp(), cancellationToken);
    }

    private static bool IsIncorporable(ConciliacionHistoricaRegistroDto record) =>
        record.EmployeeId is > 0
        && !string.IsNullOrWhiteSpace(record.Periodo)
        && !string.IsNullOrWhiteSpace(record.VinculoLaboralId)
        && record.ImpactoContable == 0m
        && (record.Tipo == ConciliacionHistoricaTipo.Compra
                ? record.Clasificacion is ConciliacionHistoricaClasificacion.ContabilizadaIdentificada
                    or ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento
                : record.Tipo == ConciliacionHistoricaTipo.Acumulacion
                  && record.Clasificacion == ConciliacionHistoricaClasificacion.ProteccionPendienteAcreditar);

    private static async Task<HashSet<string>> ExistingSourceKeysAsync(
        IbrDbContext db,
        IEnumerable<string> keys,
        CancellationToken cancellationToken)
    {
        var list = keys.ToList();
        var purchases = await db.AcuerdosCompra.AsNoTracking()
            .Where(row => row.SourceRecordKey != null && list.Contains(row.SourceRecordKey))
            .Select(row => row.SourceRecordKey!)
            .ToListAsync(cancellationToken);
        var conventions = await db.ConveniosAcumulacion.AsNoTracking()
            .Where(row => row.SourceRecordKey != null && list.Contains(row.SourceRecordKey))
            .Select(row => row.SourceRecordKey!)
            .ToListAsync(cancellationToken);
        return purchases.Concat(conventions).ToHashSet(StringComparer.Ordinal);
    }

    private static ConciliacionHistoricaIncorporacionResultDto Failure(
        string message,
        IReadOnlyList<string> errors) =>
        new(false, "Rechazado", message, 0, 0m, 0, 0m, 0, [], errors);

    private static string CanonicalDocument(string? value) =>
        (value ?? string.Empty).Trim().TrimStart('0');
}




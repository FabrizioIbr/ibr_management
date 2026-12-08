using System.Net.Mail;
using System.Text.Json;
using System.Diagnostics;
using Ibr.Application.Buk;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Buk;

/// <summary>
/// Upsert de las tablas locales a partir de los maestros de Buk.
/// No borra registros locales: solo inserta o actualiza por el ID de Buk.
/// </summary>
internal sealed class BukSyncService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IBukApiClient bukApiClient,
    IOptions<BukOptions> options,
    ILogger<BukSyncService> logger,
    TimeProvider clock) : IBukSyncService
{
    /// <summary>Filas por transacción para no retener bloqueos de tabla durante toda la sincronización.</summary>
    private const int SaveBatchSize = 100;

    public Task<BukSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default) =>
        SyncCoreAsync(connectionId, includeHistory: false, cancellationToken);

    public Task<BukSyncResult> SyncAsync(
        int connectionId,
        int? integrationRunId,
        int? flowRunId,
        CancellationToken cancellationToken = default) =>
        SyncCoreAsync(connectionId, includeHistory: false, cancellationToken,
            integrationRunId: integrationRunId, flowRunId: flowRunId);

    public Task<BukSyncResult> SyncHistoryAsync(
        int connectionId,
        CancellationToken cancellationToken = default,
        string? path = null) =>
        SyncCoreAsync(connectionId, includeHistory: true, cancellationToken, path);

    public Task<BukSyncResult> SyncHistoryByDocumentsAsync(
        int connectionId,
        IReadOnlyCollection<string> documentNumbers,
        CancellationToken cancellationToken = default) =>
        SyncCoreAsync(connectionId, includeHistory: true, cancellationToken,
            historyPath: null, documentNumbers: documentNumbers);

    public Task<IReadOnlyList<BukVinculoDto>> FindLinksByDocumentAsync(
        int connectionId,
        string documentNumber,
        CancellationToken cancellationToken = default) =>
        FindLinksByDocumentAsync(connectionId, null, documentNumber, cancellationToken);

    public async Task<IReadOnlyList<BukVinculoDto>> FindLinksByDocumentAsync(
        int connectionId,
        string? documentType,
        string documentNumber,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeDocument(documentNumber);
        if (string.IsNullOrWhiteSpace(normalized)) return [];

        var matches = await bukApiClient.GetEmployeesByDocumentAsync(connectionId, normalized, cancellationToken);
        var ids = matches.Select(employee => employee.Id).ToArray();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var localIds = ids.Length == 0
            ? []
            : (await db.Employees.AsNoTracking()
                .Where(employee => ids.Contains(employee.EmployeeId))
                .Select(employee => employee.EmployeeId)
                .ToListAsync(cancellationToken)).ToHashSet();
        var companyIds = matches
            .Select(employee => employee.CurrentJob?.CompanyId)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var companyNames = companyIds.Length == 0
            ? new Dictionary<int, string>()
            : await db.Companies.AsNoTracking()
                .Where(company => companyIds.Contains(company.CompanyId))
                .Select(company => new { company.CompanyId, company.Name })
                .ToDictionaryAsync(item => item.CompanyId, item => item.Name, cancellationToken);
        var today = clock.PeruToday();
        var requestedType = documentType?.Trim();

        return matches
            .Where(employee => string.Equals(
                NormalizeDocument(employee.DocumentNumber), normalized, StringComparison.OrdinalIgnoreCase))
            .Where(employee => string.IsNullOrWhiteSpace(requestedType)
                               || string.IsNullOrWhiteSpace(employee.DocumentType)
                               || string.Equals(employee.DocumentType.Trim(), requestedType, StringComparison.OrdinalIgnoreCase))
            .Select(employee => new BukVinculoDto
            {
                EmployeeID = employee.Id,
                CompanyID = employee.CurrentJob?.CompanyId,
                CompanyName = employee.CurrentJob?.CompanyId is int companyId
                              && companyNames.TryGetValue(companyId, out var companyName) ? companyName : null,
                TipoDocumento = Truncate(employee.DocumentType, 10),
                Documento = Truncate(employee.DocumentNumber, 20),
                Nombre = Truncate(employee.FullName, 200) ?? BuildFullName(employee),
                Status = Truncate(employee.Status, 50),
                FechaIngreso = ParseDate(employee.ActiveSince),
                FechaCese = ParseDate(employee.ActiveUntil),
                MotivoCese = Truncate(employee.TerminationReason, 100),
                Activo = IsActiveBukEmployee(employee),
                Cesado = IsCeased(employee, today),
                ExisteLocalmente = localIds.Contains(employee.Id)
            })
            .OrderByDescending(employee => employee.FechaIngreso)
            .ToList();
    }

    public async Task<BukRefrescoResultDto> RefreshEmployeeAsync(
        int connectionId,
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        var detail = await bukApiClient.GetEmployeeAsync(connectionId, employeeId, cancellationToken);
        if (detail is null)
        {
            return new BukRefrescoResultDto { EmployeeID = employeeId, Encontrado = false };
        }

        var today = clock.PeruToday();
        var now = clock.UtcStamp();
        var ceased = IsCeased(detail, today);
        var status = Truncate(detail.Status, 50);
        var fechaCese = ParseDate(detail.ActiveUntil);
        var motivo = Truncate(detail.TerminationReason, 100);

        if (detail.CurrentJob?.CompanyId != options.Value.CompanyId)
        {
            return new BukRefrescoResultDto
            {
                EmployeeID = employeeId,
                Encontrado = true,
                Actualizado = false,
                ContinuabaActivo = !ceased,
                Status = status,
                FechaCese = fechaCese,
                Motivo = "El vínculo no pertenece a la empresa configurada para IBR Perú."
            };
        }

        UpsertEmployeesOutcome upsert;
        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            var job = detail.CurrentJob;
            var areaIds = new[] { job?.MainAreaId, job?.AreaId }
                .Where(id => id is not null)
                .Select(id => id!.Value)
                .Distinct()
                .ToHashSet();
            var cargoId = job?.Role?.Id;

            // Refresco individual: solo se sincronizan el área (con su cadena de padres) y el cargo
            // del colaborador. Reutilizar la sincronización completa actualizaba todo el catálogo
            // para registrar un único cese.
            if (areaIds.Count > 0 || cargoId is not null)
            {
                var areas = await SelectAreasAsync(connectionId, areaIds, cancellationToken);
                var cargos = await SelectCargosAsync(connectionId, cargoId, cancellationToken);
                await UpsertAreasAsync(db, areas, now, options.Value.ExcludedAreaMarker, cancellationToken);
                await UpsertCargosAsync(db, cargos, now, cancellationToken);
            }

            upsert = await UpsertEmployeesAsync(db, [detail], options.Value.CompanyId, now, cancellationToken);
            await CreateUsersAsync(db, [detail], options.Value.CompanyId, now, cancellationToken);
        }

        var updated = upsert.Saved > 0;

        var ceseApplied = false;
        if (ceased)
        {
            ceseApplied = await ApplyCeseAsync(
                employeeId,
                fechaCese,
                motivo,
                today,
                now,
                confirmedByBuk: true,
                new List<string>(),
                cancellationToken);
        }

        return new BukRefrescoResultDto
        {
            EmployeeID = employeeId,
            Encontrado = true,
            Actualizado = updated,
            CeseAplicado = ceseApplied,
            ContinuabaActivo = !ceased,
            Status = status,
            FechaCese = fechaCese,
            Motivo = motivo
        };
    }

    private static string NormalizeDocument(string? value) =>
        new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

    private const string DefaultHistoryPath = "employees";

    private async Task<BukSyncResult> SyncCoreAsync(
        int connectionId,
        bool includeHistory,
        CancellationToken cancellationToken,
        string? historyPath = null,
        IReadOnlyCollection<string>? documentNumbers = null,
        int? integrationRunId = null,
        int? flowRunId = null)
    {
        var logId = await StartLogAsync(connectionId, cancellationToken);
        var stage = "areas";

        try
        {
            LogStageStarted(logId, stage, integrationRunId, flowRunId);
            var areas = await bukApiClient.GetAreasAsync(connectionId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            LogStageCompleted(logId, stage, integrationRunId, flowRunId);

            stage = "roles";
            LogStageStarted(logId, stage, integrationRunId, flowRunId);
            var cargos = await bukApiClient.GetCargosAsync(connectionId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            LogStageCompleted(logId, stage, integrationRunId, flowRunId);

            IReadOnlyList<BukEmployee> employees;
            IReadOnlyList<string> documentsNotFound = [];
            if (includeHistory && documentNumbers is { Count: > 0 })
            {
                var selected = await GetHistoryByDocumentsAsync(connectionId, documentNumbers, cancellationToken);
                employees = selected.Employees;
                documentsNotFound = selected.NotFound;
            }
            else if (includeHistory)
            {
                employees = await bukApiClient.GetEmployeesHistoryAsync(
                    connectionId,
                    string.IsNullOrWhiteSpace(historyPath) ? DefaultHistoryPath : historyPath.Trim(),
                    cancellationToken);
            }
            else
            {
                stage = "employees/active";
                LogStageStarted(logId, stage, integrationRunId, flowRunId);
                employees = await bukApiClient.GetEmployeesAsync(connectionId, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                LogStageCompleted(logId, stage, integrationRunId, flowRunId);
            }

            cancellationToken.ThrowIfCancellationRequested();
            stage = "upsert-areas-cargos";
            LogStageStarted(logId, stage, integrationRunId, flowRunId);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            // Antes esta pasada corría dentro de una única transacción. Mientras duraba, las filas de
            // Usuarios y Empleados quedaban bloqueadas y cualquier consulta simple del portal (por
            // ejemplo GetPortalsAsync) esperaba hasta el timeout. Los upserts son idempotentes: cada
            // fase confirma por su cuenta y una corrida interrumpida se repara en la siguiente.
            var now = clock.UtcStamp();
            await UpsertAreasAsync(db, areas, now, options.Value.ExcludedAreaMarker, cancellationToken);
            var cargoAreas = await UpsertCargosAsync(db, cargos, now, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            LogStageCompleted(logId, stage, integrationRunId, flowRunId);

            stage = "upsert-employees";
            LogStageStarted(logId, stage, integrationRunId, flowRunId);
            var upsert = await UpsertEmployeesAsync(db, employees, options.Value.CompanyId, now, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            LogStageCompleted(logId, stage, integrationRunId, flowRunId);

            var incomingIds = employees
                .Where(employee => employee.CurrentJob?.CompanyId == options.Value.CompanyId)
                .Select(employee => employee.Id)
                .ToHashSet();

            var reconciled = await ReconcileSupersededLinksAsync(
                db, employees, options.Value.CompanyId, upsert.ExistingIds, incomingIds,
                clock.PeruToday(), now, cancellationToken);

            MissingOutcome missing;
            if (includeHistory)
            {
                // El historial es la fuente completa (activos + cesados): no se calculan "faltantes".
                // Los que vienen inactivos/cesados se procesan como cese confirmado.
                var payload = await ApplyPayloadCessationsAsync(
                    db, employees, options.Value.CompanyId,
                    clock.PeruToday(), now, cancellationToken);
                missing = new MissingOutcome(
                    Pending: 0,
                    Deactivated: payload.Deactivated,
                    DetectedInactive: payload.Deactivated,
                    Inexistent: 0,
                    Replaced: 0,
                    ActiveUpdated: 0,
                    TechnicalErrors: 0,
                    TechnicalErrorIds: null,
                    InexistentIds: null,
                    Skipped: false,
                    Alerts: payload.Alerts);
            }
            else
            {
                missing = await ApplyMissingAsync(
                    db, connectionId, incomingIds, options.Value.CompanyId,
                    options.Value.MissingSyncsBeforeInactive, options.Value.MaxMissingRatio,
                    clock.PeruToday(), now, cancellationToken);
            }

            var newUsers = await CreateUsersAsync(db, employees, options.Value.CompanyId, now, cancellationToken);

            await BackfillEmployeeDetailsAsync(db, connectionId,
                documentNumbers is { Count: > 0 } ? employees.Select(employee => employee.Id).ToHashSet() : null,
                cancellationToken);

            var alerts = upsert.Alerts.Concat(reconciled.Alerts).Concat(missing.Alerts).ToList();
            var status = missing.Skipped
                ? SyncBukStatus.Aborted
                : missing.TechnicalErrors > 0 ? SyncBukStatus.Failed : SyncBukStatus.Completed;

            var result = new BukSyncResult(
                areas.Count,
                cargos.Count,
                cargoAreas,
                employees.Count,
                upsert.Saved,
                missing.Deactivated,
                newUsers,
                DateTimeOffset.UtcNow,
                EmployeesMissingPending: missing.Pending,
                PersonLinksReconciled: reconciled.Count,
                HireDateAnomalies: upsert.HireDateAnomalies,
                MissingDeactivationSkipped: missing.Skipped,
                BossUnresolved: upsert.BossUnresolved,
                ConfirmedCessations: 0,
                RequestedDocumentsNotFound: documentsNotFound.Count == 0 ? null : documentsNotFound,
                DetectedInactive: missing.DetectedInactive,
                InexistentInBuk: missing.Inexistent,
                ReplacedLinks: missing.Replaced,
                ActiveUpdated: missing.ActiveUpdated,
                TechnicalErrors: missing.TechnicalErrors,
                TechnicalErrorIds: missing.TechnicalErrorIds,
                InexistentInBukIds: missing.InexistentIds);

            await FinishLogAsync(
                logId, status, employees.Count, upsert.Created, upsert.Updated, newUsers,
                missing.Pending, missing.Deactivated, reconciled.Count, upsert.BossUnresolved,
                alerts, cancellationToken);

            logger.LogInformation(
                "Sync de empleados: leídos {EmployeesRead}, guardados {EmployeesSaved} ({Created} nuevos), " +
                "usuarios nuevos {NewUsers}, reconciliados por persona {Reconciled}, pendientes de baja {Pending}, " +
                "inactivados {Deactivated}, cambios de HireDate {HireDateAnomalies}, jefes sin resolver {BossUnresolved}, alertas {Alerts}.",
                result.EmployeesRead, result.EmployeesSaved, upsert.Created, result.NewUsers,
                result.PersonLinksReconciled, result.EmployeesMissingPending,
                result.EmployeesDeactivated, result.HireDateAnomalies, result.BossUnresolved, alerts.Count);

            return result;
        }
        catch (Exception exception)
        {
            if (exception is OperationCanceledException || cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    exception,
                    "Sync Buk recibió cancelación en etapa {Stage}; SyncBukLogID={SyncBukLogId}, IntegrationRunID={IntegrationRunId}, FlowRunID={FlowRunId}.",
                    stage, logId, integrationRunId, flowRunId);
            }

            try
            {
                await FailLogAsync(logId, exception, cancellationToken, stage, integrationRunId, flowRunId);
            }
            catch (Exception closeException)
            {
                logger.LogError(
                    closeException,
                    "No se pudo cerrar SyncBukLogID={SyncBukLogId} tras fallar en etapa {Stage}; IntegrationRunID={IntegrationRunId}, FlowRunID={FlowRunId}, error original: {OriginalError}.",
                    logId, stage, integrationRunId, flowRunId, exception.GetType().Name);
            }

            throw;
        }
    }

    private void LogStageStarted(int logId, string stage, int? integrationRunId, int? flowRunId) =>
        logger.LogInformation("Sync Buk inicia etapa {Stage}; SyncBukLogID={SyncBukLogId}, IntegrationRunID={IntegrationRunId}, FlowRunID={FlowRunId}.",
            stage, logId, integrationRunId, flowRunId);

    private void LogStageCompleted(int logId, string stage, int? integrationRunId, int? flowRunId) =>
        logger.LogInformation("Sync Buk completa etapa {Stage}; SyncBukLogID={SyncBukLogId}, IntegrationRunID={IntegrationRunId}, FlowRunID={FlowRunId}.",
            stage, logId, integrationRunId, flowRunId);

    private async Task<int> StartLogAsync(int connectionId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var log = new SyncBukLog
        {
            ConnectionId = connectionId,
            StartedAt = clock.UtcStamp(),
            Status = SyncBukStatus.Running
        };
        db.SyncBukLogs.Add(log);
        await db.SaveChangesAsync(cancellationToken);
        return log.SyncBukLogId;
    }

    private async Task FinishLogAsync(
        int logId,
        string status,
        int employeesRead,
        int employeesCreated,
        int employeesUpdated,
        int usersCreated,
        int missingPending,
        int deactivated,
        int personReconciled,
        int bossUnresolved,
        IReadOnlyList<string> alerts,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var log = await db.SyncBukLogs.SingleOrDefaultAsync(item => item.SyncBukLogId == logId, cancellationToken);
        if (log is null) return;

        log.Status = status;
        log.FinishedAt = clock.UtcStamp();
        log.EmployeesRead = employeesRead;
        log.EmployeesCreated = employeesCreated;
        log.EmployeesUpdated = employeesUpdated;
        log.UsersCreated = usersCreated;
        log.MissingPending = missingPending;
        log.Deactivated = deactivated;
        log.PersonReconciled = personReconciled;
        log.BossUnresolved = bossUnresolved;
        log.Alerts = alerts.Count;
        log.Detail = alerts.Count == 0 ? null : string.Join(Environment.NewLine, alerts);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task FailLogAsync(
        int logId,
        Exception exception,
        CancellationToken cancellationToken,
        string stage,
        int? integrationRunId,
        int? flowRunId)
    {
        // El token puede venir cancelado: el cierre de la bitácora no debe perderse por eso.
        var watch = Stopwatch.StartNew();
        logger.LogInformation("Cierre de SyncBukLogID={SyncBukLogId} iniciado en etapa {Stage}; IntegrationRunID={IntegrationRunId}, FlowRunID={FlowRunId}.",
            logId, stage, integrationRunId, flowRunId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _ = cancellationToken;
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(timeout.Token);
            var log = await db.SyncBukLogs.SingleOrDefaultAsync(item => item.SyncBukLogId == logId, timeout.Token);
            if (log is null)
            {
                watch.Stop();
                logger.LogWarning("SyncBukLogID={SyncBukLogId} no existe al cerrar; consulta completada en {ElapsedMs} ms.",
                    logId, watch.ElapsedMilliseconds);
                return;
            }

            log.Status = SyncBukStatus.Failed;
            log.FinishedAt = clock.UtcStamp();
            log.Alerts = 1;
            log.Detail = $"La corrida falló: {exception.Message}";
            await db.SaveChangesAsync(timeout.Token);
            watch.Stop();
            logger.LogInformation(
                "Cierre de SyncBukLogID={SyncBukLogId} completado en {ElapsedMs} ms; IntegrationRunID={IntegrationRunId}, FlowRunID={FlowRunId}.",
                logId, watch.ElapsedMilliseconds, integrationRunId, flowRunId);
        }
        catch (Exception closeException)
        {
            watch.Stop();
            logger.LogError(
                closeException,
                "Falló el cierre de SyncBukLogID={SyncBukLogId} tras {ElapsedMs} ms; IntegrationRunID={IntegrationRunId}, FlowRunID={FlowRunId}.",
                logId, watch.ElapsedMilliseconds, integrationRunId, flowRunId);
            throw;
        }
    }

    private async Task<(IReadOnlyList<BukEmployee> Employees, IReadOnlyList<string> NotFound)> GetHistoryByDocumentsAsync(
        int connectionId,
        IReadOnlyCollection<string> documentNumbers,
        CancellationToken cancellationToken)
    {
        var found = new List<BukEmployee>();
        var seen = new HashSet<int>();
        var notFound = new List<string>();

        foreach (var document in documentNumbers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = await bukApiClient.GetEmployeesByDocumentAsync(connectionId, document, cancellationToken);
            if (matches.Count == 0)
            {
                notFound.Add(document);
                continue;
            }

            foreach (var match in matches.Where(match => seen.Add(match.Id)))
            {
                found.Add(match);
            }

            if (options.Value.EmployeeDetailDelayMilliseconds > 0)
            {
                await Task.Delay(options.Value.EmployeeDetailDelayMilliseconds, cancellationToken);
            }
        }

        return (found, notFound);
    }

    private async Task BackfillEmployeeDetailsAsync(
        IbrDbContext db,
        int connectionId,
        IReadOnlySet<int>? employeeIds,
        CancellationToken cancellationToken)
    {
        var pendingQuery = db.Employees
            .Where(employee => (employee.MotivoCese == null
                    || (employee.MotivoCese != EmployeeDetection.InactivoDetectado
                        && employee.MotivoCese != EmployeeDetection.Inexistente))
                && (employee.FechaCese == null
                    || employee.MotivoCese == null
                    || employee.TipoContrato == null
                    || employee.RegimenLaboral == null
                    || employee.JornadaHorasSemana == null
                    || employee.DiasLaboralesSemana == null
                    || employee.DiasLaboralesDetalle == null
                    || employee.VacacionesProgresivasDesde == null
                    || employee.DocumentNumber == null
                    || employee.Departamento == null));

        if (employeeIds is { Count: > 0 })
        {
            pendingQuery = pendingQuery.Where(employee => employeeIds.Contains(employee.EmployeeId));
        }

        var pending = await pendingQuery
            .OrderBy(employee => employee.EmployeeId)
            .ToListAsync(cancellationToken);

        var updated = 0;
        var unchanged = 0;
        var errors = 0;

        foreach (var employee in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (options.Value.EmployeeDetailDelayMilliseconds > 0)
            {
                await Task.Delay(options.Value.EmployeeDetailDelayMilliseconds, cancellationToken);
            }

            try
            {
                var detail = await bukApiClient.GetEmployeeAsync(connectionId, employee.EmployeeId, cancellationToken);
                if (detail is null)
                {
                    errors++;
                    logger.LogError("EmployeeID {EmployeeId}: Buk respondió 404 al consultar el detalle.", employee.EmployeeId);
                    continue;
                }

                var fields = ApplyEmployeeDetails(employee, detail);
                if (fields.Count == 0)
                {
                    unchanged++;
                    continue;
                }

                await db.SaveChangesAsync(cancellationToken);
                updated++;
                logger.LogInformation("EmployeeID {EmployeeId}: campos actualizados: {Fields}.", employee.EmployeeId, string.Join(", ", fields));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                errors++;
                logger.LogError(exception, "EmployeeID {EmployeeId}: error actualizando detalle desde Buk.", employee.EmployeeId);
                db.ChangeTracker.Clear();
            }
        }

        logger.LogInformation(
            "Backfill de empleados: total procesados {Processed}, actualizados {Updated}, sin cambios {Unchanged}, errores {Errors}.",
            pending.Count, updated, unchanged, errors);
    }

    private static List<string> ApplyEmployeeDetails(
        Employee employee,
        BukEmployee source)
    {
        var job = source.CurrentJob;
        var days = job?.Days?.Where(day => !string.IsNullOrWhiteSpace(day)).ToList() ?? [];
        var daysCount = days.Count == 0 ? (int?)null : days.Count;
        var daysDetail = days.Count == 0 ? null : string.Concat(days.Select(MapDay));
        var regimen = Truncate(job?.EmploymentRegimen, 50);
        var values = new Dictionary<string, object?>
        {
            ["FechaCese"] = ParseDate(source.ActiveUntil),
            ["MotivoCese"] = Truncate(source.TerminationReason, 100),
            ["TipoContrato"] = Truncate(job?.ContractType, 100),
            ["RegimenLaboral"] = regimen,
            ["JornadaHorasSemana"] = job?.RegularHours is { } hours ? (int?)Math.Round(hours, MidpointRounding.AwayFromZero) : null,
            ["DiasLaboralesSemana"] = daysCount,
            ["DiasLaboralesDetalle"] = Truncate(daysDetail, 10),
            ["VacacionesProgresivasDesde"] = ParseDate(source.ProgressiveVacationsStart)
        };

        var fields = new List<string>();

        // El detalle (GET /employees/{id}) si trae documento; la lista (/employees/active) no siempre
        // lo incluye, por eso el backfill filtra por DocumentNumber == null. Solo se escribe cuando el
        // detalle trae valor, para no pisar con null un documento que ya estaba correcto.
        if (Truncate(source.DocumentType, 10) is { } documentType)
        {
            SetIfChanged(employee, nameof(Employee.DocumentType), documentType, fields);
        }
        if (Truncate(source.DocumentNumber, 20) is { } documentNumber)
        {
            SetIfChanged(employee, nameof(Employee.DocumentNumber), documentNumber, fields);
        }

        // Los datos de cese no se tocan si el vínculo solo está clasificado por detección: la
        // confirmación (y la FechaCese real) es responsabilidad de Remuneraciones.
        if (!EmployeeDetection.IsMarker(employee.MotivoCese))
        {
            SetIfChanged(employee, nameof(Employee.FechaCese), values["FechaCese"], fields);
            SetIfChanged(employee, nameof(Employee.MotivoCese), values["MotivoCese"], fields);
        }

        SetIfChanged(employee, nameof(Employee.TipoContrato), values["TipoContrato"], fields);
        SetIfChanged(employee, nameof(Employee.RegimenLaboral), values["RegimenLaboral"], fields);
        SetIfChanged(employee, nameof(Employee.JornadaHorasSemana), values["JornadaHorasSemana"], fields);
        SetIfChanged(employee, nameof(Employee.DiasLaboralesSemana), values["DiasLaboralesSemana"], fields);
        SetIfChanged(employee, nameof(Employee.DiasLaboralesDetalle), values["DiasLaboralesDetalle"], fields);
        SetIfChanged(employee, nameof(Employee.VacacionesProgresivasDesde), values["VacacionesProgresivasDesde"], fields);

        // Departamento viene de custom_attributes.DPTO. Solo se escribe si el detalle lo trae,
        // para no borrar con null un valor que ya estaba correcto.
        if (ReadDepartment(source) is { } department && Truncate(department, 500) is { } departmentValue)
        {
            SetIfChanged(employee, nameof(Employee.Departamento), departmentValue, fields);
        }

        return fields;
    }

    private static string MapDay(string day) => day.Trim().ToLowerInvariant() switch
    {
        "l" => "L",
        "m" => "M",
        "w" => "X",
        "j" => "J",
        "v" => "V",
        "s" => "S",
        "d" => "D",
        _ => day.Trim().ToUpperInvariant()
    };

    private static void SetIfChanged(Employee employee, string field, object? value, ICollection<string> fields)
    {
        var property = typeof(Employee).GetProperty(field)!;
        var current = property.GetValue(employee);
        if (Equals(current, value)) return;
        property.SetValue(employee, value);
        fields.Add(field);
    }

    private async Task<UpsertEmployeesOutcome> UpsertEmployeesAsync(
        IbrDbContext db,
        IReadOnlyList<BukEmployee> employees,
        int companyId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var filtered = employees
            .Where(employee => employee.CurrentJob?.CompanyId == companyId)
            .ToList();
        var ids = filtered.Select(employee => employee.Id).ToArray();
        var existing = ids.Length == 0
            ? new Dictionary<int, Employee>()
            : await db.Employees
                .Where(employee => ids.Contains(employee.EmployeeId))
                .ToDictionaryAsync(employee => employee.EmployeeId, cancellationToken);
        var existingIds = existing.Keys.ToHashSet();
        var pendientes = 0;
        var created = 0;
        var updated = 0;
        var hireDateAnomalies = 0;
        var alerts = new List<string>();

        // Jefes que ya existen en la base local. Los que no estén aquí se resuelven en una segunda
        // pasada, después de persistir todo el payload (el jefe puede venir más adelante).
        var bossIds = filtered
            .Where(employee => employee.CurrentJob!.Boss?.Id is not null)
            .Select(employee => employee.CurrentJob!.Boss!.Id!.Value)
            .Distinct()
            .ToArray();
        var knownBossIds = bossIds.Length == 0
            ? []
            : (await db.Employees
                .Where(employee => bossIds.Contains(employee.EmployeeId))
                .Select(employee => employee.EmployeeId)
                .ToListAsync(cancellationToken)).ToHashSet();
        var pendingBosses = new List<(int EmployeeId, int BossId)>();

        foreach (var source in filtered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!existing.TryGetValue(source.Id, out var employee))
            {
                employee = new Employee { EmployeeId = source.Id };
                db.Employees.Add(employee);
                created++;
            }
            else
            {
                updated++;
            }

            var job = source.CurrentJob!;
            employee.PersonId = source.PersonId;
            employee.CompanyId = job.CompanyId!.Value;
            employee.CodeSheet = Truncate(source.CodeSheet, 50);
            if (Truncate(source.DocumentType, 10) is { } documentType) employee.DocumentType = documentType;
            if (Truncate(source.DocumentNumber, 20) is { } documentNumber) employee.DocumentNumber = documentNumber;
            employee.FirstName = Truncate(source.FirstName, 100);
            employee.Surname = Truncate(source.Surname, 100);
            employee.SecondSurname = Truncate(source.SecondSurname, 100);
            employee.FullName = Truncate(source.FullName, 200)
                ?? BuildFullName(source)
                ?? $"Empleado {source.Id}";
            var personalEmail = NormalizeEmail(source.PersonalEmail)
                ?? (IsCorporateEmail(source.Email) ? null : NormalizeEmail(source.Email));
            if (personalEmail is not null)
            {
                employee.Email = personalEmail;
            }
            else if (string.IsNullOrWhiteSpace(employee.Email))
            {
                employee.Email = string.Empty;
            }

            // Reingreso: se archiva el periodo anterior y se adopta la nueva fecha de ingreso.
            var hireDate = ParseDate(source.ActiveSince);
            var wasInactive = employee.Status is not null && (employee.Status.Equals("inactivo", StringComparison.OrdinalIgnoreCase) || employee.Status.Equals("inactive", StringComparison.OrdinalIgnoreCase));
            var incomingActive = source.Status is not null && (source.Status.Equals("activo", StringComparison.OrdinalIgnoreCase) || source.Status.Equals("active", StringComparison.OrdinalIgnoreCase));
            var wasCeased = employee.FechaCese is not null;
            var wasDetectionOnly = EmployeeDetection.IsMarker(employee.MotivoCese);

            if (!existing.ContainsKey(source.Id))
            {
                employee.HireDate = hireDate;
            }
            else if (wasInactive && incomingActive && wasDetectionOnly && !wasCeased)
            {
                // Reaparece activo y nunca hubo un cese confirmado: se recupera la elegibilidad y se
                // limpia el marcador de detección sin archivar un periodo laboral.
                employee.HireDate = hireDate;
                employee.FechaCese = null;
                employee.MotivoCese = null;
                alerts.Add(
                    $"EmployeeID {source.Id}: reaparece activo en Buk; se recupera la elegibilidad y se limpia la clasificación de detección.");
            }
            else if (wasInactive && incomingActive && hireDate is not null && (employee.HireDate != hireDate || wasCeased))
            {
                // Reingreso: se archiva el periodo anterior (con la fecha de cese real si se conoce)
                // y se limpia la marca de cese para que el vínculo quede activo de nuevo.
                db.EmployeePeriods.Add(new EmployeePeriod
                {
                    EmployeeId = employee.EmployeeId,
                    PreviousHireDate = employee.HireDate,
                    TerminationDate = employee.FechaCese ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)
                });

                var previousHireDate = employee.HireDate;
                employee.HireDate = hireDate;
                employee.FechaCese = null;
                employee.MotivoCese = null;
                alerts.Add(
                    $"EmployeeID {source.Id}: Reingreso detectado. HireDate actualizado de " +
                    $"{previousHireDate:yyyy-MM-dd} a {hireDate:yyyy-MM-dd}. Periodo anterior guardado.");
            }
            else if (employee.HireDate is null || hireDate is null || employee.HireDate == hireDate)
            {
                employee.HireDate = hireDate;
                if (wasInactive && incomingActive)
                {
                    employee.FechaCese = null;
                    employee.MotivoCese = null;
                }
            }
            else
            {
                hireDateAnomalies++;
                alerts.Add(
                    $"EmployeeID {source.Id}: HireDate de Buk {hireDate:yyyy-MM-dd} difiere del local " +
                    $"{employee.HireDate:yyyy-MM-dd}; se conserva el local.");
            }

            employee.Status = Truncate(source.Status, 50);
            employee.AreaId = job.MainAreaId ?? job.AreaId;
            employee.CargoId = job.Role?.Id;
            if (ReadDepartment(source) is { } department)
            {
                employee.Departamento = Truncate(department, 500);
            }

            var bossId = job.Boss?.Id;
            if (bossId is { } pendingBossId && !knownBossIds.Contains(pendingBossId))
            {
                // No se escribe un BossID que aún no existe: la FK lo rechazaría. Se deja NULL y se
                // reintenta al final, cuando el jefe (si venía en el payload) ya está persistido.
                employee.BossId = null;
                pendingBosses.Add((source.Id, pendingBossId));
            }
            else
            {
                employee.BossId = bossId;
            }

            employee.LastSyncAt = now;
            employee.MissingSyncs = 0;

            pendientes++;
            if (pendientes >= SaveBatchSize)
            {
                await db.SaveChangesAsync(cancellationToken);
                pendientes = 0;
            }
        }

        if (pendientes > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        var bossResolution = await ResolvePendingBossesAsync(db, pendingBosses, cancellationToken);
        alerts.AddRange(bossResolution.Alerts);

        return new UpsertEmployeesOutcome(
            filtered.Count, created, updated, existingIds, hireDateAnomalies, bossResolution.Unresolved, alerts);
    }

    /// <summary>
    /// Segunda pasada de jefes: con todo el payload ya persistido, se asigna el <c>BossID</c> a los
    /// vínculos que quedaron pendientes. Los jefes que no existan localmente se dejan en NULL y se
    /// cuentan como no resueltos (una línea por jefe en la bitácora).
    /// </summary>
    private static async Task<(int Unresolved, IReadOnlyList<string> Alerts)> ResolvePendingBossesAsync(
        IbrDbContext db,
        IReadOnlyList<(int EmployeeId, int BossId)> pending,
        CancellationToken cancellationToken)
    {
        if (pending.Count == 0)
        {
            return (0, []);
        }

        var bossIds = pending.Select(item => item.BossId).Distinct().ToArray();
        var resolvable = (await db.Employees
            .Where(employee => bossIds.Contains(employee.EmployeeId))
            .Select(employee => employee.EmployeeId)
            .ToListAsync(cancellationToken)).ToHashSet();

        var employeeIds = pending.Select(item => item.EmployeeId).Distinct().ToArray();
        var tracked = await db.Employees
            .Where(employee => employeeIds.Contains(employee.EmployeeId))
            .ToDictionaryAsync(employee => employee.EmployeeId, cancellationToken);

        var unresolved = 0;
        var alerts = new List<string>();

        foreach (var (employeeId, bossId) in pending)
        {
            if (!resolvable.Contains(bossId))
            {
                unresolved++;
                continue;
            }

            if (tracked.TryGetValue(employeeId, out var employee))
            {
                employee.BossId = bossId;
            }
        }

        foreach (var group in pending.Where(item => !resolvable.Contains(item.BossId)).GroupBy(item => item.BossId))
        {
            alerts.Add(
                $"Jefe {group.Key} no existe en la base local: {group.Count()} vínculo(s) quedaron con BossID NULL.");
        }

        await db.SaveChangesAsync(cancellationToken);
        return (unresolved, alerts);
    }

    /// <summary>
    /// Un vínculo NUEVO (EmployeeID que no existía) de una persona que ya tenía otro vínculo activo
    /// significa que Buk re-creó el vínculo. El anterior se inactiva en el acto para no dejar dos
    /// activos para la misma persona; el historial no se mueve (la PK sigue siendo el id de Buk).
    /// Se reconoce por <c>PersonID</c> y, si falta, por tipo+número de documento.
    /// </summary>
    private async Task<ReconciliationOutcome> ReconcileSupersededLinksAsync(
        IbrDbContext db,
        IReadOnlyList<BukEmployee> employees,
        int companyId,
        IReadOnlySet<int> existingIds,
        IReadOnlySet<int> incomingIds,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var newLinks = employees
            .Where(employee => employee.CurrentJob?.CompanyId == companyId && !existingIds.Contains(employee.Id))
            .ToList();
        if (newLinks.Count == 0)
        {
            return new ReconciliationOutcome(0, []);
        }

        var personIds = newLinks
            .Where(employee => employee.PersonId is > 0)
            .Select(employee => employee.PersonId!.Value)
            .ToHashSet();
        var documents = newLinks
            .Where(employee => !string.IsNullOrWhiteSpace(employee.DocumentNumber))
            .Select(employee => (Type: Normalize(employee.DocumentType), Number: Normalize(employee.DocumentNumber)))
            .ToHashSet();

        if (personIds.Count == 0 && documents.Count == 0)
        {
            return new ReconciliationOutcome(0, []);
        }

        // Solo los activos que NO llegaron en esta pasada: los que siguen presentes no se tocan.
        var candidates = await db.Employees
            .Where(employee => employee.CompanyId == companyId
                && employee.Status == "activo"
                && !incomingIds.Contains(employee.EmployeeId))
            .ToListAsync(cancellationToken);

        var alerts = new List<string>();
        var reconciled = 0;

        foreach (var local in candidates)
        {
            var samePerson = local.PersonId is { } personId && personIds.Contains(personId);
            var sameDocument = !string.IsNullOrWhiteSpace(local.DocumentNumber)
                && documents.Contains((Normalize(local.DocumentType), Normalize(local.DocumentNumber)));

            if (!samePerson && !sameDocument) continue;

            local.Status = "inactivo";
            // La detección no fabrica FechaCese: un vínculo reemplazado no es un cese confirmado.
            local.LastSyncAt = now;
            reconciled++;

            var replacedBy = newLinks
                .Where(link => (samePerson && link.PersonId == local.PersonId)
                    || (sameDocument && DocumentsMatch(link, local)))
                .ToList();

            var accounts = await db.AppUsers
                .Where(user => user.EmployeeId == local.EmployeeId)
                .ToListAsync(cancellationToken);
            var accountIds = accounts.Select(account => account.UserId).ToList();

            // La cuenta solo se re-apunta si además coincide TipoDocumento+NumeroDocumento. Si el
            // PersonID coincide pero el documento no, se deja como está y se alerta para revisión
            // manual: mover la cuenta a ciegas podría dar acceso al empleado equivocado.
            var documentMatch = replacedBy.FirstOrDefault(link => DocumentsMatch(link, local));

            if (documentMatch is not null)
            {
                foreach (var account in accounts)
                {
                    account.EmployeeId = documentMatch.Id;
                    account.UpdatedAt = now;
                }

                alerts.Add(
                    $"EmployeeID {local.EmployeeId} -> {documentMatch.Id}: " +
                    $"UserID [{(accountIds.Count == 0 ? "—" : string.Join(", ", accountIds))}] " +
                    $"{(accountIds.Count == 0 ? "sin cuenta vinculada" : "re-apuntada(s)")}; " +
                    $"documento {Normalize(local.DocumentType)} {Normalize(local.DocumentNumber)} coincidente.");
            }
            else
            {
                alerts.Add(
                    $"EmployeeID {local.EmployeeId} -> [{string.Join(", ", replacedBy.Select(link => link.Id))}]: " +
                    $"UserID [{(accountIds.Count == 0 ? "—" : string.Join(", ", accountIds))}] NO movida(s); " +
                    $"el documento no coincide (local {Normalize(local.DocumentType)} {Normalize(local.DocumentNumber)}; " +
                    $"nuevo {string.Join(" | ", replacedBy.Select(link => $"{Normalize(link.DocumentType)} {Normalize(link.DocumentNumber)}"))}) " +
                    "— revisión manual.");
            }
        }

        if (reconciled > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new ReconciliationOutcome(reconciled, alerts);
    }

    /// <summary>
    /// Detecta vínculos locales activos que ya no aparecen en <c>employees/active</c>. No ejecuta
    /// ceses definitivos ni revoca accesos: solo clasifica el vínculo como inactivo detectado,
    /// inexistente con advertencia o reemplazado. La confirmación queda para Remuneraciones.
    /// </summary>
    private async Task<MissingOutcome> ApplyMissingAsync(
        IbrDbContext db,
        int connectionId,
        IReadOnlySet<int> incomingIds,
        int companyId,
        int threshold,
        double maxMissingRatio,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken)
    {
        // El umbral ya no inactiva: la detección se resuelve por clasificación. Se conserva la
        // firma para no alterar la llamada ni la configuración existente.
        _ = threshold;

        if (incomingIds.Count == 0)
        {
            logger.LogWarning(
                "Buk devolvió 0 empleados activos; se omite la detección de bajas para no inactivar la nómina local por un fallo de la API.");
            return new MissingOutcome(0, 0, 0, 0, 0, 0, 0, null, null, false,
                ["Buk devolvió 0 empleados activos; no se detectaron bajas."]);
        }

        var locals = await db.Employees
            .Where(employee => employee.CompanyId == companyId && employee.Status == "activo")
            .ToListAsync(cancellationToken);
        var missing = locals
            .Where(employee => !incomingIds.Contains(employee.EmployeeId))
            .ToList();

        if (missing.Count == 0)
        {
            return new MissingOutcome(0, 0, 0, 0, 0, 0, 0, null, null, false, []);
        }

        var alerts = new List<string>();
        var detectedInactive = new List<Employee>();
        var inexistent = new List<Employee>();
        var activeDetails = new List<BukEmployee>();
        var replaced = new List<Employee>();
        var technicalErrors = new List<(int EmployeeId, string Message)>();

        foreach (var employee in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (options.Value.EmployeeDetailDelayMilliseconds > 0)
            {
                await Task.Delay(options.Value.EmployeeDetailDelayMilliseconds, cancellationToken);
            }

            BukEmployeeLookup lookup;
            try
            {
                lookup = await bukApiClient.LookupEmployeeAsync(connectionId, employee.EmployeeId, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                technicalErrors.Add((employee.EmployeeId, exception.Message));
                logger.LogWarning(
                    exception,
                    "EmployeeID {EmployeeId}: error técnico al verificar en Buk; no se inactiva.",
                    employee.EmployeeId);
                continue;
            }

            if (lookup.Status == BukEmployeeLookupStatus.Error)
            {
                technicalErrors.Add((employee.EmployeeId, lookup.Error ?? "Error técnico desconocido."));
                logger.LogWarning(
                    "EmployeeID {EmployeeId}: {Error} No se inactiva.",
                    employee.EmployeeId, lookup.Error ?? "Error técnico al verificar en Buk.");
                continue;
            }

            if (lookup.Status == BukEmployeeLookupStatus.Found && lookup.Employee is { } detail)
            {
                if (detail.CurrentJob?.CompanyId is { } detailCompanyId && detailCompanyId != companyId)
                {
                    // El vínculo ya no pertenece a la empresa de IBR: se trata como sin correspondencia.
                    inexistent.Add(employee);
                }
                else if (IsCeased(detail, today))
                {
                    detectedInactive.Add(employee);
                }
                else
                {
                    // Sigue activo en Buk: se actualiza su información sin inactivarlo.
                    activeDetails.Add(detail);
                }

                continue;
            }

            // 404: conciliar por documento validando que el vínculo encontrado sea el correcto.
            var replacement = await FindReplacementLinkAsync(connectionId, employee, companyId, cancellationToken);
            if (replacement is not null)
            {
                replaced.Add(employee);
            }
            else
            {
                inexistent.Add(employee);
            }
        }

        // Circuit breaker: solo frena la clasificación incierta (inexistentes). Un inactivo
        // confirmado por el detalle de Buk o un vínculo reemplazado no dependen del porcentaje.
        var ratio = locals.Count == 0 ? 0d : (double)missing.Count / locals.Count;
        var breaker = inexistent.Count > 0 && ratio > maxMissingRatio;
        var appliedInexistent = breaker ? new List<Employee>() : inexistent;

        if (breaker)
        {
            var message =
                $"Circuit breaker: {missing.Count} de {locals.Count} activos ({ratio:P0}) faltan en " +
                $"employees/active (tope {maxMissingRatio:P0}); no se clasificaron {inexistent.Count} " +
                "inexistentes en esta corrida.";
            logger.LogError(message);
            alerts.Add(message);
        }

        var detected = 0;
        var appliedInexistentCount = 0;
        var appliedReplaced = 0;

        foreach (var employee in detectedInactive)
        {
            if (ApplyDetectionClassification(employee, EmployeeDetection.InactivoDetectado, now))
            {
                detected++;
                alerts.Add(
                    $"EmployeeID {employee.EmployeeId}: primera detección de inactivo en Buk. " +
                    "Sin cese definitivo ni revocación de accesos.");
            }
        }

        foreach (var employee in appliedInexistent)
        {
            if (ApplyDetectionClassification(employee, EmployeeDetection.Inexistente, now))
            {
                appliedInexistentCount++;
                alerts.Add(
                    $"EmployeeID {employee.EmployeeId}: primera detección de inexistente en Buk (404 sin vínculo activo del mismo documento). " +
                    "Advertencia para revisión humana; sin cese definitivo ni revocación de accesos.");
            }
        }

        foreach (var employee in replaced)
        {
            if (ApplyDetectionClassification(employee, EmployeeDetection.InactivoDetectado, now))
            {
                appliedReplaced++;
                alerts.Add(
                    $"EmployeeID {employee.EmployeeId}: vínculo reemplazado por otro vínculo activo del mismo documento en Buk. " +
                    "Sin cese definitivo ni revocación de accesos.");
            }
        }

        var activeUpdated = 0;
        foreach (var detail in activeDetails)
        {
            var outcome = await UpsertEmployeesAsync(db, [detail], companyId, now, cancellationToken);
            if (outcome.Saved > 0)
            {
                activeUpdated++;
            }
        }

        if (detected + appliedInexistentCount + appliedReplaced > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        foreach (var (employeeId, message) in technicalErrors)
        {
            alerts.Add($"EmployeeID {employeeId}: error técnico al verificar en Buk; no se inactivó. {message}");
        }

        var technicalErrorIds = technicalErrors.Count == 0
            ? null
            : string.Join(", ", technicalErrors.Select(item => item.EmployeeId).Distinct().OrderBy(id => id));
        var inexistentIds = inexistent.Count == 0
            ? null
            : string.Join(", ", inexistent.Select(item => item.EmployeeId).Distinct().OrderBy(id => id));

        db.ChangeTracker.Clear();
        return new MissingOutcome(
            Pending: breaker ? inexistent.Count : 0,
            Deactivated: detected + appliedInexistentCount + appliedReplaced,
            DetectedInactive: detected,
            Inexistent: appliedInexistentCount,
            Replaced: appliedReplaced,
            ActiveUpdated: activeUpdated,
            TechnicalErrors: technicalErrors.Count,
            TechnicalErrorIds: technicalErrorIds,
            InexistentIds: inexistentIds,
            Skipped: breaker,
            Alerts: alerts);
    }

    /// <summary>
    /// Reutiliza el 404 para buscar un vínculo activo del mismo documento y persona en la empresa.
    /// Un vínculo histórico cesado no se usa para confirmar el cese del vínculo actual.
    /// </summary>
    private async Task<BukEmployee?> FindReplacementLinkAsync(
        int connectionId,
        Employee local,
        int companyId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(local.DocumentNumber)) return null;

        var matches = await bukApiClient.GetEmployeesByDocumentAsync(
            connectionId, NormalizeDocument(local.DocumentNumber), cancellationToken);

        return matches.FirstOrDefault(link =>
            link.CurrentJob?.CompanyId == companyId
            && IsActiveBukEmployee(link)
            && DocumentsMatch(link, local)
            && (local.PersonId is null || link.PersonId is null || local.PersonId == link.PersonId));
    }

    /// <summary>
    /// Clasifica un vínculo como inactivo detectado sin fabricar <c>FechaCese</c> ni tocar accesos.
    /// Nunca sobrescribe un cese previamente confirmado (con fecha real).
    /// </summary>
    private static bool ApplyDetectionClassification(Employee employee, string motivo, DateTime now)
    {
        if (employee.FechaCese is not null) return false;
        if (string.Equals(employee.MotivoCese, motivo, StringComparison.Ordinal)) return false;

        employee.Status = "inactivo";
        employee.MotivoCese = motivo;
        employee.LastSyncAt = now;
        employee.MissingSyncs = 0;
        return true;
    }

    /// <summary>
    /// Aplica un cese CONFIRMADO en UNA transacción: escribe la fecha/motivo reales, inactiva al
    /// empleado (nunca lo borra) y delega la revocación de accesos en <see cref="RevokeAccessAsync"/>.
    /// La detección automática no usa este método. Idempotente: repetir no crea ni modifica nada distinto.
    /// </summary>
    private async Task<bool> ApplyCeseAsync(
        int employeeId,
        DateOnly? confirmedDate,
        string? reason,
        DateOnly today,
        DateTime now,
        bool confirmedByBuk,
        ICollection<string> alerts,
        CancellationToken cancellationToken)
    {
        // La transacción manual debe ejecutarse dentro de la estrategia de reintentos: con
        // EnableRetryOnFailure activo, SaveChanges/consultas dentro de una transacción abierta por
        // el usuario lanzan "does not support user-initiated transactions".
        await using var strategyDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();

        var changed = false;
        var cessationDate = confirmedDate ?? today;
        var motivo = "sin motivo";
        var appUser = "sin AppUser";
        var removedPortals = 0;
        var notificationsCount = 0;
        var subordinates = 0;
        var pendingRequests = 0;

        await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var employee = await db.Employees
                    .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
                if (employee is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    changed = false;
                    return;
                }

                var wasInactive = string.Equals(employee.Status, "inactivo", StringComparison.OrdinalIgnoreCase);
                var previousDate = employee.FechaCese;
                var previousReason = employee.MotivoCese;

                var attemptCessationDate = confirmedDate ?? employee.FechaCese ?? today;
                employee.Status = "inactivo";
                employee.FechaCese = attemptCessationDate;
                if (!string.IsNullOrWhiteSpace(reason))
                {
                    employee.MotivoCese = Truncate(reason, 100);
                }
                employee.LastSyncAt = now;

                var revocation = await RevokeAccessAsync(db, employeeId, now, cancellationToken);

                var attemptChanged = !wasInactive
                    || previousDate != attemptCessationDate
                    || (!string.IsNullOrWhiteSpace(reason)
                        && !string.Equals(previousReason, Truncate(reason, 100), StringComparison.Ordinal))
                    || revocation.RemovedPortals > 0
                    || revocation.AccountChanged
                    || revocation.Notifications > 0;

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                changed = attemptChanged;
                cessationDate = attemptCessationDate;
                motivo = string.IsNullOrWhiteSpace(employee.MotivoCese) ? "sin motivo" : employee.MotivoCese;
                appUser = revocation.AccountActions.Count == 0 ? "sin AppUser" : string.Join("; ", revocation.AccountActions);
                removedPortals = revocation.RemovedPortals;
                notificationsCount = revocation.Notifications;
                subordinates = revocation.Subordinates;
                pendingRequests = revocation.PendingRequests;
            }
            catch
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch
                {
                    // La transacción pudo haberse cerrado durante un fallo de commit; el reintento decide.
                }

                throw;
            }
        });

        if (!changed)
        {
            return false;
        }

        var kind = confirmedByBuk ? "cese confirmado por Buk" : "baja por umbral de ausencias";
        alerts.Add(
            $"EmployeeID {employeeId}: {kind} {cessationDate:yyyy-MM-dd} ({motivo}). " +
            $"AppUser: {appUser}. Portales eliminados: {removedPortals}. Notificaciones canceladas: {notificationsCount}.");

        if (subordinates > 0)
        {
            alerts.Add(
                $"EmployeeID {employeeId}: {subordinates} subordinado(s) activo(s) quedaron con jefe cesado; " +
                "revisar reasignación manual.");
        }

        if (pendingRequests > 0)
        {
            alerts.Add(
                $"EmployeeID {employeeId}: {pendingRequests} solicitud(es) pendiente(s) asociada(s) al jefe cesado; " +
                "revisar asignación manual.");
        }

        return true;
    }

    /// <summary>
    /// Revoca el acceso de un colaborador cesado: elimina sus asignaciones de portal, inactiva o
    /// elimina su <c>AppUser</c> según referencias, cancela notificaciones pendientes y mide el
    /// impacto en subordinados/solicitudes. Es exclusiva de un cese CONFIRMADO; la detección
    /// automática nunca la invoca.
    /// </summary>
    private static async Task<AccessRevocationOutcome> RevokeAccessAsync(
        IbrDbContext db,
        int employeeId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var accounts = await db.AppUsers
            .Include(user => user.Roles)
            .Where(user => user.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        var accountActions = new List<string>();
        var removedPortals = 0;
        var accountChanged = false;

        foreach (var account in accounts)
        {
            var portalLinks = await db.Set<Dictionary<string, object>>("UserPortal")
                .Where(link => EF.Property<int>(link, "UserId") == account.UserId)
                .ToListAsync(cancellationToken);
            removedPortals += portalLinks.Count;
            if (portalLinks.Count > 0)
            {
                db.RemoveRange(portalLinks);
                accountChanged = true;
            }

            var hasAuditTrail = await db.ImpersonationLogs
                .AnyAsync(log => log.ResolvedAppUserId == account.UserId, cancellationToken);

            if (account.Roles.Count > 0 || hasAuditTrail)
            {
                if (account.IsActive != false)
                {
                    account.IsActive = false;
                    accountChanged = true;
                }
                account.UpdatedAt = now;
                var why = account.Roles.Count > 0 ? $"{account.Roles.Count} rol(es)" : "historial de suplantación";
                accountActions.Add($"UserID {account.UserId} inactivado ({why})");
            }
            else
            {
                db.AppUsers.Remove(account);
                accountChanged = true;
                accountActions.Add($"UserID {account.UserId} eliminado");
            }
        }

        // Alerta del aprobador/gerente que cesó: se cancelan los correos aún no enviados.
        var notifications = await db.VacationAlertNotifications
            .Where(notification =>
                (notification.Estado == VacationAlertNotificationState.Pendiente
                    || notification.Estado == VacationAlertNotificationState.Error)
                && (notification.Alert.AprobadorEmployeeId == employeeId
                    || notification.Alert.GerenteEmployeeId == employeeId
                    || notification.Alert.AprobadorOriginalEmployeeId == employeeId))
            .ToListAsync(cancellationToken);
        foreach (var notification in notifications)
        {
            notification.Estado = VacationAlertNotificationState.Cancelada;
        }

        var subordinates = await db.Employees
            .CountAsync(candidate => (candidate.BossIdMap ?? candidate.BossId) == employeeId
                && candidate.EmployeeId != employeeId
                && candidate.Status == "activo", cancellationToken);

        // "Asignadas a él": solicitudes pendientes de sus subordinados (el jefe es quien aprueba).
        var pendingRequests = await db.VacationRequests
            .CountAsync(request => (request.Employee.BossIdMap ?? request.Employee.BossId) == employeeId
                && (request.Status == "submitted" || request.Status == "pre_approved"), cancellationToken);

        return new AccessRevocationOutcome(
            accountActions, removedPortals, accountChanged, notifications.Count, subordinates, pendingRequests);
    }

    /// <summary>
    /// En modo historial: los vínculos que Buk reporta cesados se clasifican como inactivos
    /// detectados. Es una sincronización automática: no confirma el cese, no fabrica
    /// <c>FechaCese</c> ni revoca accesos. Idempotente y nunca sobrescribe un cese ya confirmado.
    /// </summary>
    private async Task<PayloadCessationOutcome> ApplyPayloadCessationsAsync(
        IbrDbContext db,
        IReadOnlyList<BukEmployee> employees,
        int companyId,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var alerts = new List<string>();
        var detected = 0;

        foreach (var source in employees)
        {
            if (source.CurrentJob?.CompanyId != companyId) continue;
            if (!IsCeased(source, today)) continue;

            cancellationToken.ThrowIfCancellationRequested();

            var employee = await db.Employees
                .FirstOrDefaultAsync(item => item.EmployeeId == source.Id, cancellationToken);
            if (employee is null) continue;

            if (ApplyDetectionClassification(employee, EmployeeDetection.InactivoDetectado, now))
            {
                detected++;
                alerts.Add(
                    $"EmployeeID {source.Id}: primera detección de inactivo en el historial de Buk. " +
                    "Sin cese definitivo ni revocación de accesos.");
            }
        }

        if (detected > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new PayloadCessationOutcome(detected, alerts);
    }

    /// <summary>
    /// Buk reporta inactivo/pendiente (finiquitado) o con fecha de cese ya efectiva (no futura).
    /// </summary>
    private static bool IsCeased(BukEmployee detail, DateOnly today) =>
        string.Equals(detail.Status, "inactive", StringComparison.OrdinalIgnoreCase)
        || string.Equals(detail.Status, "inactivo", StringComparison.OrdinalIgnoreCase)
        || string.Equals(detail.Status, "pending", StringComparison.OrdinalIgnoreCase)
        || string.Equals(detail.Status, "pendiente", StringComparison.OrdinalIgnoreCase)
        || ParseDate(detail.ActiveUntil) is { } activeUntil && activeUntil <= today;

    private static string Normalize(string? value) =>
        (value ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>Coincidencia estricta de documento: ambos lados deben tener tipo y número.</summary>
    private static bool DocumentsMatch(BukEmployee link, Employee local) =>
        !string.IsNullOrWhiteSpace(local.DocumentNumber)
        && !string.IsNullOrWhiteSpace(link.DocumentNumber)
        && Normalize(link.DocumentNumber) == Normalize(local.DocumentNumber)
        && Normalize(link.DocumentType) == Normalize(local.DocumentType);

    private sealed record UpsertEmployeesOutcome(
        int Saved,
        int Created,
        int Updated,
        IReadOnlySet<int> ExistingIds,
        int HireDateAnomalies,
        int BossUnresolved,
        IReadOnlyList<string> Alerts);

    private sealed record ReconciliationOutcome(int Count, IReadOnlyList<string> Alerts);

    private sealed record MissingOutcome(
        int Pending,
        int Deactivated,
        int DetectedInactive,
        int Inexistent,
        int Replaced,
        int ActiveUpdated,
        int TechnicalErrors,
        string? TechnicalErrorIds,
        string? InexistentIds,
        bool Skipped,
        IReadOnlyList<string> Alerts);

    private sealed record PayloadCessationOutcome(int Deactivated, IReadOnlyList<string> Alerts);

    private sealed record AccessRevocationOutcome(
        IReadOnlyList<string> AccountActions,
        int RemovedPortals,
        bool AccountChanged,
        int Notifications,
        int Subordinates,
        int PendingRequests);


    private async Task<int> CreateUsersAsync(
        IbrDbContext db,
        IReadOnlyList<BukEmployee> employees,
        int companyId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        // Solo empleados activos: un cesado (o con fecha de cese) nunca recibe ni reactiva cuenta.
        var candidates = employees
            .Where(employee => employee.CurrentJob?.CompanyId == companyId && IsActiveBukEmployee(employee))
            .Select(employee => new
            {
                employee.Id,
                Email = ReadCorporateEmail(employee)
            })
            .Where(candidate => candidate.Email is not null)
            .Select(candidate => new { candidate.Id, Email = candidate.Email! })
            .ToList();
        if (candidates.Count == 0) return 0;

        var employeeIds = candidates.Select(candidate => candidate.Id).Distinct().ToArray();
        var emails = candidates.Select(candidate => candidate.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var existingUsers = await db.AppUsers
            .Where(user => (user.EmployeeId != null && employeeIds.Contains(user.EmployeeId.Value))
                           || (user.EmailCorporativo != null && emails.Contains(user.EmailCorporativo)))
            .ToListAsync(cancellationToken);

        var byEmployee = existingUsers
            .Where(user => user.EmployeeId is not null)
            .GroupBy(user => user.EmployeeId!.Value)
            .ToDictionary(group => group.Key, group => group.First());
        var byEmail = existingUsers
            .Where(user => !string.IsNullOrWhiteSpace(user.EmailCorporativo))
            .GroupBy(user => user.EmailCorporativo!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var created = 0;
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            if (!handled.Add(candidate.Email)) continue;

            // El correo corporativo ya no se trae ni se actualiza desde Buk por defecto.
            // La cuenta existente se conserva tal como está (incluido su EmailCorporativo).
            if (byEmployee.ContainsKey(candidate.Id))
            {
                continue;
            }

            // Si el correo ya pertenece a una cuenta distinta, no se crea otra ni se vincula
            // automáticamente una identidad Entra por coincidencia de correo.
            if (byEmail.ContainsKey(candidate.Email))
            {
                logger.LogWarning(
                    "Correo corporativo {Email} ya existe en otra cuenta; no se crea ni vincula automáticamente para EmployeeID {EmployeeId}.",
                    MaskEmail(candidate.Email), candidate.Id);
                continue;
            }

            var user = new AppUser
            {
                EmployeeId = candidate.Id,
                // El correo corporativo se asigna manualmente; Buk solo identifica al candidato.
                EmailCorporativo = null,
                AuthenticationSource = AppUserAuthentication.EntraId,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.AppUsers.Add(user);

            // Una fila inválida no debe tumbar el sync completo: se descarta esa fila,
            // se deja constancia y se sigue.
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                created++;
            }
            catch (DbUpdateException exception)
            {
                db.Entry(user).State = EntityState.Detached;
                logger.LogWarning(
                    exception,
                    "Usuario no creado para EmployeeID {EmployeeId}. Se continúa con el resto del sync.",
                    candidate.Id);
            }
        }

        return created;
    }

    private string? ReadCorporateEmail(BukEmployee employee)
    {
        foreach (var attributes in new[] { employee.CustomAttributes, employee.CurrentJob?.CustomAttributes })
        {
            var value = ReadCustomAttribute(attributes, "Correo Corporativo Empleado")
                ?? ReadCustomAttribute(attributes, "Correo_Corporativo_Empleado")
                ?? ReadCustomAttribute(attributes, "CORREO_CORPORATIVO_EMPLEADO");
            var normalized = NormalizeEmail(value);
            if (normalized is not null && IsCorporateEmail(normalized)) return normalized;
        }

        var fallback = NormalizeEmail(employee.Email);
        return fallback is not null && IsCorporateEmail(fallback) ? fallback : null;
    }

    private static string? NormalizeEmail(string? value)
    {
        var text = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            var address = new MailAddress(text);
            return string.Equals(address.Address, text, StringComparison.OrdinalIgnoreCase) ? text : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private bool IsCorporateEmail(string? email)
    {
        var normalized = NormalizeEmail(email);
        if (normalized is null) return false;

        var at = normalized.LastIndexOf('@');
        if (at <= 0 || at == normalized.Length - 1) return false;
        var domain = normalized[(at + 1)..];
        return options.Value.CorporateEmailDomains
            .Select(item => item.Trim().TrimStart('@'))
            .Any(item => string.Equals(item, domain, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Empleado que Buk reporta activo y sin fecha de cese efectiva.</summary>
    private static bool IsActiveBukEmployee(BukEmployee employee) =>
        (string.Equals(employee.Status, "active", StringComparison.OrdinalIgnoreCase)
            || string.Equals(employee.Status, "activo", StringComparison.OrdinalIgnoreCase))
        && ParseDate(employee.ActiveUntil) is null;

    /// <summary>Deja el correo legible en el log sin exponer el buzón completo.</summary>
    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0) return "***";
        var local = email[..at];
        var visible = Math.Min(2, local.Length);
        return $"{local[..visible]}***{email[at..]}";
    }

    /// <summary>
    /// Recorta el catálogo de áreas al conjunto estrictamente necesario para un colaborador:
    /// sus áreas asignadas y la cadena de padres (para no perder la jerarquía local).
    /// </summary>
    private async Task<IReadOnlyList<BukArea>> SelectAreasAsync(
        int connectionId,
        IReadOnlySet<int> requestedIds,
        CancellationToken cancellationToken)
    {
        if (requestedIds.Count == 0) return [];

        var all = await bukApiClient.GetAreasAsync(connectionId, cancellationToken);
        var byId = all.ToDictionary(area => area.Id);
        var selected = new List<BukArea>();
        var seen = new HashSet<int>();
        var pending = new Queue<int>(requestedIds);

        while (pending.Count > 0)
        {
            var id = pending.Dequeue();
            if (!seen.Add(id) || !byId.TryGetValue(id, out var area)) continue;
            selected.Add(area);
            if (area.ParentArea?.Id is { } parentId) pending.Enqueue(parentId);
        }

        return selected;
    }

    /// <summary>Recorta el catálogo de cargos al cargo concreto del colaborador.</summary>
    private async Task<IReadOnlyList<BukCargo>> SelectCargosAsync(
        int connectionId,
        int? cargoId,
        CancellationToken cancellationToken)
    {
        if (cargoId is null) return [];

        var all = await bukApiClient.GetCargosAsync(connectionId, cancellationToken);
        return all.Where(cargo => cargo.Id == cargoId.Value).ToList();
    }

    private static async Task UpsertAreasAsync(
        IbrDbContext db,
        IReadOnlyList<BukArea> areas,
        DateTime now,
        string excludedMarker,
        CancellationToken cancellationToken)
    {
        var includedAreas = areas.Where(area => !IsExcludedArea(area, excludedMarker)).ToList();
        var ids = includedAreas.Select(area => area.Id).ToArray();
        var existing = await db.Areas
            .Where(area => ids.Contains(area.AreaId))
            .ToDictionaryAsync(area => area.AreaId, cancellationToken);

        foreach (var source in includedAreas)
        {
            if (!existing.TryGetValue(source.Id, out var area))
            {
                area = new Area { AreaId = source.Id, CreatedAt = now };
                db.Areas.Add(area);
            }

            area.Name = Truncate(source.Name, 200) ?? $"Área {source.Id}";
            area.Status = Truncate(source.Status, 50);
            area.DepartmentId = source.SecondLevelId;
            area.DepartmentName = Truncate(source.SecondLevelName, 200);
            area.DivisionId = source.FirstLevelId;
            area.DivisionName = Truncate(source.FirstLevelName, 200);
            area.CostCenter = Truncate(source.CostCenter, 50);
            area.ParentAreaId = null;
            area.UpdatedAt = now;
        }

        // Primera pasada sin padre: evita depender del orden de inserción de la jerarquía.
        await db.SaveChangesAsync(cancellationToken);

        var localIds = existing.Keys.Concat(includedAreas.Select(area => area.Id)).ToHashSet();
        foreach (var source in includedAreas)
        {
            var parentId = source.ParentArea?.Id;
            var area = existing.TryGetValue(source.Id, out var tracked)
                ? tracked
                : await db.Areas.FindAsync([source.Id], cancellationToken);

            if (area is not null)
            {
                area.ParentAreaId = parentId is { } id && localIds.Contains(id) ? id : null;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsExcludedArea(BukArea area, string marker) =>
        !string.IsNullOrWhiteSpace(marker)
        && new[] { area.Name, area.FirstLevelName, area.SecondLevelName }
            .Any(value => value?.Contains(marker, StringComparison.OrdinalIgnoreCase) == true);

    private static async Task<int> UpsertCargosAsync(
        IbrDbContext db,
        IReadOnlyList<BukCargo> cargos,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var ids = cargos.Select(cargo => cargo.Id).ToArray();
        var existing = await db.Cargos
            .Where(cargo => ids.Contains(cargo.CargoId))
            .ToDictionaryAsync(cargo => cargo.CargoId, cancellationToken);

        foreach (var source in cargos)
        {
            if (!existing.TryGetValue(source.Id, out var cargo))
            {
                cargo = new Cargo { CargoId = source.Id, CreatedAt = now };
                db.Cargos.Add(cargo);
            }

            cargo.Code = Truncate(source.Code, 100);
            cargo.Name = Truncate(source.Name, 200) ?? source.Code ?? $"Cargo {source.Id}";
            cargo.Description = source.Description;
            cargo.Requirements = source.Requirements;
            cargo.RoleFamilyId = source.RoleFamily?.Id;
            cargo.RoleFamilyName = Truncate(source.RoleFamily?.Name, 100);
            cargo.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);

        var requestedAreaIds = cargos
            .SelectMany(cargo => cargo.AreaIds ?? [])
            .Distinct()
            .ToArray();
        var areaIds = await db.Areas
            .Where(area => requestedAreaIds.Contains(area.AreaId))
            .Select(area => area.AreaId)
            .ToListAsync(cancellationToken);
        var validAreas = areaIds.ToHashSet();

        var links = db.Set<Dictionary<string, object>>("CargoArea");
        var existingLinks = await links
            .Where(link => ids.Contains(EF.Property<int>(link, "CargoID")))
            .ToListAsync(cancellationToken);
        foreach (var link in existingLinks)
        {
            links.Remove(link);
        }

        var added = 0;
        var seen = new HashSet<(int CargoId, int AreaId)>();
        foreach (var cargo in cargos)
        {
            foreach (var areaId in cargo.AreaIds ?? [])
            {
                if (!validAreas.Contains(areaId) || !seen.Add((cargo.Id, areaId))) continue;

                links.Add(new Dictionary<string, object>
                {
                    ["CargoID"] = cargo.Id,
                    ["AreaID"] = areaId
                });
                added++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return added;
    }

    /// <summary>Departamento desde <c>custom_attributes</c> (campo "DPTO").</summary>
    private static string? ReadDepartment(BukEmployee employee) =>
        ReadCustomAttribute(employee.CustomAttributes, "DPTO")
        ?? ReadCustomAttribute(employee.CurrentJob?.CustomAttributes, "DPTO")
        ?? ReadCustomAttribute(employee.CustomAttributes, "Departamento")
        ?? ReadCustomAttribute(employee.CurrentJob?.CustomAttributes, "Departamento");

    /// <summary>
    /// Lee un atributo personalizado sin acoplarse a la forma exacta de Buk: soporta objeto
    /// (<c>{"DPTO":"..."}</c>) y arreglo de objetos (<c>[{"name":"DPTO","value":"..."}]</c>,
    /// aceptando <c>name</c>/<c>key</c>/<c>code</c>/<c>attribute</c> como clave).
    /// </summary>
    private static string? ReadCustomAttribute(JsonElement? attributes, string name)
    {
        if (attributes is not { } element) return null;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (string.Equals(property.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))
                    {
                        return ReadAttributeValue(property.Value);
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    var key = ReadString(item, "name")
                        ?? ReadString(item, "key")
                        ?? ReadString(item, "code")
                        ?? ReadString(item, "attribute");

                    if (!string.Equals(key?.Trim(), name, StringComparison.OrdinalIgnoreCase)) continue;

                    return item.TryGetProperty("value", out var value) ? ReadAttributeValue(value) : null;
                }
                break;
        }

        return null;
    }

    private static string? ReadAttributeValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.ToString(),
        JsonValueKind.Object when value.TryGetProperty("value", out var inner) => ReadAttributeValue(inner),
        _ => null
    };

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? Truncate(string? value, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static string? BuildFullName(BukEmployee employee)
    {
        var fullName = string.Join(' ', new[] { employee.FirstName, employee.Surname, employee.SecondSurname }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        return Truncate(fullName, 200);
    }

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParse(value, out var date) ? date : null;
}

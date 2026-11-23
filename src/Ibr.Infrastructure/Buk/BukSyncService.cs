using Ibr.Application.Buk;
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

    public async Task<BukSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default)
    {
        var logId = await StartLogAsync(connectionId, cancellationToken);

        try
        {
            var areas = await bukApiClient.GetAreasAsync(connectionId, cancellationToken);
            var cargos = await bukApiClient.GetCargosAsync(connectionId, cancellationToken);
            var employees = await bukApiClient.GetEmployeesAsync(connectionId, cancellationToken);

            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            // Antes esta pasada corría dentro de una única transacción. Mientras duraba, las filas de
            // Usuarios y Empleados quedaban bloqueadas y cualquier consulta simple del portal (por
            // ejemplo GetPortalsAsync) esperaba hasta el timeout. Los upserts son idempotentes: cada
            // fase confirma por su cuenta y una corrida interrumpida se repara en la siguiente.
            var now = clock.UtcStamp();
            await UpsertAreasAsync(db, areas, now, options.Value.ExcludedAreaMarker, cancellationToken);
            var cargoAreas = await UpsertCargosAsync(db, cargos, now, cancellationToken);

            var upsert = await UpsertEmployeesAsync(db, employees, options.Value.CompanyId, now, cancellationToken);

            var incomingIds = employees
                .Where(employee => employee.CurrentJob?.CompanyId == options.Value.CompanyId)
                .Select(employee => employee.Id)
                .ToHashSet();

            var reconciled = await ReconcileSupersededLinksAsync(
                db, employees, options.Value.CompanyId, upsert.ExistingIds, incomingIds,
                clock.PeruToday(), now, cancellationToken);

            var missing = await ApplyMissingAsync(
                db, incomingIds, options.Value.CompanyId,
                options.Value.MissingSyncsBeforeInactive, options.Value.MaxMissingRatio,
                clock.PeruToday(), now, cancellationToken);

            var newUsers = await CreateUsersAsync(db, employees, options.Value.CompanyId, now, cancellationToken);

            await BackfillEmployeeDetailsAsync(db, connectionId, now, cancellationToken);

            var alerts = upsert.Alerts.Concat(reconciled.Alerts).Concat(missing.Alerts).ToList();
            var status = missing.Skipped ? SyncBukStatus.Aborted : SyncBukStatus.Completed;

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
                BossUnresolved: upsert.BossUnresolved);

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
            await FailLogAsync(logId, exception, cancellationToken);
            throw;
        }
    }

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

    private async Task FailLogAsync(int logId, Exception exception, CancellationToken cancellationToken)
    {
        // El token puede venir cancelado: el cierre de la bitácora no debe perderse por eso.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _ = cancellationToken;

        await using var db = await dbContextFactory.CreateDbContextAsync(timeout.Token);
        var log = await db.SyncBukLogs.SingleOrDefaultAsync(item => item.SyncBukLogId == logId, timeout.Token);
        if (log is null) return;

        log.Status = SyncBukStatus.Failed;
        log.FinishedAt = clock.UtcStamp();
        log.Alerts = 1;
        log.Detail = $"La corrida falló: {exception.Message}";
        await db.SaveChangesAsync(timeout.Token);
    }

    private async Task BackfillEmployeeDetailsAsync(
        IbrDbContext db,
        int connectionId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var pending = await db.Employees
            .Where(employee => employee.FechaCese == null
                || employee.MotivoCese == null
                || employee.TipoContrato == null
                || employee.RegimenLaboral == null
                || employee.JornadaHorasSemana == null
                || employee.DiasLaboralesSemana == null
                || employee.DiasLaboralesDetalle == null
                || employee.DiasVacacionesAnuales == null
                || employee.VacacionesProgresivasDesde == null
                || employee.DocumentNumber == null)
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

                var fields = ApplyEmployeeDetails(employee, detail, now, logger);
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
        BukEmployee source,
        DateTime now,
        ILogger logger)
    {
        var job = source.CurrentJob;
        var days = job?.Days?.Where(day => !string.IsNullOrWhiteSpace(day)).ToList() ?? [];
        var daysCount = days.Count == 0 ? (int?)null : days.Count;
        var daysDetail = days.Count == 0 ? null : string.Concat(days.Select(MapDay));
        var regimen = Truncate(job?.EmploymentRegimen, 50);
        var vacationDays = VacationDays(regimen, employee.EmployeeId, logger);
        var values = new Dictionary<string, object?>
        {
            ["FechaCese"] = ParseDate(source.ActiveUntil),
            ["MotivoCese"] = Truncate(source.TerminationReason, 100),
            ["TipoContrato"] = Truncate(job?.ContractType, 100),
            ["RegimenLaboral"] = regimen,
            ["JornadaHorasSemana"] = job?.RegularHours is { } hours ? (int?)Math.Round(hours, MidpointRounding.AwayFromZero) : null,
            ["DiasLaboralesSemana"] = daysCount,
            ["DiasLaboralesDetalle"] = Truncate(daysDetail, 10),
            ["DiasVacacionesAnuales"] = vacationDays,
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

        SetIfChanged(employee, nameof(Employee.FechaCese), values["FechaCese"], fields);
        SetIfChanged(employee, nameof(Employee.MotivoCese), values["MotivoCese"], fields);
        SetIfChanged(employee, nameof(Employee.TipoContrato), values["TipoContrato"], fields);
        SetIfChanged(employee, nameof(Employee.RegimenLaboral), values["RegimenLaboral"], fields);
        SetIfChanged(employee, nameof(Employee.JornadaHorasSemana), values["JornadaHorasSemana"], fields);
        SetIfChanged(employee, nameof(Employee.DiasLaboralesSemana), values["DiasLaboralesSemana"], fields);
        SetIfChanged(employee, nameof(Employee.DiasLaboralesDetalle), values["DiasLaboralesDetalle"], fields);
        SetIfChanged(employee, nameof(Employee.DiasVacacionesAnuales), values["DiasVacacionesAnuales"], fields);
        SetIfChanged(employee, nameof(Employee.VacacionesProgresivasDesde), values["VacacionesProgresivasDesde"], fields);
        return fields;
    }

    private static decimal VacationDays(string? regimen, int employeeId, ILogger logger)
    {
        if (string.Equals(regimen, "general", StringComparison.OrdinalIgnoreCase)) return 30m;
        if (regimen?.Contains("mype", StringComparison.OrdinalIgnoreCase) == true) return 15m;

        logger.LogWarning("EmployeeID {EmployeeId}: régimen laboral '{Regimen}' no reconocido; se aplican 30 días de vacaciones.", employeeId, regimen ?? "NULL");
        return 30m;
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
            employee.Email = Truncate(source.Email, 150)
                ?? Truncate(source.PersonalEmail, 150)
                ?? string.Empty;

            // Reingreso: se archiva el periodo anterior y se adopta la nueva fecha de ingreso.
            var hireDate = ParseDate(source.ActiveSince);
            var wasInactive = employee.Status is not null && (employee.Status.Equals("inactivo", StringComparison.OrdinalIgnoreCase) || employee.Status.Equals("inactive", StringComparison.OrdinalIgnoreCase));
            var incomingActive = source.Status is not null && (source.Status.Equals("activo", StringComparison.OrdinalIgnoreCase) || source.Status.Equals("active", StringComparison.OrdinalIgnoreCase));

            if (!existing.ContainsKey(source.Id))
            {
                employee.HireDate = hireDate;
            }
            else if (wasInactive && incomingActive && hireDate is not null && employee.HireDate != hireDate)
            {
                db.EmployeePeriods.Add(new EmployeePeriod
                {
                    EmployeeId = employee.EmployeeId,
                    PreviousHireDate = employee.HireDate,
                    TerminationDate = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)
                });

                var previousHireDate = employee.HireDate;
                employee.HireDate = hireDate;
                alerts.Add(
                    $"EmployeeID {source.Id}: Reingreso detectado. HireDate actualizado de " +
                    $"{previousHireDate:yyyy-MM-dd} a {hireDate:yyyy-MM-dd}. Periodo anterior guardado.");
            }
            else if (employee.HireDate is null || hireDate is null || employee.HireDate == hireDate)
            {
                employee.HireDate = hireDate;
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
            local.FechaCese ??= today;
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
    /// Bajas tolerantes a fallos. Un vínculo ausente de <c>employees/active</c> acumula una
    /// <see cref="Employee.MissingSyncs"/> por corrida; solo se inactiva al llegar al umbral. Si la
    /// proporción de ausentes supera el circuit breaker, no se marca ninguna baja.
    /// </summary>
    private async Task<MissingOutcome> ApplyMissingAsync(
        IbrDbContext db,
        IReadOnlySet<int> incomingIds,
        int companyId,
        int threshold,
        double maxMissingRatio,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (incomingIds.Count == 0)
        {
            logger.LogWarning(
                "Buk devolvió 0 empleados activos; se omite el marcado de bajas para no desactivar la nómina local por un fallo de la API.");
            return new MissingOutcome(0, 0, false, ["Buk devolvió 0 empleados activos; no se marcaron bajas."]);
        }

        var locals = await db.Employees
            .Where(employee => employee.CompanyId == companyId && employee.Status == "activo")
            .ToListAsync(cancellationToken);
        var missing = locals
            .Where(employee => !incomingIds.Contains(employee.EmployeeId))
            .ToList();

        if (missing.Count == 0)
        {
            return new MissingOutcome(0, 0, false, []);
        }

        var ratio = locals.Count == 0 ? 0d : (double)missing.Count / locals.Count;
        if (ratio > maxMissingRatio)
        {
            var alert =
                $"Circuit breaker: {missing.Count} de {locals.Count} activos ({ratio:P0}) faltan en " +
                $"employees/active (tope {maxMissingRatio:P0}); no se marcaron bajas en esta corrida.";
            logger.LogError(alert);
            return new MissingOutcome(0, 0, true, [alert]);
        }

        var alerts = new List<string>();
        var pending = 0;
        var deactivated = 0;

        foreach (var employee in missing)
        {
            employee.MissingSyncs++;
            employee.LastSyncAt = now;

            if (employee.MissingSyncs >= Math.Max(1, threshold))
            {
                employee.Status = "inactivo";
                employee.FechaCese ??= today;
                deactivated++;
                alerts.Add(
                    $"EmployeeID {employee.EmployeeId}: inactivado tras {employee.MissingSyncs} corridas " +
                    "ausente de employees/active.");
            }
            else
            {
                pending++;
                alerts.Add(
                    $"EmployeeID {employee.EmployeeId}: ausente {employee.MissingSyncs}/{Math.Max(1, threshold)} " +
                    "corridas; sigue activo.");
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new MissingOutcome(pending, deactivated, false, alerts);
    }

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

    private sealed record MissingOutcome(int Pending, int Deactivated, bool Skipped, IReadOnlyList<string> Alerts);


    private async Task<int> CreateUsersAsync(
        IbrDbContext db,
        IReadOnlyList<BukEmployee> employees,
        int companyId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var candidates = employees
            .Where(employee => employee.CurrentJob?.CompanyId == companyId)
            .Select(employee => new
            {
                employee.Id,
                Email = Truncate(employee.Email, 150) ?? Truncate(employee.PersonalEmail, 150)
            })
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.Email))
            .ToList();
        if (candidates.Count == 0) return 0;

        var emails = candidates.Select(candidate => candidate.Email!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var existingUsers = await db.AppUsers
            .Where(user => emails.Contains(user.EmailCorporativo!))
            .Select(user => user.EmailCorporativo)
            .ToListAsync(cancellationToken);
        var knownEmails = existingUsers
            .Where(email => !string.IsNullOrWhiteSpace(email))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var created = 0;

        foreach (var candidate in candidates)
        {
            if (!knownEmails.Add(candidate.Email!)) continue;

            var user = new AppUser
            {
                EmployeeId = candidate.Id,
                EmailCorporativo = candidate.Email!,
                AuthenticationSource = AppUserAuthentication.EntraId,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.AppUsers.Add(user);

            // Una fila inválida (p. ej. carrera con otra corrida que dejó el mismo correo) no debe
            // tumbar el sync completo: se descarta esa fila, se deja constancia y se sigue.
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
                    "Usuario no creado para EmployeeID {EmployeeId}: el correo {Email} no pudo guardarse " +
                    "(probable choque con UX_Usuarios_EmailCorporativo). Se continúa con el resto del sync.",
                    candidate.Id, MaskEmail(candidate.Email!));
            }
        }

        return created;
    }

    /// <summary>Deja el correo legible en el log sin exponer el buzón completo.</summary>
    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0) return "***";
        var local = email[..at];
        var visible = Math.Min(2, local.Length);
        return $"{local[..visible]}***{email[at..]}";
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

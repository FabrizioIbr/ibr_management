using System.Data;
using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Libro de movimientos de vacaciones. No lee <c>Vacaciones_LedgerFinal</c> ni
/// <c>Vacaciones_ApiBuk</c>: el saldo se calcula sumando los asientos vigentes.
/// Traspasos y vencimientos se escriben como par de filas con la misma referencia; toda
/// escritura pasa por <see cref="IImpersonationWriteGuard"/>.
/// </summary>
public sealed class VacationMovementService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock) : IVacationMovementService
{
    private const string OpeningNetComponent = VacationOpeningComponent.Neto;
    private const string OpeningRightsComponent = VacationOpeningComponent.Derechos;
    private const string OpeningTruncasComponent = VacationOpeningComponent.Truncas;
    private const string OpeningGoceComponent = VacationOpeningComponent.Goce;
    private const string OpeningGoceMacroComponent = VacationOpeningComponent.GoceMacro;
    private const string OpeningGoceSolicitudComponent = VacationOpeningComponent.GoceSolicitud;
    private const string OpeningCompensationComponent = VacationOpeningComponent.Compensaciones;
    private const string OpeningSuspenseComponent = VacationOpeningComponent.Suspense;

    public async Task<VacationMovementBalanceDto> GetBalanceAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => new { movement.Period, movement.Bag, movement.Days })
            .ToListAsync(cancellationToken);

        var lines = rows
            .GroupBy(row => new { row.Period, row.Bag })
            .Select(group => new VacationMovementBalanceLineDto(
                group.Key.Period,
                group.Key.Bag,
                group.Sum(row => row.Days)))
            .OrderBy(line => line.Period)
            .ThenBy(line => line.Bag)
            .ToList();

        return new VacationMovementBalanceDto(employeeId, lines.Sum(line => line.Days), lines);
    }

    public async Task<VacationMovementDto> RegistrarDevengoAsync(
        VacationAccrualInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        EnsureBag(input.Bag);
        if (input.Days <= 0) throw new InvalidOperationException("El devengo debe ser mayor que cero.");
        EnsureV2Identity("devengo", input.PostingKey, input.VinculoLaboralId, input.Period, input.EarningPeriodId);

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = string.Equals(input.Bag, VacationMovementBag.Truncas, StringComparison.Ordinal)
                ? VacationMovementType.Truncas
                : VacationMovementType.Devengo,
            Bag = input.Bag,
            Period = input.Period,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = input.ReferenceType,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        ApplyTrace(movement, input.VinculoLaboralId, input.EarningPeriodId, input.PostingKey,
            input.SourceSystem, input.SourceRecordKey, input.SourceHash, input.OpeningRunId);

        var existing = await FindByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsureSinglePostingMatches(existing, movement, "devengo");
            return existing;
        }

        return await SaveSingleAsync(movement, cancellationToken);
    }

    public async Task<VacationMovementDto> RegistrarTruncaAjusteAsync(
        VacationTruncaInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        if (input.Days == 0m)
            throw new InvalidOperationException("El ajuste de truncas no puede ser cero.");
        if (string.IsNullOrWhiteSpace(input.Period))
            throw new InvalidOperationException("El ajuste de truncas exige un perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo.");
        EnsureV2Identity("truncas", input.PostingKey, input.VinculoLaboralId, input.Period, input.EarningPeriodId);

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Truncas,
            Bag = VacationMovementBag.Truncas,
            Period = input.Period,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = VacationMovementReference.Manual,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        ApplyTrace(movement, input.VinculoLaboralId, input.EarningPeriodId, input.PostingKey,
            input.SourceSystem, input.SourceRecordKey, sourceHash: null, openingRunId: null);

        var existing = await FindByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsureSinglePostingMatches(existing, movement, "truncas");
            return existing;
        }

        return await SaveSingleAsync(movement, cancellationToken);
    }

    public async Task<VacationMovementDto> RegistrarGoceAsync(
        VacationGoceInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        if (input.Days <= 0) throw new InvalidOperationException("El goce debe ser mayor que cero.");
        if (input.Bag is not null) EnsureBag(input.Bag);
        EnsureV2Identity("goce", input.PostingKey, input.VinculoLaboralId, input.Period, input.EarningPeriodId);

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = input.Bag,
            Period = input.Period,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = input.VacationId,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        ApplyTrace(movement, input.VinculoLaboralId, input.EarningPeriodId, input.PostingKey,
            input.SourceSystem, input.SourceRecordKey, input.SourceHash, openingRunId: null);

        var existing = await FindByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsureSinglePostingMatches(existing, movement, "goce");
            return existing;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                await EnsureConsumptionAsync(db, input.EmployeeId, input.VinculoLaboralId, input.Period,
                    input.Bag, input.Days, cancellationToken,
                    excludeReservationForVacationId: input.VacationId);

                var request = await db.VacationRequests
                    .AsNoTracking()
                    .FirstOrDefaultAsync(item => item.VacationId == input.VacationId, cancellationToken);
                if (request is null)
                    throw new InvalidOperationException($"La solicitud {input.VacationId} no existe.");
                if (request.EmployeeId != input.EmployeeId)
                    throw new InvalidOperationException("La solicitud no pertenece al empleado indicado.");

                if (await HasActiveGoceAsync(db, input.EmployeeId, input.VacationId, cancellationToken))
                    throw new InvalidOperationException(
                        $"La solicitud {input.VacationId} ya tiene un Goce vigente: solo se permite uno.");

                db.VacationMovements.Add(movement);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(movement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementDto> RegistrarGoceAsignadoAsync(
        VacationAssignedGoceInput input,
        CancellationToken cancellationToken = default,
        bool requireProjection = false)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        if (input.Days <= 0m) throw new InvalidOperationException("El goce debe ser mayor que cero.");
        if (input.Allocations.Count == 0) throw new InvalidOperationException("El goce no tiene asignaciones.");
        EnsureV2Identity("goce asignado", input.PostingKey, input.VinculoLaboralId, input.EarningPeriodId);

        var grouped = input.Allocations
            .GroupBy(allocation => (allocation.Bag, allocation.Period))
            .Select(group => new VacationAssignedGoceAllocation(
                group.Key.Bag,
                group.Key.Period,
                group.Sum(item => item.Days)))
            .ToList();

        var total = grouped.Sum(allocation => allocation.Days);
        if (Math.Abs(total - input.Days) > 0.00005m)
            throw new InvalidOperationException(
                $"Las asignaciones suman {total:0.##} y el goce {input.Days:0.##}.");

        foreach (var allocation in grouped)
        {
            ValidateMagnitude(allocation.Days, "goce asignado");
            EnsureBag(allocation.Bag);
        }

        var now = clock.UtcStamp();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        // La identidad contable del goce la fijan los derechos consumidos (asignaciones), no el
        // perÃƒÆ’Ã‚Â­odo laboral de la solicitud.
        var earningByPeriod = await ResolveLedgerEarningPeriodsAsync(
            db, input.EmployeeId, grouped.Select(item => item.Period), cancellationToken);
        var movementEarningPeriodId = ResolveMovementEarningPeriod(grouped, earningByPeriod);

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = grouped.Count == 1 ? grouped[0].Bag : null,
            Period = grouped.Count == 1 ? grouped[0].Period : null,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = input.VacationId,
            State = VacationMovementState.Vigente,
            CreatedBy = "BukLedger",
            CreatedAt = now,
        };
        ApplyTrace(movement, input.VinculoLaboralId, movementEarningPeriodId, input.PostingKey,
            VacationMovementSource.Buk, $"BukRequest:{input.VacationId}", null, null);

        var existing = await FindByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsureSinglePostingMatches(existing, movement, "goce asignado");
            return existing;
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                if (await HasActiveGoceAsync(db, input.EmployeeId, input.VacationId, cancellationToken))
                    throw new InvalidOperationException($"La solicitud {input.VacationId} ya tiene un Goce vigente.");

                await EnsureConsumptionBatchAsync(
                    db,
                    input.EmployeeId,
                    input.VinculoLaboralId,
                    grouped.Select(item => ((string?)item.Period, (string?)item.Bag, item.Days)).ToList(),
                    cancellationToken,
                    excludeReservationForVacationId: input.VacationId);

                db.VacationMovements.Add(movement);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var allocation in grouped)
                {
                    db.VacationRequestAssignments.Add(new VacationRequestAssignment
                    {
                        VacationId = input.VacationId,
                        MovementId = movement.Id,
                        Bag = allocation.Bag,
                        Period = allocation.Period,
                        Days = allocation.Days,
                        VinculoLaboralId = input.VinculoLaboralId,
                        EarningPeriodId = EarningForPeriod(earningByPeriod, allocation.Period, allocation.Period),
                        CreatedAt = now,
                    });
                }

                await db.SaveChangesAsync(cancellationToken);
                if (requireProjection)
                    await VacationOfficialLedgerProjection.SynchronizeAsync(
                        db, [input.EmployeeId], clock.PeruToday(), clock, cancellationToken,
                        throwOnBlocked: true);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(movement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementDto> ReemplazarGoceAsignadoAsync(
        VacationReplaceGoceInput input,
        CancellationToken cancellationToken = default,
        bool requireProjection = false)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.Replacement.EmployeeId, cancellationToken);
        var replacement = input.Replacement;
        if (replacement.Days <= 0m) throw new InvalidOperationException("El goce debe ser mayor que cero.");
        if (replacement.Allocations.Count == 0) throw new InvalidOperationException("El goce no tiene asignaciones.");
        EnsureV2Identity("reemplazo de goce", replacement.PostingKey, replacement.VinculoLaboralId, replacement.EarningPeriodId);
        if (string.IsNullOrWhiteSpace(input.ReversalPostingKey))
            throw new InvalidOperationException("El reemplazo exige PostingKey de reverso.");

        var grouped = replacement.Allocations
            .GroupBy(allocation => (allocation.Bag, allocation.Period))
            .Select(group => new VacationAssignedGoceAllocation(
                group.Key.Bag,
                group.Key.Period,
                group.Sum(item => item.Days)))
            .ToList();

        var total = grouped.Sum(allocation => allocation.Days);
        if (Math.Abs(total - replacement.Days) > 0.00005m)
            throw new InvalidOperationException(
                $"Las asignaciones suman {total:0.##} y el goce {replacement.Days:0.##}.");

        foreach (var allocation in grouped)
        {
            ValidateMagnitude(allocation.Days, "reemplazo de goce");
            EnsureBag(allocation.Bag);
        }

        var now = clock.UtcStamp();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var earningByPeriod = await ResolveLedgerEarningPeriodsAsync(
            db, replacement.EmployeeId, grouped.Select(item => item.Period), cancellationToken);
        var movementEarningPeriodId = ResolveMovementEarningPeriod(grouped, earningByPeriod);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var original = await db.VacationMovements
                    .FirstOrDefaultAsync(movement => movement.Id == input.OriginalMovementId, cancellationToken)
                    ?? throw new InvalidOperationException($"El movimiento {input.OriginalMovementId} no existe.");

                if (original.State != VacationMovementState.Vigente)
                    throw new InvalidOperationException("El goce original no estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ vigente.");
                if (original.ReversalOfMovementId is not null)
                    throw new InvalidOperationException("No se reemplaza una contrapartida.");

                var alreadyReversed = await db.VacationMovements
                    .AnyAsync(movement => movement.ReversalOfMovementId == original.Id
                                          && movement.State == VacationMovementState.Vigente,
                        cancellationToken);
                if (alreadyReversed)
                    throw new InvalidOperationException("El goce original ya tiene una contrapartida vigente.");

                await EnsureConsumptionBatchAsync(
                    db,
                    replacement.EmployeeId,
                    replacement.VinculoLaboralId,
                    grouped.Select(item => ((string?)item.Period, (string?)item.Bag, item.Days)).ToList(),
                    cancellationToken,
                    excludeMovementId: original.Id,
                    excludeReservationForVacationId: replacement.VacationId);

                var reversal = new VacationMovement
                {
                    EmployeeId = original.EmployeeId,
                    Type = original.Type,
                    Bag = original.Bag,
                    Period = original.Period,
                    Date = input.Date,
                    Days = -original.Days,
                    ReferenceType = original.ReferenceType,
                    ReferenceId = original.ReferenceId,
                    Reason = input.Reason,
                    State = VacationMovementState.Vigente,
                    CreatedBy = input.Actor,
                    CreatedAt = now,
                    VinculoLaboralId = original.VinculoLaboralId,
                    EarningPeriodId = original.EarningPeriodId,
                    PostingKey = input.ReversalPostingKey,
                    ReversalOfMovementId = original.Id,
                    SourceSystem = original.SourceSystem ?? VacationMovementSource.Buk,
                    SourceRecordKey = original.SourceRecordKey,
                    SourceHash = original.SourceHash,
                    OpeningRunId = original.OpeningRunId,
                };
                db.VacationMovements.Add(reversal);

                var movement = new VacationMovement
                {
                    EmployeeId = replacement.EmployeeId,
                    Type = VacationMovementType.Goce,
                    Bag = grouped.Count == 1 ? grouped[0].Bag : null,
                    Period = grouped.Count == 1 ? grouped[0].Period : null,
                    Date = replacement.Date,
                    Days = -replacement.Days,
                    ReferenceType = VacationMovementReference.Solicitud,
                    ReferenceId = replacement.VacationId,
                    State = VacationMovementState.Vigente,
                    CreatedBy = "BukLedger",
                    CreatedAt = now,
                    PreviousMovementId = original.Id,
                };
                ApplyTrace(movement, replacement.VinculoLaboralId, movementEarningPeriodId,
                    replacement.PostingKey, VacationMovementSource.Buk,
                    $"BukRequest:{replacement.VacationId}", null, null);

                db.VacationMovements.Add(movement);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var allocation in grouped)
                {
                    db.VacationRequestAssignments.Add(new VacationRequestAssignment
                    {
                        VacationId = replacement.VacationId,
                        MovementId = movement.Id,
                        Bag = allocation.Bag,
                        Period = allocation.Period,
                        Days = allocation.Days,
                        VinculoLaboralId = replacement.VinculoLaboralId,
                        EarningPeriodId = EarningForPeriod(
                            earningByPeriod, allocation.Period, allocation.Period),
                        CreatedAt = now,
                    });
                }

                await db.SaveChangesAsync(cancellationToken);
                if (requireProjection)
                    await VacationOfficialLedgerProjection.SynchronizeAsync(
                        db, [replacement.EmployeeId], clock.PeruToday(), clock, cancellationToken,
                        throwOnBlocked: true);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(movement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    /// <summary>
    /// Variante que participa de una transacciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n externa: el llamador es dueÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â±o del commit/rollback.
    /// No abre transacciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n, estrategia ni valida certificaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n (la regularizaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n ya reevaluÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³ la
    /// confianza y relajÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³ la revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n). Reutiliza la misma lÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³gica y tablas que el reemplazo normal.
    /// </summary>
    internal async Task<VacationMovementDto> ReemplazarGoceAsignadoInTransactionAsync(
        IbrDbContext db,
        VacationReplaceGoceInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        var replacement = input.Replacement;
        if (replacement.Days <= 0m) throw new InvalidOperationException("El goce debe ser mayor que cero.");
        if (replacement.Allocations.Count == 0) throw new InvalidOperationException("El goce no tiene asignaciones.");
        EnsureV2Identity("reemplazo de goce", replacement.PostingKey, replacement.VinculoLaboralId, replacement.EarningPeriodId);
        if (string.IsNullOrWhiteSpace(input.ReversalPostingKey))
            throw new InvalidOperationException("El reemplazo exige PostingKey de reverso.");

        var grouped = replacement.Allocations
            .GroupBy(allocation => (allocation.Bag, allocation.Period))
            .Select(group => new VacationAssignedGoceAllocation(
                group.Key.Bag, group.Key.Period, group.Sum(item => item.Days)))
            .ToList();
        var total = grouped.Sum(allocation => allocation.Days);
        if (Math.Abs(total - replacement.Days) > 0.00005m)
            throw new InvalidOperationException($"Las asignaciones suman {total:0.##} y el goce {replacement.Days:0.##}.");
        foreach (var allocation in grouped)
        {
            ValidateMagnitude(allocation.Days, "reemplazo de goce");
            EnsureBag(allocation.Bag);
        }

        var now = clock.UtcStamp();
        var original = await db.VacationMovements
            .FirstOrDefaultAsync(movement => movement.Id == input.OriginalMovementId, cancellationToken)
            ?? throw new InvalidOperationException($"El movimiento {input.OriginalMovementId} no existe.");
        if (original.State != VacationMovementState.Vigente)
            throw new InvalidOperationException("El goce original no estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ vigente.");
        if (original.ReversalOfMovementId is not null)
            throw new InvalidOperationException("No se reemplaza una contrapartida.");
        var alreadyReversed = await db.VacationMovements.AnyAsync(
            movement => movement.ReversalOfMovementId == original.Id && movement.State == VacationMovementState.Vigente,
            cancellationToken);
        if (alreadyReversed)
            throw new InvalidOperationException("El goce original ya tiene una contrapartida vigente.");

        await EnsureConsumptionBatchAsync(
            db,
            replacement.EmployeeId,
            replacement.VinculoLaboralId,
            grouped.Select(item => ((string?)item.Period, (string?)item.Bag, item.Days)).ToList(),
            cancellationToken,
            excludeMovementId: original.Id,
            excludeReservationForVacationId: replacement.VacationId);

        var reversal = new VacationMovement
        {
            EmployeeId = original.EmployeeId,
            Type = original.Type,
            Bag = original.Bag,
            Period = original.Period,
            Date = input.Date,
            Days = -original.Days,
            ReferenceType = original.ReferenceType,
            ReferenceId = original.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = "BukLedger",
            CreatedAt = now,
            VinculoLaboralId = original.VinculoLaboralId,
            EarningPeriodId = original.EarningPeriodId,
            PostingKey = input.ReversalPostingKey,
            ReversalOfMovementId = original.Id,
            SourceSystem = original.SourceSystem ?? VacationMovementSource.Buk,
            SourceRecordKey = original.SourceRecordKey,
            SourceHash = original.SourceHash,
            OpeningRunId = original.OpeningRunId,
        };
        db.VacationMovements.Add(reversal);

        var earningByPeriod = await ResolveLedgerEarningPeriodsAsync(
            db, replacement.EmployeeId, grouped.Select(item => item.Period), cancellationToken);
        var movementEarningPeriodId = ResolveMovementEarningPeriod(grouped, earningByPeriod);

        var movement = new VacationMovement
        {
            EmployeeId = replacement.EmployeeId,
            Type = VacationMovementType.Goce,
            Bag = grouped.Count == 1 ? grouped[0].Bag : null,
            Period = grouped.Count == 1 ? grouped[0].Period : null,
            Date = replacement.Date,
            Days = -replacement.Days,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = replacement.VacationId,
            State = VacationMovementState.Vigente,
            CreatedBy = "BukLedger",
            CreatedAt = now,
            PreviousMovementId = original.Id,
        };
        ApplyTrace(movement, replacement.VinculoLaboralId, movementEarningPeriodId,
            replacement.PostingKey, VacationMovementSource.Buk,
            $"BukRequest:{replacement.VacationId}", null, null);

        db.VacationMovements.Add(movement);
        await db.SaveChangesAsync(cancellationToken);

        foreach (var allocation in grouped)
        {
            db.VacationRequestAssignments.Add(new VacationRequestAssignment
            {
                VacationId = replacement.VacationId,
                MovementId = movement.Id,
                Bag = allocation.Bag,
                Period = allocation.Period,
                Days = allocation.Days,
                VinculoLaboralId = replacement.VinculoLaboralId,
                EarningPeriodId = EarningForPeriod(earningByPeriod, allocation.Period, allocation.Period),
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    public async Task<VacationMovementPairDto> RegistrarTraspasoAsync(
        VacationTransferInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        ValidateMagnitude(input.Days, "traspaso");
        EnsureBag(input.OriginBag);
        EnsureBag(input.DestinationBag);
        if (string.Equals(input.OriginBag, input.DestinationBag, StringComparison.Ordinal)
            && string.Equals(input.OriginPeriod, input.DestinationPeriod, StringComparison.Ordinal))
            throw new InvalidOperationException("El traspaso debe cambiar de bolsa o de periodo.");
        if (string.IsNullOrWhiteSpace(input.ReferenceType))
            throw new InvalidOperationException("El traspaso exige una referencia.");
        EnsureV2Identity("traspaso", input.PostingKey, input.VinculoLaboralId, input.OriginPeriod, input.EarningPeriodId);
        if (IsV2Identity(input.PostingKey, input.VinculoLaboralId, input.EarningPeriodId)
            && string.IsNullOrWhiteSpace(input.DestinationPeriod))
            throw new InvalidOperationException("El traspaso V2 exige perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo de destino.");

        var origin = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Traspaso,
            Bag = input.OriginBag,
            Period = input.OriginPeriod,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = input.ReferenceType,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        var destination = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Traspaso,
            Bag = input.DestinationBag,
            Period = input.DestinationPeriod,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = input.ReferenceType,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = origin.CreatedAt,
        };

        ApplyTrace(origin, input.VinculoLaboralId, input.EarningPeriodId,
            string.IsNullOrWhiteSpace(input.PostingKey) ? null : $"{input.PostingKey}:out",
            input.SourceSystem, null, null, input.OpeningRunId);
        ApplyTrace(destination, input.VinculoLaboralId, input.EarningPeriodId,
            string.IsNullOrWhiteSpace(input.PostingKey) ? null : $"{input.PostingKey}:in",
            input.SourceSystem, null, null, input.OpeningRunId);

        var existing = await FindPairByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsurePairPostingMatches(existing, origin, destination, "traspaso");
            return existing;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                await EnsureConsumptionAsync(db, input.EmployeeId, input.VinculoLaboralId,
                    input.OriginPeriod, input.OriginBag, input.Days, cancellationToken);

                db.VacationMovements.AddRange(origin, destination);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new VacationMovementPairDto(ToDto(origin), ToDto(destination));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementPairDto> RegistrarVencimientoAsync(
        VacationExpirationInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        ValidateMagnitude(input.Days, "vencimiento");
        if (!string.Equals(input.OriginPeriod, input.DestinationPeriod, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "El vencimiento mueve dÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­as del mismo periodo: Legales -> Legales_Vencidas.");
        EnsureV2Identity("vencimiento", input.PostingKey, input.VinculoLaboralId, input.OriginPeriod, input.EarningPeriodId);

        var origin = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Vencimiento,
            Bag = VacationMovementBag.Legales,
            Period = input.OriginPeriod,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = VacationMovementReference.Vencimiento,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        var destination = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Vencimiento,
            Bag = VacationMovementBag.LegalesVencidas,
            Period = input.DestinationPeriod,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = VacationMovementReference.Vencimiento,
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = origin.CreatedAt,
        };

        ApplyTrace(origin, input.VinculoLaboralId, input.EarningPeriodId,
            string.IsNullOrWhiteSpace(input.PostingKey) ? null : $"{input.PostingKey}:out",
            input.SourceSystem, null, null, input.OpeningRunId);
        ApplyTrace(destination, input.VinculoLaboralId, input.EarningPeriodId,
            string.IsNullOrWhiteSpace(input.PostingKey) ? null : $"{input.PostingKey}:in",
            input.SourceSystem, null, null, input.OpeningRunId);

        var existing = await FindPairByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsurePairPostingMatches(existing, origin, destination, "vencimiento");
            return existing;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                await EnsureConsumptionAsync(db, input.EmployeeId, input.VinculoLaboralId,
                    input.OriginPeriod, VacationMovementBag.Legales, input.Days, cancellationToken);

                db.VacationMovements.AddRange(origin, destination);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new VacationMovementPairDto(ToDto(origin), ToDto(destination));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementDto> RegistrarCompensacionAsync(
        VacationCompensationInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        ValidateMagnitude(input.Days, "compensaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n");
        if (input.Bag != VacationMovementBag.Legales)
            throw new InvalidOperationException(
                "La compensación solo se admite en la bolsa Legales.");
        EnsureV2Identity("compensaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n", input.PostingKey, input.VinculoLaboralId, input.Period, input.EarningPeriodId);

        string referenceType;
        int? referenceId;

        if (input.AcuerdoCompraId is { } acuerdoId)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var agreement = await db.AcuerdosCompra
                .AsNoTracking()
                .FirstOrDefaultAsync(acuerdo => acuerdo.Id == acuerdoId && acuerdo.EmployeeId == input.EmployeeId,
                    cancellationToken);
            if (agreement is null)
                throw new InvalidOperationException(
                    $"El acuerdo de compra {acuerdoId} no existe para el empleado {input.EmployeeId}.");
            if (agreement.EsHistorico)
                throw new InvalidOperationException(
                    "Un acuerdo de compra histÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³rico ya estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ reconocido en el Ledger; no admite una nueva compensaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n.");

            referenceType = "Compra";
            referenceId = acuerdoId;
        }
        else
        {
            referenceType = input.VacationId is null
                ? VacationMovementReference.Manual
                : VacationMovementReference.Solicitud;
            referenceId = input.VacationId;
        }

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Compensacion,
            Bag = input.Bag,
            Period = input.Period,
            Date = input.Date,
            Days = -input.Days,
            ReferenceType = referenceType,
            ReferenceId = referenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        ApplyTrace(movement, input.VinculoLaboralId, input.EarningPeriodId, input.PostingKey,
            input.SourceSystem, input.SourceRecordKey, input.SourceHash, input.OpeningRunId);

        var existing = await FindByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsureSinglePostingMatches(existing, movement, "compensaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n");
            return existing;
        }

        await using var dbWrite = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await dbWrite.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbWrite.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                await EnsureConsumptionAsync(dbWrite, input.EmployeeId, input.VinculoLaboralId, input.Period,
                    input.Bag, input.Days, cancellationToken);

                dbWrite.VacationMovements.Add(movement);
                await dbWrite.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(movement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementDto> RegistrarAjusteGanadasAsync(
        VacationGanadasAdjustmentInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (input.Days == 0m)
            throw new InvalidOperationException("El ajuste de ganadas no puede ser cero.");
        EnsureV2Identity("ajuste", input.PostingKey, input.VinculoLaboralId, input.Period, input.EarningPeriodId);

        var movement = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = input.Days > 0m ? VacationMovementType.Devengo : VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = input.Period,
            Date = input.Date,
            Days = input.Days,
            ReferenceType = VacationMovementReference.Manual,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.CreatedBy,
            CreatedAt = clock.UtcStamp(),
        };
        ApplyTrace(movement, input.VinculoLaboralId, input.EarningPeriodId, input.PostingKey,
            input.SourceSystem, null, null, input.OpeningRunId);

        var existing = await FindByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsureSinglePostingMatches(existing, movement, "ajuste");
            return existing;
        }

        return await SaveSingleAsync(movement, cancellationToken);
    }

    public async Task<VacationMovementDto> AnularAsync(
        int movementId,
        VacationVoidInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("La anulaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.AnuladoPor))
            throw new InvalidOperationException("La anulaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n exige el autor.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var movement = await db.VacationMovements
            .FirstOrDefaultAsync(item => item.Id == movementId, cancellationToken);
        if (movement is null)
            throw new InvalidOperationException($"El movimiento {movementId} no existe.");
        if (movement.State == VacationMovementState.Anulado)
            throw new InvalidOperationException($"El movimiento {movementId} ya estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ anulado.");

        movement.State = VacationMovementState.Anulado;
        movement.VoidedBy = input.AnuladoPor;
        movement.VoidedAt = clock.UtcStamp();
        movement.VoidReason = input.Motivo;

        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    public async Task<VacationMovementDto> ReasignarGoceAsync(
        int vacationId,
        VacationReassignmentInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("La reasignaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.ReasignadoPor))
            throw new InvalidOperationException("La reasignaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n exige el autor.");
        if (input.Asignaciones.Count == 0)
            throw new InvalidOperationException("La reasignaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n exige al menos una bolsa de destino.");
        foreach (var allocation in input.Asignaciones)
        {
            ValidateMagnitude(allocation.Days, "reasignaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n");
            EnsureBag(allocation.Bag);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var request = await db.VacationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.VacationId == vacationId, cancellationToken)
            ?? throw new InvalidOperationException($"La solicitud {vacationId} no existe.");

        var total = input.Asignaciones.Sum(allocation => allocation.Days);
        var allocationKey = string.Join(";", input.Asignaciones
            .OrderBy(allocation => allocation.Bag, StringComparer.OrdinalIgnoreCase)
            .ThenBy(allocation => allocation.Period, StringComparer.OrdinalIgnoreCase)
            .Select(allocation =>
                $"{allocation.Bag.Trim().ToUpperInvariant()}:{(allocation.Period ?? string.Empty).Trim().ToUpperInvariant()}:{allocation.Days:0.####}"));
        var operationHash = CesesClaves.Sha256(vacationId, request.EmployeeId, total, allocationKey);
        var sourceSystem = string.IsNullOrWhiteSpace(input.SourceSystem)
            ? VacationMovementSource.Ibr
            : input.SourceSystem.Trim();

        var previous = await db.VacationMovements
            .Where(movement => movement.EmployeeId == request.EmployeeId
                               && movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId == vacationId
                               && movement.State == VacationMovementState.Vigente)
            .OrderByDescending(movement => movement.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (previous is null)
            throw new InvalidOperationException($"La solicitud {vacationId} no tiene un Goce vigente.");

        if (previous.PreviousMovementId is not null
            && string.Equals(previous.SourceSystem, sourceSystem, StringComparison.OrdinalIgnoreCase)
            && string.Equals(previous.SourceHash, operationHash, StringComparison.Ordinal)
            && previous.Days == -total
            && (string.IsNullOrWhiteSpace(input.PostingKey)
                || string.Equals(previous.PostingKey, input.PostingKey.Trim(), StringComparison.Ordinal)))
            return ToDto(previous);

        var postingKey = string.IsNullOrWhiteSpace(input.PostingKey)
            ? $"ReasignacionGoce:{vacationId}:{previous.Id}:{operationHash}"
            : input.PostingKey.Trim();
        var sourceRecordKey = string.IsNullOrWhiteSpace(input.SourceRecordKey)
            ? $"ReasignacionGoce:{vacationId}:{previous.Id}:{operationHash}"
            : input.SourceRecordKey.Trim();

        var existingReplacement = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.PostingKey == postingKey
                               && movement.State == VacationMovementState.Vigente)
            .OrderByDescending(movement => movement.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (existingReplacement is not null)
        {
            var hasActiveReversal = await db.VacationMovements.AnyAsync(reversal =>
                reversal.ReversalOfMovementId == existingReplacement.Id
                && reversal.State == VacationMovementState.Vigente, cancellationToken);
            if (existingReplacement.EmployeeId != request.EmployeeId
                || existingReplacement.ReferenceType != VacationMovementReference.Solicitud
                || existingReplacement.ReferenceId != vacationId
                || existingReplacement.Days != -total
                || hasActiveReversal)
                throw new InvalidOperationException(
                    $"La PostingKey '{postingKey}' ya existe con contenido o estado incompatible.");
            return ToDto(existingReplacement);
        }

        var available = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == request.EmployeeId
                               && movement.State == VacationMovementState.Vigente
                               && movement.Id != previous.Id)
            .Select(movement => new { movement.Bag, movement.Period, movement.Days })
            .ToListAsync(cancellationToken);

        foreach (var allocation in input.Asignaciones)
        {
            if (string.Equals(allocation.Bag, VacationMovementBag.Adelantada, StringComparison.Ordinal))
                continue;

            var saldo = available
                .Where(movement => movement.Bag == allocation.Bag
                                   && (allocation.Period is null || movement.Period == allocation.Period))
                .Sum(movement => movement.Days);
            if (saldo < allocation.Days)
                throw new InvalidOperationException(
                    $"Saldo insuficiente en {allocation.Bag}/{allocation.Period ?? "todos"}: " +
                    $"disponible {saldo:0.##}, solicitado {allocation.Days:0.##}.");
        }

        var now = clock.UtcStamp();
        var vinculo = await ResolveCurrentVinculoAsync(db, request.EmployeeId, cancellationToken);
        var earningByPeriod = await ResolveLedgerEarningPeriodsAsync(
            db, request.EmployeeId, input.Asignaciones.Select(item => item.Period), cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                previous.State = VacationMovementState.Anulado;
                previous.VoidedBy = input.ReasignadoPor;
                previous.VoidedAt = now;
                previous.VoidReason = input.Motivo;
                await db.SaveChangesAsync(cancellationToken);

                var replacement = new VacationMovement
                {
                    EmployeeId = request.EmployeeId,
                    Type = VacationMovementType.Goce,
                    Bag = input.Asignaciones.Count == 1 ? input.Asignaciones[0].Bag : null,
                    Period = input.Asignaciones.Count == 1 ? input.Asignaciones[0].Period : null,
                    Date = input.Date,
                    Days = -total,
                    ReferenceType = VacationMovementReference.Solicitud,
                    ReferenceId = vacationId,
                    Reason = input.Motivo,
                    State = VacationMovementState.Vigente,
                    CreatedBy = input.ReasignadoPor,
                    CreatedAt = now,
                    PreviousMovementId = previous.Id,
                    VinculoLaboralId = vinculo,
                    EarningPeriodId = input.Asignaciones.Count == 1
                        ? EarningForPeriod(earningByPeriod, input.Asignaciones[0].Period, input.Asignaciones[0].Period)
                        : null,
                    PostingKey = postingKey,
                    SourceSystem = sourceSystem,
                    SourceRecordKey = sourceRecordKey,
                    SourceHash = operationHash,
                };
                db.VacationMovements.Add(replacement);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var allocation in input.Asignaciones)
                {
                    db.VacationRequestAssignments.Add(new VacationRequestAssignment
                    {
                        VacationId = vacationId,
                        MovementId = replacement.Id,
                        Bag = allocation.Bag,
                        Period = allocation.Period,
                        Days = allocation.Days,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = EarningForPeriod(earningByPeriod, allocation.Period, allocation.Period),
                        CreatedAt = now,
                    });
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(replacement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementDto> MarcarAcumuladaAsync(
        int movementId,
        VacationAccumulatedInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("Marcar acumulada exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("Marcar acumulada exige el autor.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var movement = await db.VacationMovements
            .FirstOrDefaultAsync(item => item.Id == movementId, cancellationToken)
            ?? throw new InvalidOperationException($"El movimiento {movementId} no existe.");

        if (movement.Type != VacationMovementType.Vencimiento
            || movement.Bag != VacationMovementBag.LegalesVencidas)
            throw new InvalidOperationException(
                "Solo una fila de vencimiento en Legales_Vencidas puede marcarse como acumulada.");

        if (movement.EsAcumulada == input.EsAcumulada)
            return ToDto(movement);

        movement.EsAcumulada = input.EsAcumulada;

        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    public async Task<VacationMovementDto> AceptarSugerenciaAsync(
        VacationSuggestionAcceptInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("Aceptar la sugerencia exige autor.");
        if (input.Allocations.Count == 0)
            throw new InvalidOperationException("La sugerencia no tiene asignaciones.");

        foreach (var allocation in input.Allocations)
        {
            ValidateMagnitude(allocation.Days, "sugerencia");
            EnsureBag(allocation.Bag);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var request = await db.VacationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.VacationId == input.VacationId, cancellationToken)
            ?? throw new InvalidOperationException($"La solicitud {input.VacationId} no existe.");
        if (request.EmployeeId != input.EmployeeId)
            throw new InvalidOperationException("La solicitud no pertenece al empleado indicado.");
        if (!string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Solo se aceptan solicitudes aprobadas.");

        var total = input.Allocations.Sum(allocation => allocation.Days);
        if (Math.Abs(total - request.CalendarDays) > 0.00005m)
            throw new InvalidOperationException(
                $"La sugerencia suma {total:0.##} dÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­as y la solicitud tiene {request.CalendarDays:0.##}.");

        if (await HasActiveGoceAsync(db, input.EmployeeId, input.VacationId, cancellationToken))
            throw new InvalidOperationException($"La solicitud {input.VacationId} ya tiene un Goce vigente.");

        var now = clock.UtcStamp();
        var vinculo = await ResolveCurrentVinculoAsync(db, input.EmployeeId, cancellationToken);
        var earningByPeriod = await ResolveLedgerEarningPeriodsAsync(
            db, input.EmployeeId, input.Allocations.Select(item => item.Period), cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var movement = new VacationMovement
                {
                    EmployeeId = input.EmployeeId,
                    Type = VacationMovementType.Goce,
                    Bag = input.Allocations.Count == 1 ? input.Allocations[0].Bag : null,
                    Period = input.Allocations.Count == 1 ? input.Allocations[0].Period : null,
                    Date = input.Date,
                    Days = -total,
                    ReferenceType = VacationMovementReference.Solicitud,
                    ReferenceId = input.VacationId,
                    State = VacationMovementState.Vigente,
                    CreatedBy = input.Actor,
                    CreatedAt = now,
                    VinculoLaboralId = vinculo,
                    EarningPeriodId = input.Allocations.Count == 1
                        ? EarningForPeriod(earningByPeriod, input.Allocations[0].Period, input.Allocations[0].Period)
                        : null,
                };
                db.VacationMovements.Add(movement);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var allocation in input.Allocations)
                {
                    db.VacationRequestAssignments.Add(new VacationRequestAssignment
                    {
                        VacationId = input.VacationId,
                        MovementId = movement.Id,
                        Bag = allocation.Bag,
                        Period = allocation.Period,
                        Days = allocation.Days,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = EarningForPeriod(earningByPeriod, allocation.Period, allocation.Period),
                        CreatedAt = now,
                    });
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ToDto(movement);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyList<VacationMovementDto>> ConfirmarBorradorAsync(
        int employeeId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(employeeId, cancellationToken);
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("Confirmar el borrador exige el correo del usuario.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var drafts = await db.VacationAssignmentDrafts
            .Where(draft => draft.EmployeeId == employeeId)
            .OrderBy(draft => draft.VacationId)
            .ThenBy(draft => draft.Id)
            .ToListAsync(cancellationToken);

        if (drafts.Count == 0)
            throw new InvalidOperationException("No hay lÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­neas en el borrador para confirmar.");

        var requestIds = drafts.Select(draft => draft.VacationId).Distinct().ToList();
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => requestIds.Contains(request.VacationId))
            .ToListAsync(cancellationToken);

        var goceIds = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId != null
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => movement.ReferenceId!.Value)
            .ToListAsync(cancellationToken);
        var goceSet = goceIds.ToHashSet();

        var available = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => new { movement.Bag, movement.Period, movement.Days })
            .ToListAsync(cancellationToken);

        var pool = available
            .GroupBy(item => (Bag: item.Bag ?? string.Empty, Period: item.Period ?? string.Empty))
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Days));

        var groups = new List<DraftConfirmation>();
        foreach (var group in drafts.GroupBy(draft => draft.VacationId))
        {
            var request = requests.FirstOrDefault(item => item.VacationId == group.Key)
                ?? throw new InvalidOperationException($"La solicitud {group.Key} no existe.");
            if (request.EmployeeId != employeeId)
                throw new InvalidOperationException($"La solicitud {group.Key} no pertenece al empleado.");
            if (!string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"La solicitud {group.Key} no estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ aprobada.");
            if (request.RequiereAuditoria == true)
                throw new InvalidOperationException($"La solicitud {group.Key} requiere auditorÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­a y no se puede confirmar.");
            if (goceSet.Contains(group.Key))
                throw new InvalidOperationException($"La solicitud {group.Key} ya tiene un Goce vigente.");

            var lines = group.ToList();
            var total = lines.Sum(line => line.Days);
            if (Math.Abs(total - request.CalendarDays) > 0.00005m)
                throw new InvalidOperationException(
                    $"La solicitud {group.Key} tiene {request.CalendarDays:0.##} dÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­as y el borrador suma {total:0.##}.");

            foreach (var line in lines)
            {
                ValidateMagnitude(line.Days, "borrador");
                EnsureBag(line.Bag);

                if (line.Bag == VacationMovementBag.Adelantada) continue;

                var key = (Bag: line.Bag, Period: line.Period ?? string.Empty);
                var saldo = pool.GetValueOrDefault(key);
                if (saldo < line.Days)
                    throw new InvalidOperationException(
                        $"Saldo insuficiente en {line.Bag}/{line.Period ?? "sin periodo"}: " +
                        $"disponible {saldo:0.##}, borrador {line.Days:0.##}.");
                pool[key] = saldo - line.Days;
            }

            groups.Add(new DraftConfirmation(request, lines));
        }

        var now = clock.UtcStamp();
        var vinculo = await ResolveCurrentVinculoAsync(db, employeeId, cancellationToken);
        var earningByPeriod = await ResolveLedgerEarningPeriodsAsync(
            db, employeeId,
            groups.SelectMany(group => group.Lines.Select(line => line.Period)),
            cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var created = new List<VacationMovementDto>(groups.Count);

                foreach (var group in groups)
                {
                    var total = group.Lines.Sum(line => line.Days);
                    var movement = new VacationMovement
                    {
                        EmployeeId = employeeId,
                        Type = VacationMovementType.Goce,
                        Bag = group.Lines.Count == 1 ? group.Lines[0].Bag : null,
                        Period = group.Lines.Count == 1 ? group.Lines[0].Period : null,
                        Date = group.Request.StartDate,
                        Days = -total,
                        ReferenceType = VacationMovementReference.Solicitud,
                        ReferenceId = group.Request.VacationId,
                        Reason = "ConfirmaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n de borrador",
                        State = VacationMovementState.Vigente,
                        CreatedBy = actor,
                        CreatedAt = now,
                    };

                    db.VacationMovements.Add(movement);
                    await db.SaveChangesAsync(cancellationToken);

                    foreach (var line in group.Lines)
                    {
                        db.VacationRequestAssignments.Add(new VacationRequestAssignment
                        {
                            VacationId = group.Request.VacationId,
                            MovementId = movement.Id,
                            Bag = line.Bag,
                            Period = line.Period,
                            Days = line.Days,
                            VinculoLaboralId = vinculo,
                            EarningPeriodId = EarningForPeriod(earningByPeriod, line.Period, line.Period),
                            CreatedAt = now,
                        });
                    }

                    await db.SaveChangesAsync(cancellationToken);
                    created.Add(ToDto(movement));
                }

                db.VacationAssignmentDrafts.RemoveRange(drafts);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (IReadOnlyList<VacationMovementDto>)created;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyList<VacationMovementDto>> RegistrarAperturaAsync(
        VacationOpeningInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("La apertura exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("La apertura exige el autor.");
        if (input.Lineas.Count == 0)
            throw new InvalidOperationException("La apertura exige al menos una lÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nea de periodo/bolsa.");

        foreach (var line in input.Lineas)
        {
            ValidateMagnitude(line.Days, "apertura");
            EnsureBag(line.Bag);
            if (string.IsNullOrWhiteSpace(line.Period))
                throw new InvalidOperationException("Cada lÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nea de apertura exige un periodo.");
        }

        var isV2 = input.OpeningRunId is not null
                   || input.Lineas.Any(line => !string.IsNullOrWhiteSpace(line.PostingKey)
                                              || !string.IsNullOrWhiteSpace(line.VinculoLaboralId)
                                              || HasOpeningComponents(line));
        if (isV2)
        {
            foreach (var line in input.Lineas)
            {
                if (string.IsNullOrWhiteSpace(line.PostingKey))
                    throw new InvalidOperationException("La apertura V2 exige PostingKey en cada lÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nea.");
                if (string.IsNullOrWhiteSpace(line.VinculoLaboralId))
                    throw new InvalidOperationException("La apertura V2 exige vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo en cada lÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nea.");
            }
        }

        var now = clock.UtcStamp();
        var rows = BuildOpeningRows(input, now);

        if (isV2 && rows.GroupBy(row => row.PostingKey!).Any(group => group.Count() > 1))
            throw new InvalidOperationException("La apertura V2 no admite PostingKey repetidas.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var existingRows = new List<VacationMovement>();
                if (isV2)
                {
                    foreach (var row in rows)
                    {
                        var existing = await db.VacationMovements
                            .FirstOrDefaultAsync(movement => movement.PostingKey == row.PostingKey
                                                             && movement.State == VacationMovementState.Vigente,
                                cancellationToken);
                        if (existing is not null)
                        {
                            EnsureSinglePostingMatches(ToDto(existing), row, "apertura");
                            existingRows.Add(existing);
                        }
                    }
                }

                if (existingRows.Count > 0)
                {
                    if (existingRows.Count != rows.Count)
                        throw new InvalidOperationException("La apertura idempotente estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ incompleta.");
                    await transaction.CommitAsync(cancellationToken);
                    return (IReadOnlyList<VacationMovementDto>)rows
                        .Select(row => ToDto(existingRows.Single(existing => existing.PostingKey == row.PostingKey)))
                        .ToList();
                }

                var alreadyLoaded = await db.VacationMovements
                    .AsNoTracking()
                    .AnyAsync(movement => movement.EmployeeId == input.EmployeeId
                                          && movement.ReferenceType == VacationMovementReference.Apertura,
                        cancellationToken);
                if (alreadyLoaded)
                    throw new InvalidOperationException(
                        $"El empleado {input.EmployeeId} ya tiene una apertura cargada; no se duplica.");

                db.VacationMovements.AddRange(rows);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (IReadOnlyList<VacationMovementDto>)rows.Select(ToDto).ToList();
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<VacationMovementDto> RegistrarReversoAsync(
        VacationReversalInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Motivo))
            throw new InvalidOperationException("El reverso exige un motivo.");
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("El reverso exige el autor.");
        if (string.IsNullOrWhiteSpace(input.PostingKey))
            throw new InvalidOperationException("El reverso exige una PostingKey.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var original = await db.VacationMovements
                    .FirstOrDefaultAsync(movement => movement.Id == input.MovementId, cancellationToken)
                    ?? throw new InvalidOperationException($"El movimiento {input.MovementId} no existe.");

                if (original.State != VacationMovementState.Vigente)
                    throw new InvalidOperationException("No se revierte un asiento no vigente.");
                if (original.ReversalOfMovementId is not null)
                    throw new InvalidOperationException("No se revierte una contrapartida.");
                if (VacationLedgerProjector.RequiresReview(original))
                    throw new InvalidOperationException(
                        "El movimiento histÃƒÆ’Ã‚Â¯Ãƒâ€šÃ‚Â¿Ãƒâ€šÃ‚Â½rico es ambiguo y requiere revisiÃƒÆ’Ã‚Â¯Ãƒâ€šÃ‚Â¿Ãƒâ€šÃ‚Â½n; no se revierte automÃƒÆ’Ã‚Â¯Ãƒâ€šÃ‚Â¿Ãƒâ€šÃ‚Â½ticamente.");
                if (await VacationOpeningReviewPolicy.HasPendingReviewAsync(
                    db, original.EmployeeId, original.VinculoLaboralId,
                    original.EarningPeriodId ?? original.Period, cancellationToken))
                    throw new InvalidOperationException(
                        $"La apertura del empleado {original.EmployeeId} estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ pendiente de revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n de Remuneraciones; " +
                        "no se revierte automÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ticamente.");

                var existingByKey = await db.VacationMovements
                    .FirstOrDefaultAsync(movement => movement.PostingKey == input.PostingKey
                                                     && movement.State == VacationMovementState.Vigente,
                        cancellationToken);
                if (existingByKey is not null)
                {
                    if (existingByKey.ReversalOfMovementId != original.Id)
                        throw new InvalidOperationException(
                            $"La PostingKey '{input.PostingKey}' ya existe para otro hecho de reverso.");
                    await transaction.CommitAsync(cancellationToken);
                    return ToDto(existingByKey);
                }

                var previousReversal = await db.VacationMovements
                    .FirstOrDefaultAsync(movement => movement.ReversalOfMovementId == original.Id
                                                     && movement.State == VacationMovementState.Vigente,
                        cancellationToken);

                VacationMovement reversal;
                if (previousReversal is not null)
                {
                    reversal = previousReversal;
                }
                else
                {
                    reversal = new VacationMovement
                    {
                        EmployeeId = original.EmployeeId,
                        Type = original.Type,
                        Bag = original.Bag,
                        Period = original.Period,
                        Date = input.Date,
                        Days = -original.Days,
                        ReferenceType = original.ReferenceType,
                        ReferenceId = original.ReferenceId,
                        Reason = input.Motivo,
                        State = VacationMovementState.Vigente,
                        CreatedBy = input.Actor,
                        CreatedAt = clock.UtcStamp(),
                        VinculoLaboralId = original.VinculoLaboralId,
                        EarningPeriodId = original.EarningPeriodId,
                        PostingKey = input.PostingKey.Trim(),
                        ReversalOfMovementId = original.Id,
                        SourceSystem = original.SourceSystem ?? VacationMovementSource.Ibr,
                        SourceRecordKey = original.SourceRecordKey,
                        SourceHash = original.SourceHash,
                        OpeningRunId = original.OpeningRunId,
                    };

                    db.VacationMovements.Add(reversal);
                    await db.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return ToDto(reversal);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    private async Task<VacationMovement> ReversoCoreAsync(
        IbrDbContext db,
        VacationReversalInput input,
        CancellationToken cancellationToken)
    {
        var original = await db.VacationMovements
            .FirstOrDefaultAsync(movement => movement.Id == input.MovementId, cancellationToken)
            ?? throw new InvalidOperationException($"El movimiento {input.MovementId} no existe.");

        if (original.State != VacationMovementState.Vigente)
            throw new InvalidOperationException("No se revierte un asiento no vigente.");
        if (original.ReversalOfMovementId is not null)
            throw new InvalidOperationException("No se revierte una contrapartida.");
        if (VacationLedgerProjector.RequiresReview(original))
            throw new InvalidOperationException(
                "El movimiento histÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³rico es ambiguo y requiere revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n; no se revierte automÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ticamente.");
        if (await VacationOpeningReviewPolicy.HasPendingReviewAsync(
                    db, original.EmployeeId, original.VinculoLaboralId,
                    original.EarningPeriodId ?? original.Period, cancellationToken))
            throw new InvalidOperationException(
                $"La apertura del empleado {original.EmployeeId} estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ pendiente de revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n de Remuneraciones; " +
                "no se revierte automÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ticamente.");

        var existingByKey = await db.VacationMovements
            .FirstOrDefaultAsync(movement => movement.PostingKey == input.PostingKey
                                             && movement.State == VacationMovementState.Vigente,
                cancellationToken);
        if (existingByKey is not null)
        {
            if (existingByKey.ReversalOfMovementId != original.Id)
                throw new InvalidOperationException(
                    $"La PostingKey '{input.PostingKey}' ya existe para otro hecho de reverso.");
            return existingByKey;
        }

        var previousReversal = await db.VacationMovements
            .FirstOrDefaultAsync(movement => movement.ReversalOfMovementId == original.Id
                                             && movement.State == VacationMovementState.Vigente,
                cancellationToken);
        if (previousReversal is not null) return previousReversal;

        var reversal = new VacationMovement
        {
            EmployeeId = original.EmployeeId,
            Type = original.Type,
            Bag = original.Bag,
            Period = original.Period,
            Date = input.Date,
            Days = -original.Days,
            ReferenceType = original.ReferenceType,
            ReferenceId = original.ReferenceId,
            Reason = input.Motivo,
            State = VacationMovementState.Vigente,
            CreatedBy = input.Actor,
            CreatedAt = clock.UtcStamp(),
            VinculoLaboralId = original.VinculoLaboralId,
            EarningPeriodId = original.EarningPeriodId,
            PostingKey = input.PostingKey.Trim(),
            ReversalOfMovementId = original.Id,
            SourceSystem = original.SourceSystem ?? VacationMovementSource.Ibr,
            SourceRecordKey = original.SourceRecordKey,
            SourceHash = original.SourceHash,
            OpeningRunId = original.OpeningRunId,
        };

        db.VacationMovements.Add(reversal);
        await db.SaveChangesAsync(cancellationToken);
        return reversal;
    }

    public async Task<IReadOnlyList<VacationMovementDto>> RegistrarCierrePeriodoAsync(
        VacationEarningCloseCommand input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        ValidateCloseInput(input);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var result = await CerrarPeriodoCoreAsync(db, input, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    /// <summary>
    /// RecuperaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n atÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³mica de un perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo parcialmente reconocido: reverso del ajuste anÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³malo,
    /// cierre V2 y proyecciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n LedgerFinal dentro de la misma transacciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n serializable. Usa el
    /// mismo bloqueo de aplicaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n que el cierre ordinario para impedir carreras.
    /// </summary>
    internal async Task<VacationPeriodRecoveryExecution> RecuperarPeriodoParcialAsync(
        int employeeId,
        string vinculoLaboralId,
        string earningPeriodId,
        string period,
        int anomalousMovementId,
        decimal targetRight,
        string actor,
        DateOnly today,
        CancellationToken cancellationToken = default)
    {
        ValidateCloseInput(new VacationEarningCloseCommand(
            employeeId, vinculoLaboralId, earningPeriodId, period, targetRight,
            0m, 0m, today, actor));

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var closeInput = new VacationEarningCloseCommand(
                    employeeId, vinculoLaboralId, earningPeriodId, period, targetRight,
                    0m, 0m, today, actor, "Recovery-v1",
                    PostingKeyPrefix: $"RecoveryClosing:{employeeId}:{period}:v1");

                await AcquireClosureLockAsync(db, closeInput, cancellationToken);

                var original = await db.VacationMovements
                    .FirstOrDefaultAsync(movement => movement.Id == anomalousMovementId, cancellationToken)
                    ?? throw new InvalidOperationException($"El movimiento {anomalousMovementId} no existe.");
                if (original.EmployeeId != employeeId
                    || !string.Equals(original.VinculoLaboralId?.Trim(), vinculoLaboralId.Trim(), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(original.Period, period, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "El movimiento aprobado no pertenece al colaborador, vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo o perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo de la recuperaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n.");
                }

                var reversalKey = $"RecoveryTruncas:{anomalousMovementId}:v1";
                var reversal = await db.VacationMovements
                    .FirstOrDefaultAsync(movement => movement.PostingKey == reversalKey
                                                     && movement.State == VacationMovementState.Vigente,
                        cancellationToken);
                if (reversal is null)
                {
                    reversal = await ReversoCoreAsync(db, new VacationReversalInput(
                        anomalousMovementId,
                        $"RecuperaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n de perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo {period}: neutraliza reducciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n Buk de truncas previa al consolidado.",
                        actor,
                        today,
                        reversalKey), cancellationToken);
                }

                var closing = await CerrarPeriodoCoreAsync(db, closeInput, cancellationToken);
                await VacationOfficialLedgerProjection.SynchronizeAsync(
                    db, [employeeId], today, clock, cancellationToken, throwOnBlocked: true);
                await transaction.CommitAsync(cancellationToken);

                var closureId = await db.VacationClosures
                    .AsNoTracking()
                    .Where(row => row.EmployeeId == employeeId && row.Period == period)
                    .OrderByDescending(row => row.Id)
                    .Select(row => (int?)row.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                return new VacationPeriodRecoveryExecution(reversal.Id, closureId, closing.Count);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    private static void ValidateCloseInput(VacationEarningCloseCommand input)
    {
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("El cierre exige el autor.");
        if (string.IsNullOrWhiteSpace(input.VinculoLaboralId))
            throw new InvalidOperationException("El cierre exige un vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo.");
        if (string.IsNullOrWhiteSpace(input.EarningPeriodId))
            throw new InvalidOperationException("El cierre exige un perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo de devengo.");
    }

    private async Task<IReadOnlyList<VacationMovementDto>> CerrarPeriodoCoreAsync(
        IbrDbContext db,
        VacationEarningCloseCommand input,
        CancellationToken cancellationToken)
    {
                await AcquireClosureLockAsync(db, input, cancellationToken);

                var persisted = await db.VacationMovements
                    .AsNoTracking()
                    .Where(movement => movement.EmployeeId == input.EmployeeId
                                       && movement.VinculoLaboralId == input.VinculoLaboralId
                                       && movement.EarningPeriodId == input.EarningPeriodId
                                       && movement.ReferenceType != VacationMovementReference.Cierre
                                       && movement.State == VacationMovementState.Vigente)
                    .ToListAsync(cancellationToken);

                var apertureMovements = persisted
                    .Where(movement => movement.ReferenceType == VacationMovementReference.Apertura)
                    .ToList();

                var allocationRows = (await VacationEffectiveAssignments
                        .LoadAsync(db, [input.EmployeeId], cancellationToken))
                    .Where(allocation => (SameText(allocation.Period, input.Period)
                                          || SameText(allocation.EarningPeriodId, input.EarningPeriodId))
                                         && SameText(allocation.VinculoLaboralId, input.VinculoLaboralId))
                    .ToList();
                var allocatedMovementIds = allocationRows
                    .Select(allocation => allocation.MovementId)
                    .Distinct()
                    .ToArray();
                var allocatedMovements = allocatedMovementIds.Length == 0
                    ? []
                    : await db.VacationMovements
                        .AsNoTracking()
                        .Where(movement => allocatedMovementIds.Contains(movement.Id)
                                           && movement.State == VacationMovementState.Vigente)
                        .ToListAsync(cancellationToken);
                var allocationsByMovement = allocationRows
                    .GroupBy(allocation => allocation.MovementId)
                    .ToDictionary(group => group.Key, group => group.ToList());

                var componentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    OpeningRightsComponent,
                    OpeningTruncasComponent,
                    OpeningGoceComponent,
                    OpeningGoceMacroComponent,
                    OpeningGoceSolicitudComponent,
                    OpeningCompensationComponent,
                    OpeningSuspenseComponent,
                };

                if (apertureMovements.Any(movement =>
                        !componentKeys.Contains(movement.SourceRecordKey ?? string.Empty)))
                {
                    throw new InvalidOperationException(
                        "La apertura no conserva componentes de derechos/goce/compensaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n; " +
                        "no se puede calcular T/P/C sin inventar derechos.");
                }

                var regularMovements = persisted
                    .Where(movement => movement.ReferenceType != VacationMovementReference.Apertura)
                    .ToList();

                var regularRights = regularMovements
                    .Where(movement => movement.Type is VacationMovementType.Devengo
                        or VacationMovementType.Truncas
                        or VacationMovementType.Ajuste)
                    .Sum(movement => movement.Days);

                var apertureRights = apertureMovements
                    .Where(movement => SameText(movement.SourceRecordKey, OpeningRightsComponent)
                                       || SameText(movement.SourceRecordKey, OpeningTruncasComponent))
                    .Sum(movement => movement.Days);

                var regularGoce = regularMovements
                    .Where(movement => movement.Type == VacationMovementType.Goce)
                    .Concat(allocatedMovements.Where(movement =>
                        movement.ReferenceType != VacationMovementReference.Apertura
                        && movement.Type == VacationMovementType.Goce))
                    .GroupBy(movement => movement.Id)
                    .Select(group => group.First())
                    .ToList();
                var regularConsumed = regularGoce
                    .Sum(movement => ConsumedForPeriod(movement, allocationsByMovement, input));

                var apertureGoce = apertureMovements
                    .Where(movement => SameText(movement.SourceRecordKey, OpeningGoceComponent)
                                       || SameText(movement.SourceRecordKey, OpeningGoceMacroComponent)
                                       || SameText(movement.SourceRecordKey, OpeningGoceSolicitudComponent))
                    .Concat(allocatedMovements.Where(movement =>
                        movement.ReferenceType == VacationMovementReference.Apertura
                        && (SameText(movement.SourceRecordKey, OpeningGoceComponent)
                            || SameText(movement.SourceRecordKey, OpeningGoceMacroComponent)
                            || SameText(movement.SourceRecordKey, OpeningGoceSolicitudComponent))))
                    .GroupBy(movement => movement.Id)
                    .Select(group => group.First())
                    .ToList();
                var apertureConsumed = apertureGoce
                    .Sum(movement => ConsumedForPeriod(movement, allocationsByMovement, input));

                var regularCompensated = regularMovements
                    .Where(movement => movement.Type == VacationMovementType.Compensacion)
                    .Sum(movement => -movement.Days);

                var apertureCompensated = apertureMovements
                    .Where(movement => SameText(movement.SourceRecordKey, OpeningCompensationComponent))
                    .Sum(movement => -movement.Days);

                if (input.TargetRight > 0m
                    && !regularMovements.Any(movement => movement.Type is VacationMovementType.Devengo
                        or VacationMovementType.Truncas
                        or VacationMovementType.Ajuste)
                    && !apertureMovements.Any(movement => SameText(movement.SourceRecordKey, OpeningRightsComponent)
                                                          || SameText(movement.SourceRecordKey, OpeningTruncasComponent)))
                {
                    throw new InvalidOperationException(
                        "No hay evidencia de derechos para el perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo; el cierre se bloquea.");
                }

                var truncasRecognized = Round(Math.Max(0m,
                    VacationTruncasRecognition.SumRecognized(regularMovements.Concat(apertureMovements))));

                var recognized = Round(Math.Max(0m, regularRights + apertureRights));
                var consumed = Round(Math.Max(0m, regularConsumed + apertureConsumed));
                var compensated = Round(Math.Max(0m, regularCompensated + apertureCompensated));
                var closingBalance = Round(input.TargetRight - consumed - compensated);

                var truncasConsumed = allocationRows
                    .Where(allocation => string.Equals(allocation.Bag, VacationMovementBag.Truncas, StringComparison.OrdinalIgnoreCase))
                    .Sum(allocation => allocation.Days)
                    + regularGoce
                        .Where(movement => !allocationsByMovement.ContainsKey(movement.Id)
                                           && string.Equals(movement.Bag, VacationMovementBag.Truncas, StringComparison.OrdinalIgnoreCase))
                        .Sum(movement => -movement.Days);
                var unconsumedTruncas = Round(Math.Max(0m, truncasRecognized - truncasConsumed));
                var plan = VacationEarningClosePlanner.Plan(new VacationEarningCloseInput(
                    input.VinculoLaboralId.Trim(),
                    input.EarningPeriodId.Trim(),
                    input.Period,
                    input.TargetRight,
                    recognized,
                    consumed,
                    input.ClosureDate,
                    input.RuleVersion,
                    unconsumedTruncas,
                    truncasRecognized));

                if (plan.RequiresReview)
                    throw new InvalidOperationException(
                        "El cierre requiere revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n: los derechos persistidos superan el derecho objetivo.");

                // La reclasificaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n Truncas->Legales solo puede mover truncas realmente reconocidas.
                var reclass = Round(Math.Min(plan.TruncasToLegales,
                    Math.Max(0m, truncasRecognized - plan.TruncasReduction)));
                var legs = new List<VacationLedgerDraftLeg>();

                if (plan.TruncasReduction > 0m)
                {
                    var reductionLeg = plan.Legs.FirstOrDefault(leg =>
                        leg.Type == VacationMovementType.Truncas && leg.Days < 0m);
                    if (reductionLeg is null || plan.TruncasReduction > unconsumedTruncas)
                        throw new InvalidOperationException(
                            "La reducciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n del derecho excede las truncas no consumidas verificables.");
                    legs.Add(reductionLeg);
                }

                if (plan.ResidualCredit > 0m)
                {
                    var residualKey = plan.Legs
                        .FirstOrDefault(leg => leg.Type == VacationMovementType.Devengo)?.PostingKey;
                    legs.Add(new VacationLedgerDraftLeg(
                        VacationMovementType.Devengo,
                        VacationMovementBag.Legales,
                        input.Period,
                        plan.ResidualCredit,
                        PostingKey: residualKey));
                }

                if (reclass > 0m)
                {
                    var outKey = plan.Legs.FirstOrDefault(leg =>
                        leg.Type == VacationMovementType.Traspaso
                        && leg.Bag == VacationMovementBag.Truncas
                        && leg.Days < 0m)?.PostingKey;
                    var inKey = plan.Legs.FirstOrDefault(leg =>
                        leg.Type == VacationMovementType.Traspaso
                        && leg.Bag == VacationMovementBag.Legales
                        && leg.Days > 0m)?.PostingKey;

                    legs.Add(new VacationLedgerDraftLeg(
                        VacationMovementType.Traspaso,
                        VacationMovementBag.Truncas,
                        input.Period,
                        -reclass,
                        PostingKey: outKey));
                    legs.Add(new VacationLedgerDraftLeg(
                        VacationMovementType.Traspaso,
                        VacationMovementBag.Legales,
                        input.Period,
                        reclass,
                        PostingKey: inKey));
                }

                var existingClosure = await db.VacationClosures
                    .FirstOrDefaultAsync(closure => closure.EmployeeId == input.EmployeeId
                                                    && closure.VinculoLaboralId == input.VinculoLaboralId
                                                    && closure.Period == input.Period,
                        cancellationToken);

                if (existingClosure is not null)
                {
                    if (existingClosure.EarnedDays != input.TargetRight
                        || existingClosure.TakenDays != consumed
                        || existingClosure.RecognizedRights != recognized
                        || existingClosure.CompensatedDays != compensated
                        || existingClosure.ClosingBalance != closingBalance)
                    {
                        throw new InvalidOperationException(
                            $"Ya existe un cierre para {input.VinculoLaboralId}/{input.Period} con evidencia diferente.");
                    }

                    var existingMovements = await db.VacationMovements
                        .AsNoTracking()
                        .Where(movement => movement.ReferenceType == VacationMovementReference.Cierre
                                           && movement.ReferenceId == existingClosure.Id)
                        .OrderBy(movement => movement.Id)
                        .ToListAsync(cancellationToken);

                    return (IReadOnlyList<VacationMovementDto>)existingMovements.Select(ToDto).ToList();
                }

                var closure = new VacationClosure
                {
                    EmployeeId = input.EmployeeId,
                    VinculoLaboralId = input.VinculoLaboralId.Trim(),
                    EarningPeriodId = input.EarningPeriodId.Trim(),
                    Period = input.Period,
                    CutoffDate = input.ClosureDate,
                    EarnedDays = input.TargetRight,
                    TakenDays = consumed,
                    RecognizedRights = recognized,
                    CompensatedDays = compensated,
                    ClosingBalance = closingBalance,
                    ClosedBy = input.Actor,
                    ClosedAt = clock.UtcStamp(),
                };

                db.VacationClosures.Add(closure);
                await db.SaveChangesAsync(cancellationToken);

                var created = new List<VacationMovementDto>(legs.Count);
                VacationMovement? firstMovement = null;

                foreach (var leg in legs)
                {
                    var key = string.IsNullOrWhiteSpace(input.PostingKeyPrefix)
                        ? leg.PostingKey
                        : $"{input.PostingKeyPrefix}:{leg.PostingKey}";
                    if (string.IsNullOrWhiteSpace(key))
                        throw new InvalidOperationException("El cierre generÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³ una pierna sin PostingKey.");

                    var existing = await db.VacationMovements
                        .FirstOrDefaultAsync(movement => movement.PostingKey == key
                                                         && movement.State == VacationMovementState.Vigente,
                            cancellationToken);
                    if (existing is not null)
                    {
                        if (existing.ReferenceId != closure.Id)
                            throw new InvalidOperationException(
                                $"La PostingKey '{key}' ya existe fuera de este cierre.");
                        created.Add(ToDto(existing));
                        firstMovement ??= existing;
                        continue;
                    }

                    var movement = new VacationMovement
                    {
                        EmployeeId = input.EmployeeId,
                        Type = leg.Type,
                        Bag = leg.Bag,
                        Period = leg.Period,
                        Date = input.ClosureDate,
                        Days = leg.Days,
                        ReferenceType = VacationMovementReference.Cierre,
                        ReferenceId = closure.Id,
                        Reason = "Cierre de perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo",
                        State = VacationMovementState.Vigente,
                        CreatedBy = input.Actor,
                        CreatedAt = clock.UtcStamp(),
                    };
                    ApplyTrace(movement, input.VinculoLaboralId, input.EarningPeriodId, key,
                        VacationMovementSource.Ibr,
                        leg.Type == VacationMovementType.Traspaso
                            ? VacationMovementSourceRecordKey.CierreConsolidacionTruncas
                            : null,
                        null, null);

                    db.VacationMovements.Add(movement);
                    await db.SaveChangesAsync(cancellationToken);
                    created.Add(ToDto(movement));
                    firstMovement ??= movement;
                }

                if (firstMovement is not null)
                {
                    closure.MovementId = firstMovement.Id;
                    await db.SaveChangesAsync(cancellationToken);
                }

                return (IReadOnlyList<VacationMovementDto>)created;
    }

    private static decimal Round(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);

    public async Task<VacationMovementPairDto> RegistrarConvenioAsync(
        VacationConventionCommand input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Actor))
            throw new InvalidOperationException("El convenio exige el autor.");
        if (string.IsNullOrWhiteSpace(input.PostingKey))
            throw new InvalidOperationException("El convenio exige una PostingKey.");
        if (string.IsNullOrWhiteSpace(input.VinculoLaboralId))
            throw new InvalidOperationException("El convenio exige un vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo.");
        EnsureV2Identity("convenio", input.PostingKey, input.VinculoLaboralId, input.OriginPeriod);
        if (input.ExpirationDate < input.Date)
            throw new InvalidOperationException("El convenio estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ vencido para la fecha indicada.");

        var plan = VacationConventionPlanner.Plan(new VacationConvention(
            input.EmployeeId,
            input.VinculoLaboralId.Trim(),
            input.OriginPeriod,
            input.DocumentedDays,
            input.AvailableNonConsumedDays,
            input.ExpirationDate));

        if (plan.RescuedDays == 0m)
            throw new InvalidOperationException("El convenio no tiene dÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­as rescatables.");

        var now = clock.UtcStamp();
        var legs = plan.Legs;

        var origin = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Traspaso,
            Bag = VacationMovementBag.Legales,
            Period = input.OriginPeriod,
            Date = input.Date,
            Days = legs.Single(leg => leg.Bag == VacationMovementBag.Legales).Days,
            ReferenceType = "Convenio",
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.Actor,
            CreatedAt = now,
        };
        var destination = new VacationMovement
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Traspaso,
            Bag = VacationMovementBag.LegalesVencidasAcumuladas,
            Period = input.OriginPeriod,
            Date = input.Date,
            Days = legs.Single(leg => leg.Bag == VacationMovementBag.LegalesVencidasAcumuladas).Days,
            ReferenceType = "Convenio",
            ReferenceId = input.ReferenceId,
            Reason = input.Reason,
            State = VacationMovementState.Vigente,
            CreatedBy = input.Actor,
            CreatedAt = now,
        };

        ApplyTrace(origin, input.VinculoLaboralId, input.OriginPeriod, $"{input.PostingKey}:out",
            VacationMovementSource.Ibr, null, null, null);
        ApplyTrace(destination, input.VinculoLaboralId, input.OriginPeriod, $"{input.PostingKey}:in",
            VacationMovementSource.Ibr, null, null, null);

        var existing = await FindPairByPostingKeyAsync(input.PostingKey, cancellationToken);
        if (existing is not null)
        {
            EnsurePairPostingMatches(existing, origin, destination, "convenio");
            return existing;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                await EnsureConsumptionAsync(db, input.EmployeeId, input.VinculoLaboralId,
                    input.OriginPeriod, VacationMovementBag.Legales, plan.RescuedDays, cancellationToken);

                db.VacationMovements.AddRange(origin, destination);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new VacationMovementPairDto(ToDto(origin), ToDto(destination));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyList<VacationRequestAssignmentDto>> AsignarAdelantoAsync(
        VacationAdvanceAssignmentCommand input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await EnsureOpeningCertifiedAsync(input.EmployeeId, cancellationToken);
        if (input.Days <= 0m)
            throw new InvalidOperationException("El adelanto debe ser mayor que cero.");
        if (string.IsNullOrWhiteSpace(input.FuturePeriod))
            throw new InvalidOperationException("El adelanto exige un perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo futuro.");
        if (string.IsNullOrWhiteSpace(input.VinculoLaboralId))
            throw new InvalidOperationException("El adelanto exige un vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var movement = await db.VacationMovements
                    .FirstOrDefaultAsync(item => item.Id == input.MovementId
                                                 && item.EmployeeId == input.EmployeeId
                                                 && item.State == VacationMovementState.Vigente,
                        cancellationToken)
                    ?? throw new InvalidOperationException($"El movimiento {input.MovementId} no existe.");

                if (movement.Type != VacationMovementType.Goce)
                    throw new InvalidOperationException("Solo un Goce puede tener dÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­as adelantados.");
                if (!string.Equals(movement.VinculoLaboralId, input.VinculoLaboralId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("El Goce no pertenece al vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo indicado.");
                if (movement.ReferenceId is null)
                    throw new InvalidOperationException("El Goce no tiene solicitud de origen.");

                var existing = await db.VacationRequestAssignments
                    .Where(assignment => assignment.MovementId == movement.Id
                                         && assignment.Bag == VacationMovementBag.Adelantada
                                         && assignment.Period == input.FuturePeriod)
                    .ToListAsync(cancellationToken);

                if (existing.Count > 0)
                    return (IReadOnlyList<VacationRequestAssignmentDto>)existing.Select(ToAssignmentDto).ToList();

                var assignments = await db.VacationRequestAssignments
                    .Where(assignment => assignment.MovementId == movement.Id)
                    .OrderByDescending(assignment => assignment.CreatedAt)
                    .ThenByDescending(assignment => assignment.Id)
                    .ToListAsync(cancellationToken);

                if (assignments.Count == 0)
                    throw new InvalidOperationException("El Goce no tiene asignaciones para reclasificar.");

                var remaining = input.Days;
                foreach (var assignment in assignments)
                {
                    if (remaining <= 0m) break;
                    var take = Math.Min(assignment.Days, remaining);
                    assignment.Days -= take;
                    remaining -= take;
                    if (assignment.Days == 0m)
                        db.VacationRequestAssignments.Remove(assignment);
                }

                if (remaining > 0m)
                    throw new InvalidOperationException("Los dÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­as adelantados superan las asignaciones del Goce.");

                var advance = new VacationRequestAssignment
                {
                    VacationId = movement.ReferenceId.Value,
                    MovementId = movement.Id,
                    Bag = VacationMovementBag.Adelantada,
                    Period = input.FuturePeriod,
                    Days = input.Days,
                    VinculoLaboralId = input.VinculoLaboralId,
                    EarningPeriodId = input.FuturePeriod,
                    CreatedAt = clock.UtcStamp(),
                };

                db.VacationRequestAssignments.Add(advance);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return (IReadOnlyList<VacationRequestAssignmentDto>)
                    [ToAssignmentDto(advance)];
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    private static VacationRequestAssignmentDto ToAssignmentDto(VacationRequestAssignment assignment) =>
        new(assignment.Id, assignment.VacationId, assignment.MovementId,
            assignment.Bag, assignment.Period, assignment.Days);

    private static bool IsV2Identity(string? postingKey, string? vinculoLaboralId, string? earningPeriodId) =>
        !string.IsNullOrWhiteSpace(postingKey)
        || !string.IsNullOrWhiteSpace(vinculoLaboralId)
        || !string.IsNullOrWhiteSpace(earningPeriodId);

    private static void EnsureV2Identity(
        string operation,
        string? postingKey,
        string? vinculoLaboralId,
        string? period,
        string? earningPeriodId = null)
    {
        if (!IsV2Identity(postingKey, vinculoLaboralId, earningPeriodId))
            return;

        if (string.IsNullOrWhiteSpace(postingKey))
            throw new InvalidOperationException($"La operaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n V2 '{operation}' exige PostingKey.");
        if (string.IsNullOrWhiteSpace(vinculoLaboralId))
            throw new InvalidOperationException($"La operaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n V2 '{operation}' exige vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo laboral.");
        if (string.IsNullOrWhiteSpace(period))
            throw new InvalidOperationException($"La operaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n V2 '{operation}' exige perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo.");
    }

    private static void EnsureSinglePostingMatches(
        VacationMovementDto existing,
        VacationMovement candidate,
        string operation)
    {
        if (existing.EmployeeId != candidate.EmployeeId
            || !SameText(existing.Type, candidate.Type)
            || !SameText(existing.Bag, candidate.Bag)
            || !SameText(existing.Period, candidate.Period)
            || existing.Days != candidate.Days
            || !SameText(existing.VinculoLaboralId, candidate.VinculoLaboralId)
            || !SameText(existing.EarningPeriodId, candidate.EarningPeriodId)
            || existing.ReversalOfMovementId != candidate.ReversalOfMovementId
            || !SameText(existing.ReferenceType, candidate.ReferenceType)
            || existing.ReferenceId != candidate.ReferenceId)
        {
            throw new InvalidOperationException(
                $"La PostingKey '{candidate.PostingKey}' ya existe con contenido diferente; " +
                $"no se admite un ÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â©xito silencioso en '{operation}'.");
        }
    }

    private static void EnsurePairPostingMatches(
        VacationMovementPairDto existing,
        VacationMovement origin,
        VacationMovement destination,
        string operation)
    {
        EnsureSinglePostingMatches(existing.Origin, origin, $"{operation} (origen)");
        EnsureSinglePostingMatches(existing.Destination, destination, $"{operation} (destino)");
    }

    private static bool SameText(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Consumo imputable al perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo del cierre. Si el goce tiene asignaciones definitivas, manda
    /// la asignaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n por perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo; nunca se contabiliza el movimiento completo en cada perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo.
    /// </summary>
    private static decimal ConsumedForPeriod(
        VacationMovement movement,
        IReadOnlyDictionary<int, List<VacationEffectiveAssignmentRow>> allocationsByMovement,
        VacationEarningCloseCommand input)
    {
        if (allocationsByMovement.TryGetValue(movement.Id, out var allocations) && allocations.Count > 0)
        {
            return allocations
                .Where(allocation => SameText(allocation.Period, input.Period)
                                     || SameText(allocation.EarningPeriodId, input.EarningPeriodId))
                .Sum(allocation => allocation.Days);
        }

        return SameText(movement.EarningPeriodId, input.EarningPeriodId) ? -movement.Days : 0m;
    }

    private static async Task<bool> HasActiveGoceAsync(
        IbrDbContext db,
        int employeeId,
        int vacationId,
        CancellationToken cancellationToken)
    {
        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId == vacationId
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => new { movement.Id, movement.ReversalOfMovementId, movement.Days })
            .ToListAsync(cancellationToken);

        var reversedIds = rows
            .Where(row => row.ReversalOfMovementId is not null)
            .Select(row => row.ReversalOfMovementId!.Value)
            .ToHashSet();

        return rows.Any(row => row.ReversalOfMovementId is null
                               && row.Days < 0m
                               && !reversedIds.Contains(row.Id));
    }

    private Task EnsureConsumptionAsync(
        IbrDbContext db,
        int employeeId,
        string? vinculoLaboralId,
        string? period,
        string? bag,
        decimal days,
        CancellationToken cancellationToken,
        int? excludeMovementId = null,
        int? excludeReservationForVacationId = null) =>
        EnsureConsumptionBatchAsync(db, employeeId, vinculoLaboralId,
            [(period, bag, days)], cancellationToken,
            excludeMovementId, excludeReservationForVacationId);

    private async Task EnsureConsumptionBatchAsync(
        IbrDbContext db,
        int employeeId,
        string? vinculoLaboralId,
        IReadOnlyList<(string? Period, string? Bag, decimal Days)> requested,
        CancellationToken cancellationToken,
        int? excludeMovementId = null,
        int? excludeReservationForVacationId = null)
    {
        if (string.IsNullOrWhiteSpace(vinculoLaboralId))
            return;

        var valid = requested.Where(item => item.Days > 0m).ToList();
        if (valid.Count == 0) return;

        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente
                               && (excludeMovementId == null || movement.Id != excludeMovementId))
            .ToListAsync(cancellationToken);

        var entries = movements
            .Select(movement => VacationLedgerEntry.FromMovement(
                movement,
                movement.VinculoLaboralId,
                movement.EarningPeriodId,
                movement.ReversalOfMovementId,
                movement.PostingKey))
            .ToList();

        var movementIds = movements.Select(movement => movement.Id).ToHashSet();
        var allocations = (await VacationEffectiveAssignments
                .LoadAsync(db, [employeeId], cancellationToken))
            .Where(assignment => movementIds.Contains(assignment.MovementId))
            .ToAllocations();

        var reservations = await BuildFutureReservationsAsync(
            db, employeeId, vinculoLaboralId, cancellationToken, excludeReservationForVacationId);
        var summary = VacationLedgerAccounts.Build(entries, allocations, reservations);

        var total = valid.Sum(item => item.Days);
        var vinculoAvailable = VacationLedgerAccounts.DisponibleVinculo(
            summary, employeeId, vinculoLaboralId);

        if (total > vinculoAvailable + 0.01m)
            throw new InvalidOperationException(
                $"Disponibilidad insuficiente del vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo {vinculoLaboralId}: " +
                $"disponible {vinculoAvailable:0.##}, solicitado {total:0.##}.");

        foreach (var periodGroup in valid
                     .Where(item => !string.IsNullOrWhiteSpace(item.Period))
                     .GroupBy(item => item.Period!))
        {
            var periodAvailable = VacationLedgerAccounts.DisponiblePeriodo(
                summary, employeeId, vinculoLaboralId, periodGroup.Key);
            var periodRequested = periodGroup.Sum(item => item.Days);
            if (periodRequested > periodAvailable + 0.01m)
                throw new InvalidOperationException(
                    $"Disponibilidad insuficiente del perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo {periodGroup.Key}: " +
                    $"disponible {periodAvailable:0.##}, solicitado {periodRequested:0.##}.");
        }

        // Legales y Truncas comparten la misma categorÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­a contable: se validan juntas.
        foreach (var bagGroup in valid
                     .Where(item => !string.IsNullOrWhiteSpace(item.Period)
                                    && !string.IsNullOrWhiteSpace(item.Bag)
                                    && !string.Equals(item.Bag, VacationMovementBag.Adelantada,
                                        StringComparison.OrdinalIgnoreCase))
                     .GroupBy(item => (Period: item.Period!, Category: BagCategory(item.Bag!))))
        {
            var bagAvailable = VacationLedgerAccounts.DisponiblePorBolsa(
                summary, employeeId, vinculoLaboralId, bagGroup.Key.Period, bagGroup.Key.Category);
            var bagRequested = bagGroup.Sum(item => item.Days);
            if (bagRequested > bagAvailable + 0.01m)
                throw new InvalidOperationException(
                    $"Saldo insuficiente en {bagGroup.Key.Category}/{bagGroup.Key.Period}: " +
                    $"disponible {bagAvailable:0.##}, solicitado {bagRequested:0.##}.");
        }
    }

    private static string BagCategory(string bag) => bag switch
    {
        VacationMovementBag.Truncas => VacationMovementBag.Legales,
        VacationMovementBag.Adelantada => VacationMovementBag.Legales,
        VacationMovementBag.Adelantadas => VacationMovementBag.Legales,
        VacationMovementBag.LegalesVencidasAcumuladas => VacationMovementBag.LegalesVencidas,
        _ => bag,
    };

    private Task<IReadOnlyList<VacationReservationDay>> BuildFutureReservationsAsync(
        IbrDbContext db,
        int employeeId,
        string vinculoLaboralId,
        CancellationToken cancellationToken,
        int? excludeReservationForVacationId = null) =>
        VacationReservationBuilder.BuildAsync(
            db,
            [employeeId],
            clock.PeruToday(),
            vinculoLaboralId,
            excludeReservationForVacationId,
            cancellationToken);

    private static bool HasOpeningComponents(VacationOpeningLineInput line) =>
        line.DerechosGenerados is not null
        || line.TruncasGeneradas is not null
        || line.GoceEfectivo is not null
        || line.Compensaciones is not null;

    private static List<VacationMovement> BuildOpeningRows(VacationOpeningInput input, DateTime now)
    {
        var rows = new List<VacationMovement>();

        foreach (var line in input.Lineas)
        {
            if (!HasOpeningComponents(line))
            {
                rows.Add(CreateOpeningRow(input, line, line.Days, OpeningNetComponent, line.PostingKey, now));
                continue;
            }

            var derechos = line.DerechosGenerados ?? 0m;
            var truncas = line.TruncasGeneradas ?? 0m;
            var goce = line.GoceEfectivo ?? 0m;
            var compensaciones = line.Compensaciones ?? 0m;

            if (derechos < 0m || truncas < 0m || goce < 0m || compensaciones < 0m)
                throw new InvalidOperationException("Los componentes de apertura no pueden ser negativos.");

            var neto = derechos + truncas - goce - compensaciones;
            if (Math.Abs(neto - line.Days) > 0.00005m)
                throw new InvalidOperationException(
                    $"Los componentes de apertura suman {neto:0.##} y no coinciden con el neto {line.Days:0.##}.");

            AddComponent(OpeningRightsComponent, derechos);
            AddComponent(OpeningTruncasComponent, truncas);
            AddComponent(OpeningGoceComponent, -goce);
            AddComponent(OpeningCompensationComponent, -compensaciones);

            void AddComponent(string component, decimal days)
            {
                if (days == 0m) return;
                var key = string.IsNullOrWhiteSpace(line.PostingKey) ? null : $"{line.PostingKey}:{component}";
                rows.Add(CreateOpeningRow(input, line, days, component, key, now));
            }
        }

        return rows;
    }

    private static VacationMovement CreateOpeningRow(
        VacationOpeningInput input,
        VacationOpeningLineInput line,
        decimal days,
        string component,
        string? postingKey,
        DateTime now) =>
        new()
        {
            EmployeeId = input.EmployeeId,
            Type = VacationMovementType.Ajuste,
            Bag = component switch
            {
                OpeningTruncasComponent => VacationMovementBag.Truncas,
                OpeningCompensationComponent => VacationMovementBag.Legales,
                _ => line.Bag,
            },
            Period = line.Period,
            Date = input.CutoffDate,
            Days = days,
            ReferenceType = VacationMovementReference.Apertura,
            ReferenceId = null,
            Reason = input.Motivo,
            State = VacationMovementState.Vigente,
            CreatedBy = input.Actor,
            CreatedAt = now,
            EsAcumulada = line.EsAcumulada,
            VinculoLaboralId = line.VinculoLaboralId,
            EarningPeriodId = line.Period,
            PostingKey = postingKey,
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = component,
            OpeningRunId = input.OpeningRunId,
        };

    private async Task<VacationMovementDto?> FindByPostingKeyAsync(
        string? postingKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(postingKey)) return null;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.VacationMovements
            .AsNoTracking()
            .FirstOrDefaultAsync(movement => movement.PostingKey == postingKey
                                             && movement.State == VacationMovementState.Vigente,
                cancellationToken);

        return existing is null ? null : ToDto(existing);
    }

    private async Task<VacationMovementPairDto?> FindPairByPostingKeyAsync(
        string? postingKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(postingKey)) return null;

        var originKey = $"{postingKey}:out";
        var destinationKey = $"{postingKey}:in";

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => (movement.PostingKey == originKey || movement.PostingKey == destinationKey)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0) return null;
        var origin = rows.FirstOrDefault(movement => movement.PostingKey == originKey);
        var destination = rows.FirstOrDefault(movement => movement.PostingKey == destinationKey);
        if (origin is null || destination is null)
            throw new InvalidOperationException($"El par idempotente {postingKey} estÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡ incompleto.");
        return new VacationMovementPairDto(ToDto(origin), ToDto(destination));
    }

    private static void ApplyTrace(
        VacationMovement movement,
        string? vinculoLaboralId,
        string? earningPeriodId,
        string? postingKey,
        string? sourceSystem,
        string? sourceRecordKey,
        string? sourceHash,
        int? openingRunId)
    {
        movement.VinculoLaboralId = string.IsNullOrWhiteSpace(vinculoLaboralId) ? null : vinculoLaboralId.Trim();
        movement.EarningPeriodId = string.IsNullOrWhiteSpace(earningPeriodId) ? null : earningPeriodId.Trim();
        movement.PostingKey = string.IsNullOrWhiteSpace(postingKey) ? null : postingKey.Trim();
        movement.SourceSystem = string.IsNullOrWhiteSpace(sourceSystem)
            ? (movement.PostingKey is null ? null : VacationMovementSource.Ibr)
            : sourceSystem.Trim();
        movement.SourceRecordKey = sourceRecordKey;
        movement.SourceHash = sourceHash;
        movement.OpeningRunId = openingRunId;
    }

    /// <summary>
    /// PerÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo de devengo propio de cada perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo de imputaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n (fila vigente del Ledger). Evita
    /// copiar al detalle el perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo general de un movimiento distribuido entre varios perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odos.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, string?>> ResolveLedgerEarningPeriodsAsync(
        IbrDbContext db,
        int employeeId,
        IEnumerable<string?> periods,
        CancellationToken cancellationToken)
    {
        var keys = periods
            .Where(period => !string.IsNullOrWhiteSpace(period))
            .Select(period => period!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (keys.Length == 0) return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        var rows = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId
                          && row.IsCurrent
                          && row.Period != null
                          && keys.Contains(row.Period))
            .Select(row => new { row.Period, row.EarningPeriodId, row.CalculatedAt })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.Period!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(row => row.CalculatedAt)
                    .Select(row => row.EarningPeriodId)
                    .FirstOrDefault(),
                StringComparer.OrdinalIgnoreCase);
    }

    private static string? EarningForPeriod(
        IReadOnlyDictionary<string, string?> earningByPeriod,
        string? period,
        string? fallback) =>
        period is not null && earningByPeriod.TryGetValue(period.Trim(), out var earning)
        && !string.IsNullOrWhiteSpace(earning)
            ? earning
            : fallback;

    /// <summary>
    /// Identidad de devengo del movimiento de goce a partir de las asignaciones consumidas. Si
    /// todas comparten el mismo earning period se usa; si hay mÃƒÆ’Ã‚Â¡s de uno se deja nulo para que el
    /// proyector resuelva por asignaciones. Una asignaciÃƒÆ’Ã‚Â³n sin identidad resoluble es una incidencia
    /// concreta y no se contabiliza.
    /// </summary>
    private static string? ResolveMovementEarningPeriod(
        IReadOnlyList<VacationAssignedGoceAllocation> grouped,
        IReadOnlyDictionary<string, string?> earningByPeriod)
    {
        var identities = new List<string>(grouped.Count);
        foreach (var allocation in grouped)
        {
            var earning = EarningForPeriod(earningByPeriod, allocation.Period, allocation.Period);
            if (string.IsNullOrWhiteSpace(earning))
                throw new InvalidOperationException(
                    $"No se pudo resolver la identidad de devengo de la asignaciÃƒÆ’Ã‚Â³n " +
                    $"{allocation.Bag}/{allocation.Period ?? "sin perÃƒÆ’Ã‚Â­odo"}; no se contabiliza.");
            identities.Add(earning.Trim());
        }

        var distinct = identities
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return distinct.Count == 1 ? distinct[0] : null;
    }

    /// <summary>VÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo vigente del colaborador (reingresos resueltos por EmployeePeriod).</summary>
    private static async Task<string?> ResolveCurrentVinculoAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var employee = await db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId, cancellationToken);
        if (employee is null) return null;

        var periods = await db.EmployeePeriods.AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        try
        {
            var links = VacationLaborLinkResolver.Resolve(employee, periods);
            return VacationLaborLinkResolver.Current(links)?.VinculoLaboralId;
        }
        catch
        {
            return null;
        }
    }

    private async Task<VacationMovementDto> SaveSingleAsync(
        VacationMovement movement,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.VacationMovements.Add(movement);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(movement);
    }

    private async Task<VacationMovementPairDto> SavePairAsync(
        VacationMovement origin,
        VacationMovement destination,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.VacationMovements.AddRange(origin, destination);
        await db.SaveChangesAsync(cancellationToken);
        return new VacationMovementPairDto(ToDto(origin), ToDto(destination));
    }

    private static VacationMovementDto ToDto(VacationMovement movement) =>
        new(movement.Id,
            movement.EmployeeId,
            movement.Type,
            movement.Bag,
            movement.Period,
            movement.Date,
            movement.Days,
            movement.ReferenceType,
            movement.ReferenceId,
            movement.State,
            movement.VinculoLaboralId,
            movement.EarningPeriodId,
            movement.PostingKey,
            movement.ReversalOfMovementId,
            movement.SourceSystem);

    private static async Task AcquireClosureLockAsync(
        IbrDbContext db,
        VacationEarningCloseCommand input,
        CancellationToken cancellationToken)
    {
        // SQL Server no garantiza exclusiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n por clave bajo inserciones concurrentes en un
        // ÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­ndice ÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Âºnico. El orden global + vÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­nculo/perÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­odo serializa el cierre antes de leer
        // la evidencia, evitando duplicados y los deadlocks de rango de Serializable.
        if (!db.Database.IsSqlServer()) return;

        var transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("El cierre requiere una transacciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n activa.");
        var resources = new[]
        {
            "VacationClose:Global",
            $"VacationClose:{input.EmployeeId}:{input.VinculoLaboralId.Trim()}:{input.EarningPeriodId.Trim()}",
        };

        var connection = db.Database.GetDbConnection();
        foreach (var resource in resources)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 120;
            command.CommandText =
                "DECLARE @resultado INT; " +
                "EXEC @resultado = sp_getapplock " +
                " @Resource = @recurso, @LockMode = 'Exclusive', " +
                " @LockOwner = 'Transaction', @LockTimeout = 60000; " +
                "SELECT @resultado;";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@recurso";
            parameter.Value = resource;
            command.Parameters.Add(parameter);

            var result = await command.ExecuteScalarAsync(cancellationToken);
            if (result is null || result == DBNull.Value || Convert.ToInt32(result) < 0)
            {
                throw new InvalidOperationException(
                    $"No se pudo adquirir el bloqueo de cierre '{resource}' " +
                    $"para {input.VinculoLaboralId}/{input.Period} (cÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³digo {result}).");
            }
        }
    }

    private async Task EnsureOpeningCertifiedAsync(int employeeId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // La clasificaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n histÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³rica Alta/Media/Baja no bloquea la operaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n. Solo una incidencia
        // concreta (asiento vigente en revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n) exige completar la revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n antes de operar.
        if (await VacationOpeningReviewPolicy.HasPendingReviewAsync(db, employeeId, cancellationToken: cancellationToken))
        {
            throw new InvalidOperationException(
                $"El empleado {employeeId} tiene una incidencia contable concreta pendiente de revisiÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n; " +
                "la operaciÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â³n automÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â¡tica requiere resolverla previamente.");
        }
    }

    private static void ValidateMagnitude(decimal days, string operation)
    {
        if (days <= 0)
            throw new InvalidOperationException($"Los dÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â­as del {operation} deben ser mayores que cero.");
    }

    private static void EnsureBag(string bag)
    {
        if (bag is not (VacationMovementBag.Legales
            or VacationMovementBag.LegalesVencidas
            or VacationMovementBag.Acumuladas
            or VacationMovementBag.Truncas
            or VacationMovementBag.Adelantada))
            throw new InvalidOperationException($"Bolsa desconocida: {bag}.");
    }

    private sealed record DraftConfirmation(
        VacationRequest Request,
        List<VacationAssignmentDraft> Lines);
}







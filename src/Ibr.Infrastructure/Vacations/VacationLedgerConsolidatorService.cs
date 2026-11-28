using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Capa 4 — camino feliz. Espeja <c>Vacaciones_ReporteExcel</c> (C1) en <c>Vacaciones_LedgerFinal</c>:
/// una fila por Empleado × Periodo × Tipo con todas las columnas del Excel. No toca C2 (Acumuladas = 0)
/// ni concilia contra C3: eso llega en fases posteriores.
/// </summary>
public sealed class VacationLedgerConsolidatorService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock) : IVacationLedgerConsolidator
{
    public async Task<LedgerConsolidationResult> ConsolidarCaminoFelizAsync(
        int? loteId = null,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var targetLote = loteId
            ?? await db.ReporteExcels.AsNoTracking().Select(r => (int?)r.LoteId).MaxAsync(cancellationToken)
            ?? throw new InvalidOperationException("No hay filas en Vacaciones_ReporteExcel (C1) que consolidar.");

        // Filtro "camino feliz": filas con Periodo y cuyo DNI resolvió a un empleado activo (EmployeeID != null).
        var source = await db.ReporteExcels
            .AsNoTracking()
            .Where(row => row.LoteId == targetLote && row.EmployeeId != null && row.Period != "")
            .OrderBy(row => row.EmployeeId)
            .ThenBy(row => row.Period)
            .ThenBy(row => row.BagType)
            .ToListAsync(cancellationToken);

        if (source.Count == 0)
        {
            throw new InvalidOperationException(
                $"El lote {targetLote} de C1 no tiene filas con Periodo y EmployeeID resuelto para consolidar.");
        }

        // Espejo: una fila C4 por (Empleado, Periodo, Tipo). Si el Excel trajera duplicados del mismo
        // clave, se suman los días (no se pierden); en datos limpios es exactamente la fila del Excel.
        var consolidated = source
            .GroupBy(row => new
            {
                EmployeeId = row.EmployeeId!.Value,
                row.Period,
                Tipo = VacationLedgerCategory.FromExcelTipo(row.BagType)
            })
            .Select(group =>
            {
                var first = group.First();
                return new VacationLedgerFinal
                {
                    EmployeeId = group.Key.EmployeeId,
                    Period = group.Key.Period,
                    PeriodStartDate = first.PeriodStartDate,
                    PeriodEndDate = first.PeriodEndDate,
                    MaxUseDate = first.MaxUseDate
                        ?? VacationLedgerDates.DefaultMaxUseDate(first.PeriodEndDate, first.PeriodStartDate, group.Key.Tipo),
                    BagType = group.Key.Tipo,
                    EarnedDays = group.Sum(r => r.EarnedDays),
                    TakenDays = group.Sum(r => r.TakenDays),
                    CompensatedDays = group.Sum(r => r.CompensatedDays),
                    AdvancedDays = group.Sum(r => r.AdvancedDays),
                    ExpiredDays = group.Sum(r => r.ExpiredDays),
                    TruncatedDays = group.Sum(r => r.TruncatedDays),
                    AccumulatedDays = 0m, // C2: fuera del camino feliz
                    PendingBalance = group.Sum(r => r.PendingBalance),
                    SourceLoteId = targetLote,
                    CalculatedAt = clock.UtcStamp(),
                };
            })
            .ToList();

        // Idempotente y a prueba de memoria: se borra SET-BASED (EXISTS sobre C1, sin una lista IN
        // gigante) las filas C4 de los empleados que produce este lote; luego se inserta por lotes.
        await db.LedgerFinales
            .Where(row => db.ReporteExcels.Any(source =>
                source.LoteId == targetLote
                && source.EmployeeId != null
                && source.Period != ""
                && source.EmployeeId == row.EmployeeId))
            .ExecuteDeleteAsync(cancellationToken);

        // Con EnableRetryOnFailure activo, la transacción del dominio debe correr dentro de la
        // estrategia: ante un fallo transitorio EF des-hace los SaveChanges del intento, rollback
        // y re-ejecuta el lote completo desde la lista en memoria.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            const int BatchSize = 300;
            for (var offset = 0; offset < consolidated.Count; offset += BatchSize)
            {
                db.LedgerFinales.AddRange(consolidated.GetRange(offset, Math.Min(BatchSize, consolidated.Count - offset)));
                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear(); // libera memoria entre lotes (instancia SQL limitada)
            }

            await transaction.CommitAsync(cancellationToken);
        });


        return new LedgerConsolidationResult(
            LoteOrigen: targetLote,
            EmpleadosProcesados: consolidated.Select(row => row.EmployeeId).Distinct().Count(),
            FilasLegales: consolidated.Count(row => row.BagType == VacationLedgerCategory.Legales),
            FilasLegalesVencidas: consolidated.Count(row => row.BagType == VacationLedgerCategory.LegalesVencidas),
            FilasTotales: consolidated.Count,
            CalculadoEl: clock.UtcStamp());
    }

    /// <summary>Tolerancia en días para considerar que un empleado cuadra.</summary>
    private const decimal TolDias = 0.01m;

    public async Task<AuditoriaFiltrosReport> AuditarDescuadresAsync(
        int? loteId = null,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var targetLote = loteId
            ?? await db.ReporteExcels.AsNoTracking().Select(r => (int?)r.LoteId).MaxAsync(cancellationToken)
            ?? throw new InvalidOperationException("No hay filas en Vacaciones_ReporteExcel (C1) que auditar.");

        var hoy = clock.PeruToday();
        var now = clock.UtcStamp();

        // ---- C1 (Excel) agregado por (empleado, año de InicioPeriodo) ----
        // Ingreso con NombreCompleto/HireDate: la regla del reingreso exige contar SOLO desde el
        // HireDate hacia adelante (los periodos anteriores al ingreso no generan devengo propio).
        var employees = (await db.Employees.AsNoTracking()
                .Select(e => new { e.EmployeeId, e.FullName, e.HireDate })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.EmployeeId, x => (x.FullName, x.HireDate));

        var excelRows = (await db.ReporteExcels.AsNoTracking()
                .Where(r => r.LoteId == targetLote && r.EmployeeId != null && r.Period != "")
                .Select(r => new
                {
                    Emp = r.EmployeeId!.Value,
                    r.Period,
                    r.PeriodStartDate,
                    r.BagType,
                    r.EarnedDays,
                    r.TakenDays,
                    r.CompensatedDays,
                    r.ExpiredDays,
                })
                .ToListAsync(cancellationToken))
            .Where(r => !EsPreIngreso(r.PeriodStartDate, YearOf(r.PeriodStartDate, r.Period), employees.GetValueOrDefault(r.Emp).HireDate))
            .ToList();

        var exAgg = new Dictionary<(int, int), ExcelAgg>();
        foreach (var r in excelRows)
        {
            var key = (r.Emp, YearOf(r.PeriodStartDate, r.Period));
            if (!exAgg.TryGetValue(key, out var a)) { a = new ExcelAgg(); exAgg[key] = a; }
            if (string.IsNullOrEmpty(a.PeriodLabel)) a.PeriodLabel = r.Period;
            switch (r.BagType)
            {
                case "Legales":
                    a.GanadasLegales += r.EarnedDays;
                    a.VencidasLegales += r.ExpiredDays;
                    a.CompensadasLegales += r.CompensatedDays;
                    a.TomadasLegales += r.TakenDays;
                    break;
                case "Legales vencidas":
                    a.TomadasVencidas += r.TakenDays;
                    break;
            }
        }

        // ---- C3 (ApiBuk) agregado por (empleado, año de period_start_date) ----
        // La bolsa de cada fila la decide el catálogo dinámico de definiciones (sin whitelist de ids).
        var definitions = await db.VacationDefinitions.AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        var apiRows = (await db.PeriodosApiBuk.AsNoTracking()
                .Select(a => new
                {
                    a.EmployeeId,
                    Def = a.VacationDefinitionId,
                    a.PeriodStartDate,
                    a.EarnedDays,
                    a.IsProportional,
                    a.Compensated,
                })
                .ToListAsync(cancellationToken))
            .Where(r => !EsPreIngreso(r.PeriodStartDate, r.PeriodStartDate.Year, employees.GetValueOrDefault(r.EmployeeId).HireDate))
            .ToList();

        var apiAgg = new Dictionary<(int, int), ApiAgg>();
        foreach (var r in apiRows)
        {
            var key = (r.EmployeeId, r.PeriodStartDate.Year);
            if (!apiAgg.TryGetValue(key, out var a)) { a = new ApiAgg(); apiAgg[key] = a; }
            var bolsa = BukDefinitionBag.Of(
                r.Def, r.IsProportional,
                r.Def is { } defId ? definitions.GetValueOrDefault(defId) : null);
            switch (bolsa)
            {
                case BukDefinitionBag.Truncas:
                    break; // proporcional/trunca: NO se audita
                case BukDefinitionBag.Vencidas:
                    a.Vencidas += r.EarnedDays;
                    break;
                default: // Legales: cualquier definición no vencida ni proporcional (Def 8, 12, …)
                    if (r.Compensated) a.ComprasApiComp += r.EarnedDays;
                    else a.Legales += r.EarnedDays;
                    break;
            }
        }

        // F3 (Solicitudes) se calcula aparte a nivel de empleado (Total Global) más abajo.

        // ---- C2 (locales) por (empleado, año del periodo del documento) ----
        var compras = (await db.AcuerdosCompra.AsNoTracking()
                .Select(c => new { c.EmployeeId, c.PeriodoComprado, c.DiasComprados })
                .ToListAsync(cancellationToken))
            .Where(c => !EsPreIngreso(null, YearOf(null, c.PeriodoComprado), employees.GetValueOrDefault(c.EmployeeId).HireDate))
            .GroupBy(c => (c.EmployeeId, YearOf(null, c.PeriodoComprado)))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.DiasComprados));

        var acumuladas = (await db.ConveniosAcumulacion.AsNoTracking()
                .Select(c => new { c.EmployeeId, c.PeriodoAcumulado, c.DiasAcumulados })
                .ToListAsync(cancellationToken))
            .Where(c => !EsPreIngreso(null, YearOf(null, c.PeriodoAcumulado), employees.GetValueOrDefault(c.EmployeeId).HireDate))
            .GroupBy(c => (c.EmployeeId, YearOf(null, c.PeriodoAcumulado)))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.DiasAcumulados));

        // Universo = empleados del lote (los 854). Claves = unión de (empleado, año) de todas las capas.
        var empUniverse = exAgg.Keys.Select(k => k.Item1).ToHashSet();
        var keys = new HashSet<(int, int)>();
        foreach (var k in exAgg.Keys) keys.Add(k);
        foreach (var k in apiAgg.Keys.Where(k => empUniverse.Contains(k.Item1))) keys.Add(k);
        foreach (var k in compras.Keys.Where(k => empUniverse.Contains(k.Item1))) keys.Add(k);
        foreach (var k in acumuladas.Keys.Where(k => empUniverse.Contains(k.Item1))) keys.Add(k);

        var filas = new List<VacationConciliacion>();
        var descuadresPorTipo = new Dictionary<string, int>();
        void Add(int emp, int year, string tipo, decimal? vEx, decimal? vApi, decimal? vLoc, decimal delta, string det)
        {
            if (Math.Abs(delta) <= TolDias) return;
            var label = exAgg.TryGetValue((emp, year), out var ea) && !string.IsNullOrEmpty(ea.PeriodLabel)
                ? ea.PeriodLabel!
                : $"{year}-{year + 1}";
            filas.Add(new VacationConciliacion
            {
                EmployeeId = emp,
                LoteId = targetLote,
                Period = label,
                BagType = tipo,
                Concept = tipo,
                DaysC1 = vEx,
                DaysC3 = vApi,
                DaysC2 = vLoc,
                Delta = delta,
                Status = VacationConciliationStatus.Pending,
                Detail = det,
                Date = now,
            });
            descuadresPorTipo[tipo] = descuadresPorTipo.GetValueOrDefault(tipo) + 1;
        }

        foreach (var (emp, year) in keys)
        {
            if (!exAgg.TryGetValue((emp, year), out var ex)) ex = new ExcelAgg();
            if (!apiAgg.TryGetValue((emp, year), out var ap)) ap = new ApiAgg();

            // F1 Legales (por año)
            var f1 = ex.GanadasLegales - ap.Legales;
            Add(emp, year, "Legales", ex.GanadasLegales, ap.Legales, null, f1,
                $"F1 Legales — Excel Ganadas(Legales)={ex.GanadasLegales:0.##} vs API devengadas de definiciones normales, cualquier def no vencida ni proporcional (Def 8, 12, …)={ap.Legales:0.##}; dif {f1:+0.##;-0.##;0}.");

            // F2 Vencidas (por año)
            var f2 = ex.VencidasLegales - ap.Vencidas;
            Add(emp, year, "Vencidas", ex.VencidasLegales, ap.Vencidas, null, f2,
                $"F2 Vencidas — Excel Vencidas(Legales)={ex.VencidasLegales:0.##} vs API de definiciones vencidas (tipo legales_vencidas / nombre con «vencida»)={ap.Vencidas:0.##}; dif {f2:+0.##;-0.##;0}.");
        }

        // ---- F4 Compras: por cada Acuerdo_Compra (C2), verificar que Buk la refleje como compensated
        //      (cualquier definición legal no vencida, compensated=true). Si los días comprados no
        //      cuadran con lo compensado en Buk → descuadre. Solo se evalúan los registros que existen
        //      en C2 (máximo 3 líneas). ----
        foreach (var (emp, year) in compras.Keys.Where(k => empUniverse.Contains(k.Item1)))
        {
            var dias = compras[(emp, year)];
            var apiComp = apiAgg.TryGetValue((emp, year), out var apc) ? -apc.ComprasApiComp : 0m;
            var exComp = exAgg.TryGetValue((emp, year), out var exc) ? exc.CompensadasLegales : 0m;
            var f4 = dias - apiComp; // compra local vs lo que Buk marca como compensado
            Add(emp, year, "Compras", exComp, apiComp, dias, f4,
                $"F4 Compras — Acuerdo_Compra={dias:0.##} d; Buk compensated(defs legales no vencidas)={apiComp:0.##}; Excel Compensadas={exComp:0.##}; dif compra-vs-Buk {f4:+0.##;-0.##;0}.");
        }

        // ---- F5 Acumulaciones: por cada Convenio_Acumulacion (C2), las Vencidas del Excel en ese MISMO
        //      periodo deben ser iguales a DiasAcumulados. Si difieren → descuadre. Solo los registros
        //      que existen en C2 (máximo 2 líneas). ----
        foreach (var (emp, year) in acumuladas.Keys.Where(k => empUniverse.Contains(k.Item1)))
        {
            var dias = acumuladas[(emp, year)];
            var exVenc = exAgg.TryGetValue((emp, year), out var ex5) ? ex5.VencidasLegales : 0m;
            var f5 = exVenc - dias; // Vencidas del Excel vs acumulado: deben coincidir
            Add(emp, year, "Acumulaciones", exVenc, null, dias, f5,
                $"F5 Acumulaciones — Convenio_Acumulacion={dias:0.##} d; Excel Vencidas(Legales) del periodo={exVenc:0.##}; dif {f5:+0.##;-0.##;0}.");
        }

        // ---- F3 Solicitudes: a NIVEL DE EMPLEADO (Total Global). El Excel mueve las Tomadas entre
        //      Legales y Vencidas, así que solo cuadra comparando el total del empleado:
        //      ValorExcel = SUM(Tomadas Legales + Vencidas) de todas las anualidades; ValorApi =
        //      SUM(WorkingDays) ESTRICTAMENTE approved con TipoSolicitud='Actual' (vista) — las
        //      pre_approved/submitted no restan saldo en C4. Una sola línea por descuadre, Periodo='TOTAL'. ----
        var excelTotBy = excelRows.GroupBy(r => r.Emp).ToDictionary(g => g.Key, g => g.Sum(x => x.TakenDays));
        var apiTotBy = await GetConsumoApiActualAsync(db, cancellationToken);
        foreach (var emp in empUniverse)
        {
            var exTot = excelTotBy.GetValueOrDefault(emp);
            var apTot = apiTotBy.GetValueOrDefault(emp);
            var deltaTot = exTot - apTot;
            if (Math.Abs(deltaTot) <= TolDias) continue;
            filas.Add(new VacationConciliacion
            {
                EmployeeId = emp,
                LoteId = targetLote,
                Period = "TOTAL",
                BagType = "Solicitudes",
                Concept = "Solicitudes",
                DaysC1 = exTot,
                DaysC3 = apTot,
                DaysC2 = null,
                Delta = deltaTot,
                Status = VacationConciliationStatus.Pending,
                Detail = "Descuadre global de solicitudes",
                Date = now,
            });
            descuadresPorTipo["Solicitudes"] = descuadresPorTipo.GetValueOrDefault("Solicitudes") + 1;
        }

        // Idempotente por lote: se reemplazan las conciliaciones del lote.
        await db.Conciliaciones
            .Where(c => c.LoteId == targetLote)
            .ExecuteDeleteAsync(cancellationToken);
        await SaveConciliacionesAsync(db, filas, cancellationToken);

        var denomPorTipo = new Dictionary<string, int>
        {
            ["Legales"] = keys.Count,
            ["Vencidas"] = keys.Count,
            ["Solicitudes"] = empUniverse.Count,
            ["Compras"] = compras.Keys.Count(k => empUniverse.Contains(k.Item1)),
            ["Acumulaciones"] = acumuladas.Keys.Count(k => empUniverse.Contains(k.Item1)),
        };
        var resumen = new List<FiltroResumen>();
        foreach (var tipo in new[] { "Legales", "Vencidas", "Solicitudes", "Compras", "Acumulaciones" })
        {
            var d = descuadresPorTipo.GetValueOrDefault(tipo);
            resumen.Add(new FiltroResumen(tipo, denomPorTipo[tipo] - d, d));
        }

        var muestra = filas
            .OrderByDescending(r => Math.Abs(r.Delta ?? 0m))
            .ThenBy(r => r.EmployeeId)
            .Take(10)
             .Select(r => new ConciliacionFila(
                 r.EmployeeId, employees.GetValueOrDefault(r.EmployeeId).FullName, r.Period, r.Concept,
                r.DaysC1, r.DaysC3, r.DaysC2, r.Delta ?? 0m, r.Detail))
            .ToList();

        return new AuditoriaFiltrosReport(
            LoteOrigen: targetLote,
            FechaCorte: hoy,
            EmpleadosRevisados: empUniverse.Count,
            TotalClaves: keys.Count,
            FilasInsertadas: filas.Count,
            Resumen: resumen,
            Muestra: muestra);
    }

    public async Task<AuditoriaEmpleadoResult> AuditarEmpleadoContraC4Async(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var c4 = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .OrderBy(row => row.PeriodStartDate)
            .ThenBy(row => row.Period)
            .ThenBy(row => row.BagType)
            .ToListAsync(cancellationToken);

        if (c4.Count == 0)
        {
            throw new InvalidOperationException(
                $"El colaborador #{employeeId} no tiene filas en Vacaciones_LedgerFinal (C4); no hay Historial contra el cual auditar.");
        }

        var now = clock.UtcStamp();
        var loteId = c4.Max(row => row.SourceLoteId);

        // Regla del reingreso: todo se cuenta desde el HireDate hacia adelante (periodos previos
        // no generan devengo propio; las solicitudes antiguas ya quedan fuera por TipoSolicitud).
        var hire = await db.Employees.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .Select(row => row.HireDate)
            .FirstOrDefaultAsync(cancellationToken);

        var c4Visibles = c4
            .Where(row => !EsPreIngreso(row.PeriodStartDate, YearOf(row.PeriodStartDate, row.Period), hire))
            .ToList();

        // ---- C4 (Historial Corregido): única fuente esperada del lado local ----
        var c4Agg = new Dictionary<int, C4Agg>();
        foreach (var row in c4Visibles)
        {
            var year = YearOf(row.PeriodStartDate, row.Period);
            if (!c4Agg.TryGetValue(year, out var agg))
            {
                agg = new C4Agg();
                c4Agg[year] = agg;
            }

            if (string.IsNullOrEmpty(agg.PeriodLabel)) agg.PeriodLabel = row.Period;
            agg.Acumuladas += row.AccumulatedDays;
            if (row.BagType != VacationLedgerCategory.Legales) continue;

            agg.Ganadas += row.EarnedDays;
            agg.Vencidas += row.ExpiredDays;
            agg.Compensadas += row.CompensatedDays;
        }

        // ---- C3 (ApiBuk) del colaborador: la bolsa la decide el catálogo dinámico de definiciones ----
        var definitions = await db.VacationDefinitions.AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        var apiRows = (await db.PeriodosApiBuk.AsNoTracking()
                .Where(row => row.EmployeeId == employeeId)
                .Select(row => new
                {
                    row.VacationDefinitionId,
                    row.PeriodStartDate,
                    row.EarnedDays,
                    row.IsProportional,
                    row.Compensated
                })
                .ToListAsync(cancellationToken))
            .Where(row => !EsPreIngreso(row.PeriodStartDate, row.PeriodStartDate.Year, hire))
            .ToList();

        var apiAgg = new Dictionary<int, ApiAgg>();
        foreach (var row in apiRows)
        {
            var year = row.PeriodStartDate.Year;
            if (!apiAgg.TryGetValue(year, out var agg))
            {
                agg = new ApiAgg();
                apiAgg[year] = agg;
            }

            var bolsa = BukDefinitionBag.Of(
                row.VacationDefinitionId, row.IsProportional,
                row.VacationDefinitionId is { } defId ? definitions.GetValueOrDefault(defId) : null);
            switch (bolsa)
            {
                case BukDefinitionBag.Truncas:
                    break; // proporcional/trunca: NO se audita
                case BukDefinitionBag.Vencidas:
                    agg.Vencidas += row.EarnedDays;
                    break;
                default: // Legales: cualquier definición no vencida ni proporcional (Def 8, 12, …)
                    if (row.Compensated) agg.ComprasApiComp += row.EarnedDays;
                    else agg.Legales += row.EarnedDays;
                    break;
            }
        }

        // ---- C2 (locales) del colaborador ----
        var compras = (await db.AcuerdosCompra.AsNoTracking()
                .Where(row => row.EmployeeId == employeeId)
                .Select(row => new { row.PeriodoComprado, row.DiasComprados })
                .ToListAsync(cancellationToken))
            .Where(row => !EsPreIngreso(null, YearOf(null, row.PeriodoComprado), hire))
            .GroupBy(row => YearOf(null, row.PeriodoComprado))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.DiasComprados));

        var acumuladas = (await db.ConveniosAcumulacion.AsNoTracking()
                .Where(row => row.EmployeeId == employeeId)
                .Select(row => new { row.PeriodoAcumulado, row.DiasAcumulados })
                .ToListAsync(cancellationToken))
            .Where(row => !EsPreIngreso(null, YearOf(null, row.PeriodoAcumulado), hire))
            .GroupBy(row => YearOf(null, row.PeriodoAcumulado))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.DiasAcumulados));

        var keys = new HashSet<int>(c4Agg.Keys);
        keys.UnionWith(apiAgg.Keys);
        keys.UnionWith(compras.Keys);
        keys.UnionWith(acumuladas.Keys);

        var filas = new List<VacationConciliacion>();
        void Add(int year, string concept, decimal? expected, decimal? api, decimal? local, decimal delta)
        {
            if (Math.Abs(delta) <= TolDias) return;

            var label = c4Agg.TryGetValue(year, out var agg) && !string.IsNullOrEmpty(agg.PeriodLabel)
                ? agg.PeriodLabel!
                : $"{year}-{year + 1}";

            filas.Add(new VacationConciliacion
            {
                EmployeeId = employeeId,
                LoteId = loteId,
                Period = label,
                BagType = concept,
                Concept = concept,
                DaysC1 = expected, // Historial C4: lado esperado que ya no viene del Excel
                DaysC3 = api,
                DaysC2 = local,
                Delta = delta,
                Status = VacationConciliationStatus.Pending,
                Detail = ConciliacionMensajes.Detalle(concept, label, expected, api, local, delta),
                Date = now,
            });
        }

        foreach (var year in keys)
        {
            var expected = c4Agg.TryGetValue(year, out var c4Year) ? c4Year : new C4Agg();
            var api = apiAgg.TryGetValue(year, out var apiYear) ? apiYear : new ApiAgg();

            var f1 = expected.Ganadas - api.Legales;
            Add(year, "Legales", expected.Ganadas, api.Legales, null, f1);

            var f2 = expected.Vencidas - api.Vencidas;
            Add(year, "Vencidas", expected.Vencidas, api.Vencidas, null, f2);
        }

        foreach (var (year, dias) in compras)
        {
            var expected = c4Agg.TryGetValue(year, out var c4Year) ? c4Year.Compensadas : 0m;
            var apiComp = apiAgg.TryGetValue(year, out var apiYear) ? -apiYear.ComprasApiComp : 0m;
            var f4 = dias - apiComp;
            Add(year, "Compras", expected, apiComp, dias, f4);
        }

        foreach (var (year, dias) in acumuladas)
        {
            var expected = c4Agg.TryGetValue(year, out var c4Year) ? c4Year.Acumuladas : 0m;
            var f5 = expected - dias;
            Add(year, "Acumulaciones", expected, null, dias, f5);
        }

        // F3 Solicitudes: se compara el total del empleado (las bolsas Legales/Vencidas se mueven
        // entre periodos, así que solo el global es comparable). Tomadas = SOLO approved estrictos:
        // pre_approved y submitted no restan saldo en C4 (en la matriz se pintan como «Ejecutado»).
        var c4Tomadas = c4Visibles.Sum(row => row.TakenDays);
        var apiTomadas = await db.VacationRequests.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId
                          && row.Status == "approved"
                          && (row.RequiereAuditoria == null || row.RequiereAuditoria == false))
            .SumAsync(row => row.WorkingDays, cancellationToken);

        var deltaSolicitudes = c4Tomadas - apiTomadas;
        if (Math.Abs(deltaSolicitudes) > TolDias)
        {
            filas.Add(new VacationConciliacion
            {
                EmployeeId = employeeId,
                LoteId = loteId,
                Period = "TOTAL",
                BagType = "Solicitudes",
                Concept = "Solicitudes",
                DaysC1 = c4Tomadas,
                DaysC3 = apiTomadas,
                DaysC2 = null,
                Delta = deltaSolicitudes,
                Status = VacationConciliationStatus.Pending,
                Detail = ConciliacionMensajes.Detalle("Solicitudes", "TOTAL", c4Tomadas, apiTomadas, null, deltaSolicitudes),
                Date = now,
            });
        }

        // Reemplazo atómico SOLO de las filas de este colaborador, dentro de la estrategia de
        // ejecución: un fallo transitorio se reintenta con el borrado y las inserciones completas.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Conciliaciones
                .Where(row => row.EmployeeId == employeeId)
                .ExecuteDeleteAsync(cancellationToken);
            await SaveConciliacionesAsync(db, filas, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        return new AuditoriaEmpleadoResult(employeeId, filas.Count);
    }

    /// <summary>Año de una fila: usa la fecha si viene; si no, los 4 primeros dígitos del periodo.</summary>
    private static int YearOf(DateOnly? fecha, string? periodo)
    {
        if (fecha is { } f) return f.Year;
        if (!string.IsNullOrWhiteSpace(periodo))
        {
            var n = 0;
            while (n < periodo.Length && char.IsDigit(periodo[n])) n++;
            if (n >= 4 && int.TryParse(periodo.AsSpan(0, 4), out var y)) return y;
        }
        return 0;
    }

    /// <summary>
    /// Regla del reingreso: un periodo que TERMINÓ antes del HireDate no cuenta en ninguna capa
    /// (Buk y el Excel pueden arrastrar anualidades de una tenencia previa; vw_Solicitudes ya hace lo
    /// propio con las solicitudes vía <c>TipoSolicitud='Historica'</c>). Se compara por FIN del
    /// periodo (inicio + 1 año − 1 día), no por su inicio: Buk ancla el primer aniversario a la fecha
    /// de tenencia, que suele caer 1 día antes del ingreso local, y ese primer periodo que continúa
    /// sobre el ingreso SÍ cuenta. Con solo la etiqueta del periodo (p. ej. "2020-2021") se compara
    /// por años: no cuenta si el año de cierre queda antes del año de ingreso.
    /// </summary>
    private static bool EsPreIngreso(DateOnly? inicioPeriodo, int anioPeriodo, DateOnly? hire) =>
        hire is { } h && (inicioPeriodo is { } inicio
            ? inicio.AddYears(1).AddDays(-1) < h
            : anioPeriodo > 0 && anioPeriodo + 1 < h.Year);

    private sealed class C4Agg
    {
        public string? PeriodLabel;
        public decimal Ganadas;
        public decimal Vencidas;
        public decimal Compensadas;
        public decimal Acumuladas;
    }

    private sealed class ExcelAgg
    {
        public string? PeriodLabel;
        public decimal GanadasLegales;
        public decimal VencidasLegales;
        public decimal CompensadasLegales;
        public decimal TomadasLegales;
        public decimal TomadasVencidas;
    }

    private sealed class ApiAgg
    {
        public decimal Legales;
        public decimal Vencidas;
        public decimal ComprasApiComp;
    }

    /// <summary>
    /// Consumo API de la tenencia ACTUAL: SUM(WorkingDays) de la vista
    /// vw_Solicitudes_Vacaciones_Limpio donde TipoSolicitud='Actual' y Status estrictamente
    /// <c>approved</c> — las pre_approved/submitted NO restan saldo en C4 (en la matriz se pintan
    /// como «Ejecutado») —, sin anular. SIN filtro por fecha: Buk descuenta desde que aprueba
    /// (aunque la vacación sea futura), igual que el Excel de Remuneraciones.
    /// </summary>
    private static async Task<Dictionary<int, decimal>> GetConsumoApiActualAsync(IbrDbContext db, CancellationToken cancellationToken)
    {
        var apiBy = new Dictionary<int, decimal>();
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var conn = db.Database.GetDbConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT EmployeeID, SUM(CAST(WorkingDays AS decimal(10,2))) AS D " +
                "FROM dbo.vw_Solicitudes_Vacaciones_Limpio " +
                "WHERE TipoSolicitud = 'Actual' AND Status = 'approved' " +
                "  AND ISNULL(RequiereAuditoria, 0) = 0 " +
                "GROUP BY EmployeeID;";

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                apiBy[reader.GetInt32(0)] = reader.IsDBNull(1) ? 0m : reader.GetDecimal(1);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        return apiBy;
    }

    public async Task<ConsolidacionFinalC4Result> ConsolidarFinalAsync(
        int? loteId = null,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var targetLote = loteId
            ?? await db.ReporteExcels.AsNoTracking().Select(r => (int?)r.LoteId).MaxAsync(cancellationToken)
            ?? throw new InvalidOperationException("No hay filas en Vacaciones_ReporteExcel (C1) que consolidar.");

        var now = clock.UtcStamp();

        // ===== PASO 1 — Copiar el Excel (C1) tal cual: una fila C4 por (empleado, periodo, tipo). =====
        var source = await db.ReporteExcels
            .AsNoTracking()
            .Where(row => row.LoteId == targetLote && row.EmployeeId != null && row.Period != "")
            .OrderBy(row => row.EmployeeId)
            .ThenBy(row => row.Period)
            .ThenBy(row => row.BagType)
            .ToListAsync(cancellationToken);

        if (source.Count == 0)
            throw new InvalidOperationException($"El lote {targetLote} de C1 no tiene filas consolidables.");

        var c4 = source
            .GroupBy(row => new
            {
                EmployeeId = row.EmployeeId!.Value,
                row.Period,
                Tipo = VacationLedgerCategory.FromExcelTipo(row.BagType)
            })
            .Select(group =>
            {
                var first = group.First();
                return new VacationLedgerFinal
                {
                    EmployeeId = group.Key.EmployeeId,
                    Period = group.Key.Period,
                    PeriodStartDate = first.PeriodStartDate,
                    PeriodEndDate = first.PeriodEndDate,
                    MaxUseDate = first.MaxUseDate
                        ?? VacationLedgerDates.DefaultMaxUseDate(first.PeriodEndDate, first.PeriodStartDate, group.Key.Tipo),
                    BagType = group.Key.Tipo,
                    EarnedDays = group.Sum(r => r.EarnedDays),
                    TakenDays = group.Sum(r => r.TakenDays),
                    CompensatedDays = group.Sum(r => r.CompensatedDays),
                    AdvancedDays = group.Sum(r => r.AdvancedDays),
                    ExpiredDays = group.Sum(r => r.ExpiredDays),
                    TruncatedDays = group.Sum(r => r.TruncatedDays),
                    AccumulatedDays = 0m,
                    PendingBalance = group.Sum(r => r.PendingBalance),
                    SourceLoteId = targetLote,
                    CalculatedAt = now,
                };
            })
            .ToList();

        // ===== PASO 2 — Truncas desde ApiBuk (IsProportional=true). En la fila 'Legales' del
        //      periodo actual (o la que coincida por fecha exacta) se reemplaza 'Truncas' por el
        //      EarnedDays proporcional de la API, ignorando lo que decía el Excel. Regla del
        //      reingreso: las proporcionales anteriores al HireDate no cuentan (devengo ajeno). =====
        var hireBy = (await db.Employees.AsNoTracking()
                .Select(e => new { e.EmployeeId, e.HireDate })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.EmployeeId, x => x.HireDate);

        var propBy = (await db.PeriodosApiBuk.AsNoTracking()
                .Where(p => p.IsProportional)
                .Select(p => new { p.EmployeeId, p.PeriodStartDate, p.EarnedDays })
                .ToListAsync(cancellationToken))
            .Where(p => !EsPreIngreso(p.PeriodStartDate, p.PeriodStartDate.Year, hireBy.GetValueOrDefault(p.EmployeeId)))
            .GroupBy(p => p.EmployeeId)
            .ToDictionary(g => g.Key, g => (Dias: g.Sum(x => x.EarnedDays), Inicio: g.Max(x => x.PeriodStartDate)));

        var truncasActualizadas = 0;
        foreach (var (emp, dato) in propBy)
        {
            var leg = c4
                .Where(r => r.EmployeeId == emp && r.BagType == VacationLedgerCategory.Legales)
                .OrderBy(r => r.PeriodStartDate)
                .ToList();
            if (leg.Count == 0) continue;
            var destino = leg.FirstOrDefault(r => r.PeriodStartDate == dato.Inicio) ?? leg[^1];
            destino.TruncatedDays = dato.Dias;
            truncasActualizadas++;
        }

        // ===== PASO 3 — Acumulaciones (Convenios_Acumulacion): en la fila 'Legales_Vencidas' del MISMO
        //      periodo se sobrescribe 'Acumuladas' con el total de convenios vigentes y se actualiza
        //      'MaximoGoce' = (MaximoGoce de la fila 'Legales' del mismo periodo, o su FinPeriodo si no
        //      tiene fecha) + 1 año. NO se tocan Ganadas/Compensadas/Vencidas de esa fila. =====
        var acumulaciones = await db.ConveniosAcumulacion.AsNoTracking()
            .Where(c => c.Estado != "Anulado")
            .Select(c => new { c.EmployeeId, c.PeriodoAcumulado, c.DiasAcumulados })
            .ToListAsync(cancellationToken);

        var acumuladasPorPeriodo = acumulaciones
            .GroupBy(c => (c.EmployeeId, c.PeriodoAcumulado))
            .ToDictionary(group => group.Key, group => group.Sum(c => c.DiasAcumulados));

        var acumuladasActualizadas = 0;
        foreach (var ((employeeId, periodo), dias) in acumuladasPorPeriodo)
        {
            var venc = c4.FirstOrDefault(r => r.EmployeeId == employeeId
                                              && r.BagType == VacationLedgerCategory.LegalesVencidas
                                              && r.Period == periodo);
            if (venc is null) continue;

            var legal = c4.FirstOrDefault(r => r.EmployeeId == employeeId
                                               && r.BagType == VacationLedgerCategory.Legales
                                               && r.Period == periodo);
            var fechaBase = legal?.MaxUseDate ?? legal?.PeriodEndDate ?? VacationLedgerDates.PeriodEnd(venc);
            venc.AccumulatedDays = dias;
            if (fechaBase is { } baseFecha)
            {
                venc.MaxUseDate = baseFecha.AddYears(1);
            }

            acumuladasActualizadas++;
        }

        // ===== PASO 4 — Compras (Acuerdos_Compra). En la fila 'Legales' del periodo comprado se fija
        //      'Compensadas' al total de días comprados. =====
        var comprasBy = (await db.AcuerdosCompra.AsNoTracking()
                .Select(c => new { c.EmployeeId, c.PeriodoComprado, c.DiasComprados })
                .ToListAsync(cancellationToken))
            .GroupBy(c => (c.EmployeeId, c.PeriodoComprado))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.DiasComprados));

        var comprasActualizadas = 0;
        foreach (var (k, dias) in comprasBy)
        {
            var l = c4
                .Where(r => r.EmployeeId == k.EmployeeId && r.BagType == VacationLedgerCategory.Legales)
                .ToList();
            if (l.Count == 0) continue;
            var destino = l.FirstOrDefault(r => r.Period == k.PeriodoComprado)
                          ?? l.OrderByDescending(r => r.PeriodStartDate).First();
            destino.CompensatedDays = dias;
            comprasActualizadas++;
        }

        // ===== PASO 5 — Recálculo OBLIGATORIO del Saldo en toda fila con fórmula propia:
        //      Legales:         Saldo = (Ganadas − Tomadas − Compensadas − Vencidas) + Truncas
        //      Legales_Vencidas: Saldo = (Ganadas − Tomadas − Compensadas) + Acumuladas
        //      Adelantadas NO se resta (es el mismo consumo que Tomadas). El Excel nunca cuadra el
        //      saldo con sus columnas (p. ej. Truncas 26.5 con Saldo 27.5); aquí se fija por regla. =====
        foreach (var row in c4.Where(r => r.BagType is VacationLedgerCategory.Legales
                                              or VacationLedgerCategory.LegalesVencidas))
        {
            VacationLedgerBalance.Recalculate(row);
        }

        // ===== Grabación: se limpia SOLO el lote en C4 y se reinserta. NO se toca Conciliacion. =====
        // Transacción dentro de la estrategia de ejecución (reintenta el borrado + inserciones por lotes).
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            await db.LedgerFinales
                .Where(row => row.SourceLoteId == targetLote)
                .ExecuteDeleteAsync(cancellationToken);

            await SaveInBatchesAsync(db, c4, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        });

        return new ConsolidacionFinalC4Result(
            LoteOrigen: targetLote,
            EmpleadosEnC4: c4.Select(r => r.EmployeeId).Distinct().Count(),
            FilasLegales: c4.Count(r => r.BagType == VacationLedgerCategory.Legales),
            FilasLegalesVencidas: c4.Count(r => r.BagType == VacationLedgerCategory.LegalesVencidas),
            FilasTotales: c4.Count,
            TruncasActualizadas: truncasActualizadas,
            AcumulacionesActualizadas: acumuladasActualizadas,
            ComprasActualizadas: comprasActualizadas,
            CalculadoEl: now);
    }

    /// <summary>Inserta C4 por lotes pequeños (instancia SQL con poca memoria) y libera el tracker.</summary>
    private static async Task SaveInBatchesAsync(IbrDbContext db, List<VacationLedgerFinal> rows, CancellationToken cancellationToken)
    {
        const int BatchSize = 300;
        for (var offset = 0; offset < rows.Count; offset += BatchSize)
        {
            db.LedgerFinales.AddRange(rows.GetRange(offset, Math.Min(BatchSize, rows.Count - offset)));
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }
    }

    private static async Task SaveConciliacionesAsync(IbrDbContext db, List<VacationConciliacion> rows, CancellationToken cancellationToken)
    {
        const int BatchSize = 300;
        for (var offset = 0; offset < rows.Count; offset += BatchSize)
        {
            db.Conciliaciones.AddRange(rows.GetRange(offset, Math.Min(BatchSize, rows.Count - offset)));
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }
    }
}

#pragma warning disable CS8600, CS8602, CS8629, CS8632
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations;

public sealed class VacationTeamService(IDbContextFactory<IbrDbContext> dbContextFactory, IVacationSettingsService settings, IVacationAdminService adminService, TimeProvider clock, IMemoryCache cache, IServiceScopeFactory scopeFactory, ILogger<VacationTeamService> logger, bool enableRegularizacion = true, IImpersonationWriteGuard? writeGuard = null, IOptions<PlanificacionControlOptions>? controlOptions = null, IExpiredDaysPolicyService? policyService = null, IPlanningLedgerReader? planningLedgerReader = null, bool openingPlanningValidation = false, IVacationPlanningGate? vacationPlanningGate = null, VacationFractionationService? fractionationService = null, VacationFractionationAttributionService? attributionService = null, IVacationDefinitionCache? definitionCache = null) : IVacationTeamService
{
	private static readonly ConcurrentDictionary<string, BalanceCacheLoadState> BalanceCacheLoads = new(StringComparer.Ordinal);
	private readonly DateOnly planningControlStart = controlOptions?.Value.FechaInicioControlPlanificacion ?? PlanificacionControlOptions.DefaultStart;
	private bool MpavEnforceMinimum => controlOptions?.Value.MpavEnforceMinimum == true;
	private bool JointPlanningEnabled => controlOptions?.Value.JointPlanningEnabled == true;

	/// <summary>La política de la base manda; el flag anterior solo queda como respaldo.</summary>
	private bool CarryEnabled => EffectiveExpiredDaysPolicy == ExpiredDaysPolicy.Carry;

	public const string LevelNormal = "normal";

	public const string LevelAlerta = "alerta";

	public const string LevelCritico = "critico";

	public const string LevelVencido = "vencido";

	public const string LevelAlto = "alto";

	public const string LevelRegularizacion = "regularizacion";

	public const string LevelPorVencer = "por_vencer";

	/// <summary>
	/// La misma bandera que gobierna la clasificación: con regularización activa los días
	/// vencidos se arrastran (Carry); apagada quedan congelados y se indemnizan (Freeze).
	/// </summary>
	public ExpiredDaysPolicy EffectiveExpiredDaysPolicy =>
		policyService?.GetForMonth(YearMonth.Of(clock.PeruToday()))
		?? (enableRegularizacion ? ExpiredDaysPolicy.Carry : ExpiredDaysPolicy.Freeze);

	private async Task<PlanningLedgerSnapshot> LoadPlanningLedgerAsync(
		IbrDbContext db,
		IReadOnlyCollection<int> employeeIds,
		DateOnly asOf,
		CancellationToken cancellationToken)
	{
		return await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(clock))
			.LoadAsync(db, employeeIds, asOf, cancellationToken);
	}

	/// <summary>
	/// Fase 7: cuando el planificador usa el OpeningRun Temp como fuente de validación,
	/// las escrituras de planificación quedan bloqueadas. La fuente oficial no se toca.
	/// </summary>
	private VacationPlanResult? PlanningWriteBlocked() =>
		openingPlanningValidation
			? new VacationPlanResult(
				false,
				null,
				"Modo de validación OpeningPlanning: solo lectura. No se guardan planificaciones ni se modifica Azure.")
			: null;

	private static readonly string[] PendingStatuses = new string[2] { "submitted", "pre_approved" };

	private static readonly TimeSpan TeamCacheDuration = TimeSpan.FromSeconds(20L);

	private const decimal DefaultAnnualVacationDays = 30m;

	private const decimal AccrualCapDays = 30m;

	public Task<VacationDashboardDto> GetDashboardAsync(int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken))
	{
		return GetDashboardAsync(bossEmployeeId, unrestricted, new VacationDashboardFilterDto(), cancellationToken);
	}

	public async Task<VacationDashboardDto> GetDashboardAsync(int bossEmployeeId, bool unrestricted, VacationDashboardFilterDto filter, CancellationToken cancellationToken = default(CancellationToken))
	{
		IReadOnlyList<VacationBalanceDto> balances;
		if (filter.AreaId.HasValue || filter.CargoId.HasValue || filter.GroupEmployeeId.HasValue)
		{
			HashSet<int> allowed;
			await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
			{
				allowed = FilterTeam(
					await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken), filter)
					.Select(employee => employee.EmployeeId)
					.ToHashSet();
			}
			balances = await ComputeBalancesAsync(
				bossEmployeeId, unrestricted, cancellationToken, includedEmployeeIds: allowed);
		}
		else balances = await GetBalancesAsync(bossEmployeeId, unrestricted, cancellationToken);
		var riskCounts = new Dictionary<string, int>
		{
			["normal"] = 0,
			["alerta"] = 0,
			["critico"] = 0
		};
		var priorityCounts = new Dictionary<string, int>
		{
			["critico"] = 0,
			["alto"] = 0,
			["regularizacion"] = 0,
			["normal"] = 0
		};
		var daysRisk = new Dictionary<string, decimal>
		{
			["vencido"] = 0m,
			["por_vencer"] = 0m,
			["normal"] = 0m
		};
		var planning = new List<VacationBalanceDto>();
		var members = new List<VacationDashboardMemberDto>(balances.Count);
		decimal totalPendingDays = 0m;
		decimal totalSoonToExpireDays = 0m;
		foreach (var balance in balances)
		{
			var level = PlanningRiskLevel(balance);
			if (level is not null) riskCounts[level]++;
			priorityCounts[balance.Priority] = priorityCounts.GetValueOrDefault(balance.Priority) + 1;
			if (balance.Priority is "critico" or "alto" or "regularizacion") planning.Add(balance);
			// Vencidos/Acumulados: DíasVencido ya excluye los acumulados, así que se suman sin duplicar.
			daysRisk["vencido"] += balance.DaysVencido + balance.DiasAcumulados;
			daysRisk["por_vencer"] += balance.DaysCritico + balance.DaysAlerta;
			daysRisk["normal"] += Math.Max(0m, balance.DaysPending - balance.DaysCritico - balance.DaysAlerta);
			totalPendingDays += balance.DaysPending;
			totalSoonToExpireDays += balance.DaysSoonToExpire;
			members.Add(new VacationDashboardMemberDto(balance.EmployeeId, balance.FullName, balance.Priority,
				balance.DaysPending, balance.DaysVencido, balance.DaysCritico + balance.DaysAlerta,
				balance.UpcomingExpiration ?? balance.NextExpiration, balance.DiasPrioritarios,
				balance.DiasHistoricosPrioritarios, balance.PrioridadVencimiento, balance.DiasAcumulados));
		}
		return new VacationDashboardDto(Members: members, TeamSize: balances.Count, TotalPendingDays: totalPendingDays, TotalSoonToExpireDays: totalSoonToExpireDays, MembersAtRisk: priorityCounts["critico"] + priorityCounts["alto"] + priorityCounts["regularizacion"], RiskCounts: riskCounts, TopCritical: (from vacationBalanceDto in planning
			orderby vacationBalanceDto.PriorityRank, vacationBalanceDto.DaysCritico descending, vacationBalanceDto.DaysAlerta descending, vacationBalanceDto.DaysVencido descending
			select vacationBalanceDto).Take(5).ToList(), PriorityCounts: priorityCounts, DaysRiskCounts: daysRisk, SoonToExpireWindowText: BuildSoonToExpireWindow(180), AtRiskBreakdown: BuildAtRiskBreakdown(priorityCounts));
	}

	private static string BuildSoonToExpireWindow(int alertDays)
	{
		if (alertDays % 30 == 0 && alertDays >= 30)
		{
			return (alertDays / 30 == 1) ? "Próximo mes" : $"Próximos {alertDays / 30} meses";
		}
		return (alertDays == 1) ? "Próximo día" : $"Próximos {alertDays} días";
	}

	private static string BuildAtRiskBreakdown(IReadOnlyDictionary<string, int> priorityCounts)
	{
		List<string> list = new List<string>();
		string[] array = new string[3] { "regularizacion", "critico", "alto" };
		foreach (string text in array)
		{
			int valueOrDefault = priorityCounts.GetValueOrDefault(text);
			if (valueOrDefault > 0)
			{
				string priorityLabel = VacationPriorityLabel.Of(text).ToLowerInvariant();
				list.Add(text == "regularizacion"
					? $"{valueOrDefault} en regularización"
					: $"{valueOrDefault} en riesgo {priorityLabel}");
			}
		}
		return (list.Count == 0) ? string.Empty : ("(" + string.Join(" y ", list) + ")");
	}

	public async Task<VacationDashboardFiltersDto> GetDashboardFiltersAsync(int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken))
	{
		VacationDashboardFiltersDto result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			List<Employee> team = await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken);
			int[] areaIds = (from employee in team
				where employee.AreaId.HasValue
				select employee.AreaId.Value).Distinct().ToArray();
			int[] cargoIds = (from employee in team
				where employee.CargoId.HasValue
				select employee.CargoId.Value).Distinct().ToArray();
			List<VacationFilterOptionDto> list = ((areaIds.Length != 0) ? (await (from area in db.Areas.AsNoTracking()
				where areaIds.Contains(area.AreaId)
				orderby area.Name
				select new VacationFilterOptionDto(area.AreaId, area.Name)).ToListAsync(cancellationToken)) : new List<VacationFilterOptionDto>());
			List<VacationFilterOptionDto> areas = list;
			List<VacationFilterOptionDto> list2 = ((cargoIds.Length != 0) ? (await (from cargo in db.Cargos.AsNoTracking()
				where cargoIds.Contains(cargo.CargoId)
				orderby cargo.Name
				select new VacationFilterOptionDto(cargo.CargoId, cargo.Name)).ToListAsync(cancellationToken)) : new List<VacationFilterOptionDto>());
			List<VacationFilterOptionDto> cargos = list2;
			HashSet<int> managerIds = team
				.Select(employee => employee.BossIdMap ?? employee.BossId)
				.Where(managerId => managerId.HasValue)
				.Select(managerId => managerId!.Value)
				.ToHashSet();
			List<VacationFilterOptionDto> groups = (from manager in team.Where(manager => managerIds.Contains(manager.EmployeeId)).OrderBy((Employee manager) => manager.FullName, StringComparer.CurrentCultureIgnoreCase)
				select new VacationFilterOptionDto(manager.EmployeeId, manager.FullName)).ToList();
			result = new VacationDashboardFiltersDto(areas, cargos, groups);
		}
		return result;
	}

	private static IEnumerable<Employee> FilterTeam(List<Employee> team, VacationDashboardFilterDto filter)
	{
		IEnumerable<Employee> filtered = team;
		if (filter.GroupEmployeeId is { } groupEmployeeId)
		{
			var childrenByManager = new Dictionary<int, List<Employee>>();
			foreach (var employee in team)
			{
				var managerId = employee.BossIdMap ?? employee.BossId;
				if (!managerId.HasValue) continue;
				if (!childrenByManager.TryGetValue(managerId.Value, out var children))
					childrenByManager[managerId.Value] = children = new List<Employee>();
				children.Add(employee);
			}

			var groupIds = new HashSet<int> { groupEmployeeId };
			var pending = new Queue<int>();
			pending.Enqueue(groupEmployeeId);
			while (pending.TryDequeue(out var managerId))
			{
				if (!childrenByManager.TryGetValue(managerId, out var children)) continue;
				foreach (var child in children)
					if (groupIds.Add(child.EmployeeId)) pending.Enqueue(child.EmployeeId);
			}
			filtered = filtered.Where(employee => groupIds.Contains(employee.EmployeeId));
		}
		if (filter.AreaId is { } areaId)
			filtered = filtered.Where(employee => employee.AreaId == areaId);
		if (filter.CargoId is { } cargoId)
			filtered = filtered.Where(employee => employee.CargoId == cargoId);
		return filtered;
	}

	public async Task<IReadOnlyList<VacationBalanceDto>> GetBalancesAsync(int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken))
	{
		var scopeKey = TeamScopeKey(bossEmployeeId, unrestricted);
		string cacheKey = $"vacations:balances:{scopeKey}:{clock.PeruToday():yyyyMMdd}";
		if (cache.TryGetValue<IReadOnlyList<VacationBalanceDto>>(cacheKey, out IReadOnlyList<VacationBalanceDto> cached) && cached != null)
		{
			logger.LogInformation("Saldos de planificación servidos desde caché. Jefe={BossEmployeeId}; filas={RowCount}.", bossEmployeeId, cached.Count);
			return cached;
		}
		var loadState = BalanceCacheLoads.GetOrAdd(scopeKey, static _ => new BalanceCacheLoadState());
		await loadState.Gate.WaitAsync(cancellationToken);
		try
		{
			if (cache.TryGetValue<IReadOnlyList<VacationBalanceDto>>(cacheKey, out cached) && cached != null)
				return cached;

			Ibr.Infrastructure.Integrations.FunctionalCacheKeyRegistry.Track(cacheKey,
			static key => AdvanceBalanceGenerationForCacheKey(key));
			var generation = Volatile.Read(ref loadState.Generation);
			var timer = System.Diagnostics.Stopwatch.StartNew();
			IReadOnlyList<VacationBalanceDto> balances = await ComputeBalancesAsync(bossEmployeeId, unrestricted, cancellationToken);
			Ibr.Infrastructure.Integrations.FunctionalCacheKeyRegistry.Track(cacheKey,
				balances.Select(balance => $"employee:{balance.EmployeeId}"),
				static key => AdvanceBalanceGenerationForCacheKey(key));
			lock (loadState.Sync)
			{
				if (loadState.Generation == generation)
					cache.Set(cacheKey, balances, TeamCacheDuration);
			}
			logger.LogInformation("Saldos de planificación calculados. Jefe={BossEmployeeId}; filas={RowCount}; duraciónMs={ElapsedMilliseconds}; cacheVersion={CacheVersion}.",
				bossEmployeeId, balances.Count, timer.ElapsedMilliseconds, generation);
			return balances;
		}
		finally
		{
			loadState.Gate.Release();
		}
	}

	public void InvalidateBalances(int bossEmployeeId, bool unrestricted)
	{
		var scopeKey = TeamScopeKey(bossEmployeeId, unrestricted);
		var key = $"vacations:balances:{scopeKey}:{clock.PeruToday():yyyyMMdd}";
		if (BalanceCacheLoads.TryGetValue(scopeKey, out var state))
			InvalidateBalanceCacheState(state, cache, key);
		else
			cache.Remove(key);
	}

	private static void AdvanceBalanceGenerationForCacheKey(object key)
	{
		if (key is not string cacheKey || !cacheKey.StartsWith("vacations:balances:", StringComparison.Ordinal)) return;
		var separator = cacheKey.LastIndexOf(':');
		if (separator <= "vacations:balances:".Length) return;
		var scopeKey = cacheKey["vacations:balances:".Length..separator];
		if (BalanceCacheLoads.TryGetValue(scopeKey, out var state))
		{
			lock (state.Sync) Interlocked.Increment(ref state.Generation);
		}
	}

	private static void InvalidateBalanceCacheState(BalanceCacheLoadState state, IMemoryCache cache, string key)
	{
		lock (state.Sync)
		{
			Interlocked.Increment(ref state.Generation);
			cache.Remove(key);
		}
	}

	private sealed class BalanceCacheLoadState
	{
		public readonly SemaphoreSlim Gate = new(1, 1);
		public readonly object Sync = new();
		public long Generation;
	}

	private static string TeamScopeKey(int bossEmployeeId, bool unrestricted)
	{
		return unrestricted ? "*" : bossEmployeeId.ToString(CultureInfo.InvariantCulture);
	}

	private async Task<IReadOnlyList<VacationBalanceDto>> ComputeBalancesAsync(
		int bossEmployeeId,
		bool unrestricted,
		CancellationToken cancellationToken,
		int? targetEmployeeId = null,
		IReadOnlySet<int>? includedEmployeeIds = null,
		bool targetScopeAlreadyValidated = false)
	{
		IReadOnlyList<VacationBalanceDto> result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			List<Employee> team = await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken,
				targetEmployeeId, targetScopeAlreadyValidated, includedEmployeeIds);
			if (team.Count == 0)
			{
				result = Array.Empty<VacationBalanceDto>();
			}
			else
			{
				int[] employeeIds = team.Select((Employee employee) => employee.EmployeeId).ToArray();
				List<VacationPeriod> periods = new List<VacationPeriod>();
				List<VacationRequest> requests = await (from request in db.VacationRequests.AsNoTracking()
					where employeeIds.Contains(request.EmployeeId) && (request.Status == "approved" || request.Status == "pre_approved") && request.RequiereAuditoria != (bool?)true
					select request).ToListAsync(cancellationToken);
				int[] bossIds = (from employee in team
					where (employee.BossIdMap ?? employee.BossId).HasValue
					select (employee.BossIdMap ?? employee.BossId).Value).Distinct().ToArray();
				Dictionary<int, string> dictionary = ((bossIds.Length != 0) ? (await (from employee in db.Employees.AsNoTracking()
					where bossIds.Contains(employee.EmployeeId)
					select employee).ToDictionaryAsync((Employee employee) => employee.EmployeeId, (Employee employee) => employee.FullName, cancellationToken)) : new Dictionary<int, string>());
				Dictionary<int, string> bosses = dictionary;
				IReadOnlyDictionary<int, VacationDefinition> definitions = definitionCache is not null
					? await definitionCache.GetAsync(cancellationToken)
					: await db.VacationDefinitions.AsNoTracking().ToDictionaryAsync((VacationDefinition definition) => definition.DefinitionId, cancellationToken);
				(from period in periods
					group period by period.EmployeeId).ToDictionary((IGrouping<int, VacationPeriod> group) => group.Key, (IGrouping<int, VacationPeriod> group) => group.ToList());
				Dictionary<int, List<VacationRequest>> requestsByEmployee = (from request in requests
					group request by request.EmployeeId).ToDictionary((IGrouping<int, VacationRequest> group) => group.Key, (IGrouping<int, VacationRequest> group) => group.ToList());
				var planningLedger = await LoadPlanningLedgerAsync(
					db, employeeIds, clock.PeruToday(), cancellationToken);
				Dictionary<int, IReadOnlyList<VacationLedgerFinal>> ledgerByEmployee = (from row in planningLedger.Rows
					group row by row.EmployeeId).ToDictionary((Func<IGrouping<int, VacationLedgerFinal>, int>)((IGrouping<int, VacationLedgerFinal> group) => group.Key), (Func<IGrouping<int, VacationLedgerFinal>, IReadOnlyList<VacationLedgerFinal>>)((IGrouping<int, VacationLedgerFinal> group) => group.ToList()));
				HashSet<int> requiresAudit = (await (from request in db.VacationRequests.AsNoTracking()
					where employeeIds.Contains(request.EmployeeId) && request.RequiereAuditoria == (bool?)true
					select request.EmployeeId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
				VacationSettingsDto config = settings.Current;
				DateOnly today = clock.PeruToday();
				var carryEnabled = CarryEnabled;
				DateOnly? cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);
				result = (from balance in team.Select((Employee employee) =>
					{
						List<VacationRequest> valueOrDefault = requestsByEmployee.GetValueOrDefault(employee.EmployeeId, new List<VacationRequest>());
						IReadOnlyList<VacationLedgerFinal> value;
						if (planningLedger.BlockedEmployees.Contains(employee.EmployeeId))
							return ComputeBalanceFromLedger(employee, Array.Empty<VacationLedgerFinal>(), valueOrDefault, true, bosses, today, carryEnabled);
						return (ledgerByEmployee.TryGetValue(employee.EmployeeId, out value) && value.Count > 0) ? ComputeBalanceFromLedger(employee, value, valueOrDefault, requiresAudit.Contains(employee.EmployeeId), bosses, today, carryEnabled) : ComputeBalance(employee, new List<VacationPeriod>(), valueOrDefault, requiresAudit.Contains(employee.EmployeeId), bosses, config.AlertDays, config.CriticalDays, today, definitions, carryEnabled, cutoff);
					})
					orderby balance.FullName
					select balance).ToList();
			}
		}
		return result;
	}

	public async Task<IReadOnlyList<VacationRequestDto>> GetTeamRequestsAsync(int bossEmployeeId, bool unrestricted, string? status, DateOnly? startFrom, DateOnly? startTo, string? employee = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		IReadOnlyList<VacationRequestDto> result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			IQueryable<VacationRequest> query = db.VacationRequests.AsNoTracking()
				.Where((VacationRequest request) => request.Employee.CompanyId == 2 && request.Employee.Status == "activo");
			if (unrestricted)
			{
				query = query.Where((VacationRequest request) => request.Employee.CompanyId == 2 && request.Employee.Status == "activo");
				goto IL_0334;
			}
			List<int> employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
			if (employeeIds.Count != 0)
			{
				query = query.Where((VacationRequest request) => employeeIds.Contains(request.EmployeeId));
				goto IL_0334;
			}
			result = Array.Empty<VacationRequestDto>();
			goto end_IL_00e4;
			IL_0334:
			if (!string.IsNullOrWhiteSpace(employee))
			{
				string[] terms = employee.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				query = terms.Aggregate(query, (IQueryable<VacationRequest> current, string part) => current.Where((VacationRequest request) => request.Employee.FullName.Contains(part) || request.Employee.Email.Contains(part)));
			}
			string text = status?.Trim().ToLowerInvariant();
			if (1 == 0)
			{
			}
			IQueryable<VacationRequest> queryable = text switch
			{
				"aprobado" => query.Where((VacationRequest request) => request.Status == "approved"), 
				"solicitado" => query.Where((VacationRequest request) => PendingStatuses.Contains(request.Status)), 
				"rechazado" => query.Where((VacationRequest request) => request.Status == "rejected"), 
				_ => query, 
			};
			if (1 == 0)
			{
			}
			query = queryable;
			DateOnly from = default;
			int num;
			if (startFrom.HasValue)
			{
				from = startFrom.GetValueOrDefault();
				num = 1;
			}
			else
			{
				num = 0;
			}
			if (num != 0)
			{
				query = query.Where((VacationRequest request) => request.StartDate >= from);
			}
			DateOnly to = default;
			int num2;
			if (startTo.HasValue)
			{
				to = startTo.GetValueOrDefault();
				num2 = 1;
			}
			else
			{
				num2 = 0;
			}
			if (num2 != 0)
			{
				query = query.Where((VacationRequest request) => request.StartDate <= to);
			}
			result = await (from request in query
				orderby request.StartDate descending, request.Employee.FullName
				select new VacationRequestDto(request.VacationId, request.EmployeeId, request.Employee.FullName, request.Employee.Email, request.StartDate, request.EndDate, request.CalendarDays, request.WorkingDays, request.Status, request.VacationTypeId, request.RequestedAt, request.ApprovedAt, request.RequiereAuditoria ?? false, request.FechaDeteccionAnulacion)).ToListAsync(cancellationToken);
			end_IL_00e4:;
		}
		return result;
	}

	public async Task<IReadOnlyList<VacationPendingPlanningRequestDto>> GetPendingPlanningRequestsAsync(
		int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default)
	{
		await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		List<int> employeeIds = unrestricted
			? await db.Employees.AsNoTracking()
				.Where(employee => employee.CompanyId == 2 && employee.Status == "activo")
				.Select(employee => employee.EmployeeId).ToListAsync(cancellationToken)
			: await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
		if (employeeIds.Count == 0) return [];

		var activeRequests = await db.VacationRequests.AsNoTracking()
			.Where(request => employeeIds.Contains(request.EmployeeId) && request.VacationId > 0
				&& request.Employee.CompanyId == 2 && request.Employee.Status == "activo"
				&& request.RequiereAuditoria != true
				&& request.Status != "rejected" && request.Status != "cancelled" && request.Status != "canceled")
			.Select(request => new
			{
				request.VacationId, request.EmployeeId, EmployeeName = request.Employee.FullName,
				EmployeeEmail = request.Employee.Email, request.StartDate, request.EndDate,
				request.CalendarDays, request.WorkingDays, request.Status
			})
			.ToListAsync(cancellationToken);
		var planEntities = await db.VacationPlans.AsNoTracking()
			.Where(plan => employeeIds.Contains(plan.EmployeeId) && plan.DeletedAt == null)
			.ToListAsync(cancellationToken);
		var plans = planEntities.Where(plan => !VacationPlanOrigin.IsAutoGenerated(plan))
			.Select(plan => new
			{
				plan.Id, plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta, plan.SolicitudId
			})
			.ToList();

		var pending = activeRequests.Where(request => PendingStatuses.Contains(request.Status)).ToList();
		return pending
			.Select(request =>
			{
				var linked = plans.Where(plan => plan.SolicitudId == request.VacationId
					&& plan.EmployeeId == request.EmployeeId).ToList();
				var plan = linked.Count == 1 ? linked[0] : null;
				if (plan is null)
				{
					var exactPlans = plans.Where(candidate => candidate.EmployeeId == request.EmployeeId
						&& candidate.FechaInicioPropuesta == request.StartDate
						&& candidate.FechaFinPropuesta == request.EndDate).ToList();
					var exactRequests = activeRequests.Count(candidate => candidate.EmployeeId == request.EmployeeId
						&& candidate.StartDate == request.StartDate && candidate.EndDate == request.EndDate);
					if (exactPlans.Count == 1 && exactRequests == 1) plan = exactPlans[0];
				}

				var matchStatus = plan is null
					? VacationPlanningRequestMatchStatus.Unplanned
					: plan.FechaInicioPropuesta == request.StartDate && plan.FechaFinPropuesta == request.EndDate
						? VacationPlanningRequestMatchStatus.Planned
						: linked.Count == 1
							? VacationPlanningRequestMatchStatus.DifferentDates
							: VacationPlanningRequestMatchStatus.Unplanned;
				return new VacationPendingPlanningRequestDto(
					request.VacationId, request.EmployeeId, request.EmployeeName, request.EmployeeEmail,
					request.StartDate, request.EndDate, request.CalendarDays, request.WorkingDays,
					request.Status, plan?.Id,
					matchStatus == VacationPlanningRequestMatchStatus.DifferentDates ? plan?.FechaInicioPropuesta : null,
					matchStatus == VacationPlanningRequestMatchStatus.DifferentDates ? plan?.FechaFinPropuesta : null,
					matchStatus);
			})
			.OrderBy(request => request.StartDate)
			.ThenBy(request => request.EmployeeName)
			.ThenBy(request => request.VacationId)
			.ToList();
	}

	public async Task<EmployeeVacationDto?> GetMemberPeriodsAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (targetEmployeeId <= 0)
		{
			return null;
		}
		if (!unrestricted)
		{
			await using IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
			if (!(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(targetEmployeeId))
			{
				return null;
			}
		}
		return await adminService.GetEmployeeVacationsAsync(targetEmployeeId, cancellationToken);
	}

	public async Task<VacationColaboradorResumenDto?> GetColaboradorResumenAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken), bool includeAudit = true)
	{
		if (targetEmployeeId <= 0)
		{
			return null;
		}
		// El detalle necesita el saldo de una persona, no la materialización de todo el equipo.
		IReadOnlyList<VacationBalanceDto> targetBalances = Array.Empty<VacationBalanceDto>();
		VacationBalanceDto? ledgerBalance = null;
		VacationColaboradorResumenDto result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(targetEmployeeId))
			{
				result = null;
			}
			else
			{
				var employee = await (from candidate in db.Employees.AsNoTracking()
					where candidate.EmployeeId == targetEmployeeId && candidate.CompanyId == 2
					select new
					{
						EmployeeId = candidate.EmployeeId,
						FullName = candidate.FullName,
						Email = candidate.Email,
						HireDate = candidate.HireDate,
						Status = candidate.Status,
						SaldoActualBuk = candidate.SaldoActualBuk,
						Cargo = ((candidate.Cargo != null) ? candidate.Cargo.Name : null),
						Area = ((candidate.Area != null) ? candidate.Area.Name : null)
					}).FirstOrDefaultAsync(cancellationToken);
				if (employee == null)
				{
					result = null;
				}
				else
				{
					if (string.Equals(employee.Status, "activo", StringComparison.OrdinalIgnoreCase))
					{
						targetBalances = await ComputeBalancesAsync(
							bossEmployeeId, unrestricted, cancellationToken, targetEmployeeId,
							targetScopeAlreadyValidated: true);
						ledgerBalance = targetBalances.FirstOrDefault(balance => balance.EmployeeId == targetEmployeeId);
					}
					EmployeeVacationDto vacations = await adminService.GetEmployeeVacationsAsync(targetEmployeeId, cancellationToken);
					bool esMaster = vacations?.EsLedgerMaestro ?? false;
					VacationSettingsDto config = settings.Current;
					DateOnly today = clock.PeruToday();
					decimal disponibles = 0m;
					decimal vencidos = 0m;
					decimal acumulados = 0m;
					DateOnly? proximaFecha = null;
					List<(VacationPeriodResumenDto Dto, int Anio, bool EsAjuste, DateOnly Inicio)> periodos = new List<(VacationPeriodResumenDto, int, bool, DateOnly)>();
					DateOnly vencimiento = default;
					DateOnly expirationLabel = default;
					DateOnly? expirationDate;
					foreach (VacationPeriodDto period in vacations?.Periods ?? Array.Empty<VacationPeriodDto>())
					{
						bool esAjuste = period.EarnedDays < 0m;
						decimal saldo = (esAjuste ? 0m : Math.Max(0m, period.RemainingDays));
						string estado;
						if (esAjuste)
						{
							estado = "ajustado";
						}
						else if (period.EsVencidasPorBuk && string.Equals(period.TipoBolsa, "prioritaria", StringComparison.OrdinalIgnoreCase))
						{
							estado = "prioritaria";
						}
						else if (period.EsVencidasPorBuk)
						{
							estado = "vencido";
						}
						else if (period.RemainingDays <= 0m)
						{
							estado = "agotado";
						}
						else if (period.EsTransferido)
						{
							estado = "transferido";
						}
						else
						{
							expirationDate = period.ExpirationDate;
							int num;
							if (expirationDate.HasValue)
							{
								vencimiento = expirationDate.GetValueOrDefault();
								num = 1;
							}
							else
							{
								num = 0;
							}
							if (num == 0)
							{
								if (period.EsNoVencible)
								{
									estado = "no_vence";
									disponibles += saldo;
								}
								else
								{
									estado = "disponible";
									disponibles += saldo;
								}
							}
							else if (esMaster)
							{
								disponibles += saldo;
								estado = "disponible";
							}
							else if (vencimiento < today)
							{
								estado = "transferido";
							}
							else
							{
								disponibles += saldo;
								if (vencimiento <= today.AddDays(config.CriticalDays))
								{
									estado = "critico";
								}
								else
								{
									estado = ((vencimiento <= today.AddDays(config.AlertDays)) ? "por_vencer" : "disponible");
								}
							}
						}
						bool anioCompleto = period.PeriodEndDate.DayNumber - period.PeriodStartDate.DayNumber + 1 >= 365;
						int labelEndYear = period.PeriodEndDate.Year;
						int num2;
						if (period.PeriodEndDate.Year == period.PeriodStartDate.Year)
						{
							expirationDate = period.ExpirationDate;
							if (expirationDate.HasValue)
							{
								expirationLabel = expirationDate.GetValueOrDefault();
								num2 = ((expirationLabel.Year > period.PeriodStartDate.Year) ? 1 : 0);
								goto IL_0a8d;
							}
						}
						num2 = 0;
						goto IL_0a8d;
						IL_0a8d:
						if (num2 != 0)
						{
							labelEndYear = expirationLabel.Year;
						}
						string periodoLabel;
						if (anioCompleto)
						{
							periodoLabel = ((period.PeriodStartDate.Year == labelEndYear) ? period.PeriodStartDate.Year.ToString() : $"{period.PeriodStartDate.Year} - {labelEndYear}");
						}
						else
						{
							periodoLabel = "Ajuste Especial";
						}
						if (1 == 0)
						{
						}
						string text;
						switch (estado)
						{
						case "prioritaria":
							text = "prioritaria";
							break;
						case "vencido":
							text = "vencido";
							break;
						case "critico":
						case "por_vencer":
							text = "por_vencer";
							break;
						default:
							text = "normal";
							break;
						}
						if (1 == 0)
						{
						}
						string clasificacion = text;
						periodos.Add((new VacationPeriodResumenDto(period.PeriodId, periodoLabel, period.EarnedDays, period.UsedDays, period.RemainingDays, period.ExpirationDate, period.IsProportional, estado, period.DefinitionName, period.EsNoVencible, period.EsVencidasPorBuk, clasificacion, period.EsTransferido, period.Allocations, period.TipoBolsa), period.PeriodStartDate.Year, esAjuste, period.PeriodStartDate));
					}
					List<(DateOnly Expiration, decimal Days)> tramosPorVencer = UpcomingTranches((from row in vacations?.Periods ?? Array.Empty<VacationPeriodDto>()
						where !row.EsVencidasPorBuk
						select (ExpirationDate: row.ExpirationDate, esMaster ? row.RemainingDays : row.EarnedDays)).ToList(), esMaster ? new decimal?(vacations.DiasNormales + vacations.DiasTruncas) : employee.SaldoActualBuk, today);
					decimal proximos = 0m;
					decimal criticos = 0m;
					foreach (var (vencimientoTramo, diasTramo) in tramosPorVencer)
					{
						if (vencimientoTramo <= today.AddDays(config.AlertDays))
						{
							proximos += diasTramo;
						}
						if (vencimientoTramo <= today.AddDays(config.CriticalDays))
						{
							criticos += diasTramo;
						}
						int num3;
						if (proximaFecha.HasValue)
						{
							DateOnly value = vencimientoTramo;
							expirationDate = proximaFecha;
							num3 = ((value < expirationDate) ? 1 : 0);
						}
						else
						{
							num3 = 1;
						}
						if (num3 != 0)
						{
							proximaFecha = vencimientoTramo;
						}
					}
					List<VacationPeriodResumenDto> periodosOrdenados = (from item in periodos
						orderby item.Anio, item.EsAjuste ? 1 : 0, item.Inicio
						select item.Dto).ToList();
					IQueryable<VacationRequest> solicitudesQuery = from request in db.VacationRequests.AsNoTracking()
						where request.EmployeeId == targetEmployeeId && request.RequiereAuditoria != (bool?)true
						select request;
					expirationDate = employee.HireDate;
					DateOnly hireDate = default;
					int num4;
					if (expirationDate.HasValue)
					{
						hireDate = expirationDate.GetValueOrDefault();
						num4 = 1;
					}
					else
					{
						num4 = 0;
					}
					if (num4 != 0)
					{
						solicitudesQuery = solicitudesQuery.Where((VacationRequest request) => request.StartDate >= hireDate);
					}
					List<VacationRequestDto> solicitudes = await (from request in solicitudesQuery
						orderby request.StartDate descending
						select new VacationRequestDto(request.VacationId, request.EmployeeId, employee.FullName, employee.Email, request.StartDate, request.EndDate, request.CalendarDays, request.WorkingDays, request.Status, request.VacationTypeId, request.RequestedAt, request.ApprovedAt, request.RequiereAuditoria ?? false, request.FechaDeteccionAnulacion)).ToListAsync(cancellationToken);
					var bukEvidence = await db.PeriodosApiBuk.AsNoTracking()
						.Where(row => row.EmployeeId == targetEmployeeId)
						.ToListAsync(cancellationToken);
					decimal? bukSaldoDisponible = null;
					var ambiguousBukEvidence = bukEvidence
						.GroupBy(row => (row.PeriodStartDate, row.VacationDefinitionId, row.IsProportional, row.Compensated))
						.Any(group => group.Count() > 1);
					if (bukEvidence.Count > 0 && !ambiguousBukEvidence)
					{
						var bukDefinitions = definitionCache is not null
							? await definitionCache.GetAsync(cancellationToken)
							: await db.VacationDefinitions.AsNoTracking()
								.ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
						var bukPeriods = bukEvidence.Select(row =>
						{
							var bag = BukDefinitionBag.Of(row.VacationDefinitionId, row.IsProportional,
								row.VacationDefinitionId is { } definitionId ? bukDefinitions.GetValueOrDefault(definitionId) : null);
							return new VacationPeriod
							{
								PeriodId = row.Id,
								EmployeeId = row.EmployeeId,
								PeriodStartDate = row.PeriodStartDate,
								PeriodEndDate = row.PeriodEndDate ?? row.PeriodStartDate.AddYears(1).AddDays(-1),
								EarnedDays = row.EarnedDays,
								IsProportional = row.IsProportional,
								EarnedAt = row.EarnedAt,
								Compensated = row.Compensated,
								ExpirationDate = row.ExpirationDate,
								VacationDefinitionId = row.VacationDefinitionId,
								BagType = bag switch
								{
									BukDefinitionBag.Vencidas => VacationBagType.Priority,
									BukDefinitionBag.Truncas => VacationBagType.Truncated,
									_ => VacationBagType.Normal
								},
								Origin = VacationPeriodOrigin.Api
							};
						}).ToList();
					var cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);
					bukSaldoDisponible = VacationFifoEngine.Compute(
						bukPeriods, await solicitudesQuery.ToListAsync(cancellationToken),
						bukDefinitions, today, cutoff).Pending;
					}
					IReadOnlyList<VacationLedgerRowDto> ledger = includeAudit
						? await GetLedgerAuditRowsAsync(db, targetEmployeeId, cancellationToken)
						: Array.Empty<VacationLedgerRowDto>();
					var officialSnapshot = await LoadPlanningLedgerAsync(db, [targetEmployeeId], today, cancellationToken);
					var officialComposition = officialSnapshot.BlockedEmployees.Contains(targetEmployeeId)
						? null
						: await GetPlanContextCoreAsync(bossEmployeeId, targetEmployeeId, unrestricted,
							reconcilePlanning: false, cancellationToken, balanceSnapshot: targetBalances,
							planningLedgerSnapshot: officialSnapshot);
					disponibles = (esMaster ? (vacations.DiasNormales + vacations.DiasTruncas) : (vacations?.CurrentBalance ?? Math.Max(0m, disponibles)));
					vencidos = (esMaster ? vacations.DiasPrioritarios : (vacations?.CajaBDisponible ?? vencidos));
					if (ledgerBalance is not null)
					{
						disponibles = Math.Max(0m, ledgerBalance.DaysPending - ledgerBalance.DiasPorVencer);
						proximos = ledgerBalance.DiasPorVencer;
						criticos = ledgerBalance.DaysCritico;
						vencidos = ledgerBalance.DaysVencido;
						acumulados = ledgerBalance.DiasAcumulados;
						proximaFecha = ledgerBalance.NextExpiration ?? proximaFecha;
					}
					var (reservations, saldoDisponible) = ComputeOfficialAvailability(
						officialSnapshot,
						targetEmployeeId,
						Math.Max(0m, disponibles + proximos + vencidos + acumulados));
					int employeeId = employee.EmployeeId;
					string fullName = employee.FullName;
					string email = employee.Email;
					string cargo = employee.Cargo;
					string area = employee.Area;
					DateOnly? hireDate2 = employee.HireDate;
					decimal diasDisponibles = disponibles;
					decimal diasProximosAVencer = proximos;
					DateOnly? fechaVencimientoProxima = proximaFecha;
					int? diasFaltantesParaVencer = ((!proximaFecha.HasValue) ? ((int?)null) : new int?(proximaFecha.GetValueOrDefault().DayNumber - today.DayNumber));
					decimal diasVencidos = vencidos;
					decimal diasAcumulando = Math.Max(0m, disponibles - proximos);
					List<VacationPeriodResumenDto> periodos2 = periodosOrdenados;
					List<VacationRequestDto> solicitudes2 = solicitudes;
					decimal diasCriticos = criticos;
					string nivelRiesgo;
					if (criticos > 0m)
					{
						nivelRiesgo = "critico";
					}
					else
					{
						nivelRiesgo = ((proximos > 0m) ? "alerta" : "normal");
					}
					result = new VacationColaboradorResumenDto(employeeId, fullName, email, cargo, area, hireDate2, diasDisponibles, diasProximosAVencer, fechaVencimientoProxima, diasFaltantesParaVencer, diasVencidos, diasAcumulando, periodos2, solicitudes2, diasCriticos, nivelRiesgo, vacations?.BukLegales, vacations?.BukLegalesVencidas, vacations?.CajaADisponible ?? disponibles, vacations?.CajaBDisponible ?? vencidos, vacations?.DescuadreCajaB, vacations?.DiasPrioritarios ?? 0m, vacations?.DiasNormales ?? 0m, vacations?.DiasTruncas ?? 0m, vacations?.DiasHistoricosPrioritarios ?? 0m, vacations?.PrioridadVencimiento, acumulados, includeAudit ? ledger : null, officialComposition, bukSaldoDisponible, reservations, saldoDisponible);
				}
			}
		}
		return result;
	}

	public async Task<IReadOnlyList<VacationLedgerRowDto>> GetLedgerSaldoPeriodosAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (targetEmployeeId <= 0) return Array.Empty<VacationLedgerRowDto>();
		await using IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(targetEmployeeId))
		{
			return Array.Empty<VacationLedgerRowDto>();
		}

		if (planningLedgerReader is OfficialV2PlanningLedgerReader)
			return await GetLedgerAuditRowsAsync(db, targetEmployeeId, cancellationToken);

		return await (from row in db.LedgerFinales.AsNoTracking()
			where row.EmployeeId == targetEmployeeId && row.IsCurrent && row.PendingBalance != 0m
			orderby row.PeriodStartDate
			select new VacationLedgerRowDto(
				row.Id,
				row.Period,
				row.BagType,
				row.EarnedDays,
				row.TakenDays,
				row.ExpiredDays,
				row.TruncatedDays,
				row.AccumulatedDays,
				row.PendingBalance,
				row.MaxUseDate,
				row.PeriodStartDate,
				row.PeriodEndDate,
				row.CompensatedDays)).ToListAsync(cancellationToken);
	}

	public async Task<VacationPlanningAvailabilityDto?> SimularDisponibilidadAsync(
		int bossEmployeeId,
		int targetEmployeeId,
		DateOnly start,
		DateOnly end,
		bool unrestricted,
		int? excludePlanId = null,
		CancellationToken cancellationToken = default,
		int? excludeVacationId = null)
	{
		if (targetEmployeeId <= 0 || fractionationService is null) return null;
		await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(targetEmployeeId))
			return null;

		var availability = new VacationPlanningAvailabilityService(fractionationService);
		var result = await availability.SimulateAsync(
			targetEmployeeId,
			start,
			end,
			clock.PeruToday(),
			excludePlanId is { } id ? [id] : [],
			cancellationToken,
			excludeVacationId);
		if (excludePlanId is { } planId)
		{
			var rows = await db.VacationFractionationAttributions.AsNoTracking()
				.Where(row => row.EmployeeId == targetEmployeeId
					&& row.OriginType == VacationFractionationOriginType.Plan
					&& row.OriginId == planId)
				.ToListAsync(cancellationToken);
			result = result with { ExistingAllocation = ReadPersistedPlanAllocation(rows) };
		}
		return result;
	}

	private static IReadOnlyList<VacationPlanningAllocationLeg> ReadPersistedPlanAllocation(
		IReadOnlyList<VacationFractionationAttributionRecord> rows)
	{
		var result = new List<VacationPlanningAllocationLeg>();
		foreach (var row in rows)
		{
			if (string.IsNullOrWhiteSpace(row.EvidenceJson)) continue;
			try
			{
				using var json = JsonDocument.Parse(row.EvidenceJson);
				if (json.RootElement.ValueKind != JsonValueKind.Array) continue;
				foreach (var item in json.RootElement.EnumerateArray())
				{
					if (!TryProperty(item, "period", out var period)
						|| !TryProperty(item, "startDate", out var start)
						|| !TryProperty(item, "endDate", out var end)
						|| !TryProperty(item, "policy", out var policy)
						|| !DateOnly.TryParse(start.GetString(), out var startDate)
						|| !DateOnly.TryParse(end.GetString(), out var endDate)
						|| !TryEnum(policy, out VacationFractionationPolicy parsedPolicy))
						continue;
					VacationFractionationBlock parsedBlock;
					try { parsedBlock = VacationFractionationPersistenceMap.BlockFromDb(row.Block); }
					catch (InvalidOperationException) { continue; }
					var days = endDate.DayNumber - startDate.DayNumber + 1;
					result.Add(new VacationPlanningAllocationLeg(
						period.GetString() ?? row.EarningPeriodId,
						row.VinculoLaboralId,
						row.EarningPeriodId,
						parsedPolicy,
						parsedBlock,
						days,
						startDate,
						endDate));
				}
			}
			catch (JsonException)
			{
				return [];
			}
		}
		return result.OrderBy(leg => leg.StartDate).ToList();
	}

	private static bool TryProperty(JsonElement element, string name, out JsonElement value)
	{
		if (element.TryGetProperty(name, out value)) return true;
		foreach (var property in element.EnumerateObject())
			if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				value = property.Value;
				return true;
			}
		value = default;
		return false;
	}

	private static bool TryEnum<TEnum>(JsonElement element, out TEnum value) where TEnum : struct, Enum
	{
		if (element.ValueKind == JsonValueKind.String
			&& Enum.TryParse(element.GetString(), true, out value)) return true;
		if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var numeric))
		{
			value = (TEnum)Enum.ToObject(typeof(TEnum), numeric);
			return Enum.IsDefined(value);
		}
		value = default;
		return false;
	}

	private async Task<IReadOnlyList<VacationLedgerRowDto>> GetLedgerAuditRowsAsync(IbrDbContext db, int employeeId, CancellationToken cancellationToken)
	{
		if (planningLedgerReader is OfficialV2PlanningLedgerReader)
		{
			var snapshot = await planningLedgerReader.LoadAsync(
				db, [employeeId], clock.PeruToday(), cancellationToken);
			return snapshot.Rows
				.Where(row => row.EmployeeId == employeeId && row.IsCurrent)
				.Select(row => new VacationLedgerRowDto(
					row.Id,
					row.Period,
					row.BagType,
					row.EarnedDays,
					row.TakenDays,
					row.ExpiredDays,
					row.TruncatedDays,
					row.AccumulatedDays,
					row.PendingBalance,
					row.MaxUseDate,
					row.PeriodStartDate,
					row.PeriodEndDate,
					row.CompensatedDays))
				.OrderBy(row => row.InicioPeriodo ?? DateOnly.MaxValue)
				.ThenBy(row => row.Periodo, StringComparer.OrdinalIgnoreCase)
				.ThenBy(row => row.Tipo, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		return await (from row in db.LedgerFinales.AsNoTracking()
			where row.EmployeeId == employeeId && row.IsCurrent
			orderby row.PeriodStartDate ?? DateOnly.MaxValue, row.Period, row.BagType
			select new VacationLedgerRowDto(
				row.Id,
				row.Period,
				row.BagType,
				row.EarnedDays,
				row.TakenDays,
				row.ExpiredDays,
				row.TruncatedDays,
				row.AccumulatedDays,
				row.PendingBalance,
				row.MaxUseDate,
				row.PeriodStartDate,
				row.PeriodEndDate,
				row.CompensatedDays)).ToListAsync(cancellationToken);
	}

	public async Task<VacationPlanResult> PlanificarAsync(int bossEmployeeId, int targetEmployeeId, DateOnly start, DateOnly end, bool unrestricted, string? observaciones = null, string? createdByEmail = null, CancellationToken cancellationToken = default(CancellationToken), IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null, bool deferIndicatorSnapshots = false)
	{
		var result = await PlanificarIntentoAsync(bossEmployeeId, targetEmployeeId, start, end, unrestricted,
			observaciones, createdByEmail, cancellationToken, allocation, deferIndicatorSnapshots);
		if (result.Succeeded) InvalidateBalances(bossEmployeeId, unrestricted);
		return result;
	}

	private async Task<VacationPlanResult> PlanificarIntentoAsync(int bossEmployeeId, int targetEmployeeId, DateOnly start, DateOnly end, bool unrestricted, string? observaciones = null, string? createdByEmail = null, CancellationToken cancellationToken = default(CancellationToken), IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null, bool deferIndicatorSnapshots = false)
	{
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		await using var planningWrite = vacationPlanningGate is null
			? NoopAsyncDisposable.Instance
			: await vacationPlanningGate.EnterPlanningWriteAsync(cancellationToken);
		if (writeGuard != null)
		{
			await writeGuard.EnsureCanWriteAsync(cancellationToken);
		}
		if (targetEmployeeId <= 0)
		{
			return new VacationPlanResult(false, null, "Colaborador no válido.");
		}
		await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		var attempt = 0;
		return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
		{
			if (attempt++ > 0)
			{
				db.ChangeTracker.Clear();
				if (allocation is not null
					&& await FindCommittedPlanAsync(db, targetEmployeeId, start, end, bossEmployeeId,
						createdByEmail, allocation, expectedPlanId: null, cancellationToken) is { } committedPlanId)
					return new VacationPlanResult(true, committedPlanId);
			}
			VacationPlanResult result;
			if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(targetEmployeeId))
			{
				result = new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
			}
			else
			{
				DateOnly today = clock.PeruToday();
				if (start < today)
				{
					result = new VacationPlanResult(false, null, "La fecha de inicio no puede ser anterior a hoy.");
				}
				else if (end < start)
				{
					result = new VacationPlanResult(false, null, "La fecha de fin no puede ser anterior al inicio.");
				}
				else if (end.DayNumber - start.DayNumber + 1 > 366)
				{
					result = new VacationPlanResult(false, null, "El rango no puede superar un año.");
				}
				else
				{
					if (await db.Employees.AsNoTracking().FirstOrDefaultAsync((Employee candidate) => candidate.EmployeeId == targetEmployeeId && candidate.CompanyId == 2 && candidate.Status == "activo", cancellationToken) == null)
					{
						result = new VacationPlanResult(false, null, "El colaborador no existe o no está activo en IBR Perú.");
					}
					else if (await db.VacationRequests.AnyAsync((VacationRequest request) => request.EmployeeId == targetEmployeeId && request.Status != "rejected" && request.RequiereAuditoria != (bool?)true && request.StartDate <= end && request.EndDate >= start, cancellationToken))
					{
						result = new VacationPlanResult(false, null, "El colaborador ya tiene una solicitud en Buk que cruza esas fechas.");
					}
					else if (await db.VacationPlans.AnyAsync((VacationPlan vacationPlan3) => vacationPlan3.EmployeeId == targetEmployeeId && vacationPlan3.FechaInicioPropuesta <= end && vacationPlan3.FechaFinPropuesta >= start, cancellationToken))
					{
						result = new VacationPlanResult(false, null, "El colaborador ya tiene un plan que cruza esas fechas.");
					}
					else
					{
						string notes = (string.IsNullOrWhiteSpace(observaciones) ? null : observaciones.Trim());
						if (notes != null && notes.Length > 500)
						{
							result = new VacationPlanResult(false, null, "Las observaciones no pueden superar 500 caracteres.");
						}
						else
						{
							var prevalidatedSimulation = allocation is null
								? await SimularPlanAsync(bossEmployeeId, targetEmployeeId, unrestricted, start, end,
									null, db, cancellationToken)
								: null;
							await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
							var applicationLockTimer = System.Diagnostics.Stopwatch.StartNew();
							if (allocation is not null)
								await VacationFractionationConcurrencyLocks.LockForPlanWriteAsync(
					db, targetEmployeeId, allocation, cancellationToken);
							logger.LogInformation("[Planificación] application_locks_ms={ElapsedMs} employee={EmployeeId}", applicationLockTimer.ElapsedMilliseconds, targetEmployeeId);

							var finalValidationTimer = System.Diagnostics.Stopwatch.StartNew();
							string? pisoError = await ValidarPisoAsync(
								db, bossEmployeeId, targetEmployeeId, unrestricted, clock.PeruToday(),
				[new BloqueSimulacion(start, end)], Array.Empty<int>(), cancellationToken,
				applyMpavMinimum: false);
							if (pisoError is not null)
							{
								result = new VacationPlanResult(false, null, pisoError);
								return result;
							}

							var availabilityTimer = System.Diagnostics.Stopwatch.StartNew();
							var distribution = await ValidateAvailabilityAndResolveAsync(
								db, targetEmployeeId, start, end, allocation, [], cancellationToken);
							logger.LogInformation("[Planificación] availability_resolve_ms={ElapsedMs} employee={EmployeeId}", availabilityTimer.ElapsedMilliseconds, targetEmployeeId);
							if (distribution.Error is not null)
								return new VacationPlanResult(false, null, distribution.Error);
							var temporalTimer = System.Diagnostics.Stopwatch.StartNew();
							var temporalPriority = await EvaluateTemporalPriorityAsync(
								db, targetEmployeeId, start, end, distribution.Legs, [], cancellationToken);
							logger.LogInformation("[Planificación] temporal_priority_ms={ElapsedMs} employee={EmployeeId}", temporalTimer.ElapsedMilliseconds, targetEmployeeId);
							if (temporalPriority is { IsAllowed: false })
								return new VacationPlanResult(false, null, temporalPriority.Message);

							var simulationTimer = System.Diagnostics.Stopwatch.StartNew();
							SimulacionPlanInterna simulacion = prevalidatedSimulation ?? await SimularPlanAsync(
				bossEmployeeId, targetEmployeeId, unrestricted, start, end, null, db, cancellationToken,
				failOnError: allocation is not null);
							logger.LogInformation("[Planificación] simulation_ms={ElapsedMs} employee={EmployeeId}", simulationTimer.ElapsedMilliseconds, targetEmployeeId);
							if (allocation is not null && simulacion.Falla)
								return new VacationPlanResult(false, null,
									"No se pudo completar la validación de disponibilidad y ritmo. El plan no fue guardado.");
							logger.LogInformation("[Planificación] final_validation_ms={ElapsedMs} employee={EmployeeId}", finalValidationTimer.ElapsedMilliseconds, targetEmployeeId);
														DateTime now = clock.UtcStamp();
							if (allocation is not null)
								await LockAllocationEligibilityAsync(db, targetEmployeeId, allocation, cancellationToken);
							var groups = distribution.Legs is null
								? [new PlanningPlanGroup(start, end, [])]
								: SplitAllocationIntoPlans(distribution.Legs, start, end);
							if (distribution.Legs is not null && attributionService is null)
								throw new InvalidOperationException("No está disponible el servicio de atribuciones de fraccionamiento.");
							var savedPlans = new List<VacationPlan>(groups.Count);
							var persistenceTimer = System.Diagnostics.Stopwatch.StartNew();
							try
							{
								foreach (var group in groups)
								{
									int dias = group.End.DayNumber - group.Start.DayNumber + 1;
									var plan = new VacationPlan
									{
										EmployeeId = targetEmployeeId,
										FechaInicioPropuesta = group.Start,
										FechaFinPropuesta = group.End,
										DiasPropuestos = dias,
										Estado = "Pendiente",
										Observaciones = notes,
										DesgloseBolsas = await DesgloseBolsasAsync(db, targetEmployeeId, group.Start, dias, null, cancellationToken),
										CreatedAt = now,
										UpdatedAt = now,
										CreatedByEmail = string.IsNullOrWhiteSpace(createdByEmail) ? null : createdByEmail.Trim(),
										CreatedByEmployeeId = bossEmployeeId > 0 ? bossEmployeeId : null
									};
									db.VacationPlans.Add(plan);
									await db.SaveChangesAsync(cancellationToken);
									savedPlans.Add(plan);
									if (distribution.Legs is not null)
										await attributionService!.ReplacePlanDistributionAsync(
											db, plan, group.Legs, bossEmployeeId, createdByEmail, cancellationToken);
								}
																	await tx.CommitAsync(cancellationToken);
									logger.LogInformation("[Planificación] persistence_commit_ms={ElapsedMs} employee={EmployeeId} plans={PlanCount}", persistenceTimer.ElapsedMilliseconds, targetEmployeeId, savedPlans.Count);
							}
							catch (InvalidOperationException exception) when (
								exception.Message.Contains("capacidad del bloque", StringComparison.OrdinalIgnoreCase))
							{
								await tx.RollbackAsync(cancellationToken);
								return new VacationPlanResult(false, null,
									"La disponibilidad cambió mientras se guardaba el plan. Actualiza la disponibilidad y vuelve a intentarlo.");
							}
							var snapshotTimer = System.Diagnostics.Stopwatch.StartNew();
							if (!deferIndicatorSnapshots)
							{
								await RefrescarSnapshotAsync(targetEmployeeId, start, end);
								logger.LogInformation("[Planificación] refresh_snapshot_ms={ElapsedMs} employee={EmployeeId}", snapshotTimer.ElapsedMilliseconds, targetEmployeeId);
							}
							result = ExitoPlan(savedPlans[0].Id, simulacion, BuildPersistedPlans(savedPlans, groups));
						}
					}
				}
			}
		return result;
		});
	}

	private async Task<int?> FindCommittedPlanAsync(
		IbrDbContext db,
		int? employeeId,
		DateOnly start,
		DateOnly end,
		int actorEmployeeId,
		string? actorEmail,
		IReadOnlyList<VacationPlanningAllocationLeg> allocation,
		int? expectedPlanId,
		CancellationToken cancellationToken,
		int? expectedVacationId = null)
	{
		var groups = SplitAllocationIntoPlans(allocation, start, end);
		var committedIds = new List<int>(groups.Count);
		int? ownerEmployeeId = employeeId;
		for (var index = 0; index < groups.Count; index++)
		{
			var group = groups[index];
			var query = db.VacationPlans.AsNoTracking().Where(plan =>
				plan.FechaInicioPropuesta == group.Start && plan.FechaFinPropuesta == group.End);
			if (expectedVacationId is { } vacationId)
				query = query.Where(plan => plan.SolicitudId == vacationId && plan.Estado == VacationPlanStatus.Confirmado);
			if (index == 0 && expectedPlanId is { } expectedId)
				query = query.Where(plan => plan.Id == expectedId);
			else if (expectedPlanId is not null)
				query = query.Where(plan => plan.EmployeeId == ownerEmployeeId);
			else
				query = query.Where(plan => plan.EmployeeId == ownerEmployeeId
					&& plan.CreatedByEmployeeId == actorEmployeeId
					&& plan.CreatedByEmail == (string.IsNullOrWhiteSpace(actorEmail) ? null : actorEmail.Trim()));

			var plans = await query.OrderBy(plan => plan.Id).Take(2).ToListAsync(cancellationToken);
			if (plans.Count != 1 || (employeeId is { } expectedEmployeeId && plans[0].EmployeeId != expectedEmployeeId))
				return null;
			var candidate = plans[0];
			ownerEmployeeId ??= candidate.EmployeeId;
			var rows = await db.VacationFractionationAttributions.AsNoTracking().Where(row =>
				row.EmployeeId == candidate.EmployeeId
				&& row.OriginType == VacationFractionationOriginType.Plan
				&& row.OriginId == candidate.Id).ToListAsync(cancellationToken);
			if (!AllocationMatchesPersistedRows(group.Legs, rows)) return null;
			committedIds.Add(candidate.Id);
		}

		return committedIds.Count > 0 ? committedIds[0] : null;
	}
	private static bool AllocationMatchesPersistedRows(
		IReadOnlyList<VacationPlanningAllocationLeg> allocation,
		IReadOnlyList<VacationFractionationAttributionRecord> rows)
	{
		var expected = allocation.GroupBy(leg => (
			Vinculo: leg.VinculoLaboralId.Trim().ToUpperInvariant(),
			Earning: leg.EarningPeriodId.Trim().ToUpperInvariant(),
			Block: VacationFractionationPersistenceMap.BlockToDb(leg.Block)))
			.OrderBy(group => group.Key.Vinculo, StringComparer.Ordinal)
			.ThenBy(group => group.Key.Earning, StringComparer.Ordinal)
			.ThenBy(group => group.Key.Block, StringComparer.Ordinal)
			.ToList();
		if (rows.Count != expected.Count) return false;

		foreach (var group in expected)
		{
			var row = rows.SingleOrDefault(candidate =>
				string.Equals(candidate.VinculoLaboralId.Trim(), group.Key.Vinculo, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(candidate.EarningPeriodId.Trim(), group.Key.Earning, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(candidate.Block, group.Key.Block, StringComparison.OrdinalIgnoreCase));
			if (row is null || row.Days != group.Sum(leg => leg.Days) || string.IsNullOrWhiteSpace(row.EvidenceJson))
				return false;

			using var evidence = JsonDocument.Parse(row.EvidenceJson);
			if (evidence.RootElement.ValueKind != JsonValueKind.Array) return false;
			var persistedLegs = evidence.RootElement.EnumerateArray().Select(item => (
				Period: item.GetProperty("period").GetString(),
				Start: DateOnly.Parse(item.GetProperty("startDate").GetString()!, CultureInfo.InvariantCulture),
				End: DateOnly.Parse(item.GetProperty("endDate").GetString()!, CultureInfo.InvariantCulture),
				Days: item.GetProperty("days").GetInt32()))
				.OrderBy(leg => leg.Start).ThenBy(leg => leg.End).ToList();
			var requestedLegs = group.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate).ToList();
			if (persistedLegs.Count != requestedLegs.Count) return false;
			for (var index = 0; index < requestedLegs.Count; index++)
			{
				var persisted = persistedLegs[index];
				var requested = requestedLegs[index];
				if (!string.Equals(persisted.Period, requested.Period, StringComparison.OrdinalIgnoreCase)
					|| persisted.Start != requested.StartDate || persisted.End != requested.EndDate
					|| persisted.Days != requested.Days)
					return false;
			}
		}
		return true;
	}

	private async Task<string?> ValidarFraccionamientoAsync(
		int employeeId,
		DateOnly start,
		DateOnly end,
		int? excludePlanId,
		CancellationToken cancellationToken)
	{
		return await ValidarFraccionamientoAsync(employeeId, [(start, end)],
			excludePlanId is { } id ? [id] : [], cancellationToken);
	}

	private async Task<string?> ValidarFraccionamientoAsync(
		int employeeId,
		IReadOnlyList<(DateOnly Start, DateOnly End)> ranges,
		IReadOnlyCollection<int> excludePlanIds,
		CancellationToken cancellationToken)
	{
		if (fractionationService is null) return null;
		var availabilityService = new VacationPlanningAvailabilityService(fractionationService);
		foreach (var range in ranges)
		{
			var simulation = await availabilityService.SimulateAsync(
				employeeId, range.Start, range.End, clock.PeruToday(), excludePlanIds, cancellationToken);
			if (!simulation.IsCovered) return simulation.RejectionReason;
		}
		return null;
	}

	private async Task<VacationPlanningTemporalAssessment?> EvaluateTemporalPriorityAsync(
		IbrDbContext db,
		int employeeId,
		DateOnly start,
		DateOnly end,
		IReadOnlyList<VacationPlanningAllocationLeg>? allocation,
		IReadOnlyCollection<int> excludePlanIds,
		CancellationToken cancellationToken)
	{
		if (fractionationService is null) return null;
		var periods = await fractionationService.BuildAsync(
			db,
			[employeeId],
			clock.PeruToday(),
			includePersistedMetadata: true,
			cancellationToken: cancellationToken,
			excludePlanIds: excludePlanIds);
		return VacationPlanningTemporalPriority.Evaluate(
			clock.PeruToday(), start, end, periods, allocation);
	}

	private async Task<(string? Error, IReadOnlyList<VacationPlanningAllocationLeg>? Legs)> ResolveAllocationAsync(
		int employeeId,
		DateOnly start,
		DateOnly end,
		IReadOnlyList<VacationPlanningAllocationLeg>? requested,
		IReadOnlyCollection<int> excludePlanIds,
		CancellationToken cancellationToken)
	{
		if (requested is null) return (null, null);
		if (fractionationService is null)
			return ("No está disponible la validación de fraccionamiento para guardar esta distribución.", null);
		var availability = await new VacationPlanningAvailabilityService(fractionationService).SimulateAsync(
			employeeId, start, end, clock.PeruToday(), excludePlanIds, cancellationToken);
		if (!availability.IsCovered)
			return (availability.RejectionReason
				?? "La disponibilidad cambi\u00F3 mientras se guardaba el plan. Actualiza la disponibilidad y vuelve a intentarlo.", null);
		var desired = requested.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate).ToList();
		var matched = availability.Alternatives.FirstOrDefault(alternative =>
		{
			var legs = alternative.Legs.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate).ToList();
			return legs.SequenceEqual(desired);
		});
		return matched is null
			? ("La disponibilidad cambi\u00F3 mientras se guardaba el plan. Actualiza la disponibilidad y vuelve a intentarlo.", null)
			: (null, matched.Legs);
	}

	/// <summary>
	/// Valida cobertura de fraccionamiento y resuelve la distribución en una sola simulación de C4.
	/// Antes se ejecutaban dos simulaciones idénticas (validación y resolución) para el mismo rango.
	/// </summary>
	private async Task<(string? Error, IReadOnlyList<VacationPlanningAllocationLeg>? Legs)> ValidateAvailabilityAndResolveAsync(
		IbrDbContext db,
		int employeeId,
		DateOnly start,
		DateOnly end,
		IReadOnlyList<VacationPlanningAllocationLeg>? requested,
		IReadOnlyCollection<int> excludePlanIds,
		CancellationToken cancellationToken,
		int? excludeVacationId = null)
	{
		if (fractionationService is null)
		{
			return requested is null
				? (null, null)
				: ("No está disponible la validación de fraccionamiento para guardar esta distribución.", null);
		}

		var availability = await new VacationPlanningAvailabilityService(fractionationService).SimulateAsync(
			db, employeeId, start, end, clock.PeruToday(), excludePlanIds, cancellationToken, excludeVacationId);
		if (!availability.IsCovered)
		{
			// Sin distribución pedida se conserva el comportamiento previo de la validación:
			// un rechazo sin motivo no bloquea; con distribución se informa el motivo o el fallback.
			return requested is null
				? (availability.RejectionReason, null)
				: (availability.RejectionReason
					?? "La disponibilidad cambi\u00F3 mientras se guardaba el plan. Actualiza la disponibilidad y vuelve a intentarlo.", null);
		}

		if (requested is null) return (null, null);

		var desired = requested.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate).ToList();
		var matched = availability.Alternatives.FirstOrDefault(alternative =>
		{
			var legs = alternative.Legs.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate).ToList();
			return legs.SequenceEqual(desired);
		});
		return matched is null
			? ("La disponibilidad cambi\u00F3 mientras se guardaba el plan. Actualiza la disponibilidad y vuelve a intentarlo.", null)
			: (null, matched.Legs);
	}

	public async Task<VacationPlanResult> ActualizarPlanAsync(int bossEmployeeId, int planId, DateOnly start, DateOnly end, bool unrestricted, string? observaciones = null, CancellationToken cancellationToken = default(CancellationToken), IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null, bool deferIndicatorSnapshots = false)
	{
		var result = await ActualizarPlanIntentoAsync(bossEmployeeId, planId, start, end, unrestricted,
			observaciones, cancellationToken, allocation, deferIndicatorSnapshots);
		if (result.Succeeded) InvalidateBalances(bossEmployeeId, unrestricted);
		return result;
	}

	private async Task<VacationPlanResult> ActualizarPlanIntentoAsync(int bossEmployeeId, int planId, DateOnly start, DateOnly end, bool unrestricted, string? observaciones = null, CancellationToken cancellationToken = default(CancellationToken), IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null, bool deferIndicatorSnapshots = false)
	{
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		await using var planningWrite = vacationPlanningGate is null
			? NoopAsyncDisposable.Instance
			: await vacationPlanningGate.EnterPlanningWriteAsync(cancellationToken);
		if (writeGuard != null)
		{
			await writeGuard.EnsureCanWriteAsync(cancellationToken);
		}
		await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		var attempt = 0;
		return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
		{
			if (attempt++ > 0)
			{
				db.ChangeTracker.Clear();
				if (allocation is not null
					&& await FindCommittedPlanAsync(db, null, start, end, bossEmployeeId,
						null, allocation, expectedPlanId: planId, cancellationToken) is { } committedPlanId)
					return new VacationPlanResult(true, committedPlanId);
			}
			VacationPlanResult result;
			VacationPlan plan = await db.VacationPlans.FirstOrDefaultAsync((VacationPlan candidate) => candidate.Id == planId, cancellationToken);
			if (plan == null)
			{
				result = new VacationPlanResult(false, null, "El plan ya no existe.");
			}
			else if (!string.IsNullOrWhiteSpace(plan.ConnectId))
			{
				result = new VacationPlanResult(false, null, "Los planes conjuntos no se pueden editar individualmente.");
			}
			else if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(plan.EmployeeId))
			{
				result = new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
			}
			else if (plan.Estado == "Confirmado")
			{
				result = new VacationPlanResult(false, null, "El plan ya está confirmado en Buk; no se puede editar desde el portal.");
			}
			else
			{
				DateOnly today = clock.PeruToday();
				if (start < today)
				{
					result = new VacationPlanResult(false, null, "La fecha de inicio no puede ser anterior a hoy.");
				}
				else if (end < start)
				{
					result = new VacationPlanResult(false, null, "La fecha de fin no puede ser anterior al inicio.");
				}
				else if (end.DayNumber - start.DayNumber + 1 > 366)
				{
					result = new VacationPlanResult(false, null, "El rango no puede superar un año.");
				}
				else
				{
					if (await db.Employees.AsNoTracking().FirstOrDefaultAsync((Employee candidate) => candidate.EmployeeId == plan.EmployeeId && candidate.CompanyId == 2 && candidate.Status == "activo", cancellationToken) == null)
					{
						result = new VacationPlanResult(false, null, "El colaborador no existe o no está activo en IBR Perú.");
					}
					else if (await db.VacationRequests.AnyAsync((VacationRequest request) => request.EmployeeId == plan.EmployeeId && request.Status != "rejected" && request.RequiereAuditoria != (bool?)true && request.StartDate <= end && request.EndDate >= start, cancellationToken))
					{
						result = new VacationPlanResult(false, null, "El colaborador ya tiene una solicitud en Buk que cruza esas fechas.");
					}
					else if (await db.VacationPlans.AnyAsync((VacationPlan other) => other.Id != planId && other.EmployeeId == plan.EmployeeId && other.FechaInicioPropuesta <= end && other.FechaFinPropuesta >= start, cancellationToken))
					{
						result = new VacationPlanResult(false, null, "El colaborador ya tiene otro plan que cruza esas fechas.");
					}
					else
					{
						string notes = (string.IsNullOrWhiteSpace(observaciones) ? null : observaciones.Trim());
						if (notes != null && notes.Length > 500)
						{
							result = new VacationPlanResult(false, null, "Las observaciones no pueden superar 500 caracteres.");
						}
						else
						{
							var prevalidatedSimulation = allocation is null
								? await SimularPlanAsync(bossEmployeeId, plan.EmployeeId, unrestricted, start, end,
										plan.Id, db, cancellationToken)
								: null;
							await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
							if (allocation is not null)
								await VacationFractionationConcurrencyLocks.LockForPlanWriteAsync(
					db, plan.EmployeeId, allocation, cancellationToken);

							string? pisoError = await ValidarPisoAsync(
								db, bossEmployeeId, plan.EmployeeId, unrestricted, clock.PeruToday(),
				[new BloqueSimulacion(start, end)], [plan.Id], cancellationToken,
				applyMpavMinimum: false);
							if (pisoError is not null)
							{
								result = new VacationPlanResult(false, null, pisoError);
								return result;
							}

							var distribution = await ValidateAvailabilityAndResolveAsync(
								db, plan.EmployeeId, start, end, allocation, [plan.Id], cancellationToken);
							if (distribution.Error is not null)
								return new VacationPlanResult(false, null, distribution.Error);

							var hasPersistedDistribution = await db.VacationFractionationAttributions.AsNoTracking()
								.AnyAsync(row => row.EmployeeId == plan.EmployeeId
									&& row.OriginType == VacationFractionationOriginType.Plan
									&& row.OriginId == plan.Id, cancellationToken);
							if (allocation is null && hasPersistedDistribution
								&& (start != plan.FechaInicioPropuesta || end != plan.FechaFinPropuesta))
								return new VacationPlanResult(false, null,
									"La planificación tiene una distribución guardada. Vuelve a simularla y selecciona una distribución para cambiar las fechas.");
							var temporalPriority = await EvaluateTemporalPriorityAsync(
								db, plan.EmployeeId, start, end, distribution.Legs, [plan.Id], cancellationToken);
							if (temporalPriority is { IsAllowed: false })
								return new VacationPlanResult(false, null, temporalPriority.Message);

							SimulacionPlanInterna simulacion = prevalidatedSimulation ?? await SimularPlanAsync(
				bossEmployeeId, plan.EmployeeId, unrestricted, start, end, plan.Id, db, cancellationToken,
				failOnError: allocation is not null);
							if (allocation is not null && simulacion.Falla)
								return new VacationPlanResult(false, null,
									"No se pudo completar la validación de disponibilidad y ritmo. El plan no fue actualizado.");
														DateOnly oldStart = plan.FechaInicioPropuesta;
							DateOnly oldEnd = plan.FechaFinPropuesta;
							if (allocation is not null)
								await LockAllocationEligibilityAsync(db, plan.EmployeeId, allocation, cancellationToken);
							var groups = distribution.Legs is null
								? [new PlanningPlanGroup(start, end, [])]
								: SplitAllocationIntoPlans(distribution.Legs, start, end);
							if (distribution.Legs is not null && attributionService is null)
								throw new InvalidOperationException("No está disponible el servicio de atribuciones de fraccionamiento.");
							DateTime now = clock.UtcStamp();
							var persistedPlans = new List<VacationPlan>(groups.Count);
							try
							{
							for (var index = 0; index < groups.Count; index++)
							{
								var group = groups[index];
								var targetPlan = index == 0 ? plan : new VacationPlan
								{
									EmployeeId = plan.EmployeeId,
									Estado = "Pendiente",
									CreatedAt = now,
									CreatedByEmail = plan.CreatedByEmail,
									CreatedByEmployeeId = plan.CreatedByEmployeeId
								};
								int dias = group.End.DayNumber - group.Start.DayNumber + 1;
								targetPlan.FechaInicioPropuesta = group.Start;
								targetPlan.FechaFinPropuesta = group.End;
								targetPlan.DiasPropuestos = dias;
								targetPlan.Observaciones = notes;
								targetPlan.DesgloseBolsas = await DesgloseBolsasAsync(
									db, plan.EmployeeId, group.Start, dias, index == 0 ? plan.Id : null, cancellationToken);
								targetPlan.UpdatedAt = now;
								if (index > 0) db.VacationPlans.Add(targetPlan);
								await db.SaveChangesAsync(cancellationToken);
								persistedPlans.Add(targetPlan);
								if (distribution.Legs is not null)
									await attributionService!.ReplacePlanDistributionAsync(
										db, targetPlan, group.Legs, bossEmployeeId, null, cancellationToken);
							}
															await tx.CommitAsync(cancellationToken);
							}
							catch (InvalidOperationException exception) when (
								exception.Message.Contains("capacidad del bloque", StringComparison.OrdinalIgnoreCase))
							{
								await tx.RollbackAsync(cancellationToken);
								return new VacationPlanResult(false, null,
									"La disponibilidad cambió mientras se guardaba el plan. Actualiza la disponibilidad y vuelve a intentarlo.");
							}
							if (!deferIndicatorSnapshots)
							{
								await RefrescarSnapshotAsync(plan.EmployeeId, oldStart, oldEnd);
								await RefrescarSnapshotAsync(plan.EmployeeId, start, end);
							}
							result = ExitoPlan(plan.Id, simulacion, BuildPersistedPlans(persistedPlans, groups));
						}
					}
				}
			}
		return result;
		});
	}

	public async Task<VacationPlanResult> PlanificarConjuntoAsync(
		int bossEmployeeId, int targetEmployeeId,
		DateOnly start1, DateOnly end1, DateOnly start2, DateOnly end2,
		bool unrestricted, string? observaciones = null, string? createdByEmail = null,
		CancellationToken cancellationToken = default, bool deferIndicatorSnapshots = false)
	{
		if (!JointPlanningEnabled)
			return new VacationPlanResult(false, null, "La planificación conjunta está deshabilitada.");
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		await using var planningWrite = vacationPlanningGate is null
			? NoopAsyncDisposable.Instance
			: await vacationPlanningGate.EnterPlanningWriteAsync(cancellationToken);
		if (writeGuard != null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
		if (targetEmployeeId <= 0) return new VacationPlanResult(false, null, "Colaborador no válido.");

		await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(targetEmployeeId))
			return new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");

		DateOnly today = clock.PeruToday();
		if (start1 < today || start2 < today) return new VacationPlanResult(false, null, "La fecha de inicio no puede ser anterior a hoy.");
		if (end1 < start1 || end2 < start2) return new VacationPlanResult(false, null, "La fecha de fin no puede ser anterior al inicio.");
		if (!await db.Employees.AsNoTracking().AnyAsync(e => e.EmployeeId == targetEmployeeId && e.CompanyId == 2 && e.Status == "activo", cancellationToken))
			return new VacationPlanResult(false, null, "El colaborador no existe o no está activo en IBR Perú.");

		DateOnly? limite = await PlanningLimitAsync(targetEmployeeId, cancellationToken);
		if (limite is { } fechaLimite && (end1 > fechaLimite || end2 > fechaLimite))
			return new VacationPlanResult(false, null, $"No puedes planificar vacaciones después del {fechaLimite:dd/MM/yyyy} para este periodo.");

		if (await db.VacationRequests.AnyAsync(r => r.EmployeeId == targetEmployeeId && r.Status != "rejected" && r.RequiereAuditoria != true
			&& ((r.StartDate <= end1 && r.EndDate >= start1) || (r.StartDate <= end2 && r.EndDate >= start2)), cancellationToken))
			return new VacationPlanResult(false, null, "El colaborador ya tiene una solicitud en Buk que cruza esas fechas.");
		if (await db.VacationPlans.AnyAsync(p => p.EmployeeId == targetEmployeeId
			&& ((p.FechaInicioPropuesta <= end1 && p.FechaFinPropuesta >= start1) || (p.FechaInicioPropuesta <= end2 && p.FechaFinPropuesta >= start2)), cancellationToken))
			return new VacationPlanResult(false, null, "El colaborador ya tiene un plan que cruza esas fechas.");

		string? notes = string.IsNullOrWhiteSpace(observaciones) ? null : observaciones.Trim();
		if (notes?.Length > 500) return new VacationPlanResult(false, null, "Las observaciones no pueden superar 500 caracteres.");

		var nuevos = new[] { new BloqueSimulacion(start1, end1), new BloqueSimulacion(start2, end2) };
		string? pisoError = await ValidarPisoAsync(db, bossEmployeeId, targetEmployeeId, unrestricted, today, nuevos, Array.Empty<int>(), cancellationToken);
		if (pisoError is not null) return new VacationPlanResult(false, null, pisoError);
		string? fraccionError = await ValidarFraccionamientoAsync(targetEmployeeId,
			[(start1, end1), (start2, end2)], Array.Empty<int>(), cancellationToken);
		if (fraccionError is not null) return new VacationPlanResult(false, null, fraccionError);

		await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
		string connectId = Guid.NewGuid().ToString("N");
		DateTime now = clock.UtcStamp();
		var plans = new List<VacationPlan>();
		foreach (var (start, end) in new[] { (start1, end1), (start2, end2) })
		{
			int dias = end.DayNumber - start.DayNumber + 1;
			var plan = new VacationPlan
			{
				EmployeeId = targetEmployeeId,
				FechaInicioPropuesta = start,
				FechaFinPropuesta = end,
				DiasPropuestos = dias,
				Estado = "Pendiente",
				ConnectId = connectId,
				Observaciones = notes,
				CreatedAt = now,
				UpdatedAt = now,
				CreatedByEmail = string.IsNullOrWhiteSpace(createdByEmail) ? null : createdByEmail.Trim(),
				CreatedByEmployeeId = bossEmployeeId > 0 ? bossEmployeeId : null
			};
			db.VacationPlans.Add(plan);
			await db.SaveChangesAsync(cancellationToken);
			plan.DesgloseBolsas = await DesgloseBolsasAsync(db, targetEmployeeId, start, dias, plan.Id, cancellationToken);
			await db.SaveChangesAsync(cancellationToken);
			plans.Add(plan);
		}
		await tx.CommitAsync(cancellationToken);
		if (!deferIndicatorSnapshots)
		{
			foreach (var plan in plans) await RefrescarSnapshotAsync(targetEmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta);
		}
		InvalidateBalances(bossEmployeeId, unrestricted);
		return new VacationPlanResult(true, plans[0].Id, Plans: plans
			.Select(plan => new VacationPlanPersistedDto(
				plan.Id, plan.FechaInicioPropuesta, plan.FechaFinPropuesta, plan.DiasPropuestos, plan.Estado))
			.ToArray());
	}

	public async Task<VacationPlanResult> ActualizarConjuntoAsync(
		int bossEmployeeId, int planId,
		DateOnly start1, DateOnly end1, DateOnly start2, DateOnly end2,
		bool unrestricted, string? observaciones = null,
		CancellationToken cancellationToken = default, bool deferIndicatorSnapshots = false)
	{
		if (!JointPlanningEnabled)
			return new VacationPlanResult(false, null, "La planificación conjunta está deshabilitada.");
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		if (writeGuard != null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
		await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		var plan = await db.VacationPlans.FirstOrDefaultAsync(p => p.Id == planId, cancellationToken);
		if (plan is null) return new VacationPlanResult(false, null, "El plan ya no existe.");
		if (string.IsNullOrWhiteSpace(plan.ConnectId)) return new VacationPlanResult(false, null, "El plan no pertenece a un Plan de Pares.");
		if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(plan.EmployeeId))
			return new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");

		var group = await db.VacationPlans.Where(p => p.EmployeeId == plan.EmployeeId && p.ConnectId == plan.ConnectId).OrderBy(p => p.Id).ToListAsync(cancellationToken);
		if (group.Count != 2) return new VacationPlanResult(false, null, "El Plan de Pares no tiene exactamente dos tramos.");
		if (group.Any(p => p.Estado == "Confirmado")) return new VacationPlanResult(false, null, "El plan ya está confirmado en Buk; no se puede editar desde el portal.");

		DateOnly today = clock.PeruToday();
		if (start1 < today || start2 < today) return new VacationPlanResult(false, null, "La fecha de inicio no puede ser anterior a hoy.");
		if (end1 < start1 || end2 < start2) return new VacationPlanResult(false, null, "La fecha de fin no puede ser anterior al inicio.");
		DateOnly? limite = await PlanningLimitAsync(plan.EmployeeId, cancellationToken);
		if (limite is { } fechaLimite && (end1 > fechaLimite || end2 > fechaLimite))
			return new VacationPlanResult(false, null, $"No puedes planificar vacaciones después del {fechaLimite:dd/MM/yyyy} para este periodo.");
		if (await db.VacationRequests.AnyAsync(r => r.EmployeeId == plan.EmployeeId && r.Status != "rejected" && r.RequiereAuditoria != true
			&& ((r.StartDate <= end1 && r.EndDate >= start1) || (r.StartDate <= end2 && r.EndDate >= start2)), cancellationToken))
			return new VacationPlanResult(false, null, "El colaborador ya tiene una solicitud en Buk que cruza esas fechas.");

		var groupIds = group.Select(p => p.Id).ToArray();
		if (await db.VacationPlans.AnyAsync(p => p.EmployeeId == plan.EmployeeId && !groupIds.Contains(p.Id)
			&& ((p.FechaInicioPropuesta <= end1 && p.FechaFinPropuesta >= start1) || (p.FechaInicioPropuesta <= end2 && p.FechaFinPropuesta >= start2)), cancellationToken))
			return new VacationPlanResult(false, null, "El colaborador ya tiene otro plan que cruza esas fechas.");

		string? notes = string.IsNullOrWhiteSpace(observaciones) ? null : observaciones.Trim();
		if (notes?.Length > 500) return new VacationPlanResult(false, null, "Las observaciones no pueden superar 500 caracteres.");
		var nuevos = new[] { new BloqueSimulacion(start1, end1), new BloqueSimulacion(start2, end2) };
		string? pisoError = await ValidarPisoAsync(db, bossEmployeeId, plan.EmployeeId, unrestricted, today, nuevos, groupIds, cancellationToken);
		if (pisoError is not null) return new VacationPlanResult(false, null, pisoError);
		string? fraccionError = await ValidarFraccionamientoAsync(plan.EmployeeId,
			[(start1, end1), (start2, end2)], groupIds, cancellationToken);
		if (fraccionError is not null) return new VacationPlanResult(false, null, fraccionError);

		await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
		var ranges = new[] { (start1, end1), (start2, end2) };
		for (int i = 0; i < group.Count; i++)
		{
			group[i].FechaInicioPropuesta = ranges[i].Item1;
			group[i].FechaFinPropuesta = ranges[i].Item2;
			group[i].DiasPropuestos = ranges[i].Item2.DayNumber - ranges[i].Item1.DayNumber + 1;
			group[i].Observaciones = notes;
			group[i].UpdatedAt = clock.UtcStamp();
			group[i].DesgloseBolsas = await DesgloseBolsasAsync(db, plan.EmployeeId, ranges[i].Item1, group[i].DiasPropuestos, group[i].Id, cancellationToken);
			await db.SaveChangesAsync(cancellationToken);
			if (!deferIndicatorSnapshots)
				await RefrescarSnapshotAsync(plan.EmployeeId, ranges[i].Item1, ranges[i].Item2);
		}
		await tx.CommitAsync(cancellationToken);
		InvalidateBalances(bossEmployeeId, unrestricted);
		return new VacationPlanResult(true, group[0].Id, Plans: group
			.Select(plan2 => new VacationPlanPersistedDto(
				plan2.Id, plan2.FechaInicioPropuesta, plan2.FechaFinPropuesta, plan2.DiasPropuestos, plan2.Estado))
			.ToArray());
	}

	/// <summary>
	/// Simulación única para crear y editar: usa S bruto del periodo y descuenta los
	/// bloques existentes. No escribe ni bloquea por sí sola.
	/// </summary>
	private async Task<SimulacionPlanInterna> SimularPlanAsync(
		int bossEmployeeId,
		int employeeId,
		bool unrestricted,
		DateOnly start,
		DateOnly end,
		int? excludePlanId,
		IbrDbContext db,
		CancellationToken cancellationToken,
		bool failOnError = false)
	{
		try
		{
			DateOnly today = clock.PeruToday();
			VacationMatrizDto matriz = await GetMatrizAsync(bossEmployeeId, unrestricted, 12, cancellationToken, targetEmployeeId: employeeId);
			VacationMatrizRowDto? row = matriz.Rows.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
			if (row is null) return new SimulacionPlanInterna(null, null, Falla: true);

			RitmoSnapshot snapshot = await VacationRitmoSnapshotLoader.LoadAsync(
				db, row, today, excludePlanId, planningControlStart, cancellationToken);

			var ledgerSnapshot = await LoadPlanningLedgerAsync(db, [employeeId], today, cancellationToken);
			if (ledgerSnapshot.BlockedEmployees.Contains(employeeId)) return new SimulacionPlanInterna(null, null, Falla: true);
			var ledgerRows = ledgerSnapshot.Rows
				.Where(candidate => candidate.EmployeeId == employeeId && candidate.IsCurrent)
				.Select(candidate => new LedgerBalanceRow(
					candidate.BagType,
					candidate.PendingBalance,
					candidate.TruncatedDays,
					candidate.AccumulatedDays))
				.ToList();
			var buckets = VacationPlanningDataSource.Classify(ledgerRows, EffectiveExpiredDaysPolicy);
			decimal saldoUsable = PlanningCents.ToDays(AvailabilityCalculator.Calculate(buckets).UsableCents);

			DateOnly limite = await PlanningLimitAsync(employeeId, cancellationToken) ?? today.AddMonths(12);
			var existentes = snapshot.Existentes
				.Select(item => new BloqueSimulacion(item.Inicio, item.Fin, item.Id))
				.ToList();
			var entrada = new EntradaRitmo(today, limite, PlanningCents.ToDays(snapshot.SBrutoCents), saldoUsable, Nivel: "operativo");
			var impacto = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
				entrada,
				[new BloqueSimulacion(start, end, excludePlanId)],
				existentes));
			return new SimulacionPlanInterna(impacto, snapshot, Falla: false);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			if (failOnError) throw;
			logger.LogWarning(exception, "No se pudo simular el plan del empleado {EmployeeId}; se conserva la validación básica.", employeeId);
			return new SimulacionPlanInterna(null, null, Falla: true);
		}
	}

	private sealed record PlanningPlanGroup(
		DateOnly Start,
		DateOnly End,
		IReadOnlyList<VacationPlanningAllocationLeg> Legs);

	private static IReadOnlyList<PlanningPlanGroup> SplitAllocationIntoPlans(
		IReadOnlyList<VacationPlanningAllocationLeg> allocation,
		DateOnly requestedStart,
		DateOnly requestedEnd)
	{
		var ordered = allocation.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate).ToList();
		if (ordered.Count == 0)
			throw new InvalidOperationException("La distribución seleccionada no contiene tramos.");

		var cursor = requestedStart;
		foreach (var leg in ordered)
		{
			if (leg.StartDate != cursor || leg.EndDate < leg.StartDate
				|| leg.EndDate.DayNumber - leg.StartDate.DayNumber + 1 != leg.Days)
				throw new InvalidOperationException("La distribución seleccionada debe cubrir las fechas sin huecos ni superposiciones.");
			if (leg.Block == VacationFractionationBlock.Fixed7 && leg.Days != 7
				|| leg.Block == VacationFractionationBlock.Fixed8 && leg.Days != 8)
				throw new InvalidOperationException("Un bloque fijo debe conservar sus días consecutivos.");
			cursor = leg.EndDate.AddDays(1);
		}
		if (cursor != requestedEnd.AddDays(1))
			throw new InvalidOperationException("La distribución seleccionada no cubre el rango completo.");

		var groups = new List<PlanningPlanGroup>();
		var flexibleRun = new List<VacationPlanningAllocationLeg>();
		void FlushFlexible()
		{
			if (flexibleRun.Count == 0) return;
			groups.Add(new PlanningPlanGroup(flexibleRun[0].StartDate, flexibleRun[^1].EndDate, flexibleRun.ToArray()));
			flexibleRun.Clear();
		}

		foreach (var leg in ordered)
		{
			if (leg.Block == VacationFractionationBlock.Flexible)
			{
				flexibleRun.Add(leg);
				continue;
			}

			FlushFlexible();
			groups.Add(new PlanningPlanGroup(leg.StartDate, leg.EndDate, [leg]));
		}
		FlushFlexible();
		return groups.OrderBy(group => group.Start).ToArray();
	}

	private static VacationPlanResult ExitoPlan(int planId, SimulacionPlanInterna simulacion, IReadOnlyList<VacationPlanPersistedDto>? plans = null)
	{
		var advertencias = new List<AdvertenciaRitmo>();
		if (simulacion.Falla)
		{
			advertencias.Add(new AdvertenciaRitmo(
				"Advertir",
				"SIMULACION_NO_DISPONIBLE",
				RequiereJustificacion: false,
				new Dictionary<string, string>()));
		}
		if (simulacion.Impacto is { } impacto)
		{
			advertencias.AddRange(impacto.Advertencias);
		}

		return new VacationPlanResult(
			true,
			planId,
			Impacto: simulacion.Impacto,
			Advertencias: advertencias,
			SBrutoCents: simulacion.Snapshot?.SBrutoCents,
			Existentes: simulacion.Snapshot?.Existentes,
			Plans: plans);
	}

	/// <summary>
	/// Proyecta los planes ya confirmados por el commit a DTOs de presentación, alineando cada plan
	/// con su grupo de distribución cuando existe.
	/// </summary>
	private static IReadOnlyList<VacationPlanPersistedDto> BuildPersistedPlans(
		IReadOnlyList<VacationPlan> plans,
		IReadOnlyList<PlanningPlanGroup> groups)
	{
		if (plans.Count == 0) return [];
		var result = new List<VacationPlanPersistedDto>(plans.Count);
		for (var index = 0; index < plans.Count; index++)
		{
			var plan = plans[index];
			var legs = index < groups.Count ? groups[index].Legs : [];
			result.Add(new VacationPlanPersistedDto(
				plan.Id,
				plan.FechaInicioPropuesta,
				plan.FechaFinPropuesta,
				plan.DiasPropuestos,
				plan.Estado,
				legs.Count == 0
					? []
					: legs.Select(leg => new VacationPlanPersistedLegDto(
						leg.VinculoLaboralId,
						leg.EarningPeriodId,
						leg.Block,
						leg.Days,
						leg.StartDate,
						leg.EndDate)).ToArray()));
		}
		return result;
	}

	private sealed record SimulacionPlanInterna(ImpactoPlan? Impacto, RitmoSnapshot? Snapshot, bool Falla);

	/// <summary>
	/// Regla de piso: por cada mes debe existir al menos un plan lógico
	/// (individual o par con el mismo ConnectId) que alcance el piso.
	/// Los planes adicionales son libres si otro ya cubrió ese mes.
	/// </summary>
	private async Task<string?> ValidarPisoAsync(
		IbrDbContext db,
		int bossEmployeeId,
		int employeeId,
		bool unrestricted,
		DateOnly today,
		IReadOnlyList<BloqueSimulacion> nuevos,
		IReadOnlyCollection<int> excludePlanIds,
		CancellationToken cancellationToken,
		bool applyMpavMinimum = true)
	{
		if (!applyMpavMinimum || !MpavEnforceMinimum || nuevos.Count == 0) return null;

		var matriz = await GetMatrizAsync(bossEmployeeId, unrestricted, 24, cancellationToken, targetEmployeeId: employeeId);
		var row = matriz.Rows.FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
		if (row is null) return "No se encontró el colaborador en la matriz.";

		var limite = await PlanningLimitAsync(employeeId, cancellationToken) ?? today.AddMonths(12);
		var existentesDb = await db.VacationPlans
			.AsNoTracking()
			.Where(plan => plan.EmployeeId == employeeId && !excludePlanIds.Contains(plan.Id))
			.Select(plan => new { plan.Id, plan.ConnectId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta })
			.ToListAsync(cancellationToken);

		var entrada = new EntradaRitmo(
			today,
			limite,
			row.DiasEnRiesgo,
			row.SaldoDevengado,
			Nivel: "operativo");
		var existentes = existentesDb
			.Select(plan => new BloqueSimulacion(plan.FechaInicioPropuesta, plan.FechaFinPropuesta, plan.Id))
			.ToList();
		var impacto = MotorRitmoForma.SimularPlan(new EntradaSimulacion(entrada, nuevos.ToList(), existentes));
		if (impacto.Meses.Count == 0) return null;

		var grupos = existentesDb
			.GroupBy(plan => plan.ConnectId ?? $"plan:{plan.Id}")
			.Select(group => new
			{
				Key = group.Key,
				DaysByMonth = group
					.SelectMany(plan => DiasPorMes(plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
					.GroupBy(item => item.Mes)
					.ToDictionary(item => item.Key, item => item.Sum(x => x.Dias))
			})
			.ToList();

		foreach (var month in impacto.Meses)
		{
			if (month.Piso <= 0m || month.Zona != MotorRitmoForma.ModoObligatoria) continue;

			int diasNuevos = nuevos
				.SelectMany(block => DiasPorMes(block.Inicio, block.Fin))
				.Where(item => item.Mes == month.Mes)
				.Sum(item => item.Dias);
			logger.LogInformation(
				"[DIAG-MPAV][SERVER] empleado={EmployeeId} mes={Mes} piso={Piso} zona={Zona} nuevos={Nuevos}",
				employeeId, month.Mes, month.Piso, month.Zona, diasNuevos);
			if (diasNuevos <= 0) continue;

			bool cubiertoPorOtro = grupos.Any(group =>
				group.DaysByMonth.TryGetValue(month.Mes, out int dias)
				&& dias >= month.Piso);
			if (cubiertoPorOtro || diasNuevos >= month.Piso) continue;

			string falta = (month.Piso - diasNuevos).ToString("0.##");
			if (nuevos.Count == 1
				&& nuevos[0].Inicio.Month != nuevos[0].Fin.Month)
			{
				return $"El Plan Individual no alcanza el piso de {month.Piso:0.##} d en {month.Mes:MM/yyyy}. Faltan {falta} d. Usa un Plan de Pares para cubrir ese mes.";
			}

			return $"El plan no alcanza el piso de {month.Piso:0.##} d en {month.Mes:MM/yyyy}. Faltan {falta} d.";
		}

		return null;
	}

	private static IEnumerable<(DateOnly Mes, int Dias)> DiasPorMes(DateOnly inicio, DateOnly fin)
	{
		var cursor = inicio;
		while (cursor <= fin)
		{
			var mes = new DateOnly(cursor.Year, cursor.Month, 1);
			var finMes = new DateOnly(mes.Year, mes.Month, DateTime.DaysInMonth(mes.Year, mes.Month));
			var finTramo = finMes < fin ? finMes : fin;
			yield return (mes, finTramo.DayNumber - cursor.DayNumber + 1);
			cursor = finTramo.AddDays(1);
		}
	}

	private async Task<string> DesgloseBolsasAsync(IbrDbContext db, int employeeId, DateOnly start, decimal dias, int? excludePlanId, CancellationToken cancellationToken)
	{
		var snapshot = await LoadPlanningLedgerAsync(db, [employeeId], clock.PeruToday(), cancellationToken);
		if (snapshot.BlockedEmployees.Contains(employeeId)) throw new InvalidOperationException("Saldo oficial pendiente de revisión.");
		var ledgerRows = snapshot.Rows.Where(row => row.EmployeeId == employeeId && row.IsCurrent).ToList();
		decimal diasPrevios = (await (from plan in db.VacationPlans.AsNoTracking()
			where plan.EmployeeId == employeeId && (excludePlanId == (int?)null || (int?)plan.Id != excludePlanId) && plan.FechaInicioPropuesta < start
			select plan.DiasPropuestos).ToListAsync(cancellationToken)).Sum();
		VacationBagPool pool = new VacationBagPool(VacationBagFifo.FromLedger(ledgerRows));
		pool.Take(diasPrevios);
		return VacationBagFifo.ToJson(pool.Take(dias));
	}

	public async Task<VacationPlanResult> EliminarPlanAsync(int bossEmployeeId, int planId, bool unrestricted, string? motivo = null, CancellationToken cancellationToken = default(CancellationToken), bool deferIndicatorSnapshots = false)
	{
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		await using var planningWrite = vacationPlanningGate is null
			? NoopAsyncDisposable.Instance
			: await vacationPlanningGate.EnterPlanningWriteAsync(cancellationToken);
		if (writeGuard != null)
		{
			await writeGuard.EnsureCanWriteAsync(cancellationToken);
		}
		VacationPlanResult result;
		int? empleadoAfectado = null;
		DateOnly desde = default, hasta = default;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			// IgnoreQueryFilters para detectar también un plan ya borrado y mantener idempotencia.
			VacationPlan plan = await db.VacationPlans.IgnoreQueryFilters().FirstOrDefaultAsync((VacationPlan candidate) => candidate.Id == planId, cancellationToken);
			if (plan == null)
			{
				result = new VacationPlanResult(false, null, "El plan ya no existe.");
			}
			else if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(plan.EmployeeId))
			{
				result = new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
			}
			else if (plan.DeletedAt is not null)
			{
				result = new VacationPlanResult(true, planId);
			}
			else if (plan.Estado == "Confirmado")
			{
				result = new VacationPlanResult(false, null, "El plan ya está confirmado en Buk; no se puede eliminar desde el portal.");
			}
			else
			{
				DateTime now = clock.UtcStamp();
				plan.DeletedAt = now;
				plan.DeletedByEmployeeId = (bossEmployeeId > 0 ? new int?(bossEmployeeId) : ((int?)null));
				string reason = string.IsNullOrWhiteSpace(motivo) ? "Cancelado desde el portal" : motivo.Trim();
				plan.DeleteReason = reason.Length <= 300 ? reason : reason[..300];
				plan.UpdatedAt = now;
				var attributions = await db.VacationFractionationAttributions
					.Where(row => row.EmployeeId == plan.EmployeeId
						&& row.OriginType == VacationFractionationOriginType.Plan
						&& row.OriginId == plan.Id)
					.ToListAsync(cancellationToken);
				db.VacationFractionationAttributions.RemoveRange(attributions);
				await db.SaveChangesAsync(cancellationToken);
				empleadoAfectado = plan.EmployeeId;
				desde = plan.FechaInicioPropuesta;
				hasta = plan.FechaFinPropuesta;
				result = new VacationPlanResult(true, planId);
			}
		}

		// El borrado lógico ya quedó guardado. El refresco de snapshots es derivado y puede diferirse.
		if (!deferIndicatorSnapshots && result.Succeeded && empleadoAfectado is { } employeeId)
		{
			try
			{
				await RefrescarSnapshotAsync(employeeId, desde, hasta);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				logger.LogError(exception,
					"No se pudo refrescar el snapshot del empleado {EmployeeId} tras eliminar el plan {PlanId}.",
					employeeId, planId);
			}
		}
		if (result.Succeeded) InvalidateBalances(bossEmployeeId, unrestricted);

		return result;
	}

	/// <summary>
	/// Recalcula los snapshots de indicadores del colaborador para el rango indicado. Es la parte
	/// diferible del guardado: el plan ya está confirmado; la UI la ejecuta después de mostrar la
	/// confirmación y puede reintentarla si falla.
	/// </summary>
	public Task RefreshIndicatorSnapshotsAsync(int employeeId, DateOnly desde, DateOnly hasta, CancellationToken cancellationToken = default(CancellationToken))
		=> RefrescarSnapshotAsync(employeeId, desde, hasta);

	/// <summary>
	/// Refresca el snapshot del empleado afectado al guardar/editar/cancelar un plan. Se espera
	/// el recálculo para no dejar indicadores desactualizados en segundo plano; los meses cerrados
	/// se preservan. Un fallo se registra y no revierte el plan ya guardado.
	/// </summary>
	private async Task RefrescarSnapshotAsync(int employeeId, DateOnly desde, DateOnly hasta)
	{
		DateOnly today = clock.PeruToday();
		List<(int Anio, int Mes)> months = new() { (today.Year, today.Month) };
		DateOnly cursor = new(desde.Year, desde.Month, 1);
		while (cursor <= hasta)
		{
			(int, int) month = (cursor.Year, cursor.Month);
			if (!months.Contains(month)) months.Add(month);
			cursor = cursor.AddMonths(1);
		}

		// Los vencimientos del ledger pueden caer en un mes distinto al del plan. Se incluyen
		// porque el mismo plan cambia el «Necesario» del mes de vencimiento.
		await using (IbrDbContext ledgerDb = await dbContextFactory.CreateDbContextAsync(CancellationToken.None))
		{
			var expirations = await ledgerDb.LedgerFinales.AsNoTracking()
				.Where(row => row.EmployeeId == employeeId && row.IsCurrent && row.MaxUseDate != null)
				.Select(row => row.MaxUseDate!.Value)
				.ToListAsync(CancellationToken.None);
			foreach (var expiration in expirations)
			{
				var month = (expiration.Year, expiration.Month);
				if (!months.Contains(month)) months.Add(month);
			}
		}

		await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
		IIndicatorSnapshotService? snapshots = scope.ServiceProvider.GetService<IIndicatorSnapshotService>();
		if (snapshots is null)
		{
			logger.LogDebug("No hay IIndicatorSnapshotService registrado; se omite el refresco inmediato del snapshot.");
			return;
		}

		try
		{
			await snapshots.RecalcularEmpleadoMesesAsync(
				employeeId, months, CancellationToken.None, overwriteClosed: false);
		}
		catch (Exception exception)
		{
			logger.LogError(exception,
				"No se pudo refrescar el conjunto de snapshots del empleado {EmployeeId} tras modificar su planificación. Meses={Months}.",
				employeeId, string.Join(",", months.Select(month => $"{month.Anio:D4}-{month.Mes:D2}")));
		}
	}

	private async Task<DateOnly?> PlanningLimitAsync(int employeeId, CancellationToken cancellationToken)
	{
		EmployeeVacationDto vacations = await adminService.GetEmployeeVacationsAsync(employeeId, cancellationToken);
		DateOnly today = clock.PeruToday();
		return (from period in (vacations?.Periods ?? Array.Empty<VacationPeriodDto>()).Where((VacationPeriodDto period) =>
			{
				int result;
				if (period.RemainingDays > 0m)
				{
					DateOnly? expirationDate = period.ExpirationDate;
					if (expirationDate.HasValue)
					{
						DateOnly valueOrDefault = expirationDate.GetValueOrDefault();
						result = ((valueOrDefault >= today) ? 1 : 0);
						goto IL_0039;
					}
				}
				result = 0;
				goto IL_0039;
				IL_0039:
				return (byte)result != 0;
			})
			orderby period.ExpirationDate
			select period.ExpirationDate).FirstOrDefault();
	}

	public async Task<VacationPlanResult> AjustarPlanASolicitudAsync(int bossEmployeeId, int planId, int vacationId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken), IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null)
	{
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		if (writeGuard != null)
		{
			await writeGuard.EnsureCanWriteAsync(cancellationToken);
		}
		VacationPlanResult result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			var attempt = 0;
			result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
			{
				var isRetry = attempt++ > 0;
				if (isRetry) db.ChangeTracker.Clear();
				VacationPlan plan = await db.VacationPlans.FirstOrDefaultAsync((VacationPlan candidate) => candidate.Id == planId, cancellationToken);
				VacationRequest? request = await db.VacationRequests.AsNoTracking().FirstOrDefaultAsync((VacationRequest candidate) => candidate.VacationId == vacationId, cancellationToken);
				if (isRetry
					&& plan is not null
					&& request is not null
					&& allocation is { Count: > 0 }
					&& await FindCommittedPlanAsync(db, plan.EmployeeId, request.StartDate, request.EndDate,
						bossEmployeeId, null, allocation, expectedPlanId: planId, cancellationToken,
						expectedVacationId: vacationId) is { } committedPlanId)
					return new VacationPlanResult(true, committedPlanId);
				VacationPlanResult result;
				if (plan == null)
				{
					result = new VacationPlanResult(false, null, "El plan ya no existe.");
				}
				else
				{
					if (request == null)
					{
						result = new VacationPlanResult(false, null, "La solicitud ya no existe.");
					}
					else if (request.RequiereAuditoria == true)
					{
						result = new VacationPlanResult(false, null, "La solicitud fue borrada en Buk: requiere auditoría.");
					}
					else if (request.EmployeeId != plan.EmployeeId)
					{
						result = new VacationPlanResult(false, null, "La solicitud pertenece a otro colaborador.");
					}
					else if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(plan.EmployeeId))
					{
						result = new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
					}
					else if (await db.VacationPlans.AnyAsync((VacationPlan candidate) => candidate.Id != planId && candidate.EmployeeId == plan.EmployeeId && candidate.FechaInicioPropuesta <= request.EndDate && candidate.FechaFinPropuesta >= request.StartDate, cancellationToken))
					{
						result = new VacationPlanResult(false, null, "Al ajustar, el plan se cruzaría con otro plan del colaborador.");
					}
					else
					{
						if (!IsPendingBukRequest(request.Status))
							return new VacationPlanResult(false, null, "La solicitud no está pendiente en Buk; requiere revisión y trazabilidad antes de modificar el plan.");
						if (allocation is null || allocation.Count == 0)
							return new VacationPlanResult(false, null, "Selecciona una distribución válida del motor de fraccionamiento antes de adaptar el plan.");
						var validated = await ValidateAvailabilityAndResolveAsync(
							db, plan.EmployeeId, request.StartDate, request.EndDate, allocation, [plan.Id], cancellationToken, request.VacationId);
						if (validated.Error is not null || validated.Legs is null)
							return new VacationPlanResult(false, null, validated.Error ?? "La distribución dejó de estar disponible; vuelve a simularla.");
						if (!IsSingleRequestDistribution(validated.Legs, request.StartDate, request.EndDate))
							return new VacationPlanResult(false, null, "La solicitud requiere dividirse entre bloques. Permanece pendiente de regularización en Buk; no se incorporó.");
						if (attributionService is null)
							return new VacationPlanResult(false, null, "No está disponible la persistencia de la distribución de fraccionamiento.");
						DateOnly inicioAnterior = plan.FechaInicioPropuesta;
						DateOnly finAnterior = plan.FechaFinPropuesta;
						plan.FechaInicioPropuesta = request.StartDate;
						plan.FechaFinPropuesta = request.EndDate;
						plan.DiasPropuestos = request.EndDate.DayNumber - request.StartDate.DayNumber + 1;
						plan.Estado = VacationPlanStatus.Confirmado;
						plan.SolicitudId = request.VacationId;
						if (!await VacationFractionationAttributionLifecycle.CopyPlanToRequestAsync(
								db, plan, request, clock.UtcStamp(), cancellationToken))
							return new VacationPlanResult(false, null,
								"La atribución de fraccionamiento no coincide con la solicitud y requiere revisión.");
						VacationPlan vacationPlan = plan;
						vacationPlan.DesgloseBolsas = await DesgloseBolsasAsync(db, plan.EmployeeId, request.StartDate, plan.DiasPropuestos, plan.Id, cancellationToken);
						plan.UpdatedAt = clock.UtcStamp();
						await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
						await db.SaveChangesAsync(cancellationToken);
						await attributionService.ReplacePlanDistributionAsync(
							db, plan, validated.Legs, bossEmployeeId, null, cancellationToken);
						await transaction.CommitAsync(cancellationToken);
						await RefrescarSnapshotAsync(desde: (inicioAnterior < request.StartDate) ? inicioAnterior : request.StartDate, hasta: (finAnterior > request.EndDate) ? finAnterior : request.EndDate, employeeId: plan.EmployeeId);
						result = new VacationPlanResult(true, plan.Id);
					}
				}
				return result;
			});
		}
		if (result.Succeeded) InvalidateBalances(bossEmployeeId, unrestricted);
		return result;
	}

	public async Task<VacationPlanResult> EmparejarPlanConSolicitudAsync(int bossEmployeeId, int planId, int vacationId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		if (writeGuard != null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
		await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		var plan = await db.VacationPlans.FirstOrDefaultAsync(candidate => candidate.Id == planId, cancellationToken);
		if (plan is null) return new VacationPlanResult(false, null, "El plan ya no existe.");
		var request = await db.VacationRequests.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.VacationId == vacationId, cancellationToken);
		if (request is null) return new VacationPlanResult(false, null, "La solicitud ya no existe.");
		if (request.RequiereAuditoria == true || string.Equals(request.Status, "rejected", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(request.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(request.Status, "canceled", StringComparison.OrdinalIgnoreCase))
			return new VacationPlanResult(false, null, "La solicitud no está vigente en Buk.");
		if (request.EmployeeId != plan.EmployeeId) return new VacationPlanResult(false, null, "La solicitud pertenece a otro colaborador.");
		if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(plan.EmployeeId))
			return new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
		if (plan.FechaInicioPropuesta != request.StartDate || plan.FechaFinPropuesta != request.EndDate)
			return new VacationPlanResult(false, null, "El emparejamiento manual solo une coincidencias exactas. Usa AjustarPlanASolicitudAsync para adaptar fechas.");
		if (!await VacationFractionationAttributionLifecycle.CopyPlanToRequestAsync(
				db, plan, request, clock.UtcStamp(), cancellationToken))
			return new VacationPlanResult(false, null,
				"Las atribuciones guardadas no coinciden con la solicitud; requiere revisión antes de emparejar.");

		plan.SolicitudId = request.VacationId;
		plan.Estado = VacationPlanStatus.Confirmado;
		plan.UpdatedAt = clock.UtcStamp();
		await db.SaveChangesAsync(cancellationToken);
		InvalidateBalances(bossEmployeeId, unrestricted);
		return new VacationPlanResult(true, plan.Id);
	}
	public async Task<VacationPlanResult> VincularSolicitudAMatrizAsync(int bossEmployeeId, int vacationId, bool unrestricted, string? createdByEmail = null, CancellationToken cancellationToken = default(CancellationToken), IReadOnlyList<VacationPlanningAllocationLeg>? allocation = null)
	{
		if (PlanningWriteBlocked() is { } blocked) return blocked;
		if (writeGuard != null)
		{
			await writeGuard.EnsureCanWriteAsync(cancellationToken);
		}
		VacationPlanResult result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			var attempt = 0;
			result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
			{
				var isRetry = attempt++ > 0;
				if (isRetry) db.ChangeTracker.Clear();
				VacationRequest? request = await db.VacationRequests.AsNoTracking().FirstOrDefaultAsync((VacationRequest candidate) => candidate.VacationId == vacationId, cancellationToken);
				if (isRetry
					&& request is not null
					&& allocation is { Count: > 0 }
					&& await FindCommittedIncorporationAsync(db, request, allocation, cancellationToken) is { } committedPlanId)
					return new VacationPlanResult(true, committedPlanId);
				VacationPlanResult result;
				if (request == null)
				{
					result = new VacationPlanResult(false, null, "La solicitud ya no existe.");
				}
				else if (request.RequiereAuditoria == true)
				{
					result = new VacationPlanResult(false, null, "La solicitud fue borrada en Buk: requiere auditoría.");
				}
				else if (!IsPendingBukRequest(request.Status))
				{
					result = new VacationPlanResult(false, null, "La solicitud aprobada o con estado no pendiente requiere revisión y trazabilidad; no se incorporó automáticamente.");
				}
				else if (!unrestricted && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(request.EmployeeId))
				{
					result = new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
				}
				else if (allocation is null || allocation.Count == 0)
				{
					result = new VacationPlanResult(false, null, "Selecciona una distribución válida del motor de fraccionamiento antes de incorporar la solicitud.");
				}
				else if (fractionationService is null || attributionService is null)
				{
					result = new VacationPlanResult(false, null, "No está disponible la validación y persistencia del motor de fraccionamiento.");
				}
				else if (await db.VacationPlans.AnyAsync(candidate => candidate.EmployeeId == request.EmployeeId
					&& candidate.SolicitudId == request.VacationId
					&& (candidate.Origen != VacationPlanOrigin.BukEspejo
						|| candidate.FechaInicioPropuesta != request.StartDate
						|| candidate.FechaFinPropuesta != request.EndDate), cancellationToken))
				{
					result = new VacationPlanResult(false, null, "La solicitud ya tiene una planificación formal asociada o una asociación con fechas distintas.");
				}
				else
				{
					VacationPlan? exactPlan = await db.VacationPlans.FirstOrDefaultAsync(
						(VacationPlan candidate) => candidate.EmployeeId == request.EmployeeId
							&& candidate.FechaInicioPropuesta == request.StartDate
							&& candidate.FechaFinPropuesta == request.EndDate,
						cancellationToken);
					DateTime now = clock.UtcStamp();

					if (exactPlan is not null && !VacationPlanOrigin.IsAutoGenerated(exactPlan))
					{
						result = new VacationPlanResult(false, null, "Ya existe un plan local con las mismas fechas de esa solicitud.");
					}
					else if (exactPlan is not null)
					{
						var validated = await ValidateAvailabilityAndResolveAsync(
							db, request.EmployeeId, request.StartDate, request.EndDate, allocation, [exactPlan.Id], cancellationToken, request.VacationId);
						if (validated.Error is not null || validated.Legs is null)
							return new VacationPlanResult(false, null, validated.Error ?? "La distribución dejó de estar disponible; vuelve a simularla.");
						await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
						// El plan espejo de Buk se reconoce como planificación incorporada sin tocar fechas.
						exactPlan.Estado = VacationPlanStatus.Confirmado;
						exactPlan.Origen = VacationPlanOrigin.BukIncorporado;
						exactPlan.SolicitudId = request.VacationId;
						exactPlan.Observaciones = $"{VacationPlanOrigin.IncorporadoPrefix} - Solicitud #{request.VacationId}";
						exactPlan.UpdatedAt = now;
						exactPlan.CreatedByEmail = string.IsNullOrWhiteSpace(createdByEmail) ? exactPlan.CreatedByEmail : createdByEmail.Trim();
						exactPlan.CreatedByEmployeeId = bossEmployeeId > 0 ? bossEmployeeId : exactPlan.CreatedByEmployeeId;
						await db.SaveChangesAsync(cancellationToken);
						await attributionService.ReplacePlanDistributionAsync(db, exactPlan, validated.Legs, bossEmployeeId, createdByEmail, cancellationToken);
						await transaction.CommitAsync(cancellationToken);
						await RefrescarSnapshotAsync(request.EmployeeId, request.StartDate, request.EndDate);
						result = new VacationPlanResult(true, exactPlan.Id);
					}
					else
					{
						var validated = await ValidateAvailabilityAndResolveAsync(
							db, request.EmployeeId, request.StartDate, request.EndDate, allocation, [], cancellationToken, request.VacationId);
						if (validated.Error is not null || validated.Legs is null)
							return new VacationPlanResult(false, null, validated.Error ?? "La distribución dejó de estar disponible; vuelve a simularla.");
						if (!IsSingleRequestDistribution(validated.Legs, request.StartDate, request.EndDate))
							return new VacationPlanResult(false, null, "La solicitud requiere dividirse entre bloques. Permanece pendiente de regularización en Buk; no se incorporó.");
						int dias = request.EndDate.DayNumber - request.StartDate.DayNumber + 1;
						VacationPlan vacationPlan = new VacationPlan
						{
							EmployeeId = request.EmployeeId,
							FechaInicioPropuesta = request.StartDate,
							FechaFinPropuesta = request.EndDate,
							DiasPropuestos = dias,
							Estado = VacationPlanStatus.Confirmado,
							Origen = VacationPlanOrigin.BukIncorporado,
							SolicitudId = request.VacationId
						};
						VacationPlan vacationPlan2 = vacationPlan;
						vacationPlan2.DesgloseBolsas = await DesgloseBolsasAsync(db, request.EmployeeId, request.StartDate, dias, null, cancellationToken);
						vacationPlan.CreatedAt = now;
						vacationPlan.UpdatedAt = now;
						vacationPlan.CreatedByEmail = (string.IsNullOrWhiteSpace(createdByEmail) ? null : createdByEmail.Trim());
						vacationPlan.CreatedByEmployeeId = ((bossEmployeeId > 0) ? new int?(bossEmployeeId) : ((int?)null));
						VacationPlan plan = vacationPlan;
						await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
						db.VacationPlans.Add(plan);
						await db.SaveChangesAsync(cancellationToken);
						await attributionService.ReplacePlanDistributionAsync(db, plan, validated.Legs, bossEmployeeId, createdByEmail, cancellationToken);
						await transaction.CommitAsync(cancellationToken);
						await RefrescarSnapshotAsync(request.EmployeeId, request.StartDate, request.EndDate);
						result = new VacationPlanResult(true, plan.Id);
					}
				}
				return result;
			});
		}
		if (result.Succeeded) InvalidateBalances(bossEmployeeId, unrestricted);
		return result;
	}

	private async Task<int?> FindCommittedIncorporationAsync(
		IbrDbContext db,
		VacationRequest request,
		IReadOnlyList<VacationPlanningAllocationLeg> allocation,
		CancellationToken cancellationToken)
	{
		var plans = await db.VacationPlans.AsNoTracking()
			.Where(plan => plan.EmployeeId == request.EmployeeId
				&& plan.SolicitudId == request.VacationId
				&& plan.FechaInicioPropuesta == request.StartDate
				&& plan.FechaFinPropuesta == request.EndDate
				&& plan.Estado == VacationPlanStatus.Confirmado
				&& plan.Origen == VacationPlanOrigin.BukIncorporado)
			.OrderBy(plan => plan.Id)
			.Take(2)
			.ToListAsync(cancellationToken);
		if (plans.Count != 1) return null;
		var rows = await db.VacationFractionationAttributions.AsNoTracking()
			.Where(row => row.EmployeeId == plans[0].EmployeeId
				&& row.OriginType == VacationFractionationOriginType.Plan
				&& row.OriginId == plans[0].Id)
			.ToListAsync(cancellationToken);
		return AllocationMatchesPersistedRows(allocation, rows) ? plans[0].Id : null;
	}

	private static bool IsPendingBukRequest(string? status) =>
		string.Equals(status?.Trim(), "submitted", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(status?.Trim(), "pre_approved", StringComparison.OrdinalIgnoreCase);

	private static bool IsSingleRequestDistribution(
		IReadOnlyList<VacationPlanningAllocationLeg> legs,
		DateOnly start,
		DateOnly end) =>
		legs.Count == 1 && legs[0].StartDate == start && legs[0].EndDate == end;

	private async Task LockAllocationEligibilityAsync(
		IbrDbContext db,
		int employeeId,
		IReadOnlyList<VacationPlanningAllocationLeg> allocation,
		CancellationToken cancellationToken)
	{
		var asOf = clock.PeruToday();
		var groups = allocation
			.GroupBy(leg => (Vinculo: leg.VinculoLaboralId.Trim(), Earning: leg.EarningPeriodId.Trim()))
			.OrderBy(group => group.Key.Vinculo, StringComparer.OrdinalIgnoreCase)
			.ThenBy(group => group.Key.Earning, StringComparer.OrdinalIgnoreCase);
		foreach (var group in groups)
			await VacationFractionationConcurrencyLocks.LockForEligibilityAsync(
				db, employeeId, group.Key.Vinculo, group.Key.Earning, asOf, cancellationToken);
	}

	public async Task<VacationMatrizDto> GetMatrizAsync(int bossEmployeeId, bool unrestricted, int horizonMonths = 4, CancellationToken cancellationToken = default(CancellationToken), int? targetEmployeeId = null)
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var result = await GetMatrizCoreAsync(bossEmployeeId, unrestricted, horizonMonths, reconcilePlanning: true, cancellationToken, targetEmployeeId);
		logger.LogInformation("Matriz de planificación calculada. Jefe={BossEmployeeId}; filas={RowCount}; horizonteMeses={HorizonMonths}; duraciónMs={ElapsedMilliseconds}.",
			bossEmployeeId, result.Rows.Count, horizonMonths, timer.ElapsedMilliseconds);
		return result;
	}

	public async Task<VacationMatrizDto> GetMatrizConsultaAsync(int bossEmployeeId, bool unrestricted, int horizonMonths = 4, CancellationToken cancellationToken = default, int? targetEmployeeId = null, IReadOnlyCollection<int>? includedEmployeeIds = null)
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var result = await GetMatrizCoreAsync(bossEmployeeId, unrestricted, horizonMonths, reconcilePlanning: false,
			cancellationToken, targetEmployeeId, includedEmployeeIds: includedEmployeeIds);
		logger.LogInformation("Matriz lectura completa: filas={Rows}; empleados_solicitados={RequestedEmployees}; irrestricto={Unrestricted}; ms={ElapsedMs}; reconciliation=false.",
			result.Rows.Count, includedEmployeeIds?.Count, unrestricted, timer.ElapsedMilliseconds);
		return result;
	}

	private async Task<VacationMatrizDto> GetMatrizCoreAsync(
		int bossEmployeeId,
		bool unrestricted,
		int horizonMonths,
		bool reconcilePlanning,
		CancellationToken cancellationToken,
		int? targetEmployeeId = null,
		IReadOnlyList<VacationBalanceDto>? balanceSnapshot = null,
		PlanningLedgerSnapshot? planningLedgerSnapshot = null,
		IReadOnlyCollection<int>? includedEmployeeIds = null)
	{
		var matrixTimer = System.Diagnostics.Stopwatch.StartNew();
		var balanceTimer = System.Diagnostics.Stopwatch.StartNew();
		IReadOnlyList<VacationBalanceDto> balances = balanceSnapshot ?? (targetEmployeeId is { } target
			? await ComputeBalancesAsync(bossEmployeeId, unrestricted, cancellationToken, target)
			: includedEmployeeIds is { } included
				? await ComputeBalancesAsync(bossEmployeeId, unrestricted, cancellationToken,
					includedEmployeeIds: included.ToHashSet())
				: await GetBalancesAsync(bossEmployeeId, unrestricted, cancellationToken));
		logger.LogInformation("Matriz lectura: saldos_ms={ElapsedMs}; empleados={Employees}; irrestricto={Unrestricted}.", balanceTimer.ElapsedMilliseconds, balances.Count, unrestricted);
		DateOnly now = clock.PeruToday();
		DateOnly firstMonth = new DateOnly(now.Year, now.Month, 1);
		int horizon = Math.Max(1, horizonMonths);
		DateOnly windowEnd = firstMonth.AddMonths(horizon).AddDays(-1);
		CultureInfo culture = CultureInfo.GetCultureInfo("es-PE");
		List<VacationMatrizMonthDto> months = Enumerable.Range(0, horizon).Select((int offset) =>
		{
			DateOnly dateOnly2 = firstMonth.AddMonths(offset);
			string monthName = culture.DateTimeFormat.GetMonthName(dateOnly2.Month);
			return new VacationMatrizMonthDto(dateOnly2.Year, dateOnly2.Month, $"{char.ToUpper(monthName[0], culture)}{monthName.Substring(1)} {dateOnly2.Year}");
		}).ToList();
		if (balances.Count == 0)
		{
			return new VacationMatrizDto(months, Array.Empty<VacationMatrizRowDto>());
		}
		VacationMatrizDto result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			int[] employeeIds = balances.Select((VacationBalanceDto vacationBalanceDto) => vacationBalanceDto.EmployeeId).ToArray();
			Dictionary<int, Employee> accrualEmployees = (await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken, targetEmployeeId,
				includedEmployeeIds: includedEmployeeIds?.ToHashSet())).ToDictionary((Employee employee) => employee.EmployeeId);
			IReadOnlyDictionary<int, decimal?> confirmedAnnualDays = await LoadConfirmedAnnualDaysAsync(
				db, accrualEmployees.Values, now, cancellationToken);
			logger.LogInformation("[DIAG-COVERAGE] GetMatriz: {EmployeeCount} colaboradores; inicio reconciliación.", employeeIds.Length);
			if (reconcilePlanning)
			{
				try
				{
					if (vacationPlanningGate is null)
					{
						await VacationPlanReconciler.ReconcileAsync(db, employeeIds, clock, cancellationToken, planningLedgerReader);
					}
					else if (await vacationPlanningGate.TryEnterPlanningReconciliationAsync(cancellationToken) is { } reconciliationLease)
					{
						await using (reconciliationLease)
							await VacationPlanReconciler.ReconcileAsync(db, employeeIds, clock, cancellationToken, planningLedgerReader);
					}
				}
				catch (Exception exception)
				{
					logger.LogError(exception, "[DIAG-COVERAGE] GetMatriz falló en VacationPlanReconciler. Empleados={EmployeeIds}.", string.Join(',', employeeIds));
					throw;
				}
			}
			List<VacationRequest> requests = await (from request in db.VacationRequests.AsNoTracking()
				where employeeIds.Contains(request.EmployeeId) && request.VacationId > 0 && request.Status != "rejected" && request.Status != "cancelled" && request.Status != "canceled" && request.RequiereAuditoria != (bool?)true && request.EndDate >= firstMonth
				select request).ToListAsync(cancellationToken);
			logger.LogInformation("[DIAG-COVERAGE] GetMatriz: {RequestCount} solicitudes cargadas.", requests.Count);
			List<VacationPlan> plans;
			try
			{
				plans = await (from plan in db.VacationPlans.AsNoTracking().Include((VacationPlan plan) => plan.CreatedByEmployee)
					where employeeIds.Contains(plan.EmployeeId) && plan.FechaFinPropuesta >= firstMonth
					select plan).ToListAsync(cancellationToken);
			}
			catch (Exception exception)
			{
				logger.LogError(exception, "[DIAG-COVERAGE] GetMatriz falló al cargar planes. Empleados={EmployeeIds}.", string.Join(',', employeeIds));
				throw;
			}
			logger.LogInformation("[DIAG-COVERAGE] GetMatriz: {PlanCount} planes cargados. Mes inicial={FirstMonth}.", plans.Count, firstMonth);			DateOnly criticalLimit = now.AddMonths(3);
			DateOnly alertLimit = now.AddMonths(6);
			var ledgerLoadTimer = System.Diagnostics.Stopwatch.StartNew();
			var planningLedger = planningLedgerSnapshot
				?? await LoadPlanningLedgerAsync(db, employeeIds, now, cancellationToken);
			logger.LogInformation("Matriz lectura: ledger_cargado_ms={ElapsedMs}; ledger={LedgerRows}; cuentas={Accounts}; reservas={Reservations}; retenciones={Holds}.", ledgerLoadTimer.ElapsedMilliseconds, planningLedger.Rows.Count, planningLedger.Accounts.Count, planningLedger.Reservations.Count, planningLedger.Holds.Count);
			var indexTimer = System.Diagnostics.Stopwatch.StartNew();
			var requestsByEmployee = requests.ToLookup(request => request.EmployeeId);
			var plansByEmployee = plans.ToLookup(plan => plan.EmployeeId);
			var ledgerByEmployee = planningLedger.Rows.ToLookup(row => row.EmployeeId);
			var accountsByEmployee = planningLedger.Accounts.ToLookup(row => row.EmployeeId);
			var reservationsByEmployee = planningLedger.Reservations.ToLookup(row => row.EmployeeId);
			var holdsByEmployee = planningLedger.Holds.ToLookup(row => row.EmployeeId);
			logger.LogInformation("Matriz lectura: indices_ms={ElapsedMs}; empleados={Employees}.", indexTimer.ElapsedMilliseconds, employeeIds.Length);
			Dictionary<int, List<(DateOnly Expiration, decimal Days, string Level)>> c4RiskTranches =
				planningLedger.Rows
					.Where(row => row.BagType == "Legales" && row.PendingBalance > 0m && row.MaxUseDate != null
						&& row.MaxUseDate.Value >= now && row.MaxUseDate.Value < alertLimit)
					.GroupBy(row => row.EmployeeId)
					.ToDictionary(
						g => g.Key,
						g => g.OrderBy(row => row.MaxUseDate)
							.Select(row => (
								Expiration: row.MaxUseDate.GetValueOrDefault(),
								Days: row.PendingBalance,
								Level: row.MaxUseDate.Value < criticalLimit ? "critico" : "alerta"))
							.ToList());
			var ledgerPeriodRows = planningLedger.Rows
				.Where(row => employeeIds.Contains(row.EmployeeId) && row.IsCurrent && !string.IsNullOrEmpty(row.Period))
				.Select(row => new
				{
					row.EmployeeId,
					row.Period,
					row.PeriodStartDate,
					row.PeriodEndDate,
					row.MaxUseDate,
					row.PendingBalance,
					row.TruncatedDays
				}).ToList();
			Dictionary<int, List<(string Period, DateOnly? Start, DateOnly? End, DateOnly? MaxUse, decimal Saldo, decimal Truncas)>> periodsByEmployee =
				(from row in ledgerPeriodRows
				 group row by row.EmployeeId).ToDictionary(
					group => group.Key,
					group => group.Select(row => (row.Period, row.PeriodStartDate, row.PeriodEndDate, row.MaxUseDate, row.PendingBalance, row.TruncatedDays)).ToList());
			List<VacationMatrizRowDto> rows = new List<VacationMatrizRowDto>();
			foreach (VacationBalanceDto balance in balances)
			{
				DateOnly? dateOnly = accrualEmployees.GetValueOrDefault(balance.EmployeeId)?.HireDate;
				int num;
				if (dateOnly.HasValue)
				{
					DateOnly hire = dateOnly.GetValueOrDefault();
					num = ((now < hire.AddYears(1)) ? 1 : 0);
				}
				else
				{
					num = 0;
				}
				bool esPrimerPeriodo = (byte)num != 0;
				var employeeRequests = requestsByEmployee[balance.EmployeeId].ToList();
				var employeePlans = plansByEmployee[balance.EmployeeId].ToList();
				decimal overdueDays = balance.DaysVencido + balance.DiasAcumulados;
				decimal riskTotal = balance.DaysVencido + balance.DiasAcumulados + balance.DaysCritico + balance.DaysAlerta;
				PlanningCoverageResult planningCoverage;
				try
				{
					planningCoverage = PlanningCoverageBuilder.Build(new PlanningCoverageInput(
						balance.EmployeeId,
						now,
						riskTotal,
						PlanningCoverageReader.MapPlans(employeePlans),
						PlanningCoverageReader.MapRequests(employeeRequests),
						HistoricalRegularizationStart: planningControlStart));
				}
				catch (Exception exception)
				{
					logger.LogError(exception,
						"[DIAG-COVERAGE] PlanningCoverageBuilder falló. Empleado={EmployeeId}; planes={PlanCount}; solicitudes={RequestCount}; riesgo={Risk}; pendientes={Pending}.",
						balance.EmployeeId, employeePlans.Count, employeeRequests.Count, riskTotal, balance.DaysPending);
					throw;
				}
				logger.LogInformation(
					"[DIAG-COVERAGE] Empleado={EmployeeId}; planes={PlanCount}; solicitudes={RequestCount}; cobertura={Covered}; local={Local}; conciliado={Conciliated}; pendientePlan={Pending}.",
					balance.EmployeeId, employeePlans.Count, employeeRequests.Count,
					planningCoverage.TotalPlanningCoverageDays,
					planningCoverage.LocalUnconciliatedDays,
					planningCoverage.ConciliatedBukDays,
					planningCoverage.PendingPlanningDays);				int pendingConciliations = planningCoverage.PendingConciliations;

				List<VacationMatrizBlockDto> blocks = BuildBlocks(
					employeeRequests.Where((VacationRequest request) => request.StartDate <= windowEnd).ToList(),
					employeePlans
						.Where((VacationPlan plan) => !VacationPlanOrigin.IsAutoGenerated(plan) && plan.FechaInicioPropuesta <= windowEnd)
						.ToList());
				blocks = SplitBlocksByMonth(blocks, firstMonth, windowEnd);
				blocks = blocks.Select((VacationMatrizBlockDto block) => (block.Kind == "consolidado" && block.EndDate <= now) ? block with
				{
					Kind = "gozado"
				} : block).ToList();
				List<(DateOnly End, decimal Days)> bukItems = planningCoverage.CoverageItems
					.Where(item => item.Kind == PlanningCoverageKind.Conciliated)
					.Select(item => (End: item.EndDate, Days: item.Days))
					.ToList();
				List<(DateOnly End, decimal Days)> localItems = planningCoverage.CoverageItems
					.Where(item => item.Kind == PlanningCoverageKind.Local)
					.Select(item => (End: item.EndDate, Days: item.Days))
					.ToList();
				List<(DateOnly End, decimal Days)> bukPeriodItems = bukItems.ToList();
				List<(DateOnly End, decimal Days)> localPeriodItems = localItems.ToList();
				List<(DateOnly Expiration, decimal Days, string Level, bool Historical)> riskTranches = new List<(DateOnly, decimal, string, bool)>();
				if (overdueDays > 0m)
				{
					// La deuda histórica se imputa al mes actual solo para el semáforo; NO es un
					// vencimiento real y se marca como tal para diferenciarla en el modal.
					riskTranches.Add((now, overdueDays, "critico", true));
				}
				riskTranches.AddRange(c4RiskTranches.GetValueOrDefault(balance.EmployeeId, new List<(DateOnly Expiration, decimal Days, string Level)>())
					.Select(tranche => (tranche.Expiration, tranche.Days, tranche.Level, false)));
				DateOnly? limitExpiration = null;
				foreach (var tranche in riskTranches)
				{
					if (tranche.Historical) continue;
					limitExpiration = tranche.Expiration;
					break;
				}
				if (limitExpiration is null && riskTranches.Count > 0) limitExpiration = riskTranches[0].Expiration;
				List<VacationMatrizExpirationDto> merged = (from tranche in riskTranches
					group tranche by (Year: tranche.Expiration.Year, Month: tranche.Expiration.Month) into @group
					select new VacationMatrizExpirationDto(@group.Key.Year, @group.Key.Month, @group.Sum(tranche => tranche.Days))).ToList();
				int bukCursor = 0;
				int localCursor = 0;
				Dictionary<(int Year, int Month), decimal> bukCoveredByMonth = new Dictionary<(int, int), decimal>();
				Dictionary<(int Year, int Month), decimal> coveredByMonth = new Dictionary<(int, int), decimal>();
				Dictionary<(int Year, int Month), List<VacationMatrizRiskExpirationDto>> tranchesByMonth = new Dictionary<(int, int), List<VacationMatrizRiskExpirationDto>>();
				Dictionary<(int Year, int Month), decimal> historicalByMonth = new Dictionary<(int, int), decimal>();
				Dictionary<(int Year, int Month), (decimal Expiring, decimal Covered, decimal Buk, decimal Remaining)> alertaByMonth = new Dictionary<(int, int), (decimal, decimal, decimal, decimal)>();
				foreach (var item in riskTranches)
				{
					DateOnly expiration = item.Expiration;
					decimal days = item.Days;
					string level = item.Level;
					bool historical = item.Historical;
					decimal remaining = days;
					decimal bukCovered = TakeCoverage(bukItems, ref bukCursor, expiration, remaining);
					remaining -= bukCovered;
					decimal localCovered = TakeCoverage(localItems, ref localCursor, expiration, remaining);
					remaining -= localCovered;
					(int Year, int Month) key = (Year: expiration.Year, Month: expiration.Month);
					bukCoveredByMonth[key] = bukCoveredByMonth.GetValueOrDefault(key) + bukCovered;
					coveredByMonth[key] = coveredByMonth.GetValueOrDefault(key) + bukCovered + localCovered;
					if (historical) historicalByMonth[key] = historicalByMonth.GetValueOrDefault(key) + days;
					if (!tranchesByMonth.TryGetValue(key, out List<VacationMatrizRiskExpirationDto> list))
					{
						list = new List<VacationMatrizRiskExpirationDto>();
						tranchesByMonth[key] = list;
					}
					list.Add(new VacationMatrizRiskExpirationDto(expiration, days, remaining, level, historical));
					if (level == "alerta")
					{
						var (alertExpiring, alertCovered, alertBuk, alertRemaining) = alertaByMonth.GetValueOrDefault(key);
						alertaByMonth[key] = (alertExpiring + days, alertCovered + bukCovered + localCovered, alertBuk + bukCovered, alertRemaining + remaining);
					}
					list = null;
				}
				decimal alertPlanned = alertaByMonth.Values.Sum(((decimal Expiring, decimal Covered, decimal Buk, decimal Remaining) entry) => entry.Covered);
				decimal coberturaMeta = coveredByMonth.Values.Sum();
				decimal bukCoveredTotal = bukCoveredByMonth.Values.Sum();
				decimal planCoveredTotal = Math.Max(0m, coberturaMeta - bukCoveredTotal);
				decimal remainingCoverage = Math.Max(0m, riskTotal - coberturaMeta);
				IReadOnlyList<VacationPeriodCoverageDto> periodCoverage = BuildPeriodCoverage(
					periodsByEmployee.GetValueOrDefault(balance.EmployeeId) ?? [],
					bukPeriodItems,
					localPeriodItems,
					now);
				var (approvedReservations, saldoDisponible) = ComputeOfficialAvailability(
					ledgerByEmployee[balance.EmployeeId],
					accountsByEmployee[balance.EmployeeId],
					reservationsByEmployee[balance.EmployeeId],
					holdsByEmployee[balance.EmployeeId],
					Math.Max(0m, balance.DaysPending + balance.DaysVencido + balance.DiasAcumulados));
				rows.Add(new VacationMatrizRowDto(BossName: balance.BossName, DaysPlanned: Math.Max(0m, coberturaMeta - alertPlanned), CoberturaMeta: Math.Min(riskTotal, planningCoverage.TotalPlanningCoverageDays), PlanCoveredDays: planCoveredTotal, BukCoveredDays: bukCoveredTotal, RemainingDays: remainingCoverage, PeriodCoverage: periodCoverage, PlanningCoveredDays: planningCoverage.TotalPlanningCoverageDays, LocalUnconciliatedDays: planningCoverage.LocalUnconciliatedDays, ConciliatedBukDays: planningCoverage.ConciliatedBukDays, PendingPlanningDays: planningCoverage.PendingPlanningDays, Risks: months.Select((VacationMatrizMonthDto month) =>
				{
					(int, int) key2 = (month.Year, month.Month);
					List<VacationMatrizRiskExpirationDto> list3 = tranchesByMonth.GetValueOrDefault(key2) ?? new List<VacationMatrizRiskExpirationDto>();
					decimal num2 = list3.Sum((VacationMatrizRiskExpirationDto tranche) => tranche.Days);
					decimal valueOrDefault = coveredByMonth.GetValueOrDefault(key2);
					decimal valueOrDefault2 = bukCoveredByMonth.GetValueOrDefault(key2);
					decimal remainingDays = list3.Sum((VacationMatrizRiskExpirationDto tranche) => tranche.RemainingDays);
					var (daysAlerta, coveredAlertaDays, bukAlertaDays, remainingAlertaDays) = alertaByMonth.GetValueOrDefault(key2);
					decimal historicalDays = historicalByMonth.GetValueOrDefault(key2);
					IReadOnlyList<VacationMatrizRiskDetailDto> readOnlyList2;
					if (!(num2 <= 0m))
					{
						IReadOnlyList<VacationMatrizRiskDetailDto> readOnlyList = new VacationMatrizRiskDetailDto[] { new VacationMatrizRiskDetailDto(balance.EmployeeId, balance.FullName, num2, (list3.FirstOrDefault((VacationMatrizRiskExpirationDto tranche) => tranche.RemainingDays > 0m) ?? list3[0]).Date, valueOrDefault, valueOrDefault2, remainingDays, list3, historicalDays) };
						readOnlyList2 = readOnlyList;
					}
					else
					{
						IReadOnlyList<VacationMatrizRiskDetailDto> readOnlyList = Array.Empty<VacationMatrizRiskDetailDto>();
						readOnlyList2 = readOnlyList;
					}
					IReadOnlyList<VacationMatrizRiskDetailDto> details = readOnlyList2;
					return new VacationMatrizMonthRiskDto(month.Year, month.Month, num2, valueOrDefault, remainingDays, valueOrDefault2, details, daysAlerta, coveredAlertaDays, bukAlertaDays, remainingAlertaDays, historicalDays);
				}).ToList(), EsAdelanto: balance.DiasTruncas > 0m && balance.DiasNormales - balance.DiasTruncas <= 0.01m && balance.DiasPrioritarios <= 0m && balance.DiasAcumulados <= 0m, EmployeeId: balance.EmployeeId, FullName: balance.FullName, Email: balance.Email, IsBoss: balance.EmployeeId == bossEmployeeId, DaysPending: balance.DaysPending, NextExpiration: balance.NextExpiration ?? balance.UpcomingExpiration, RequiresAudit: balance.RequiresAudit, HasActiveRequests: balance.HasActiveRequests, Blocks: blocks, Expirations: merged, DaysPorVencer: balance.DaysCritico, LimitExpiration: limitExpiration, Priority: balance.Priority, DaysVencido: balance.DaysVencido, DiasPrioritarios: balance.DiasPrioritarios, DiasHistoricosPrioritarios: balance.DiasHistoricosPrioritarios, PrioridadVencimiento: balance.PrioridadVencimiento, DiasAcumulados: balance.DiasAcumulados, DaysAlerta: balance.DaysAlerta, EsPrimerPeriodo: esPrimerPeriodo, DiasTruncas: balance.DiasTruncas, PendingConciliations: pendingConciliations, PlanningBuckets: BuildPlanBuckets(ledgerByEmployee[balance.EmployeeId].ToList(), balance, now), ReservasAprobadas: approvedReservations, SaldoDisponible: saldoDisponible));
			}
			rows = rows
				.OrderBy((VacationMatrizRowDto row) => row.Priority switch
				{
					"critico" => 0,
					"alto" => 1,
					_ => 2
				})
				.ThenByDescending((VacationMatrizRowDto row) => row.FaltanteMeta)
				.ThenBy((VacationMatrizRowDto row) => row.NextExpiration ?? row.LimitExpiration ?? DateOnly.MaxValue)
				.ThenBy((VacationMatrizRowDto row) => row.FullName, StringComparer.CurrentCultureIgnoreCase)
				.ToList();
			List<VacationMatrizRowDto> list2 = new List<VacationMatrizRowDto>();
			list2.AddRange(rows.Where((VacationMatrizRowDto row) => !row.EsPrimerPeriodo));
			IReadOnlyList<VacationMatrizAccrualRowDto> accrualRows;
			try
			{
				accrualRows = BuildAccrualRows(list2, accrualEmployees, confirmedAnnualDays, months, now);
			}
			catch (Exception exception)
			{
				logger.LogError(exception, "[DIAG-COVERAGE] GetMatriz falló construyendo devengo. Filas={RowCount}.", list2.Count);
				throw;
			}
			IReadOnlyList<VacationMatrizAdelantoRowDto> adelantoRows;
			try
			{
				adelantoRows = await BuildAdelantoRowsAsync(db, rows, accrualEmployees, confirmedAnnualDays, now, cancellationToken);
			}
			catch (Exception exception)
			{
				logger.LogError(exception, "[DIAG-COVERAGE] GetMatriz falló construyendo adelantos. Filas={RowCount}.", rows.Count);
				throw;
			}
			result = new VacationMatrizDto(months, rows, accrualRows, adelantoRows);
			logger.LogInformation("[DIAG-COVERAGE] GetMatriz completado. Filas={RowCount}; devengo={AccrualCount}; adelantos={AdvanceCount}.", rows.Count, accrualRows.Count, adelantoRows.Count);
		}
		logger.LogInformation("Matriz de consulta calculada. Jefe={BossEmployeeId}; filas={RowCount}; horizonteMeses={HorizonMonths}; irrestricto={Unrestricted}; duraciónMs={ElapsedMilliseconds}.", bossEmployeeId, result.Rows.Count, horizonMonths, unrestricted, matrixTimer.ElapsedMilliseconds);
		return result;
	}

	private static decimal TakeCoverage(List<(DateOnly End, decimal Days)> items, ref int cursor, DateOnly expiration, decimal want)
	{
		decimal num = 0m;
		while (cursor < items.Count && num < want && items[cursor].End <= expiration)
		{
			decimal num2 = Math.Min(items[cursor].Days, want - num);
			num += num2;
			items[cursor] = (items[cursor].End, items[cursor].Days - num2);
			if (items[cursor].Days <= 0m)
			{
				cursor++;
			}
		}
		return num;
	}

	private static IReadOnlyList<VacationPeriodCoverageDto> BuildPeriodCoverage(
		IReadOnlyList<(string Period, DateOnly? Start, DateOnly? End, DateOnly? MaxUse, decimal Saldo, decimal Truncas)> ledger,
		List<(DateOnly End, decimal Days)> bukItems,
		List<(DateOnly End, decimal Days)> localItems,
		DateOnly today)
	{
		if (ledger.Count == 0)
		{
			return Array.Empty<VacationPeriodCoverageDto>();
		}

		var groups = (from row in ledger
			group row by row.Period into grouped
			select new
			{
				Label = grouped.Key,
				Starts = grouped.Where(row => row.Start is not null).Select(row => row.Start!.Value).ToList(),
				Ends = grouped.Where(row => row.End is not null).Select(row => row.End!.Value).ToList(),
				MaxUses = grouped.Where(row => row.MaxUse is not null).Select(row => row.MaxUse!.Value).ToList(),
				Saldo = grouped.Sum(row => row.Saldo),
				EsTrunco = grouped.Any(row => row.Truncas > 0m)
			}).Select(item => new
			{
				item.Label,
				Start = item.Starts.Count > 0 ? item.Starts.Min() : today,
				Limit = item.MaxUses.Count > 0
					? item.MaxUses.Min()
					: item.Ends.Count > 0 ? item.Ends.Max() : today.AddYears(1),
				item.Saldo,
				item.EsTrunco
			}).OrderBy(item => item.Limit).ThenBy(item => item.Label, StringComparer.OrdinalIgnoreCase).ToList();

		string? currentLabel = (from item in groups
			where !item.EsTrunco && item.Limit >= today
			orderby item.Limit
			select item.Label).FirstOrDefault() ?? groups.FirstOrDefault()?.Label;

		var result = new List<VacationPeriodCoverageDto>(groups.Count);
		int bukCursor = 0;
		int localCursor = 0;
		foreach (var group in groups)
		{
			if (group.Saldo == 0m && !string.Equals(group.Label, currentLabel, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			decimal want = Math.Max(0m, group.Saldo);
			decimal bukCovered = TakeCoverage(bukItems, ref bukCursor, group.Limit, want);
			decimal planCovered = TakeCoverage(localItems, ref localCursor, group.Limit, want - bukCovered);
			result.Add(new VacationPeriodCoverageDto(
				group.Label,
				today,
				group.Limit,
				group.Saldo,
				planCovered,
				bukCovered,
				Math.Max(0m, group.Saldo - planCovered - bukCovered),
				group.EsTrunco,
				string.Equals(group.Label, currentLabel, StringComparison.OrdinalIgnoreCase),
				group.Start));
		}

		return result;
	}

	private static IReadOnlyList<VacationPlanBucketDto> BuildPlanBuckets(
		IReadOnlyList<VacationLedgerFinal> ledgerRows,
		VacationBalanceDto balance,
		DateOnly today)
	{
		DateOnly criticalLimit = today.AddMonths(3);
		DateOnly alertLimit = today.AddMonths(6);
		DateOnly? vencidasDate = FirstDate(ledgerRows.Where(row => row.BagType == "Legales_Vencidas"
			&& Math.Max(0m, row.PendingBalance - row.AccumulatedDays) > 0m).Select(row => row.MaxUseDate));
		DateOnly? acumuladasDate = FirstDate(ledgerRows.Where(row => row.AccumulatedDays > 0m).Select(row => row.MaxUseDate));
		DateOnly? porVencerDate = FirstDate(ledgerRows.Where(row => row.BagType == "Legales" && row.PendingBalance > 0m
			&& row.MaxUseDate >= today && row.MaxUseDate < criticalLimit).Select(row => row.MaxUseDate));
		DateOnly? altoDate = FirstDate(ledgerRows.Where(row => row.BagType == "Legales" && row.PendingBalance > 0m
			&& row.MaxUseDate >= criticalLimit && row.MaxUseDate < alertLimit).Select(row => row.MaxUseDate));
		decimal diasDisponibles = Math.Max(0m, balance.DaysPending - balance.DaysCritico - balance.DaysAlerta);
		decimal truncas = Math.Min(diasDisponibles, Math.Max(0m, balance.DiasTruncas));
		decimal disponibles = Math.Max(0m, diasDisponibles - truncas);
		return
		[
			new VacationPlanBucketDto("vencidas", "Vencidas (Caja B)", balance.DaysVencido, vencidasDate),
			new VacationPlanBucketDto("acumuladas", "Acumuladas (Convenios)", balance.DiasAcumulados, acumuladasDate),
			new VacationPlanBucketDto("por_vencer", "Por vencer (< 3 meses)", balance.DaysCritico, porVencerDate),
			new VacationPlanBucketDto("alto", "Por vencer (4-6 meses)", balance.DaysAlerta, altoDate),
			new VacationPlanBucketDto("disponibles", "Disponibles", disponibles, null),
			new VacationPlanBucketDto("truncas", "Adelanto (truncas)", truncas, null)
		];

		static DateOnly? FirstDate(IEnumerable<DateOnly?> dates)
		{
			var values = dates.Where(date => date.HasValue).Select(date => date!.Value).ToArray();
			return values.Length == 0 ? null : values.Min();
		}
	}

	public async Task<VacationPlanFifoBreakdownDto> GetPlanFifoBreakdownAsync(int employeeId, decimal dias, CancellationToken cancellationToken = default(CancellationToken))
	{
		DateOnly today = clock.PeruToday();
		DateOnly criticalLimit = today.AddMonths(3);
		VacationPlanFifoBreakdownDto result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			var planningLedger = await LoadPlanningLedgerAsync(db, new[] { employeeId }, today, cancellationToken);
			var rows = planningLedger.Rows.Select(row => new
			{
				row.BagType,
				row.PendingBalance,
				row.AccumulatedDays,
				row.TruncatedDays,
				row.MaxUseDate
			}).ToList();
			decimal vencidas = rows.Where(row => row.BagType == "Legales_Vencidas").Sum(row => Math.Max(0m, row.PendingBalance - row.AccumulatedDays));
			decimal acumuladas = rows.Sum(row => Math.Max(0m, row.AccumulatedDays));
			decimal porVencer = rows.Where(row =>
			{
				int result2;
				if (row.BagType == "Legales" && row.PendingBalance > 0m)
				{
					DateOnly? maxUseDate = row.MaxUseDate;
					if (maxUseDate.HasValue)
					{
						DateOnly valueOrDefault = maxUseDate.GetValueOrDefault();
						if (valueOrDefault >= today)
						{
							result2 = ((valueOrDefault < criticalLimit) ? 1 : 0);
							goto IL_0059;
						}
					}
				}
				result2 = 0;
				goto IL_0059;
				IL_0059:
				return (byte)result2 != 0;
			}).Sum(row => Math.Max(0m, row.PendingBalance - row.TruncatedDays));
			decimal truncas = rows.Where(row => row.BagType == "Legales" && row.PendingBalance > 0m).Sum(row => Math.Max(0m, Math.Min(row.PendingBalance, row.TruncatedDays)));
			decimal disponibles = Math.Max(0m, rows.Sum(row => Math.Max(0m, row.PendingBalance)) - vencidas - acumuladas - porVencer - truncas);
			decimal remaining = Math.Max(0m, dias);
			decimal useVencidas = Math.Min(vencidas, remaining);
			remaining -= useVencidas;
			decimal useAcumuladas = Math.Min(acumuladas, remaining);
			remaining -= useAcumuladas;
			decimal usePorVencer = Math.Min(porVencer, remaining);
			remaining -= usePorVencer;
			decimal useDisponibles = Math.Min(disponibles, remaining);
			remaining -= useDisponibles;
			decimal useTruncas = Math.Min(truncas, remaining);
			remaining -= useTruncas;
			result = new VacationPlanFifoBreakdownDto(useVencidas, useAcumuladas, usePorVencer, useDisponibles, remaining, useTruncas);
		}
		return result;
	}

	public Task<VacationPlanContextDto?> GetPlanContextAsync(int bossEmployeeId, int targetEmployeeId, bool unrestricted, CancellationToken cancellationToken = default(CancellationToken), int horizonMonths = 4)
		=> GetPlanContextCoreAsync(bossEmployeeId, targetEmployeeId, unrestricted, reconcilePlanning: true, cancellationToken, horizonMonths);

	private async Task<VacationPlanContextDto?> GetPlanContextCoreAsync(
		int bossEmployeeId,
		int targetEmployeeId,
		bool unrestricted,
		bool reconcilePlanning,
		CancellationToken cancellationToken,
		int horizonMonths = 4,
		IReadOnlyList<VacationBalanceDto>? balanceSnapshot = null,
		PlanningLedgerSnapshot? planningLedgerSnapshot = null)
	{
		VacationMatrizDto planningMatrix = await GetMatrizCoreAsync(
			bossEmployeeId, unrestricted, horizonMonths: Math.Clamp(horizonMonths, 1, 60), reconcilePlanning,
			cancellationToken, targetEmployeeId, balanceSnapshot, planningLedgerSnapshot);
		VacationMatrizRowDto row = planningMatrix.Rows.FirstOrDefault((VacationMatrizRowDto candidate) => candidate.EmployeeId == targetEmployeeId);
		if ((object)row == null)
		{
			return null;
		}
		var buckets = row.PlanningBuckets ?? [];
		return new VacationPlanContextDto(buckets, row.DaysPlanned, row.DiasEnRiesgo,
			row.PendientesPorPlanificar, row.LimitExpiration, row.SaldoTotalBuk, planningMatrix);
	}

	private async Task<IReadOnlyDictionary<int, decimal?>> LoadConfirmedAnnualDaysAsync(
		IbrDbContext db,
		IEnumerable<Employee> employees,
		DateOnly today,
		CancellationToken cancellationToken)
	{
		var list = employees.ToList();
		if (list.Count == 0) return new Dictionary<int, decimal?>();

		int[] ids = list.Select(employee => employee.EmployeeId).ToArray();
		var evidence = await db.PeriodosApiBuk
			.AsNoTracking()
			.Where(row => ids.Contains(row.EmployeeId))
			.ToListAsync(cancellationToken);
		IReadOnlyDictionary<int, VacationDefinition> definitions = definitionCache is not null
			? await definitionCache.GetAsync(cancellationToken)
			: await db.VacationDefinitions
				.AsNoTracking()
				.ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
		var employeePeriods = await db.EmployeePeriods
			.AsNoTracking()
			.Where(period => ids.Contains(period.EmployeeId))
			.ToListAsync(cancellationToken);

		var evidenceByEmployee = evidence.ToLookup(row => row.EmployeeId);
		var periodsByEmployee = employeePeriods.ToLookup(period => period.EmployeeId);
		var result = new Dictionary<int, decimal?>(list.Count);
		foreach (Employee employee in list)
		{
			DateOnly? vinculoStart = VacationPeriodResolver.ResolveAnchor(
				employee.HireDate, periodsByEmployee[employee.EmployeeId]);
			VacationPolicyResolution resolution = VacationPolicyResolver.ResolveCurrent(
				evidenceByEmployee[employee.EmployeeId],
				definitions,
				today,
				vinculoStart,
				employee.DiasVacacionesAnuales);
			result[employee.EmployeeId] = resolution.IsConfirmed ? resolution.NominalAnnualDays : null;
		}

		return result;
	}

	private static IReadOnlyList<VacationMatrizAccrualRowDto> BuildAccrualRows(IReadOnlyList<VacationMatrizRowDto> rows, IReadOnlyDictionary<int, Employee> employees, IReadOnlyDictionary<int, decimal?> confirmedAnnualDays, IReadOnlyList<VacationMatrizMonthDto> months, DateOnly today)
	{
		List<VacationMatrizAccrualRowDto> list = new List<VacationMatrizAccrualRowDto>(rows.Count);
		foreach (VacationMatrizRowDto row in rows)
		{
			Employee valueOrDefault = employees.GetValueOrDefault(row.EmployeeId);
			decimal num = (confirmedAnnualDays.GetValueOrDefault(row.EmployeeId) ?? 0m);
			decimal monthlyAccrualDays = RoundDays(num / 12m);
			DateOnly? hireDate = valueOrDefault?.HireDate;
			int num2;
			if (hireDate.HasValue)
			{
				DateOnly valueOrDefault2 = hireDate.GetValueOrDefault();
				num2 = ((today < valueOrDefault2.AddYears(1)) ? 1 : 0);
			}
			else
			{
				num2 = 0;
			}
			bool isProportional = (byte)num2 != 0;
			List<VacationMatrizAccrualCellDto> list2 = new List<VacationMatrizAccrualCellDto>(months.Count);
			decimal num3 = RoundDays(row.DaysPending);
			decimal diasPrioritarios = row.DiasPrioritarios;
			decimal num4 = num3;
			foreach (VacationMatrizMonthDto month in months)
			{
				DateOnly monthStart = new DateOnly(month.Year, month.Month, 1);
				DateOnly monthEnd = monthStart.AddMonths(1).AddDays(-1);
				List<VacationMatrizBlockDto> source = row.Blocks.Where((VacationMatrizBlockDto block) => block.StartDate <= monthEnd && block.EndDate >= monthStart).ToList();
				bool flag = month.Year == today.Year && month.Month == today.Month;
				decimal num5 = ComputeEarnedDays(valueOrDefault, num, monthStart, monthEnd, today);
				decimal value = source.Sum((VacationMatrizBlockDto block) => block.CalendarDays);
				decimal num6 = source.Where(IsPendingBlock).Sum((VacationMatrizBlockDto block) => block.CalendarDays);
				decimal num7 = Math.Min(num6, diasPrioritarios);
				diasPrioritarios -= num7;
				decimal num8 = num6 - num7;
				decimal value2;
				decimal num9;
				if (flag)
				{
					value2 = num3;
					num9 = num3;
					num4 = RoundDays(num3 - num8);
				}
				else
				{
					value2 = num4;
					num9 = RoundDays(num4 + num5 - num8);
					num4 = num9;
				}
				decimal accrualNeedDays = RoundDays(Math.Max(0m, num9 - 30m));
				list2.Add(new VacationMatrizAccrualCellDto(month.Year, month.Month, RoundDays(value2), num5, RoundDays(value), RoundDays(num6), num9, accrualNeedDays, flag, RoundDays(num7)));
			}
			list.Add(new VacationMatrizAccrualRowDto(row.EmployeeId, row.FullName, row.Email, row.IsBoss, num3, num, monthlyAccrualDays, hireDate, isProportional, SeniorityLabel(hireDate, today), 30m, list2, row.DiasPrioritarios, row.DiasHistoricosPrioritarios));
		}
		return list;
	}

	private static async Task<IReadOnlyList<VacationMatrizAdelantoRowDto>> BuildAdelantoRowsAsync(IbrDbContext db, IReadOnlyList<VacationMatrizRowDto> rows, IReadOnlyDictionary<int, Employee> employees, IReadOnlyDictionary<int, decimal?> confirmedAnnualDays, DateOnly today, CancellationToken cancellationToken)
	{
		List<VacationMatrizRowDto> firstPeriodRows = rows.Where((VacationMatrizRowDto vacationMatrizRowDto) => vacationMatrizRowDto.EsPrimerPeriodo).ToList();
		if (firstPeriodRows.Count == 0)
		{
			return Array.Empty<VacationMatrizAdelantoRowDto>();
		}
		int[] firstIds = firstPeriodRows.Select((VacationMatrizRowDto vacationMatrizRowDto) => vacationMatrizRowDto.EmployeeId).ToArray();
		Dictionary<int, (decimal Ganadas, decimal Tomadas, decimal Adelantadas)> ledgerTotals = (await (from ledgerRow in db.LedgerFinales.AsNoTracking()
			where firstIds.Contains(ledgerRow.EmployeeId) && ledgerRow.IsCurrent
			group ledgerRow by ledgerRow.EmployeeId into @group
			select new
			{
				EmployeeId = @group.Key,
				Ganadas = @group.Sum((VacationLedgerFinal ledgerRow) => ledgerRow.EarnedDays),
				Tomadas = @group.Sum((VacationLedgerFinal ledgerRow) => ledgerRow.TakenDays),
				Adelantadas = @group.Sum((VacationLedgerFinal ledgerRow) => ledgerRow.AdvancedDays)
			}).ToListAsync(cancellationToken)).ToDictionary(anon => anon.EmployeeId, anon => (Ganadas: anon.Ganadas, Tomadas: anon.Tomadas, Adelantadas: anon.Adelantadas));
		Dictionary<int, decimal> takenToDay = (from request in await (from request in db.VacationRequests.AsNoTracking()
				where firstIds.Contains(request.EmployeeId) && request.VacationId > 0 && request.Status != "rejected" && request.Status != "cancelled" && request.Status != "canceled" && request.RequiereAuditoria != (bool?)true && request.EndDate <= today
				select new { request.EmployeeId, request.CalendarDays }).ToListAsync(cancellationToken)
			group request by request.EmployeeId).ToDictionary(group => group.Key, group => group.Sum(request => request.CalendarDays));
		List<VacationMatrizAdelantoRowDto> result = new List<VacationMatrizAdelantoRowDto>(firstPeriodRows.Count);
		using (List<VacationMatrizRowDto>.Enumerator enumerator = firstPeriodRows.GetEnumerator())
		{
			(decimal Ganadas, decimal Tomadas, decimal Adelantadas) totals;
			VacationMatrizRowDto row;
			decimal adelantadas;
			decimal proyectadas;
			decimal truncos;
			DateOnly? hireDate;
			DateOnly hire = default;
			for (; enumerator.MoveNext(); totals = ledgerTotals.GetValueOrDefault(row.EmployeeId), adelantadas = Math.Max(val2: Math.Max(totals.Tomadas, takenToDay.GetValueOrDefault(row.EmployeeId)), val1: totals.Adelantadas), proyectadas = RoundDays(row.Blocks.Where((VacationMatrizBlockDto block) => block.EndDate >= today).Sum((VacationMatrizBlockDto block) => block.CalendarDays)), result.Add(new VacationMatrizAdelantoRowDto(Disponible: RoundDays(truncos - adelantadas - proyectadas), EmployeeId: row.EmployeeId, FullName: row.FullName, Email: row.Email, IsBoss: row.IsBoss, HireDate: hireDate, SeniorityLabel: SeniorityLabel(hireDate, today), Ganadas: RoundDays(totals.Ganadas), Truncos: truncos, Adelantadas: RoundDays(adelantadas), Proyectadas: proyectadas)))
			{
				row = enumerator.Current;
				Employee employee = employees.GetValueOrDefault(row.EmployeeId);
				hireDate = employee?.HireDate;
				decimal annualDays = (confirmedAnnualDays.GetValueOrDefault(row.EmployeeId) ?? 0m);
				truncos = 0m;
				int num;
				if (hireDate.HasValue)
				{
					hire = hireDate.GetValueOrDefault();
					num = 1;
				}
				else
				{
					num = 0;
				}
				if (num == 0)
				{
					continue;
				}
				DateOnly? dateOnly = employee?.FechaCese;
				DateOnly dateOnly2;
				if (dateOnly.HasValue)
				{
					DateOnly cese = dateOnly.GetValueOrDefault();
					if (cese < today)
					{
						dateOnly2 = cese;
						goto IL_0999;
					}
				}
				dateOnly2 = today;
				goto IL_0999;
				IL_0999:
				DateOnly periodEnd = dateOnly2;
				if (periodEnd >= hire)
				{
					int workedDays = periodEnd.DayNumber - hire.DayNumber + 1;
					truncos = RoundDays((decimal)workedDays * annualDays / 360m);
				}
			}
		}
		return result;
	}

	private static decimal ComputeEarnedDays(Employee? employee, decimal annualDays, DateOnly monthStart, DateOnly monthEnd, DateOnly today)
	{
		decimal num = annualDays / 360m;
		DateOnly dateOnly = monthStart;
		DateOnly dateOnly2 = monthEnd;
		DateOnly? dateOnly3 = employee?.HireDate;
		if (dateOnly3.HasValue)
		{
			DateOnly valueOrDefault = dateOnly3.GetValueOrDefault();
			if (valueOrDefault > dateOnly)
			{
				dateOnly = valueOrDefault;
			}
		}
		dateOnly3 = employee?.FechaCese;
		if (dateOnly3.HasValue)
		{
			DateOnly valueOrDefault2 = dateOnly3.GetValueOrDefault();
			if (valueOrDefault2 < dateOnly2)
			{
				dateOnly2 = valueOrDefault2;
			}
		}
		if (monthEnd < today)
		{
			if (dateOnly2 < dateOnly)
			{
				return 0m;
			}
			int num2 = dateOnly2.DayNumber - dateOnly.DayNumber + 1;
			return RoundDays((decimal)num2 * num);
		}
		if (monthStart <= today && today <= monthEnd)
		{
			DateOnly dateOnly4 = today;
			dateOnly3 = employee?.FechaCese;
			if (dateOnly3.HasValue)
			{
				DateOnly valueOrDefault3 = dateOnly3.GetValueOrDefault();
				if (valueOrDefault3 < dateOnly4)
				{
					dateOnly4 = valueOrDefault3;
				}
			}
			if (dateOnly4 < dateOnly)
			{
				return 0m;
			}
			int num3 = dateOnly4.DayNumber - dateOnly.DayNumber + 1;
			return RoundDays((decimal)num3 * num);
		}
		if (dateOnly2 < dateOnly)
		{
			return 0m;
		}
		int num4 = monthEnd.DayNumber - monthStart.DayNumber + 1;
		int num5 = dateOnly2.DayNumber - dateOnly.DayNumber + 1;
		return (num5 >= num4) ? RoundDays(annualDays / 12m) : RoundDays((decimal)num5 * num);
	}

	private static bool IsPendingBlock(VacationMatrizBlockDto block)
	{
		string kind = block.Kind;
		bool flag = ((kind == "plan" || kind == "ejecutado") ? true : false);
		return flag || (block.Kind == "consolidado" && !string.Equals(block.BukStatus, "approved", StringComparison.OrdinalIgnoreCase));
	}

	private static string SeniorityLabel(DateOnly? hireDate, DateOnly today)
	{
		if (hireDate.HasValue)
		{
			DateOnly valueOrDefault = hireDate.GetValueOrDefault();
			if (true)
			{
				if (today < valueOrDefault.AddYears(1))
				{
					return "Menos de 1 año (proporcional)";
				}
				int num = today.Year - valueOrDefault.Year;
				if (today < valueOrDefault.AddYears(num))
				{
					num--;
				}
				return (num == 1) ? "1 año de antigüedad" : $"{num} años de antigüedad";
			}
		}
		return "Antigüedad no registrada";
	}

	private static decimal RoundDays(decimal value)
	{
		return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
	}

	private static bool MatchesPlan(VacationRequest request, VacationPlan plan)
	{
		return request.EmployeeId == plan.EmployeeId && request.StartDate == plan.FechaInicioPropuesta && request.EndDate == plan.FechaFinPropuesta && request.RequiereAuditoria != true;
	}

	private static List<VacationMatrizBlockDto> BuildBlocks(List<VacationRequest> bukRequests, List<VacationPlan> plans)
	{
		List<VacationMatrizBlockDto> list = new List<VacationMatrizBlockDto>();
		HashSet<int> used = new HashSet<int>();
		Dictionary<int, VacationRequest> dictionary = new Dictionary<int, VacationRequest>();
		foreach (VacationPlan plan in plans)
		{
			VacationRequest vacationRequest = bukRequests.FirstOrDefault((VacationRequest candidate) => !used.Contains(candidate.VacationId) && MatchesPlan(candidate, plan));
			if (vacationRequest != null)
			{
				dictionary[plan.Id] = vacationRequest;
				used.Add(vacationRequest.VacationId);
			}
		}
		foreach (VacationPlan plan2 in plans)
		{
			if (dictionary.TryGetValue(plan2.Id, out var value))
			{
				list.Add(PlanBlock(BlockKindFor(value), plan2, value, value));
			}
			else
			{
				list.Add(PlanBlock("plan", plan2, null, null));
			}
		}
		list.AddRange(from request in bukRequests
			where !used.Contains(request.VacationId)
			select new VacationMatrizBlockDto(BlockKindFor(request), request.StartDate, request.EndDate, request.CalendarDays, request.WorkingDays, request.VacationId, request.Status, request.RequestedAt, request.ApprovedAt, RequiresAudit: false, null, "Confirmado", "Auto-conciliado desde Buk", null, "exacto", request.VacationId, request.StartDate, request.EndDate));
		return list.OrderBy((VacationMatrizBlockDto block) => block.StartDate).ToList();
	}

	private static string BlockKindFor(VacationRequest request)
	{
		return string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase) ? "consolidado" : "ejecutado";
	}

	private static List<VacationMatrizBlockDto> SplitBlocksByMonth(List<VacationMatrizBlockDto> blocks, DateOnly windowStart, DateOnly windowEnd)
	{
		List<VacationMatrizBlockDto> list = new List<VacationMatrizBlockDto>();
		foreach (VacationMatrizBlockDto block in blocks)
		{
			DateOnly startDate = block.StartDate;
			DateOnly endDate = block.EndDate;
			DateOnly dateOnly = ((startDate < windowStart) ? windowStart : startDate);
			DateOnly dateOnly2 = ((endDate > windowEnd) ? windowEnd : endDate);
			if (dateOnly2 < dateOnly)
			{
				continue;
			}
			List<(DateOnly, DateOnly)> list2 = new List<(DateOnly, DateOnly)>();
			DateOnly dateOnly3 = new DateOnly(dateOnly.Year, dateOnly.Month, 1);
			while (dateOnly3 <= dateOnly2)
			{
				DateOnly dateOnly4 = dateOnly3.AddMonths(1).AddDays(-1);
				DateOnly dateOnly5 = ((dateOnly > dateOnly3) ? dateOnly : dateOnly3);
				DateOnly dateOnly6 = ((dateOnly2 < dateOnly4) ? dateOnly2 : dateOnly4);
				if (dateOnly6 >= dateOnly5)
				{
					list2.Add((dateOnly5, dateOnly6));
				}
				dateOnly3 = dateOnly3.AddMonths(1);
			}
			if (list2.Count <= 1 && dateOnly == startDate && dateOnly2 == endDate)
			{
				list.Add(block);
				continue;
			}
			for (int i = 0; i < list2.Count; i++)
			{
				var (startDate2, endDate2) = list2[i];
				list.Add(block with
				{
					StartDate = startDate2,
					EndDate = endDate2,
					CalendarDays = endDate2.DayNumber - startDate2.DayNumber + 1,
					WorkingDays = endDate2.DayNumber - startDate2.DayNumber + 1,
					FullStartDate = startDate,
					FullEndDate = endDate,
					SegmentIndex = i + 1,
					SegmentCount = list2.Count
				});
			}
		}
		return (from block in list
			orderby block.StartDate, block.PlanId, block.VacationId
			select block).ToList();
	}

	private static VacationMatrizBlockDto PlanBlock(string kind, VacationPlan plan, VacationRequest? source, VacationRequest? match)
	{
		int num = plan.FechaFinPropuesta.DayNumber - plan.FechaInicioPropuesta.DayNumber + 1;
		return new VacationMatrizBlockDto(kind, plan.FechaInicioPropuesta, plan.FechaFinPropuesta, source?.CalendarDays ?? ((decimal)num), source?.CalendarDays ?? ((decimal)num), source?.VacationId, source?.Status, source?.RequestedAt, source?.ApprovedAt, RequiresAudit: false, plan.Id, plan.Estado, plan.Observaciones, plan.CreatedByEmployee?.FullName ?? plan.CreatedByEmail, (source == null) ? null : "exacto", match?.VacationId, match?.StartDate, match?.EndDate, ConnectId: plan.ConnectId, SolicitudId: plan.SolicitudId);
	}

	private async Task<List<Employee>> GetTeamEmployeesAsync(IbrDbContext db, int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken, int? targetEmployeeId = null, bool targetScopeAlreadyValidated = false, IReadOnlySet<int>? includedEmployeeIds = null)
	{
		if (targetEmployeeId is { } target)
		{
			if (!unrestricted && !targetScopeAlreadyValidated && !(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(target))
				return [];
			return await db.Employees.AsNoTracking()
				.Where(employee => employee.EmployeeId == target && employee.CompanyId == 2 && employee.Status == "activo")
				.ToListAsync(cancellationToken);
		}
		if (includedEmployeeIds is not null)
		{
			var includedIds = unrestricted
				? includedEmployeeIds.ToArray()
				: includedEmployeeIds.Intersect(await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).ToArray();
			if (includedIds.Length == 0) return [];
			return await db.Employees.AsNoTracking()
				.Where(employee => includedIds.Contains(employee.EmployeeId)
					&& employee.CompanyId == 2 && employee.Status == "activo")
				.ToListAsync(cancellationToken);
		}
		string cacheKey = "vacations:team:" + TeamScopeKey(bossEmployeeId, unrestricted);
		if (cache.TryGetValue<List<Employee>>(cacheKey, out List<Employee> cached) && cached != null)
		{
			return cached;
		}
		List<Employee> team = await LoadTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken);
		Ibr.Infrastructure.Integrations.FunctionalCacheKeyRegistry.Track(cacheKey);
		cache.Set(cacheKey, team, TeamCacheDuration);
		return team;
	}

	private static async Task<List<Employee>> LoadTeamEmployeesAsync(IbrDbContext db, int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken)
	{
		if (unrestricted)
		{
			return await (from employee in db.Employees.AsNoTracking()
				where employee.CompanyId == 2 && employee.Status == "activo"
				select employee).ToListAsync(cancellationToken);
		}
		List<int> ids = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
		if (ids.Count == 0)
		{
			return new List<Employee>();
		}
		return await (from employee in db.Employees.AsNoTracking()
			where ids.Contains(employee.EmployeeId) && employee.Status == "activo" && employee.CompanyId == 2
			select employee).ToListAsync(cancellationToken);
	}

	private static Task<List<int>> GetTeamEmployeeIdsAsync(IbrDbContext db, int bossEmployeeId, CancellationToken cancellationToken)
	{
		return TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
	}

	public async Task<bool> IsInScopeAsync(int bossEmployeeId, int employeeId, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (bossEmployeeId <= 0 || employeeId <= 0)
		{
			return false;
		}
		if (bossEmployeeId == employeeId)
		{
			return true;
		}
		bool result;
		await using (IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
		{
			result = (await TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken)).Contains(employeeId);
		}
		return result;
	}

	public async Task<IReadOnlyCollection<int>> GetScopedEmployeeIdsAsync(int bossEmployeeId, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (bossEmployeeId <= 0) return Array.Empty<int>();
		await using IbrDbContext db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
		return await TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
	}

	private static (decimal ReservasAprobadas, decimal SaldoDisponible) ComputeOfficialAvailability(
		PlanningLedgerSnapshot planningLedger,
		int employeeId,
		decimal fallbackTotal)
	{
		return ComputeOfficialAvailability(
			planningLedger.Rows.Where(row => row.EmployeeId == employeeId),
			planningLedger.Accounts.Where(account => account.EmployeeId == employeeId),
			planningLedger.Reservations.Where(reservation => reservation.EmployeeId == employeeId),
			planningLedger.Holds.Where(hold => hold.EmployeeId == employeeId),
			fallbackTotal);
	}

	private static (decimal ReservasAprobadas, decimal SaldoDisponible) ComputeOfficialAvailability(
		IEnumerable<VacationLedgerFinal> employeeRows,
		IEnumerable<VacationLedgerAccountRow> employeeAccounts,
		IEnumerable<VacationReservationDay> employeeReservations,
		IEnumerable<VacationVinculoHold> employeeHolds,
		decimal fallbackTotal)
	{
		var currentLinks = employeeRows
			.Where(row => !string.IsNullOrWhiteSpace(row.VinculoLaboralId))
			.Select(row => row.VinculoLaboralId!.Trim())
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var accountRows = employeeAccounts
			.Where(account => account.EsOperativa
				&& account.BagType != "Suspense"
				&& (currentLinks.Count == 0 || currentLinks.Contains(account.VinculoLaboralId?.Trim() ?? string.Empty)))
			.ToList();
		var approvedReservations = employeeReservations
			.Where(reservation => currentLinks.Count == 0 || currentLinks.Contains(reservation.VinculoLaboralId?.Trim() ?? string.Empty))
			.Sum(reservation => reservation.Days);
		var holds = employeeHolds
			.Where(hold => currentLinks.Count == 0 || currentLinks.Contains(hold.VinculoLaboralId.Trim()))
			.Sum(hold => hold.ReservasSinAsignar + hold.Suspense);
		var saldoDisponible = accountRows.Count == 0
			? Math.Max(0m, fallbackTotal - approvedReservations)
			: Math.Max(0m, accountRows.Sum(account => account.SaldoDisponible) - holds);
		return (approvedReservations, saldoDisponible);
	}

	private static string? PlanningRiskLevel(VacationBalanceDto balance)
	{
		string? result;
		if (balance.DaysCritico > 0m)
		{
			result = "critico";
		}
		else if (balance.DaysAlerta > 0m)
		{
			result = "alerta";
		}
		else
		{
			result = ((balance.DaysVencido > 0m) ? null : "normal");
		}
		return result;
	}

	private static VacationBalanceDto ComputeBalanceFromLedger(Employee employee, IReadOnlyList<VacationLedgerFinal> ledger, List<VacationRequest> requests, bool requiresAudit, IReadOnlyDictionary<int, string> bosses, DateOnly today, bool enableRegularizacion)
	{
		List<VacationLedgerFinal> list = ledger.Where((VacationLedgerFinal row) => string.Equals(row.BagType, "Legales_Vencidas", StringComparison.OrdinalIgnoreCase)).ToList();
		decimal num = ledger.Where((VacationLedgerFinal row) => string.Equals(row.BagType, "Legales", StringComparison.OrdinalIgnoreCase)).Sum((VacationLedgerFinal row) => Math.Max(0m, row.ExpiredDays - row.AccumulatedDays));
		decimal num2 = list.Sum((VacationLedgerFinal row) => Math.Max(0m, row.PendingBalance - row.AccumulatedDays));
		decimal num3 = ((list.Count > 0) ? num2 : num);
		decimal num4 = ledger.Sum((VacationLedgerFinal row) => row.AccumulatedDays);
		decimal num5 = ledger.Sum((VacationLedgerFinal row) => row.PendingBalance);
		DateOnly dateOnly = today.AddMonths(3);
		DateOnly dateOnly2 = today.AddMonths(6);
		decimal num6 = 0m;
		decimal num7 = 0m;
		decimal daysFutureExpiration = 0m;
		DateOnly? dateOnly3 = null;
		DateOnly? dateOnly4 = null;
		foreach (VacationLedgerFinal item in ledger.Where((VacationLedgerFinal row) => row.PendingBalance > 0m))
		{
			DateOnly? maxUseDate = item.MaxUseDate;
			if (!maxUseDate.HasValue)
			{
				continue;
			}
			DateOnly valueOrDefault = maxUseDate.GetValueOrDefault();
			if (valueOrDefault < today)
			{
				continue;
			}
			if (dateOnly3.HasValue)
			{
				DateOnly value = valueOrDefault;
				maxUseDate = dateOnly3;
				if (!(value < maxUseDate))
				{
					goto IL_01df;
				}
			}
			dateOnly3 = valueOrDefault;
			goto IL_01df;
			IL_022c:
			if (!string.Equals(item.BagType, "Legales_Vencidas", StringComparison.OrdinalIgnoreCase))
			{
				// Las truncas forman parte del PendingBalance, pero son derechos aún en
				// formación: no son necesidad de planificación ni deben inflar «por vencer».
				// Se descuentan antes de clasificar el tramo por su fecha legal.
				var operationalPending = Math.Max(0m,
					item.PendingBalance - Math.Clamp(item.TruncatedDays, 0m, item.PendingBalance));
				daysFutureExpiration += operationalPending;
				if (valueOrDefault < dateOnly)
				{
					num6 += operationalPending;
				}
				else if (valueOrDefault <= dateOnly2)
				{
					num7 += operationalPending;
				}
			}
			continue;
			IL_01df:
			if (valueOrDefault <= dateOnly2)
			{
				if (dateOnly4.HasValue)
				{
					DateOnly value = valueOrDefault;
					maxUseDate = dateOnly4;
					if (!(value < maxUseDate))
					{
						goto IL_022c;
					}
				}
				dateOnly4 = valueOrDefault;
			}
			goto IL_022c;
		}
		// Próximo vencimiento real: exclusivamente períodos legales con saldo operativo positivo
		// (PendingBalance − truncas) que aún no vencieron. Las truncas y los períodos ya consumidos
		// (saldo cero) no fijan la fecha. Se ignora cualquier fecha sintética de regularización.
		var legalOpenExpirations = ledger
			.Where(row => string.Equals(row.BagType, "Legales", StringComparison.OrdinalIgnoreCase)
				&& row.MaxUseDate is { } expiration
				&& expiration >= today
				&& row.PendingBalance - Math.Clamp(row.TruncatedDays, 0m, row.PendingBalance) > 0m)
			.Select(row => row.MaxUseDate!.Value)
			.ToList();
		dateOnly3 = legalOpenExpirations.Select(expiration => (DateOnly?)expiration).Min();
		dateOnly4 = legalOpenExpirations.Where(expiration => expiration <= dateOnly2)
			.Select(expiration => (DateOnly?)expiration).Min();
		decimal daysSoonToExpire = num6 + num7;
		string priority = PriorityForPolicy(num3, num4, daysSoonToExpire, dateOnly3, today, enableRegularizacion);
		string riskLevel;
		if (enableRegularizacion && num3 > 0m)
		{
			riskLevel = "vencido";
		}
		else if (num6 > 0m)
		{
			riskLevel = "critico";
		}
		else if (num7 > 0m)
		{
			riskLevel = "alerta";
		}
		else if (num4 > 0m)
		{
			riskLevel = "critico";
		}
		else if (num3 > 0m)
		{
			riskLevel = "vencido";
		}
		else
		{
			riskLevel = "normal";
		}
		decimal num8 = ((list.Count > 0) ? list.Sum((VacationLedgerFinal row) => Math.Max(Math.Max(0m, row.PendingBalance), Math.Max(0m, row.AccumulatedDays))) : num3);
		decimal diasNormales = ledger.Where((VacationLedgerFinal row) => string.Equals(row.BagType, "Legales", StringComparison.OrdinalIgnoreCase)).Sum((VacationLedgerFinal row) => row.PendingBalance);
		decimal diasTruncas = ledger.Where((VacationLedgerFinal row) => string.Equals(row.BagType, "Legales", StringComparison.OrdinalIgnoreCase)).Sum((VacationLedgerFinal row) => row.TruncatedDays);
		decimal diasHistoricosPrioritarios = list.Sum((VacationLedgerFinal row) => row.EarnedDays);
		DateOnly? prioridadVencimiento = (from row in list
			where row.PendingBalance + row.AccumulatedDays > 0m && row.MaxUseDate.HasValue
			select row.MaxUseDate).Min();
		decimal daysPreApproved = requests.Where((VacationRequest request) => request.Status == "pre_approved").Sum((VacationRequest request) => request.CalendarDays);
		decimal daysApproved = requests.Where((VacationRequest request) => request.Status == "approved").Sum((VacationRequest request) => request.CalendarDays);
		int? daysToNextExpiration = ((!dateOnly3.HasValue) ? ((int?)null) : new int?(Math.Max(0, dateOnly3.GetValueOrDefault().DayNumber - today.DayNumber)));
		int employeeId = employee.EmployeeId;
		string fullName = employee.FullName;
		string email = employee.Email;
		int? bossId = employee.BossIdMap ?? employee.BossId;
		int? bossId2 = employee.BossIdMap ?? employee.BossId;
		object bossName;
		if (bossId2.HasValue)
		{
			int valueOrDefault2 = bossId2.GetValueOrDefault();
			bossName = bosses.GetValueOrDefault(valueOrDefault2);
		}
		else
		{
			bossName = null;
		}
		return new VacationBalanceDto(employeeId, fullName, email, bossId, (string?)bossName, ledger.Sum((VacationLedgerFinal row) => row.EarnedDays), Math.Max(0m, num5 - num8), num3, num6, num7, daysSoonToExpire, dateOnly3, riskLevel, daysPreApproved, daysApproved, requiresAudit, dateOnly4, priority, daysToNextExpiration, daysFutureExpiration, num8, diasNormales, diasTruncas, diasHistoricosPrioritarios, prioridadVencimiento, num4);
	}

	private static VacationBalanceDto ComputeBalance(Employee employee, List<VacationPeriod> periods, List<VacationRequest> requests, bool requiresAudit, IReadOnlyDictionary<int, string> bosses, int alertDays, int criticalDays, DateOnly today, IReadOnlyDictionary<int, VacationDefinition>? definitions = null, bool enableRegularizacion = true, DateOnly? cutoff = null, bool hasMasterLedger = false)
	{
		VacationFifoResult vacationFifoResult = VacationFifoEngine.Compute(periods, requests, definitions, today, cutoff, hasMasterLedger);
		List<VacationFifoPeriodResult> source = vacationFifoResult.Periods.Where((VacationFifoPeriodResult row) => !row.EsAjuste && string.Equals(row.Period.Origin, "master", StringComparison.OrdinalIgnoreCase)).ToList();
		decimal num = source.Where((VacationFifoPeriodResult row) => row.EsVencida || string.Equals(row.Period.BagType, "prioritaria", StringComparison.OrdinalIgnoreCase)).Sum((VacationFifoPeriodResult row) => row.Remaining);
		decimal num2 = source.Where((VacationFifoPeriodResult row) => !row.EsVencida && string.Equals(row.Period.BagType, "normal", StringComparison.OrdinalIgnoreCase)).Sum((VacationFifoPeriodResult row) => row.Remaining);
		decimal num3 = source.Where((VacationFifoPeriodResult row) => string.Equals(row.Period.BagType, "trunca", StringComparison.OrdinalIgnoreCase)).Sum((VacationFifoPeriodResult row) => row.Remaining);
		decimal diasHistoricosPrioritarios = source.Where((VacationFifoPeriodResult row) => row.EsVencida || string.Equals(row.Period.BagType, "prioritaria", StringComparison.OrdinalIgnoreCase)).Sum((VacationFifoPeriodResult row) => row.Period.EarnedDays);
		DateOnly? prioridadVencimiento = (from row in source
			where (row.EsVencida || string.Equals(row.Period.BagType, "prioritaria", StringComparison.OrdinalIgnoreCase)) && row.Remaining > 0m
			select VacationFifoEngine.EffectiveExpiration(row.Period) into date
			where date.HasValue
			select date).Min();
		decimal num4 = (hasMasterLedger ? num : (employee.SaldoLegalesVencidasBuk ?? vacationFifoResult.VencidaNet));
		decimal daysPending = (hasMasterLedger ? (num2 + num3) : (employee.SaldoActualBuk ?? vacationFifoResult.NormalNet));
		decimal daysPreApproved = requests.Where((VacationRequest request) => request.Status == "pre_approved" && (hasMasterLedger || !VacationFifoEngine.IsVencidaRequest(request, definitions))).Sum((VacationRequest request) => request.CalendarDays);
		decimal num5 = 0m;
		decimal num6 = 0m;
		decimal daysFutureExpiration = 0m;
		DateOnly? dateOnly = null;
		DateOnly? dateOnly2 = null;
		DateOnly? dateOnly3 = null;
		List<(DateOnly?, decimal)> normalRows = (from row in vacationFifoResult.Periods
			where !row.EsVencida && !row.EsAjuste
			select (Expiration: VacationFifoEngine.EffectiveExpiration(row.Period), Days: hasMasterLedger ? row.Remaining : row.Period.EarnedDays)).ToList();
		decimal? saldoActualBuk = (hasMasterLedger ? new decimal?(num2 + num3) : employee.SaldoActualBuk);
		foreach (var (dateOnly4, num7) in UpcomingTranches(normalRows, saldoActualBuk, today))
		{
			daysFutureExpiration += num7;
			if (dateOnly4 <= today.AddDays(criticalDays))
			{
				num5 += num7;
			}
			else if (dateOnly4 <= today.AddDays(alertDays))
			{
				num6 += num7;
			}
			if (dateOnly.HasValue)
			{
				DateOnly value = dateOnly4;
				DateOnly? dateOnly5 = dateOnly;
				if (!(value < dateOnly5))
				{
					goto IL_03eb;
				}
			}
			dateOnly = dateOnly4;
			goto IL_03eb;
			IL_03eb:
			if (dateOnly3.HasValue)
			{
				DateOnly value = dateOnly4;
				DateOnly? dateOnly5 = dateOnly3;
				if (!(value < dateOnly5))
				{
					goto IL_042a;
				}
			}
			dateOnly3 = dateOnly4;
			goto IL_042a;
			IL_042a:
			if (!(dateOnly4 <= today.AddDays(alertDays)))
			{
				continue;
			}
			if (dateOnly2.HasValue)
			{
				DateOnly value = dateOnly4;
				DateOnly? dateOnly5 = dateOnly2;
				if (!(value < dateOnly5))
				{
					continue;
				}
			}
			dateOnly2 = dateOnly4;
		}
		string riskLevel;
		if (enableRegularizacion && num4 > 0m)
		{
			riskLevel = "vencido";
		}
		else if (num5 > 0m)
		{
			riskLevel = "critico";
		}
		else if (num6 > 0m)
		{
			riskLevel = "alerta";
		}
		else if (num4 > 0m)
		{
			riskLevel = "vencido";
		}
		else
		{
			riskLevel = "normal";
		}
		string priority = PriorityForPolicy(num4, 0m, num5 + num6, dateOnly3, today, enableRegularizacion);
		int? daysToNextExpiration = ((!dateOnly.HasValue) ? ((int?)null) : new int?(Math.Max(0, dateOnly.GetValueOrDefault().DayNumber - today.DayNumber)));
		int employeeId = employee.EmployeeId;
		string fullName = employee.FullName;
		string email = employee.Email;
		int? bossId = employee.BossIdMap ?? employee.BossId;
		int? bossId2 = employee.BossIdMap ?? employee.BossId;
		object bossName;
		if (bossId2.HasValue)
		{
			int valueOrDefault = bossId2.GetValueOrDefault();
			bossName = bosses.GetValueOrDefault(valueOrDefault);
		}
		else
		{
			bossName = null;
		}
		return new VacationBalanceDto(employeeId, fullName, email, bossId, (string?)bossName, vacationFifoResult.Generated, daysPending, num4, num5, num6, num5 + num6, dateOnly, riskLevel, daysPreApproved, vacationFifoResult.Consumed, requiresAudit, dateOnly2, priority, daysToNextExpiration, daysFutureExpiration, num, num2, num3, diasHistoricosPrioritarios, prioridadVencimiento);
	}

	private static List<(DateOnly Expiration, decimal Days)> UpcomingTranches(IReadOnlyList<(DateOnly? Expiration, decimal Earned)> normalRows, decimal? saldoActualBuk, DateOnly today)
	{
		List<(DateOnly?, decimal)> source = normalRows.Where(((DateOnly? Expiration, decimal Earned) row) => row.Earned > 0m).ToList();
		List<(DateOnly?, decimal)> list = source.Where(((DateOnly? Expiration, decimal Earned) row) =>
		{
			var (dateOnly, _) = row;
			int result;
			if (dateOnly.HasValue)
			{
				DateOnly valueOrDefault2 = dateOnly.GetValueOrDefault();
				result = ((valueOrDefault2 >= today) ? 1 : 0);
			}
			else
			{
				result = 0;
			}
			return (byte)result != 0;
		}).OrderBy(((DateOnly? Expiration, decimal Earned) row) => row.Expiration.Value).ToList();
		decimal num = source.Where(((DateOnly? Expiration, decimal Earned) row) =>
		{
			var (dateOnly, _) = row;
			return !dateOnly.HasValue;
		}).Sum(((DateOnly? Expiration, decimal Earned) row) => row.Earned);
		decimal num2;
		if (saldoActualBuk.HasValue)
		{
			decimal valueOrDefault = saldoActualBuk.GetValueOrDefault();
			num2 = Math.Max(0m, valueOrDefault - num);
		}
		else
		{
			num2 = list.Sum(((DateOnly? Expiration, decimal Earned) row) => row.Earned);
		}
		decimal num3 = num2;
		List<(DateOnly, decimal)> list2 = new List<(DateOnly, decimal)>();
		foreach (var item3 in list)
		{
			if (num3 <= 0m)
			{
				break;
			}
			decimal num4 = Math.Min(item3.Item2, num3);
			num3 -= num4;
			list2.Add((item3.Item1.Value, num4));
		}
		if (num3 > 0m && list2.Count > 0)
		{
			(DateOnly, decimal) tuple = list2[0];
			DateOnly item = tuple.Item1;
			decimal item2 = tuple.Item2;
			list2[0] = (item, item2 + num3);
		}
		return list2;
	}

	/// <summary>
	/// Clasificación única para ambos modos. Carry conserva la regla vigente (los vencidos mandan).
	/// Freeze prioriza el riesgo de las bolsas vigentes: los vencidos solo clasifican como
	/// Regularización cuando no hay días próximos a vencer.
	/// </summary>
	private static string PriorityForPolicy(
		decimal vencido,
		decimal acumulados,
		decimal proximoVencer,
		DateOnly? nextExpiration,
		DateOnly today,
		bool enableRegularizacion)
	{
		// Carry: regla vigente (vencidos mandan; acumulados por convenio son críticos).
		if (enableRegularizacion)
		{
			if (vencido > 0m) return "regularizacion";
			if (acumulados > 0m) return "critico";
			return proximoVencer > 0m ? UpcomingPriority(nextExpiration, today) : "normal";
		}

		// Freeze: el riesgo de las bolsas vigentes manda; los vencidos no lo anulan.
		if (proximoVencer > 0m) return UpcomingPriority(nextExpiration, today);
		if (acumulados > 0m) return "critico";
		if (vencido > 0m) return "regularizacion";
		return "normal";
	}

	/// <summary>
	/// Umbrales vigentes: Crítico si vence dentro de 3 meses; Alto si vence después (3-6 meses
	/// o el resto del horizonte configurado). Se comparan fechas con AddMonths para no truncar
	/// un vencimiento como 17/03 respecto de 01/12 (que debe ser Alto, no Crítico).
	/// </summary>
	private static string UpcomingPriority(DateOnly? nextExpiration, DateOnly today)
	{
		if (!nextExpiration.HasValue)
		{
			return "critico";
		}

		return nextExpiration.GetValueOrDefault() <= today.AddMonths(3) ? "critico" : "alto";
	}
}


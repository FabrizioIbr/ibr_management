using Ibr.Application.Vacations.Alerts;
using Ibr.Infrastructure.Vacations.Alerts;

namespace Ibr.Tests;

public sealed class VacationAlertEmailPreviewTests
{
    private static readonly DateOnly Periodo = new(2026, 11, 1);
    private static readonly DateOnly FechaInforme = new(2026, 11, 15);
    private static readonly DateOnly LimitePlanificacion = new(2026, 11, 25);
    private static readonly DateOnly LimiteRegistro = new(2026, 11, 30);

    [Fact]
    public void Executive_email_previews_cover_required_team_sizes_and_keep_length_stable()
    {
        var cases = new Dictionary<string, IReadOnlyList<VacationAlertEmployeeReport>>
        {
            ["01_3_colaboradores_sin_criticos"] = BuildSmallDirectTeam(),
            ["02_15_colaboradores_directo_indirecto"] = BuildMixedTeam(15),
            ["03_33_colaboradores_multiples_criticos"] = BuildDirectTeam(33),
            ["04_60_colaboradores_directo_indirecto"] = BuildMixedTeam(60),
            ["05_equipo_estable_sin_criticos"] = BuildStableTeam(),
            ["06_incidencias_pendientes_fuera_de_fecha"] = BuildIncidentTeam()
        };

        var logo = VacationAlertPdfBuilder.LoadLogo();
        var assistant = VacationAlertPdfBuilder.LoadAssistant();
        var output = Path.Combine(ResolveRepoRoot(), "docs", "vacaciones", "vistas-previas-correo");
        Directory.CreateDirectory(output);

        var lengths = new Dictionary<string, int>();
        foreach (var (name, collaborators) in cases)
        {
            var (_, body) = VacationAlertEmailBuilder.Build(
                "Erick Jefe",
                Periodo,
                FechaInforme,
                LimitePlanificacion,
                LimiteRegistro,
                collaborators,
                [],
                0m,
                0m,
                0m,
                0m,
                0m,
                esPrueba: true,
                testRecipient: "qa@ibr.com.pe",
                portalUrl: "https://ibr.pe");

            var preview = body
                .Replace("cid:ibr-ekos-logo", "data:image/png;base64," + Convert.ToBase64String(logo), StringComparison.OrdinalIgnoreCase)
                .Replace("cid:ibri-assistant", "data:image/png;base64," + Convert.ToBase64String(assistant), StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(Path.Combine(output, name + ".html"), preview);
            lengths[name] = preview.Length;

            Assert.Contains("max-width:800px", preview, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("¡Hola, Erick Jefe!", preview, StringComparison.Ordinal);
            Assert.Contains("SIMULACIÓN", preview, StringComparison.Ordinal);

        }

        var shortest = lengths.Values.Min();
        var longest = lengths.Values.Max();
        Assert.True(longest <= shortest * 1.2, $"La longitud varió demasiado: min={shortest}, max={longest}.");
    }

    [Fact]
    public void Executive_email_uses_the_decision_sequence_without_the_risk_snapshot()
    {
        var (_, body) = VacationAlertEmailBuilder.Build(
            "Erick Jefe",
            Periodo,
            FechaInforme,
            LimitePlanificacion,
            LimiteRegistro,
            BuildMixedTeam(60),
            [],
            0m,
            0m,
            0m,
            0m,
            0m,
            esPrueba: true,
            testRecipient: "qa@ibr.com.pe",
            portalUrl: "https://ibr.pe");

        Assert.Contains("¿Cuántos días debo planificar?", body, StringComparison.Ordinal);
        Assert.Contains("¿A quién debo planificar?", body, StringComparison.Ordinal);
        Assert.Contains("¿Puedo planificar después del vencimiento?", body, StringComparison.Ordinal);
        Assert.Contains("¿Hasta cuándo tengo plazo?", body, StringComparison.Ordinal);
        Assert.Contains("¿Cómo va mi cumplimiento trimestral?", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Colaboradores por nivel de riesgo", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Objetivos del ciclo", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Carry operativo", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ir a planificación vacacional", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Executive_email_groups_incidents_and_scope_without_individual_details()
    {
        var body = BuildEmailBody(BuildIncidentTeam());

        var readableBody = System.Net.WebUtility.HtmlDecode(body);
        Assert.Contains("5 situaciones abiertas", readableBody, StringComparison.Ordinal);
        Assert.Contains("fuera de fecha", readableBody, StringComparison.Ordinal);
        Assert.Contains("requieren revisión", readableBody, StringComparison.Ordinal);
        Assert.Contains("pendientes de aprobación", readableBody, StringComparison.Ordinal);
        Assert.Contains("planes sin solicitud", readableBody, StringComparison.Ordinal);
        Assert.Contains("Revisar situaciones en iBr EKOS", readableBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Solicitud Fuera de Fecha", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Charlotte responsable", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Estados presentes:", body, StringComparison.Ordinal);

        Assert.DoesNotContain("Resumen de responsabilidades", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Equipo directo</th>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("ledger", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fotograf", body, StringComparison.OrdinalIgnoreCase);

        var singleIncident = BuildEmailBody(
        [
            Employee("Colaborador de prueba", "Tu equipo directo", null, RiskClass("normal"),
                Action("pre_approved", new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2), pendienteFueraFecha: true))
        ]);
        Assert.Contains("1 situación abierta", System.Net.WebUtility.HtmlDecode(singleIncident), StringComparison.Ordinal);
        Assert.DoesNotContain("1 situaciones abiertas", singleIncident, StringComparison.Ordinal);
    }

    private static string BuildEmailBody(IReadOnlyList<VacationAlertEmployeeReport> collaborators) =>
        VacationAlertEmailBuilder.Build(
            "Erick Jefe",
            Periodo,
            FechaInforme,
            LimitePlanificacion,
            LimiteRegistro,
            collaborators,
            [],
            0m,
            0m,
            0m,
            0m,
            0m,
            esPrueba: true,
            testRecipient: "qa@ibr.com.pe",
            portalUrl: "https://ibr.pe").Body;
    private static IReadOnlyList<VacationAlertEmployeeReport> BuildSmallDirectTeam() =>
    [
        Employee("Ana Torres", "Tu equipo directo", null, RiskClass("normal")),
        Employee("Luis Paredes", "Tu equipo directo", null, RiskClass("alto")),
        Employee("María Quispe", "Tu equipo directo", null, RiskClass("normal"))
    ];

    private static IReadOnlyList<VacationAlertEmployeeReport> BuildStableTeam() =>
        Enumerable.Range(1, 8)
            .Select(index => Employee($"Colaborador Estable {index:00}", "Tu equipo directo", null, RiskClass("normal")))
            .ToList();

    private static IReadOnlyList<VacationAlertEmployeeReport> BuildIncidentTeam() =>
    [
        Employee("Solicitud Fuera de Fecha", "Tu equipo directo", null, RiskClass("normal"),
            Action("pre_approved", new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2), pendienteFueraFecha: true)),
        Employee("Preaprobada Futura", "Tu equipo directo", null, RiskClass("normal"),
            Action("pre_approved", new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 9))),
        Employee("Requiere Conciliación", "Tu equipo directo", null, RiskClass("normal"),
            Action("submitted", new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16), requiereConciliacion: true)),
        Employee("Plan Sin Solicitud", "Tu equipo directo", null, RiskClass("normal"),
            Action("Planificado", new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 23), planIds: [10], vacationIds: [])),
        Employee("Aprobada y Gozada", "Tu equipo directo", null, RiskClass("normal"),
            Action("approved", new DateOnly(2026, 10, 12), new DateOnly(2026, 10, 16), descansoCompletado: true)),
        Employee("Equipo Indirecto", "Equipos bajo tu supervisión", "Charlotte responsable", RiskClass("normal"),
            Action("submitted", new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11)))
    ];

    private static IReadOnlyList<VacationAlertEmployeeReport> BuildDirectTeam(int count) =>
        Enumerable.Range(1, count)
            .Select(index =>
            {
                var classification = (index % 5) switch
                {
                    0 => "regularizacion",
                    1 => "critico",
                    2 => "alto",
                    _ => "normal"
                };
                return Employee($"Colaborador Directo {index:00}", "Tu equipo directo", null, RiskClass(classification));
            })
            .ToList();

    private static IReadOnlyList<VacationAlertEmployeeReport> BuildMixedTeam(int total)
    {
        var list = new List<VacationAlertEmployeeReport>
        {
            Employee("Erick Jefe", "Tu situación vacacional", null, RiskClass("critico"))
        };
        var directCount = Math.Max(2, total / 3);
        for (var index = 1; index <= directCount; index++)
        {
            var classification = (index % 4) switch
            {
                0 => "regularizacion",
                1 => "critico",
                2 => "alto",
                _ => "normal"
            };
            list.Add(Employee($"Colaborador Directo {index:00}", "Tu equipo directo", null, RiskClass(classification)));
        }

        var responsables = new[] { "Charlotte responsable", "Pablo responsable", "Lucía responsable", "Diego responsable", "Rosa responsable", "Jorge responsable", "Elena responsable", "Marco responsable" };
        var indirectCount = total - list.Count;
        for (var index = 1; index <= indirectCount; index++)
        {
            var responsable = responsables[(index - 1) % responsables.Length];
            var classification = (index % 6) switch
            {
                0 => "regularizacion",
                1 => "critico",
                2 => "alto",
                _ => "normal"
            };
            list.Add(Employee($"Colaborador Indirecto {index:00}", "Equipos bajo tu supervisión", responsable, RiskClass(classification)));
        }
        return list;
    }

    private static VacationAlertEmployeeReport Employee(
        string fullName,
        string section,
        string? responsableDirecto,
        RiskInput risk,
        params VacationAlertActionItem[] actions) =>
        new(0, fullName, $"{fullName.Replace(' ', '.').ToLowerInvariant()}@ibr.pe", null, responsableDirecto, risk.Risk)
        {
            Seccion = section,
            ResponsableDirectoNombre = responsableDirecto,
            NecesidadTrimestral = risk.Necesidad,
            Acciones = actions
        };

    private static VacationAlertActionItem Action(
        string estado,
        DateOnly start,
        DateOnly end,
        bool pendienteFueraFecha = false,
        bool requiereConciliacion = false,
        bool descansoCompletado = false,
        IReadOnlyList<int>? planIds = null,
        IReadOnlyList<int>? vacationIds = null) =>
        new("Solicitud", start, end, end.DayNumber - start.DayNumber + 1, estado, requiereConciliacion,
            planIds ?? [], vacationIds ?? [100 + start.Day])
        {
            PendienteFueraFecha = pendienteFueraFecha,
            DescansoCompletado = descansoCompletado
        };

    private static RiskInput RiskClass(string classification)
    {
        var periods = new List<VacationAlertRiskPeriod>();
        decimal riskDays;
        decimal overdue;
        decimal critical;
        decimal high;
        decimal covered;
        decimal pending;
        decimal registered = 0m;
        decimal approved = 0m;

        switch (classification)
        {
            case "regularizacion":
                riskDays = 10m; overdue = 6m; critical = 4m; high = 0m; covered = 4m; pending = 6m;
                periods.Add(new VacationAlertRiskPeriod("2025-2026", "Legales_Vencidas", new DateOnly(2026, 11, 1), 6m, classification, 1));
                periods.Add(new VacationAlertRiskPeriod("2026-2027", "Legales", new DateOnly(2026, 12, 31), 4m, "critico", 2));
                break;
            case "critico":
                riskDays = 12m; overdue = 0m; critical = 12m; high = 0m; covered = 6m; pending = 6m;
                registered = 6m; approved = 2m;
                periods.Add(new VacationAlertRiskPeriod("2026-2027", "Legales", new DateOnly(2026, 12, 31), 12m, classification, 3));
                break;
            case "alto":
                riskDays = 8m; overdue = 0m; critical = 0m; high = 8m; covered = 0m; pending = 8m;
                periods.Add(new VacationAlertRiskPeriod("2026-2027", "Legales", new DateOnly(2027, 3, 15), 8m, classification, 4));
                break;
            default:
                riskDays = 0m; overdue = 0m; critical = 0m; high = 0m; covered = 0m; pending = 0m;
                break;
        }

        var risk = new VacationAlertEmployeeRisk(
            riskDays, overdue, 0m, critical, high, 0m, registered, approved, covered, pending,
            classification, "Carry", periods, false);
        var need = new VacationAlertQuarterlyNeed(
            riskDays, overdue, Math.Max(riskDays - overdue, 0m), covered,
            Math.Max(0m, covered - registered), registered, approved, 0m,
            new DateOnly(2026, 11, 1), new DateOnly(2027, 1, 31), false);
        return new RiskInput(risk, need);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static string ResolveRepoRoot()
    {
        var workingDirectory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (workingDirectory is not null && !IsGitRoot(workingDirectory))
            workingDirectory = workingDirectory.Parent;
        if (workingDirectory is not null)
            return workingDirectory.FullName;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !IsGitRoot(directory))
            directory = directory.Parent;
        return directory?.FullName ?? AppContext.BaseDirectory;
    }

    private static bool IsGitRoot(DirectoryInfo directory) =>
        Directory.Exists(Path.Combine(directory.FullName, ".git"))
        || File.Exists(Path.Combine(directory.FullName, ".git"));

    private sealed record RiskInput(VacationAlertEmployeeRisk Risk, VacationAlertQuarterlyNeed Necesidad);
}

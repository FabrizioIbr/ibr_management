namespace Ibr.Tests;

/// <summary>
/// Invariante de escritura: ningún servicio puede crear un IbrDbContext a mano (saltaría el guard)
/// y todo servicio invocado desde la app que escribe debe llamar a EnsureCanWriteAsync. Los jobs de
/// fondo y el propio registro de suplantación quedan fuera: no existe suplantación en ese contexto.
/// ExecuteUpdate/ExecuteDelete no pasa por SaveChanges y por eso también exige el guard explícito.
/// </summary>
public sealed class ImpersonationWriteArchitectureTests
{
    private static readonly HashSet<string> BackgroundOrSystemServices = new(StringComparer.Ordinal)
    {
        "Auth/AuthService.cs",
        "Buk/BukSyncService.cs",
        "Buk/CompanySyncService.cs",
        "Integrations/IntegrationRunner.cs",
        "Integrations/IntegrationFlowRunner.cs",
        "Remuneraciones/VacationHistoricalIncorporationWriter.cs",
        "Vacations/Indicators/IndicatorSnapshotService.cs",
        "Maestros/CatalogDefinition.cs",
        "Persistence/IbrDbContext.cs",
        "Auth/ImpersonationService.cs",
        "Vacations/VacationPlanReconciler.cs",
        "Buk/VacationSyncService.cs",
        "External/Ceses/ExternalCesesAccessService.cs"
    };

    [Fact]
    public void Every_app_write_service_goes_through_the_guard()
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Ibr.Infrastructure"));

        Assert.True(Directory.Exists(root), $"No se encontró el código fuente en {root}.");

        var violations = new List<string>();

        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var normalized = relative.Replace('\\', '/');
            var text = File.ReadAllText(file);

            if (relative.StartsWith("Persistence/", StringComparison.Ordinal))
            {
                continue;
            }

            if (text.Contains("new IbrDbContext(", StringComparison.Ordinal))
            {
                violations.Add($"{relative}: crea IbrDbContext directamente (bypass del guard).");
            }

            var writes =
                text.Contains("SaveChangesAsync", StringComparison.Ordinal)
                || text.Contains("ExecuteUpdate", StringComparison.Ordinal)
                || text.Contains("ExecuteDelete", StringComparison.Ordinal);

            if (writes
                && !BackgroundOrSystemServices.Contains(normalized)
                && !text.Contains("EnsureCanWriteAsync", StringComparison.Ordinal))
            {
                violations.Add($"{relative}: escribe sin EnsureCanWriteAsync.");
            }
        }

        Assert.Empty(violations);
    }
}

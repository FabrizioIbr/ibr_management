namespace Ibr.Tests;

/// <summary>
/// Dependencias de presentación: Shared no referencia componentes exclusivos de un portal y
/// un portal no referencia componentes exclusivos de otro. Las excepciones deben declararse aquí.
/// </summary>
public sealed class PortalDependencyArchitectureTests
{
    private static readonly HashSet<string> AllowedCrossPortalReferences = new(StringComparer.Ordinal)
    {
        // Vacío a propósito: hoy no hay cruces. Si aparece uno justificado, se documenta aquí.
    };

    [Fact]
    public void Shared_and_portals_do_not_reference_other_portals()
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Ibr.Web", "Components"));

        Assert.True(Directory.Exists(root), $"No se encontró {root}.");

        var portals = Path.Combine(root, "Portals");
        var shared = Path.Combine(root, "Shared");

        var owned = Directory.GetDirectories(portals)
            .ToDictionary(
                dir => Path.GetFileName(dir),
                dir => Directory.GetFiles(dir, "*.razor", SearchOption.AllDirectories)
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(name => name is not null)
                    .Select(name => name!)
                    .ToHashSet(StringComparer.Ordinal));

        var duplicated = owned.Values
            .SelectMany(names => names)
            .GroupBy(name => name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .Concat(Directory.GetFiles(shared, "*.razor")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => name is not null)
                .Select(name => name!))
            .ToHashSet(StringComparer.Ordinal);

        var violations = new List<string>();

        foreach (var (portal, names) in owned)
        {
            var files = Directory.GetFiles(Path.Combine(portals, portal), "*.razor", SearchOption.AllDirectories);

            foreach (var file in files)
            {
                foreach (var (owner, otherNames) in owned.Where(pair => pair.Key != portal))
                {
                    Check(file, otherNames, owner, violations);
                }
            }
        }

        foreach (var file in Directory.GetFiles(shared, "*.razor"))
        {
            foreach (var (portal, names) in owned)
            {
                Check(file, names, portal, violations);
            }
        }

        Assert.True(violations.Count == 0, string.Join(" | ", violations));

        void Check(string file, HashSet<string> names, string owner, List<string> found)
        {
            var text = File.ReadAllText(file);
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');

            foreach (var name in names)
            {
                if (duplicated.Contains(name)
                    || AllowedCrossPortalReferences.Contains($"{relative}->{name}"))
                {
                    continue;
                }

                if (System.Text.RegularExpressions.Regex.IsMatch(
                        text,
                        $"<{System.Text.RegularExpressions.Regex.Escape(name)}(?:\\s|/|>)",
                        System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                {
                    found.Add($"{relative} referencia {name} del portal {owner}.");
                }
            }
        }
    }
}

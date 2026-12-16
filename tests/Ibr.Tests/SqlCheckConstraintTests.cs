using Ibr.Domain.Entities;

namespace Ibr.Tests;

/// <summary>
/// Los <c>CHECK</c> del modelo EF se derivan de las constantes del dominio, pero los scripts de
/// <c>db/migrations/historical/</c> los tienen escritos a mano. Sin esta prueba, agregar un valor nuevo al dominio
/// pasa en SQLite y en el modelo, y SQL Server lo rechaza recién en producción.
/// </summary>
public sealed class SqlCheckConstraintTests
{
    /// <summary>Un caso por valor: el nombre del test que falla ya dice qué valor falta en los scripts.</summary>
    public static TheoryData<string, string> DomainValues
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var value in IntegrationAuthType.All) data.Add(nameof(IntegrationAuthType), value);
            foreach (var value in IntegrationTrigger.All) data.Add(nameof(IntegrationTrigger), value);
            foreach (var value in IntegrationRunStatus.All) data.Add(nameof(IntegrationRunStatus), value);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(DomainValues))]
    public void Every_domain_value_appears_in_a_sql_script(string source, string value)
    {
        var scripts = SqlScripts();

        var found = scripts.Any(script => script.Content.Contains($"'{value}'", StringComparison.Ordinal));

        Assert.True(found,
            $"El valor «{value}» de {source} no aparece como '{value}' en ningún script de sql/. " +
            $"Agrégalo al CHECK correspondiente (revisados: {string.Join(", ", scripts.Select(script => script.Name))}).");
    }

    [Fact]
    public void The_sql_folder_is_found_and_has_scripts()
    {
        // Si la carpeta no se encuentra, la prueba de arriba pasaría en falso.
        var scripts = SqlScripts();

        Assert.NotEmpty(scripts);
        Assert.Contains(scripts, script => script.Content.Contains("CHECK", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<(string Name, string Content)> SqlScripts()
    {
        // Se ancla al repositorio, no al directorio de salida: el proyecto de pruebas copia
        // únicamente la migración 89 a bin/.../db/migrations y la búsqueda hacia arriba la
        // encontraría primero, ocultando el resto de scripts.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "Ibr.Management.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return Directory.GetFiles(Path.Combine(directory!.FullName, "db", "migrations"), "*.sql", SearchOption.AllDirectories)
            .Select(path => (Path.GetFileName(path), File.ReadAllText(path)))
            .ToList();
    }
}

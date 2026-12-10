namespace Ibr.Tests;

public sealed class PlanningCenterPresenterEncodingTests
{
    [Fact]
    public void Los_textos_visibles_del_presentador_conservan_utf8()
    {
        var root = FindRepositoryRoot();
        var path = Path.Combine(root, "src", "Ibr.Web", "Components", "Portals", "ControlVacaciones", "PlanningCenterPresenter.cs");
        var source = File.ReadAllText(path, System.Text.Encoding.UTF8);

        Assert.Contains("Centro de Planificación", source);
        Assert.Contains("Se consumen después de las vencidas.", source);
        Assert.Contains("justificar la decisión.", source);
        Assert.Contains("estos días se generan después de esta fecha.", source);
        Assert.Contains("\"Salvación\"", source);
        Assert.Contains("? \"—\"", source);
        Assert.Contains("? \"+\" : \"−\"", source);
        Assert.DoesNotContain("Ã", source);
        Assert.DoesNotContain("�", source);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Ibr.Management.slnx"))) return directory.FullName;

        throw new DirectoryNotFoundException("No se encontró la raíz del repositorio.");
    }
}

namespace Ibr.Tests;

/// <summary>
/// La migración 89 ya está aplicada. Estas pruebas verifican que el script del repositorio
/// represente el esquema temporal y sus restricciones sin ejecutarlo.
/// </summary>
public sealed class VacationFractionationPersistenceSchemaTests
{
    [Fact]
    public void La_politica_es_estable_por_empleado_vinculo_y_periodo()
    {
        var sql = Script();

        Assert.Contains("PRIMARY KEY CLUSTERED (EmployeeID, VinculoLaboralId, EarningPeriodId)", sql);
        Assert.Contains("PoliticaVersion", sql);
        Assert.Contains("AdoptadaEl", sql);
        Assert.Contains("Motivo                  NVARCHAR(1000)  NOT NULL", sql);
        Assert.Contains("ResponsableEmployeeID", sql);
        Assert.Contains("ModificadoPorEmployeeID", sql);
    }

    [Fact]
    public void El_esquema_es_temporal_y_no_expone_historial_editable()
    {
        var sql = Script();

        Assert.Contains("SYSTEM_VERSIONING = ON", sql);
        Assert.Contains("PERIOD FOR SYSTEM_TIME (SysStartTime, SysEndTime)", sql);
        Assert.Contains("Vacaciones_Fraccionamiento_Politica_Historial", sql);
        Assert.Contains("Vacaciones_Fraccionamiento_Atribucion_Historial", sql);
        Assert.Contains("ix_Vacaciones_Fraccionamiento_Politica_Historial", sql);
        Assert.Contains("ix_Vacaciones_Fraccionamiento_Atribucion_Historial", sql);
    }

    [Fact]
    public void La_atribucion_diferencia_origen_bloque_y_atribucion()
    {
        var sql = Script();

        Assert.Contains("[Atribucion]='NoResuelta' OR [Atribucion]='Confirmada' OR [Atribucion]='Inferida'", sql);
        Assert.Contains("[OrigenTipo]='Compra' OR [OrigenTipo]='Planificacion' OR [OrigenTipo]='Solicitud'", sql);
        Assert.Contains("[Bloque]='NoResuelta' OR [Bloque]='Flexible' OR [Bloque]='Fijo8' OR [Bloque]='Fijo7'", sql);
        Assert.Contains("CK_VacFraccAtribucion_Compra", sql);
        Assert.Contains("CK_VacFraccAtribucion_Confirmada", sql);
        Assert.Contains("CK_VacFraccAtribucion_Json", sql);
        Assert.Contains("FK_VacFraccAtribucion_Politica", sql);
    }

    [Fact]
    public void ReviewRequired_no_es_una_politica_persistible()
    {
        var sql = Script();

        Assert.DoesNotContain("'ReviewRequired'", sql);
        Assert.Contains("'FixedFlexible7815'", sql);
        Assert.Contains("'LegacyFlexible'", sql);
        Assert.Contains("'CustomEntitlement'", sql);
    }

    private static string Script()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "db", "migrations", "historical")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var path = Path.Combine(
            directory!.FullName,
            "db",
            "migrations",
            "historical",
            "89_2026-12-07_fraccionamiento_7_8_15.sql");
        Assert.True(File.Exists(path), $"No se encontró la migración SQL en {path}.");
        return File.ReadAllText(path);
    }
}

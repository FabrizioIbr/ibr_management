using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationFractionationEfCoreTests
{
    [Fact]
    public void El_modelo_SQL_Server_genera_tablas_temporales_y_versionado()
    {
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=IbrModelOnly;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;
        using var db = new IbrDbContext(options);

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("Vacaciones_Fraccionamiento_Politica", script);
        Assert.Contains("Vacaciones_Fraccionamiento_Atribucion", script);
        Assert.Contains("SYSTEM_VERSIONING = ON", script);
        Assert.Contains("Vacaciones_Fraccionamiento_Politica_Historial", script);
        Assert.Contains("Vacaciones_Fraccionamiento_Atribucion_Historial", script);
        Assert.Contains("SysStartTime", script);
        Assert.Contains("SysEndTime", script);
        Assert.Contains("RowVersion", script);
        Assert.Contains("FK_VacFraccAtribucion_Politica", script);
        Assert.Contains("CK_VacFraccAtribucion_Compra", script);
    }
}

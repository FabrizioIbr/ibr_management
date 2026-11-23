namespace Ibr.Domain.Entities;

public class Employee
{
    public int EmployeeId { get; set; }
    public int? PersonId { get; set; }
    public int CompanyId { get; set; }
    public string? CodeSheet { get; set; }
    public string? DocumentType { get; set; }
    public string? DocumentNumber { get; set; }
    public string? FirstName { get; set; }
    public string? Surname { get; set; }
    public string? SecondSurname { get; set; }
    public string FullName { get; set; } = null!;
    public string Email { get; set; } = null!;
    public DateOnly? HireDate { get; set; }
    public string? Status { get; set; }
    public int? AreaId { get; set; }
    public int? CargoId { get; set; }
    public int? BossId { get; set; }
    public DateTime? LastSyncAt { get; set; }
    public DateOnly? FechaCese { get; set; }
    public string? MotivoCese { get; set; }
    public string? TipoContrato { get; set; }
    public string? RegimenLaboral { get; set; }
    public int? JornadaHorasSemana { get; set; }
    public int? DiasLaboralesSemana { get; set; }
    public string? DiasLaboralesDetalle { get; set; }
    public decimal? DiasVacacionesAnuales { get; set; }
    public DateOnly? VacacionesProgresivasDesde { get; set; }
    public decimal? SaldoActualBuk { get; set; }
    /// <summary>Saldo exacto de la bolsa <c>legales</c> en <c>vacations_available</c>.</summary>
    public decimal? SaldoLegalesBuk { get; set; }
    /// <summary>Saldo exacto de la bolsa <c>legales_vencidas</c> en <c>vacations_available</c>.</summary>
    public decimal? SaldoLegalesVencidasBuk { get; set; }

    /// <summary>Id del empleado en Buk (único cuando existe): ancla la sincronización aunque cambie el correo.</summary>
    public int? BukEmployeeId { get; set; }

    /// <summary>SHA-256 del registro recibido de Buk: si no cambia, no hay nada que actualizar.</summary>
    public string? SourceHash { get; set; }

    /// <summary>Última vez que la sincronización detectó un cambio real (no cada pasada).</summary>
    public DateTime? LastChangedAt { get; set; }

    public Employee? Boss { get; set; }
    public Company? Company { get; set; }
    public Area? Area { get; set; }
    public Cargo? Cargo { get; set; }
}

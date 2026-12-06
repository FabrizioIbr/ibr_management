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

    /// <summary>
    /// Corridas consecutivas del sync en las que el vínculo estuvo activo en la BD pero ausente de
    /// <c>employees/active</c>. Se conserva como señal histórica; la etapa de detección actual no
    /// inactiva por este contador: clasifica con el detalle por <c>EmployeeID</c> y la conciliación
    /// por documento, sin confirmar el cese ni revocar accesos.
    /// </summary>
    public int MissingSyncs { get; set; }

    public int? AreaId { get; set; }
    public int? CargoId { get; set; }

    /// <summary>Jefe que reporta Buk (<c>CurrentJob.Boss</c>). Solo lo escribe el sync.</summary>
    public int? BossId { get; set; }

    /// <summary>
    /// Jefe interno definido por el negocio. Cuando tiene valor reemplaza a <see cref="BossId"/> en
    /// toda la jerarquía operativa (vacaciones, alertas e indicadores). Buk nunca lo escribe.
    /// </summary>
    public int? BossIdMap { get; set; }

    /// <summary>Departamento de Buk (<c>custom_attributes.DPTO</c>). Texto libre, no FK.</summary>
    public string? Departamento { get; set; }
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

    /// <summary>
    /// Marca UTC de la última lectura y persistencia exitosa de <c>vacations_available</c>.
    /// Es independiente de <see cref="LastSyncAt"/>, que pertenece al sync general del empleado.
    /// </summary>
    public DateTime? SaldosBukSyncAt { get; set; }

    public Employee? Boss { get; set; }
    public Employee? BossMap { get; set; }
    public Company? Company { get; set; }
    public Area? Area { get; set; }
    public Cargo? Cargo { get; set; }
}

namespace Ibr.Domain.Entities;

public class VacationPeriod
{
    public int PeriodId { get; set; }
    public int EmployeeId { get; set; }
    public DateOnly PeriodStartDate { get; set; }
    public DateOnly PeriodEndDate { get; set; }
    public decimal EarnedDays { get; set; }
    public bool? IsProportional { get; set; }
    /// <summary>Fecha en que Buk reconoció el devengo; base de la regla de vencimiento.</summary>
    public DateOnly? EarnedAt { get; set; }
    /// <summary>Buk ya compensó estos días: no forman saldo disponible.</summary>
    public bool Compensated { get; set; }
    public DateOnly? ExpirationDate { get; set; }
    public int? VacationDefinitionId { get; set; }
    /// <summary>Bolsa del periodo: <c>prioritaria</c>, <c>normal</c>, <c>compra</c> o <c>trunca</c>.</summary>
    public string BagType { get; set; } = VacationBagType.Normal;
    /// <summary>Origen del registro: <c>api</c> (Buk), <c>excel</c> (Base Maestra)…</summary>
    public string Origin { get; set; } = VacationPeriodOrigin.Api;
    public DateTime? CreatedAt { get; set; }

    public Employee Employee { get; set; } = null!;
}

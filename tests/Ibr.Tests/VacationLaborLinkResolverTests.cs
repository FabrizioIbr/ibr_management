using Ibr.Application.Ceses;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationLaborLinkResolverTests
{
    private const int EmployeeId = 500;

    [Fact]
    public void Resuelve_el_vinculo_vigente_desde_la_fecha_de_ingreso()
    {
        var links = VacationLaborLinkResolver.Resolve(
            EmployeeId,
            new DateOnly(2024, 3, 1),
            terminationDate: null,
            periods: []);

        var current = Assert.Single(links);
        Assert.True(current.IsCurrent);
        Assert.Equal(CesesClaves.VinculoLaboralId(EmployeeId, new DateOnly(2024, 3, 1)),
            current.VinculoLaboralId);
        Assert.Null(current.EmployeePeriodId);
    }

    [Fact]
    public void Conserva_el_vinculo_cerrado_y_el_vigente_sin_unirlos_por_employee_id()
    {
        var links = VacationLaborLinkResolver.Resolve(
            EmployeeId,
            new DateOnly(2024, 3, 1),
            terminationDate: null,
            [
                new EmployeePeriod
                {
                    PeriodId = 77,
                    EmployeeId = EmployeeId,
                    PreviousHireDate = new DateOnly(2018, 5, 10),
                    TerminationDate = new DateOnly(2023, 12, 31),
                    VinculoLaboralId = CesesClaves.VinculoLaboralId(EmployeeId, new DateOnly(2018, 5, 10)),
                },
            ]);

        Assert.Equal(2, links.Count);
        Assert.Equal(2, links.Select(link => link.VinculoLaboralId).Distinct().Count());

        var closed = Assert.Single(links, link => !link.IsCurrent);
        Assert.Equal(77, closed.EmployeePeriodId);
        Assert.Equal(new DateOnly(2018, 5, 10), closed.HireDate);
        Assert.Equal(new DateOnly(2023, 12, 31), closed.TerminationDate);

        var current = Assert.Single(links, link => link.IsCurrent);
        Assert.Equal(new DateOnly(2024, 3, 1), current.HireDate);
    }

    [Fact]
    public void Fecha_en_el_vinculo_anterior_no_se_imputa_al_vigente()
    {
        var links = VacationLaborLinkResolver.Resolve(
            EmployeeId,
            new DateOnly(2024, 3, 1),
            terminationDate: null,
            [
                new EmployeePeriod
                {
                    PeriodId = 77,
                    EmployeeId = EmployeeId,
                    PreviousHireDate = new DateOnly(2018, 5, 10),
                    TerminationDate = new DateOnly(2023, 12, 31),
                },
            ]);

        var previous = VacationLaborLinkResolver.ResolveForDate(links, new DateOnly(2022, 7, 1));
        Assert.NotNull(previous);
        Assert.False(previous!.IsCurrent);
        Assert.Equal(new DateOnly(2018, 5, 10), previous.HireDate);

        var current = VacationLaborLinkResolver.ResolveForDate(links, new DateOnly(2024, 7, 1));
        Assert.NotNull(current);
        Assert.True(current!.IsCurrent);
    }

    [Fact]
    public void Fecha_en_el_hueco_entre_vinculos_no_tiene_vinculo()
    {
        var links = VacationLaborLinkResolver.Resolve(
            EmployeeId,
            new DateOnly(2024, 3, 1),
            terminationDate: null,
            [
                new EmployeePeriod
                {
                    PeriodId = 77,
                    EmployeeId = EmployeeId,
                    PreviousHireDate = new DateOnly(2018, 5, 10),
                    TerminationDate = new DateOnly(2023, 12, 31),
                },
            ]);

        Assert.Null(VacationLaborLinkResolver.ResolveForDate(links, new DateOnly(2024, 1, 15)));
    }

    [Fact]
    public void Fecha_anterior_al_primer_ingreso_no_resuelve()
    {
        var links = VacationLaborLinkResolver.Resolve(
            EmployeeId,
            new DateOnly(2024, 3, 1),
            terminationDate: null);

        Assert.Null(VacationLaborLinkResolver.ResolveForDate(links, new DateOnly(2020, 1, 1)));
    }

    [Fact]
    public void Reutiliza_el_vinculo_laboral_id_ya_persistido_en_el_periodo()
    {
        var links = VacationLaborLinkResolver.Resolve(
            EmployeeId,
            new DateOnly(2024, 3, 1),
            terminationDate: null,
            [
                new EmployeePeriod
                {
                    PeriodId = 88,
                    EmployeeId = EmployeeId,
                    PreviousHireDate = new DateOnly(2018, 5, 10),
                    TerminationDate = new DateOnly(2023, 12, 31),
                    VinculoLaboralId = "BUK:500:2018-05-10",
                },
            ]);

        Assert.Contains(links, link => link.VinculoLaboralId == "BUK:500:2018-05-10");
    }

    [Fact]
    public void Resuelve_la_solicitud_por_su_fecha_de_inicio()
    {
        var links = VacationLaborLinkResolver.Resolve(
            EmployeeId,
            new DateOnly(2024, 3, 1),
            terminationDate: null,
            [
                new EmployeePeriod
                {
                    PeriodId = 77,
                    EmployeeId = EmployeeId,
                    PreviousHireDate = new DateOnly(2018, 5, 10),
                    TerminationDate = new DateOnly(2023, 12, 31),
                },
            ]);

        var request = new VacationRequest
        {
            VacationId = 1,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2022, 7, 1),
            EndDate = new DateOnly(2022, 7, 5),
        };

        var link = VacationLaborLinkResolver.ResolveForRequest(links, request);
        Assert.NotNull(link);
        Assert.False(link!.IsCurrent);
    }
}

using System.Security.Claims;
using Ibr.Application.Auth;

namespace Ibr.Tests;

public sealed class CurrentUserExtensionsTests
{
    [Fact]
    public void Impersonated_employee_wins_over_the_real_one()
    {
        var user = Principal(new Claim(AuthClaims.EmployeeId, "10"),
            new Claim(AuthClaims.ImpersonatedEmployeeId, "20"));

        Assert.Equal(20, user.GetEmployeeId());
        Assert.Equal(10, user.GetRealEmployeeId());
        Assert.True(user.IsImpersonating());
    }

    [Fact]
    public void Without_impersonation_the_real_employee_is_returned()
    {
        var user = Principal(new Claim(AuthClaims.EmployeeId, "10"));

        Assert.Equal(10, user.GetEmployeeId());
        Assert.False(user.IsImpersonating());
    }

    [Fact]
    public void Impersonation_metadata_is_exposed_for_the_warning_bar()
    {
        var user = Principal(
            new Claim(AuthClaims.ImpersonatedEmployeeId, "20"),
            new Claim(AuthClaims.ImpersonatedName, "Erick Escalante"),
            new Claim(AuthClaims.ImpersonationLogId, "7"));

        Assert.Equal("Erick Escalante", user.GetImpersonatedName());
        Assert.Equal(7, user.GetImpersonationLogId());
    }

    [Fact]
    public void Can_impersonate_reads_the_flag_claim()
    {
        Assert.True(Principal(new Claim(AuthClaims.CanImpersonate, "true")).CanImpersonate());
        Assert.False(Principal(new Claim(AuthClaims.CanImpersonate, "false")).CanImpersonate());
        Assert.False(Principal().CanImpersonate());
    }

    [Fact]
    public void Malformed_ids_are_treated_as_absent()
    {
        var user = Principal(
            new Claim(AuthClaims.EmployeeId, "no-es-numero"),
            new Claim(AuthClaims.ImpersonatedEmployeeId, "0"));

        Assert.Null(user.GetEmployeeId());
        Assert.False(user.IsImpersonating());
    }

    private static ClaimsPrincipal Principal(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, authenticationType: "test"));
}

using Ibr.Application.Auth;

namespace Ibr.Tests;

public sealed class EntraOptionsTests
{
    private const string PrimaryTenant = "46aade5b-3d3f-4fe7-9f60-5886dd800bef";
    private const string SecondaryTenant = "b4116da4-0e7d-4a27-ad29-2bcdbf364c34";

    [Fact]
    public void Un_solo_inquilino_conserva_la_autoridad_del_directorio()
    {
        var options = new EntraOptions
        {
            TenantId = PrimaryTenant,
            ClientId = "client"
        };

        Assert.False(options.IsMultiTenant);
        Assert.Equal(
            "https://login.microsoftonline.com/46aade5b-3d3f-4fe7-9f60-5886dd800bef/v2.0",
            options.Authority);
    }

    [Fact]
    public void Dos_inquilinos_usan_la_autoridad_organizations()
    {
        var options = new EntraOptions
        {
            TenantId = PrimaryTenant,
            AdditionalTenants = [SecondaryTenant],
            ClientId = "client"
        };

        Assert.True(options.IsMultiTenant);
        Assert.Equal("https://login.microsoftonline.com/organizations/v2.0", options.Authority);
        Assert.Equal(2, options.AllowedTenants.Count);
    }

    [Fact]
    public void El_inquilino_principal_y_los_adicionales_se_aceptan_sin_duplicar()
    {
        var options = new EntraOptions
        {
            TenantId = PrimaryTenant,
            AdditionalTenants = [SecondaryTenant, $" {PrimaryTenant} ", "", "   "]
        };

        Assert.Equal(2, options.AllowedTenants.Count);
        Assert.True(options.IsTenantAllowed(PrimaryTenant));
        Assert.True(options.IsTenantAllowed(SecondaryTenant.ToUpperInvariant()));
        Assert.True(options.IsTenantAllowed($"  {SecondaryTenant}  "));
    }

    [Fact]
    public void Un_inquilino_no_configurado_se_rechaza()
    {
        var options = new EntraOptions
        {
            TenantId = PrimaryTenant,
            AdditionalTenants = [SecondaryTenant]
        };

        Assert.False(options.IsTenantAllowed("99999999-9999-9999-9999-999999999999"));
        Assert.False(options.IsTenantAllowed(""));
        Assert.False(options.IsTenantAllowed(null));
    }

    [Fact]
    public void Sin_inquilinos_no_esta_configurado_aunque_haya_client_id()
    {
        var options = new EntraOptions
        {
            ClientId = "client",
            AdditionalTenants = ["", " "]
        };

        Assert.False(options.IsConfigured);
    }
}

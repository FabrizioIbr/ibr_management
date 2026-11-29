using Ibr.Web.Auth;

namespace Ibr.Tests;

public sealed class BlazorEndpointMatcherTests
{
    [Theory]
    [InlineData("_blazor", true)]
    [InlineData("/_blazor", true)]
    [InlineData("_blazor/negotiate", true)]
    [InlineData("/_blazor/negotiate", true)]
    [InlineData("/_blazor/initializers", true)]
    [InlineData("/_blazorfake", false)]
    [InlineData("/_blazorx", false)]
    [InlineData("/other/_blazor", false)]
    [InlineData("/", false)]
    [InlineData("", false)]
    public void Matches_only_the_blazor_hub_segment(string raw, bool expected) =>
        Assert.Equal(expected, BlazorEndpointExtensions.IsBlazorHubPath(raw));
}

using Ibr.Application.Auth;

namespace Ibr.Tests;

public sealed class ReturnUrlSanitizerTests
{
    [Theory]
    [InlineData("/dashboard", "/dashboard")]
    [InlineData("/portal/7", "/portal/7")]
    [InlineData("/", "/")]
    [InlineData("https://evil.example", "/dashboard")]
    [InlineData("//evil.example", "/dashboard")]
    [InlineData("/\\evil.example", "/dashboard")]
    [InlineData("/%2F%2Fevil.example", "/dashboard")]
    [InlineData("/%5Cevil.example", "/dashboard")]
    // QueryHelpers.ParseQuery ya decodifica una vez: estos son los valores que ve el sanitizer.
    [InlineData("%2F%2Fevil.example", "/dashboard")]
    [InlineData("%2f%2fevil.example", "/dashboard")]
    [InlineData("/%2f%2fevil.example", "/dashboard")]
    [InlineData("%252f%252fevil.example", "/dashboard")]
    [InlineData("/%252f%252fevil.example", "/dashboard")]
    [InlineData("", "/dashboard")]
    [InlineData(null, "/dashboard")]
    public void Only_local_paths_are_accepted(string? candidate, string expected) =>
        Assert.Equal(expected, ReturnUrlSanitizer.Local(candidate));
}

using Microsoft.Extensions.Configuration;
using Modulix.Modules.Crm.Activities;

namespace Modulix.Modules.Crm.Tests;

public class CalendarPublicBaseUrlTests
{
    [Theory]
    [InlineData("https://crm.example.test", "https://crm.example.test")]
    [InlineData("https://crm.example.test/", "https://crm.example.test")]
    [InlineData("https://crm.example.test/modulix/", "https://crm.example.test/modulix")]
    public void Https_address_is_accepted_without_the_trailing_slash(string value, string expected)
    {
        Assert.Equal(expected, Resolve(value, out bool invalid));
        Assert.False(invalid);
    }

    [Theory]
    [InlineData("http://crm.example.test")]
    [InlineData("/api/public")]
    [InlineData("crm.example.test")]
    [InlineData("https://user:pass@crm.example.test")]
    [InlineData("https://crm.example.test?a=1")]
    [InlineData("https://crm.example.test#parca")]
    public void Unusable_address_is_rejected(string value)
    {
        Assert.Null(Resolve(value, out bool invalid));
        Assert.True(invalid);
    }

    [Fact]
    public void Empty_setting_is_not_an_error()
    {
        Assert.Null(Resolve("", out bool invalid));
        Assert.False(invalid);
    }

    private static string? Resolve(string value, out bool invalid) => CalendarPublicBaseUrl.Resolve(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [CalendarPublicBaseUrl.Key] = value }).Build(),
        out invalid);
}

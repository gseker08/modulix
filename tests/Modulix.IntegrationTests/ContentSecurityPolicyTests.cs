using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Modulix.Api.Auth;

namespace Modulix.IntegrationTests;

/// <summary>
/// Zorunlu içerik güvenlik politikası: arayüzün satır içi import map'i karmayla izinlidir. Dosya yanıtlarının kendi
/// CSP'sinin ezilmediğini <see cref="ContractSignatureFlowTests"/> denetler.
/// </summary>
public class ContentSecurityPolicyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Theory]
    [InlineData("/")]
    [InlineData("/crm/firmalar")]
    public async Task Ui_page_policy_is_enforced_and_allows_the_served_import_map(string path)
    {
        using var client = factory.CreateBrowserClient();

        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var importMap = Regex.Match(body, "<script type=\"importmap\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;
        Assert.NotEmpty(importMap);

        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        // Test host'u Development'tır: karmadan sonra yalnız yerel geliştirme araçları için localhost izni gelir.
        Assert.Contains($"script-src 'self' 'wasm-unsafe-eval' {Hash(importMap.Replace("\r\n", "\n"))} http://localhost:* https://localhost:*;", policy);
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("connect-src 'self'", policy);
        Assert.DoesNotContain("'unsafe-eval'", policy);
        Assert.False(response.Headers.Contains("Content-Security-Policy-Report-Only"));
    }

    [Fact]
    public async Task Report_only_switch_restores_the_previous_headers()
    {
        using var reporting = factory.WithWebHostBuilder(builder => builder.UseSetting(ContentSecurityPolicy.ReportOnlyKey, "true"));
        using var client = reporting.CreateClient();

        var response = await client.GetAsync("/");

        Assert.Equal(Hardening.EnforcedCsp, response.Headers.GetValues("Content-Security-Policy").Single());
        var reported = response.Headers.GetValues("Content-Security-Policy-Report-Only").Single();
        Assert.Contains("script-src 'self' 'wasm-unsafe-eval' 'sha256-", reported);
    }

    [Theory]
    [InlineData("<html><head></head></html>", new string[0])]
    [InlineData("<script src=\"a.js\"></script><script defer src='b.js'>yedek</script>", new string[0])]
    [InlineData("<script type=\"importmap\"></script>", new string[0])]
    [InlineData("<!-- <script>yorum()</script> --><script>a()</script>", new[] { "a()" })]
    [InlineData("<SCRIPT type=\"importmap\">{\n  \"a\": 1\n}</SCRIPT ><script src=\"x.js\"></script><script data-src=\"y\">b()</script>",
        new[] { "{\n  \"a\": 1\n}", "b()" })]
    [InlineData("<script>\r\n  a();\r\n</script>", new[] { "\n  a();\n" })]
    public void Inline_script_hashes_cover_only_inline_scripts(string html, string[] bodies) =>
        Assert.Equal(bodies.Select(Hash), ContentSecurityPolicy.InlineScriptHashes(html));

    [Fact]
    public void Websocket_is_allowed_only_in_development()
    {
        Assert.Contains("connect-src 'self';", ContentSecurityPolicy.Build([], development: false));
        Assert.DoesNotContain("ws:", ContentSecurityPolicy.Build([], development: false));
        Assert.DoesNotContain("localhost", ContentSecurityPolicy.Build([], development: false));
        Assert.Contains("ws://localhost:*", ContentSecurityPolicy.Build([], development: true));
    }

    private static string Hash(string body) => $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(body)))}'";
}

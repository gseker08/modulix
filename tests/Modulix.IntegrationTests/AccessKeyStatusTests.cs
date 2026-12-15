using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Settings;

namespace Modulix.IntegrationTests;

/// <summary>Bağlayıcı durum ucu (ADR-0047 Ek A): ayar durumu, adres, sınır, tenant izolasyonu ve oturum şartı.</summary>
public sealed class AccessKeyStatusTests : IClassFixture<ModulixApiFactory>, IAsyncLifetime
{
    private const string Status = "/api/account/access-keys/status";
    private const string SettingKey = "core.ai-connector.enabled";

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public AccessKeyStatusTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.WithWebHostBuilder(builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await host.DisposeAsync();

    [Fact]
    public async Task Setting_off_reports_disabled()
    {
        using HttpClient client = await StartAsync(connectorEnabled: false);
        AccessKeyStatusDto status = (await client.GetFromJsonAsync<AccessKeyStatusDto>(Status))!;
        Assert.False(status.Enabled);
    }

    [Fact]
    public async Task Setting_on_reports_enabled_with_url_and_limit()
    {
        using HttpClient client = await StartAsync(connectorEnabled: true);
        HttpResponseMessage response = await client.GetAsync(Status);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        AccessKeyStatusDto status = (await response.Content.ReadFromJsonAsync<AccessKeyStatusDto>())!;
        Assert.True(status.Enabled);
        Assert.Equal(5, status.MaxActive);
        Assert.StartsWith("http", status.McpUrl, StringComparison.Ordinal);
        Assert.EndsWith("/api/mcp", status.McpUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_public_url_on_a_non_loopback_host_returns_an_empty_address()
    {
        // App:PublicUrl boş ve Host yerel değil: PublicUrl.Resolve atar, uç 500 yerine boş adres döner (arayüz uyarı gösterir).
        var tenant = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        await using WebApplicationFactory<Program> noUrl = factory.WithWebHostBuilder(builder => builder.UseSetting("App:PublicUrl", ""));
        using HttpClient client = noUrl.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://app.example.test"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);

        HttpResponseMessage response = await client.GetAsync(Status);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(string.Empty, (await response.Content.ReadFromJsonAsync<AccessKeyStatusDto>())!.McpUrl);
    }

    [Fact]
    public async Task Status_is_scoped_to_the_session_tenant()
    {
        using HttpClient on = await StartAsync(connectorEnabled: true);
        using HttpClient off = await StartAsync(connectorEnabled: false);
        Assert.True((await on.GetFromJsonAsync<AccessKeyStatusDto>(Status))!.Enabled);
        Assert.False((await off.GetFromJsonAsync<AccessKeyStatusDto>(Status))!.Enabled);
    }

    [Fact]
    public async Task Unauthenticated_request_is_unauthorized()
    {
        using HttpClient anonymous = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Status)).StatusCode);
    }

    private async Task<HttpClient> StartAsync(bool connectorEnabled)
    {
        var tenant = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        if (connectorEnabled)
        {
            SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == SettingKey);
            var put = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
                new Dictionary<string, SettingWriteDto> { [SettingKey] = new("true", setting.Version) }));
            Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        }

        return client;
    }
}

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Settings;
using Modulix.Shared.Templates;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0066 dilim d1b: e-posta imzaları. Kuruluş imzası (tek), kullanıcı imzaları (tek varsayılan, sınır), ayar kapalıyken 403, doğrulama ve
/// eşzamanlılık, tenant izolasyonu, yetki (başkasının imzası 404, izinsiz kuruluş imzası 403), önizlemede imza ve denetim kaydı (gövdesiz).
/// </summary>
public sealed class EmailSignatureTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/templates/signatures";
    private const string Marker = "IMZA-ISARETI-5521";

    private sealed record Setup(Guid TenantId, ModulixUser Admin, HttpClient Client);

    // ---------- mutlu yol ----------

    [Fact]
    public async Task Organization_signature_is_created_updated_read_and_deleted()
    {
        Setup setup = await SetUpAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.GetAsync($"{Api}/organization")).StatusCode);

        SignatureDto created = await ReadAsync<SignatureDto>(await setup.Client.PutAsJsonAsync($"{Api}/organization",
            new SaveSignatureRequest(null, "<p>Saygılarımla, {{gonderen.ad}}</p>")), HttpStatusCode.OK);
        Assert.Equal("Organization", created.Kind);
        Assert.Equal(1, created.Version);

        SignatureDto updated = await ReadAsync<SignatureDto>(await setup.Client.PutAsJsonAsync($"{Api}/organization",
            new SaveSignatureRequest("Resmi imza", "<p>Yeni</p>", Version: created.Version)), HttpStatusCode.OK);
        Assert.Equal("Resmi imza", updated.Name);
        Assert.Equal(created.Id, updated.Id);

        Assert.Equal(updated.Id, (await ReadAsync<SignatureDto>(await setup.Client.GetAsync($"{Api}/organization"), HttpStatusCode.OK)).Id);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{Api}/organization?version={updated.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.GetAsync($"{Api}/organization")).StatusCode);
    }

    [Fact]
    public async Task There_is_only_one_organization_signature_and_a_stale_version_conflicts()
    {
        Setup setup = await SetUpAsync();
        SignatureDto first = await ReadAsync<SignatureDto>(await setup.Client.PutAsJsonAsync($"{Api}/organization",
            new SaveSignatureRequest(null, "<p>a</p>")), HttpStatusCode.OK);
        // Sürümsüz ikinci yazma yeni imza açmaz; varsa sürüm eşleşmelidir.
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>b</p>", Version: 99))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>b</p>"))).StatusCode);

        using IServiceScope scope = TenantScope(setup.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.EmailSignatures.CountAsync(s => s.Kind == SignatureKind.Organization));
        Assert.Equal(first.Id, (await db.EmailSignatures.SingleAsync()).Id);
    }

    [Fact]
    public async Task User_signatures_have_a_single_default_and_the_first_one_becomes_default()
    {
        Setup setup = await SetUpAsync();
        SignatureDto a = await CreateMineAsync(setup.Client, "A");
        SignatureDto b = await CreateMineAsync(setup.Client, "B");
        Assert.True(a.IsDefault);
        Assert.False(b.IsDefault);

        SignatureDto madeDefault = await ReadAsync<SignatureDto>(await setup.Client.PutAsync($"{Api}/mine/{b.Id}/default", null), HttpStatusCode.OK);
        Assert.True(madeDefault.IsDefault);

        List<SignatureDto> mine = await ReadAsync<List<SignatureDto>>(await setup.Client.GetAsync($"{Api}/mine"), HttpStatusCode.OK);
        Assert.Equal(b.Id, Assert.Single(mine, s => s.IsDefault).Id);

        // Güncellemede IsDefault=true da eskisini kaldırır.
        SignatureDto aNow = mine.Single(s => s.Id == a.Id);
        await ReadAsync<SignatureDto>(await setup.Client.PutAsJsonAsync($"{Api}/mine/{a.Id}",
            new SaveSignatureRequest("A", "<p>a2</p>", true, aNow.Version)), HttpStatusCode.OK);
        mine = await ReadAsync<List<SignatureDto>>(await setup.Client.GetAsync($"{Api}/mine"), HttpStatusCode.OK);
        Assert.Equal(a.Id, Assert.Single(mine, s => s.IsDefault).Id);

        SignatureDto bNow = mine.Single(s => s.Id == b.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{Api}/mine/{b.Id}?version={bNow.Version}")).StatusCode);
    }

    // ---------- ayar ----------

    [Fact]
    public async Task User_signatures_cannot_be_written_while_the_setting_is_off_but_stay_stored()
    {
        Setup setup = await SetUpAsync();
        SignatureDto mine = await CreateMineAsync(setup.Client, "Benim");
        await SetSettingAsync(setup.Client, "false");

        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.PostAsJsonAsync($"{Api}/mine", new SaveSignatureRequest("Yeni", "<p>x</p>"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.PutAsJsonAsync($"{Api}/mine/{mine.Id}", new SaveSignatureRequest("Benim", "<p>y</p>", Version: mine.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.PutAsync($"{Api}/mine/{mine.Id}/default", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.DeleteAsync($"{Api}/mine/{mine.Id}?version={mine.Version}")).StatusCode);

        // Kayıt saklanır; kuruluş imzası ayardan etkilenmez.
        Assert.Single(await ReadAsync<List<SignatureDto>>(await setup.Client.GetAsync($"{Api}/mine"), HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.OK, (await setup.Client.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>k</p>"))).StatusCode);
    }

    // ---------- doğrulama ----------

    [Fact]
    public async Task Invalid_signatures_get_400_with_the_failing_field_and_the_limit_is_enforced()
    {
        Setup setup = await SetUpAsync();
        (SaveSignatureRequest Request, string Field)[] cases =
        [
            (new SaveSignatureRequest("", "<p>x</p>"), "name"),
            (new SaveSignatureRequest(new string('a', EmailSignature.NameMaxLength + 1), "<p>x</p>"), "name"),
            (new SaveSignatureRequest("Ad", ""), "bodyHtml"),
            (new SaveSignatureRequest("Ad", "<script>alert(1)</script>"), "bodyHtml"),
            (new SaveSignatureRequest("Ad", "<p>" + new string('a', EmailSignature.BodyMaxLength) + "</p>"), "bodyHtml"),
            (new SaveSignatureRequest("Ad", "<p>{{alan.ad}}</p>"), "bodyHtml"),
            (new SaveSignatureRequest("Ad", "<p>{{gonderen.imza}}</p>"), "bodyHtml"),
        ];
        foreach ((SaveSignatureRequest request, string field) in cases)
        {
            HttpResponseMessage response = await setup.Client.PostAsJsonAsync($"{Api}/mine", request);
            string text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
            Assert.Contains($"\"{field}\"", text);
        }

        for (int i = 0; i < EmailSignature.MaxPerUser; i++)
        {
            await CreateMineAsync(setup.Client, $"İmza {i}");
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsJsonAsync($"{Api}/mine", new SaveSignatureRequest("Fazla", "<p>x</p>"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.DeleteAsync($"{Api}/mine/{Guid.NewGuid()}")).StatusCode); // sürüm yok
    }

    [Fact]
    public async Task Signature_body_is_sanitized_when_saved()
    {
        Setup setup = await SetUpAsync();
        SignatureDto created = await ReadAsync<SignatureDto>(await setup.Client.PostAsJsonAsync($"{Api}/mine",
            new SaveSignatureRequest("Temiz", "<p>iyi</p><script>alert(1)</script><a href=\"javascript:alert(1)\">x</a>")), HttpStatusCode.Created);

        Assert.Contains("<p>iyi</p>", created.BodyHtml);
        Assert.DoesNotContain("script", created.BodyHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", created.BodyHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stale_version_on_update_and_delete_gets_409()
    {
        Setup setup = await SetUpAsync();
        SignatureDto created = await CreateMineAsync(setup.Client, "Sürüm");

        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PutAsJsonAsync($"{Api}/mine/{created.Id}",
            new SaveSignatureRequest("Sürüm", "<p>z</p>", Version: created.Version + 5))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.DeleteAsync($"{Api}/mine/{created.Id}?version={created.Version + 5}")).StatusCode);
    }

    // ---------- tenant izolasyonu ----------

    [Fact]
    public async Task Another_tenant_cannot_see_or_change_signatures()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        SignatureDto mine = await CreateMineAsync(a.Client, "A firması");
        await a.Client.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>A kuruluş</p>"));

        Assert.Empty(await ReadAsync<List<SignatureDto>>(await b.Client.GetAsync($"{Api}/mine"), HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.NoContent, (await b.Client.GetAsync($"{Api}/organization")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PutAsync($"{Api}/mine/{mine.Id}/default", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"{Api}/mine/{mine.Id}?version={mine.Version}")).StatusCode);

        using IServiceScope scope = TenantScope(b.TenantId);
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailSignatures.ToListAsync());
    }

    // ---------- yetki ----------

    [Fact]
    public async Task Someone_elses_signature_is_404_and_organization_writes_need_the_permission()
    {
        Setup setup = await SetUpAsync();
        SignatureDto adminSignature = await CreateMineAsync(setup.Client, "Yöneticinin");
        (_, HttpClient reader) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);

        // Başkasının imzası (yönetici de olsa sahibi değil): görünmez, değişmez, silinmez.
        Assert.Equal(HttpStatusCode.NotFound, (await reader.PutAsJsonAsync($"{Api}/mine/{adminSignature.Id}",
            new SaveSignatureRequest("Ele geçirildi", "<p>x</p>", Version: adminSignature.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.PutAsync($"{Api}/mine/{adminSignature.Id}/default", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.DeleteAsync($"{Api}/mine/{adminSignature.Id}?version={adminSignature.Version}")).StatusCode);
        Assert.Empty(await ReadAsync<List<SignatureDto>>(await reader.GetAsync($"{Api}/mine"), HttpStatusCode.OK));

        // Kuruluş imzası: okuma izniyle yazılamaz; yönetim izniyle yazılır.
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>x</p>"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Api}/organization?version=1")).StatusCode);
        (_, HttpClient manager) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates, CoreModule.Permissions.ManageSignatures]);
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>Kurum</p>"))).StatusCode);

        // Oturumsuz istek 401; izinsiz üye kuruluş imzasını okuyamaz.
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().GetAsync($"{Api}/mine")).StatusCode);
        (_, HttpClient nobody) = await AddMemberAsync(setup.TenantId, []);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Api}/organization")).StatusCode);
    }

    // ---------- önizlemede imza ----------

    [Fact]
    public async Task Preview_appends_the_user_default_signature_else_the_organization_one_and_ignores_user_signatures_when_off()
    {
        Setup setup = await SetUpAsync();
        await setup.Client.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>KURUM-IMZASI {{gonderen.ad}}</p>"));
        TemplateDto template = await ReadAsync<TemplateDto>(await setup.Client.PostAsJsonAsync("/api/templates", new SaveTemplateRequest(
            "İmzalı", null, null, "Organization", null, "Active", [new TemplateTextDto("tr", "Konu", "<p>Merhaba</p>")])), HttpStatusCode.Created);

        FilledTemplateDto organization = await PreviewAsync(setup.Client, template.Id);
        Assert.Contains("KURUM-IMZASI", organization.BodyHtml);
        Assert.DoesNotContain("{{", organization.BodyHtml);

        await CreateMineAsync(setup.Client, "Kişisel", "<p>KISISEL-IMZA</p>");
        FilledTemplateDto user = await PreviewAsync(setup.Client, template.Id);
        Assert.Contains("KISISEL-IMZA", user.BodyHtml);
        Assert.DoesNotContain("KURUM-IMZASI", user.BodyHtml);

        await SetSettingAsync(setup.Client, "false");
        FilledTemplateDto off = await PreviewAsync(setup.Client, template.Id);
        Assert.Contains("KURUM-IMZASI", off.BodyHtml);
        Assert.DoesNotContain("KISISEL-IMZA", off.BodyHtml);
    }

    [Fact]
    public async Task Signature_placeholder_in_the_template_places_the_signature_there()
    {
        Setup setup = await SetUpAsync();
        await setup.Client.PutAsJsonAsync($"{Api}/organization", new SaveSignatureRequest(null, "<p>KURUM-IMZASI</p>"));
        TemplateDto template = await ReadAsync<TemplateDto>(await setup.Client.PostAsJsonAsync("/api/templates", new SaveTemplateRequest(
            "Yerli imza", null, null, "Organization", null, "Active", [new TemplateTextDto("tr", "Konu", "<p>Ön</p>{{gonderen.imza}}<p>Son</p>")])), HttpStatusCode.Created);

        string body = (await PreviewAsync(setup.Client, template.Id)).BodyHtml;

        Assert.True(body.IndexOf("KURUM-IMZASI", StringComparison.Ordinal) < body.IndexOf("Son", StringComparison.Ordinal));
        Assert.Equal(1, body.Split("KURUM-IMZASI").Length - 1);
    }

    // ---------- denetim ----------

    [Fact]
    public async Task Signature_writes_are_audited_without_the_body()
    {
        Setup setup = await SetUpAsync();
        SignatureDto created = await ReadAsync<SignatureDto>(await setup.Client.PostAsJsonAsync($"{Api}/mine",
            new SaveSignatureRequest("Denetimli", $"<p>{Marker}</p>")), HttpStatusCode.Created);
        SignatureDto updated = await ReadAsync<SignatureDto>(await setup.Client.PutAsJsonAsync($"{Api}/mine/{created.Id}",
            new SaveSignatureRequest("Denetimli 2", $"<p>{Marker} 2</p>", Version: created.Version)), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{Api}/mine/{created.Id}?version={updated.Version}")).StatusCode);

        using IServiceScope scope = TenantScope(setup.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var audit = await db.AuditLog.Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.EmailSignature && a.RecordId == created.Id).ToListAsync();

        Assert.Equal(3, audit.Count);
        Assert.All(audit, a => Assert.DoesNotContain(Marker, a.Changes));
    }

    // ---------- yardımcılar ----------

    private static async Task<SignatureDto> CreateMineAsync(HttpClient client, string name, string body = "<p>İmza {{gonderen.ad}}</p>") =>
        await ReadAsync<SignatureDto>(await client.PostAsJsonAsync($"{Api}/mine", new SaveSignatureRequest(name, body)), HttpStatusCode.Created);

    private static async Task<FilledTemplateDto> PreviewAsync(HttpClient client, Guid templateId) =>
        await ReadAsync<FilledTemplateDto>(await client.PostAsJsonAsync($"/api/templates/{templateId}/preview", new FillTemplateRequest("tr")), HttpStatusCode.OK);

    private static async Task SetSettingAsync(HttpClient client, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == CoreModule.SettingKeys.UserSignaturesEnabled);
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [setting.Key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, admin, await LoginAsync(admin));
    }

    private async Task<(ModulixUser User, HttpClient Client)> AddMemberAsync(Guid tenantId, IReadOnlyCollection<string> permissions)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        if (permissions.Count > 0)
        {
            await factory.CreateRoleAsync(tenantId, permissions, user);
        }

        return (user, await LoginAsync(user));
    }

    private HttpClient NewClient() =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = NewClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private IServiceScope TenantScope(Guid tenantId)
    {
        IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Modulix.Api.Tenancy.HttpTenantContextAccessor>().Current =
            new Modulix.Core.Contracts.Tenancy.TenantContext(tenantId, Guid.Empty, Guid.Empty);
        return scope;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0075: okuma denetimi ("Görüntüledi") ve başarılı giriş kaydı anahtarı. Mutlu yol, doğrulama, tenant izolasyonu ve yetki.
/// MCP okuması <see cref="McpRecordToolsTests"/>, içe aktarmayı geri alma <see cref="ImportRunTests"/> içindedir.
/// </summary>
public class ReadAuditTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Company = "crm.company";
    private const string CompanyViews = "crm.audit.viewed";
    private const string SignIns = "core.audit.sign-ins";
    private const string CoreViews = "core.audit.viewed";
    private const string Parties = "/api/records/core.party";

    [Fact]
    public async Task Views_are_recorded_once_per_member_and_only_for_open_types()
    {
        var tenant = await CrmTenantAsync();
        using var manager = await MemberAsync(tenant, ManageSettings, ReadAudit, CompaniesRead, CompaniesWrite);
        CompanyDto company = await CreateCompanyAsync(manager);
        string generic = $"/api/records/{Company}/{company.Id}";

        // Varsayılan kapalı: okuma satır yazmaz.
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(generic)).StatusCode);
        Assert.Empty(await ViewsAsync(tenant.Id, company.Id));

        await SaveAsync(manager, CompanyViews, Company, 0);

        // Liste, lookup amaçlı liste ve kayıt geçmişi okuma sayılmaz.
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/crm/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/records/{Company}?search=Anka")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"{generic}/history")).StatusCode);
        Assert.Empty(await ViewsAsync(tenant.Id, company.Id));

        // Tipli uç yazar; 15 dakika içinde genel uç ikinci satır yazmaz.
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(generic)).StatusCode);
        var view = Assert.Single(await ViewsAsync(tenant.Id, company.Id));
        Assert.Equal((ExecutionSource.Api, "{}"), (view.Source, view.Changes));

        // Başka üyenin okuması ayrı satırdır.
        using var other = await MemberAsync(tenant, CompaniesRead);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(generic)).StatusCode);
        Assert.Equal(2, (await ViewsAsync(tenant.Id, company.Id)).Count);

        // Kayıt geçmişinde yoktur; denetim listesinde ve CSV'de vardır.
        var history = (await manager.GetFromJsonAsync<AuditPageResponse>($"{generic}/history"))!;
        Assert.Equal(AuditOperation.Created, Assert.Single(history.Items).Action);
        var page = (await manager.GetFromJsonAsync<AuditPageResponse>($"/api/audit?action={AuditOperation.Viewed}"))!;
        Assert.Equal(2, page.TotalCount);
        Assert.All(page.Items, i => Assert.Equal(company.Name, i.RecordTitle));
        Assert.Contains("Görüntüledi", await manager.GetStringAsync($"/api/audit/export?action={AuditOperation.Viewed}"));

        // Kayıt türünü göremeyen denetim okuru kaydın adını görmez.
        using var auditor = await MemberAsync(tenant, ReadAudit);
        var hidden = (await auditor.GetFromJsonAsync<AuditPageResponse>($"/api/audit?action={AuditOperation.Viewed}"))!;
        Assert.All(hidden.Items, i =>
        {
            Assert.True(i.ValuesHidden);
            Assert.Null(i.RecordTitle);
        });
    }

    [Fact]
    public async Task A_repeated_view_is_recorded_again_only_after_the_window_expires()
    {
        // Satırın OccurredAt değeri de sahte saatten gelir.
        var start = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero);
        var time = new MutableTimeProvider(start);
        using var timed = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(time);
        }));
        var tenant = await CrmTenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ManageSettings, CompaniesRead, CompaniesWrite], user);
        using var client = timed.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        CompanyDto company = await CreateCompanyAsync(client);
        await SaveAsync(client, CompanyViews, Company, 0);
        string url = $"/api/crm/companies/{company.Id}";

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Single(await ViewsAsync(tenant.Id, company.Id));

        time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Single(await ViewsAsync(tenant.Id, company.Id));

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(2, (await ViewsAsync(tenant.Id, company.Id)).Count);

        using var scope = factory.OpenScope(tenant.Id);
        Assert.Equal(
            [start, start + TimeSpan.FromMinutes(16)],
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().AuditLog.AsNoTracking()
                .Where(a => a.RecordId == company.Id && a.Action == AuditAction.Viewed)
                .OrderBy(a => a.OccurredAt)
                .Select(a => a.OccurredAt)
                .ToListAsync());
    }

    [Fact]
    public async Task Shared_records_are_audited_only_when_opened_and_only_for_that_tenant()
    {
        var a = await CrmTenantAsync();
        var b = await CrmTenantAsync();
        using var inA = await MemberAsync(a, ManageSettings, CompaniesRead, CompaniesWrite);
        using var inB = await MemberAsync(b, ManageSettings, CompaniesRead, CompaniesWrite);
        Guid partyA = await CreatePartyAsync(inA);
        Guid partyB = await CreatePartyAsync(inB);

        // Varsayılan kapalı.
        Assert.Equal(HttpStatusCode.OK, (await inA.GetAsync($"{Parties}/{partyA}")).StatusCode);
        Assert.Empty(await ViewsAsync(a.Id, partyA));

        await SaveAsync(inA, CoreViews, SharedEntities.Party, 0);
        Assert.Equal(HttpStatusCode.OK, (await inA.GetAsync($"{Parties}/{partyA}")).StatusCode);
        Assert.Single(await ViewsAsync(a.Id, partyA));

        // A'nın ayarı B'yi etkilemez.
        Assert.Equal(HttpStatusCode.OK, (await inB.GetAsync($"{Parties}/{partyB}")).StatusCode);
        Assert.Empty(await ViewsAsync(b.Id, partyB));
    }

    [Fact]
    public async Task Core_read_audit_setting_needs_permission_and_rejects_management_types()
    {
        var tenant = await CrmTenantAsync();
        using var manager = await MemberAsync(tenant, ManageSettings);
        using var member = await MemberAsync(tenant, CompaniesRead);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(manager, CoreViews, "core.role", 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(member, CoreViews, SharedEntities.Party, 0)).StatusCode);
        await SaveAsync(manager, CoreViews, SharedEntities.Party, 0);
        var visible = (await member.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings;
        Assert.DoesNotContain(visible, s => s.Key == CoreViews);
    }

    [Fact]
    public async Task A_retired_type_key_is_dropped_on_write_but_a_new_unknown_key_is_rejected()
    {
        const string Retired = "crm.retired-type";
        var tenant = await CrmTenantAsync();
        using var manager = await MemberAsync(tenant, ManageSettings, ReadAudit);
        await SaveAsync(manager, CompanyViews, Company, 0);

        // Katalogdan kalkmış türü kayıtlı değere doğrudan yazarak taklit eder.
        await SetStoredAsync(tenant.Id, $"{Company},{Retired}");
        var current = await SettingAsync(manager, CompanyViews);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutAsync(manager, CompanyViews, $"{Company},crm.never", current.Version)).StatusCode);
        await SaveAsync(manager, CompanyViews, $"{Retired},{Company}", current.Version);
        Assert.Equal(Company, (await SettingAsync(manager, CompanyViews)).Value);

        // Genel kayıt ucu da aynı kuralı izler.
        await SetStoredAsync(tenant.Id, $"{Company},{Retired}");
        var page = (await manager.GetFromJsonAsync<RecordPageResponse>("/api/records/core.tenant-setting?pageSize=100"))!;
        var row = Assert.Single(page.Items, i => i.Values["key"]!.GetValue<string>() == CompanyViews);
        var updated = await manager.PutAsJsonAsync($"/api/records/core.tenant-setting/{row.Id}",
            new RecordWriteRequest(new JsonObject { ["value"] = $"{Retired},{Company}" }, row.Version));
        Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        Assert.Equal(Company, (await SettingAsync(manager, CompanyViews)).Value);
    }

    [Fact]
    public async Task Differently_cased_type_keys_are_recorded_under_the_canonical_key()
    {
        var tenant = await CrmTenantAsync();
        using var manager = await MemberAsync(tenant, ManageSettings, CompaniesRead, CompaniesWrite);
        CompanyDto company = await CreateCompanyAsync(manager);
        await SaveAsync(manager, CompanyViews, Company, 0);

        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/records/crm.Company/{company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/records/CRM.COMPANY/{company.Id}")).StatusCode);

        using var scope = factory.OpenScope(tenant.Id);
        Assert.Equal(Company, Assert.Single(await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().AuditLog.AsNoTracking()
            .Where(a => a.RecordId == company.Id && a.Action == AuditAction.Viewed)
            .Select(a => a.EntityKey)
            .ToListAsync()));
    }

    [Fact]
    public async Task Audit_settings_are_hidden_from_members_without_permission()
    {
        var tenant = await CrmTenantAsync();
        using var manager = await MemberAsync(tenant, ManageSettings);
        using var auditor = await MemberAsync(tenant, ReadAudit);
        using var member = await MemberAsync(tenant, CompaniesRead);
        await SaveAsync(manager, CompanyViews, Company, 0);
        await SaveAsync(manager, SignIns, "false", 0);
        const string Records = "/api/records/core.tenant-setting";
        var hidden = new List<Guid>();

        foreach (var client in new[] { manager, auditor })
        {
            var page = (await client.GetFromJsonAsync<RecordPageResponse>($"{Records}?pageSize=100"))!;
            Assert.Equal(page.Items.Count, page.TotalCount);
            hidden = [.. page.Items
                .Where(i => i.Values["key"]!.GetValue<string>() is CompanyViews or SignIns)
                .Select(i => i.Id)];
            Assert.Equal(2, hidden.Count);
            foreach (var id in hidden)
            {
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Records}/{id}")).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Records}/{id}/history")).StatusCode);
            }
        }

        var filtered = (await member.GetFromJsonAsync<RecordPageResponse>($"{Records}?pageSize=100"))!;
        Assert.DoesNotContain(filtered.Items, i => hidden.Contains(i.Id));
        Assert.Equal(filtered.Items.Count, filtered.TotalCount);
        foreach (var id in hidden)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{Records}/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{Records}/{id}/history")).StatusCode);
        }

        foreach (var client in new[] { manager, auditor })
        {
            var keys = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Select(s => s.Key).ToList();
            Assert.Contains(CompanyViews, keys);
            Assert.Contains(SignIns, keys);
        }

        var visible = (await member.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings;
        Assert.NotEmpty(visible);
        Assert.DoesNotContain(visible, s => s.Key == SignIns || s.Key.EndsWith(".audit.viewed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_reads_are_not_recorded_and_hand_written_endpoints_are_covered()
    {
        var tenant = await CrmTenantAsync();
        var administrator = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, administrator);
        using var admin = await LoginAsync(administrator);
        CompanyDto company = await CreateCompanyAsync(admin);
        const string Forecast = "crm.forecast-submission";
        await SaveAsync(admin, CompanyViews, $"{Company},{Forecast}", 0);

        using var stranger = await MemberAsync(tenant, LeadsRead);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/crm/companies/{company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/records/{Company}/{company.Id}")).StatusCode);
        Guid missing = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/crm/companies/{missing}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/records/{Company}/{missing}")).StatusCode);
        Assert.Empty(await ViewsAsync(tenant.Id, company.Id));
        Assert.Empty(await ViewsAsync(tenant.Id, missing));

        var response = await admin.PostAsJsonAsync("/api/crm/sales/forecasts",
            new CreateForecastRequestDto("Month", DateOnly.FromDateTime(DateTime.UtcNow), "Tenant", null, null));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var forecast = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Guid id = response.Headers.Location is { } location
            ? Guid.Parse(location.OriginalString.Split('/')[^1])
            : Guid.Parse(forecast["id"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/crm/sales/forecasts/{id}")).StatusCode);
        Assert.Single(await ViewsAsync(tenant.Id, id));
    }

    [Fact]
    public async Task One_tenants_settings_and_views_do_not_reach_another()
    {
        var a = await CrmTenantAsync();
        var b = await CrmTenantAsync();
        var user = await factory.CreateUserAsync(a, b);
        await factory.CreateRoleAsync(a.Id, [ManageSettings, ReadAudit, CompaniesRead, CompaniesWrite], user);
        await factory.CreateRoleAsync(b.Id, [ManageSettings, ReadAudit, CompaniesRead, CompaniesWrite], user);
        using var client = await LoginAsync(user);
        await SelectAsync(client, a.Id);
        CompanyDto inA = await CreateCompanyAsync(client);
        await SaveAsync(client, CompanyViews, Company, 0);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/crm/companies/{inA.Id}")).StatusCode);

        await SelectAsync(client, b.Id);
        CompanyDto inB = await CreateCompanyAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/crm/companies/{inB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/crm/companies/{inA.Id}")).StatusCode);
        Assert.Empty(await ViewsAsync(b.Id, inB.Id));
        Assert.Empty(await ViewsAsync(b.Id, inA.Id));
        Assert.Equal(0, (await client.GetFromJsonAsync<AuditPageResponse>($"/api/audit?action={AuditOperation.Viewed}"))!.TotalCount);
        Assert.Single(await ViewsAsync(a.Id, inA.Id));
    }

    [Fact]
    public async Task Settings_card_needs_audit_read_and_saving_needs_settings_manage()
    {
        var tenant = await CrmTenantAsync();
        using var member = await MemberAsync(tenant, ManageSettings);
        using var auditor = await MemberAsync(tenant, ReadAudit);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/audit/settings")).StatusCode);

        var card = (await auditor.GetFromJsonAsync<AuditSettingsResponse>("/api/audit/settings"))!;
        Assert.Equal(24, card.HotMonths);
        Assert.Null(card.LastArchivePeriod);
        Assert.Equal(["core", "crm"], card.Modules.Select(m => m.Key));
        Assert.Equal(
            SharedEntities.All.Order(StringComparer.Ordinal),
            card.Modules[0].Types.Select(t => t.Key).Order(StringComparer.Ordinal));
        var crm = card.Modules[1];
        Assert.Contains(crm.Types, t => t.Key == Company && t.SensitiveFieldCount == 0);
        Assert.Contains(crm.Types, t => t.Key == "crm.opportunity" && t.SensitiveFieldCount > 0);

        var write = new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [CompanyViews] = new(Company, 0) });
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PutAsJsonAsync("/api/settings", write)).StatusCode);
    }

    [Fact]
    public async Task Invalid_values_are_rejected_on_both_write_paths()
    {
        var tenant = await CrmTenantAsync();
        using var manager = await MemberAsync(tenant, ManageSettings, ReadAudit);

        foreach (var (key, value) in new[] { (CompanyViews, "crm.yok"), (CompanyViews, "core.role"), (SignIns, "belki") })
        {
            var response = await PutAsync(manager, key, value, 0);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var generic = await manager.PostAsJsonAsync("/api/records/core.tenant-setting",
                new RecordWriteRequest(new JsonObject { ["key"] = key, ["value"] = value }, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, generic.StatusCode);
        }

        // Kapalı modülün ayarı yazılamaz.
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(manager, "hr.audit.viewed", "hr.employee", 0)).StatusCode);

        // Kayıt kalıcıdır, "Firma ayarı" satırı eski ve yeni değeri taşır; eski sürüm çakışır.
        await SaveAsync(manager, CompanyViews, Company, 0);
        await SaveAsync(manager, CompanyViews, string.Empty, 1);
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(manager, CompanyViews, Company, 1)).StatusCode);
        var audit = (await manager.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=core.tenant-setting"))!;
        Assert.Contains(audit.Items, i => i.Changes.Any(c => c.Field == "value" && c.Old == Company && string.IsNullOrEmpty(c.New)));
    }

    [Fact]
    public async Task Successful_sign_ins_can_be_turned_off_per_tenant_but_failures_and_support_are_always_recorded()
    {
        var quiet = await factory.CreateTenantAsync();
        var loud = await factory.CreateTenantAsync();
        using (var manager = await MemberAsync(quiet, ManageSettings))
        {
            await SaveAsync(manager, SignIns, "false", 0);
        }

        var user = await factory.CreateUserAsync(quiet, loud);
        using var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, "Yanlis.Sifre1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        await SelectAsync(client, quiet.Id);
        await SelectAsync(client, loud.Id);
        Assert.Equal([AuditAction.SignInFailed], await SignInEventsAsync(quiet.Id, user.Id));
        Assert.Equal([AuditAction.SignInFailed, AuditAction.SignedIn], await SignInEventsAsync(loud.Id, user.Id));

        // Destek erişimiyle giriş ayardan bağımsız yazılır.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == user.Id && m.TenantId == quiet.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
            db.SupportAccessGrants.Add(new SupportAccessGrant(
                quiet.Id, user.Id, await factory.GetMembershipIdAsync(user.Id, quiet.Id), "Giriş kaydı sınaması", DateTimeOffset.UtcNow, 30));
            await db.SaveChangesAsync();
        }

        await SelectAsync(client, quiet.Id);
        Assert.Equal([AuditAction.SignInFailed, AuditAction.SignedIn], await SignInEventsAsync(quiet.Id, user.Id));
    }

    [Fact]
    public void Every_modules_full_type_list_fits_in_the_setting()
    {
        var catalog = factory.Services.GetRequiredService<ModuleCatalog>();
        Assert.All(catalog.Modules, module =>
        {
            string all = string.Join(',', module.AuditedEntities.Select(e => e.EntityKey));
            Assert.True(all.Length <= ReadAuditRules.ValueMaxLength, $"{module.Key}: {all.Length}");
        });
    }

    private static async Task<Guid> CreatePartyAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(Parties, new RecordWriteRequest(
            new JsonObject { ["name"] = $"Anka {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
    }

    private static async Task<SettingDto> SettingAsync(HttpClient client, string key) =>
        Assert.Single((await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings, s => s.Key == key);

    private async Task SetStoredAsync(Guid tenantId, string value)
    {
        using var scope = factory.OpenScope(tenantId);
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().TenantSettings
            .Where(s => s.Key == CompanyViews)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, value)));
    }

    private async Task<Tenant> CrmTenantAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        return tenant;
    }

    private async Task<HttpClient> MemberAsync(Tenant tenant, params string[] permissions)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, user);
        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task SelectAsync(HttpClient client, Guid tenantId) =>
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(tenantId))).StatusCode);

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Anka {Guid.NewGuid():N}"[..20]));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string key, string value, long version) =>
        client.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [key] = new(value, version) }));

    private static async Task SaveAsync(HttpClient client, string key, string value, long version)
    {
        var response = await PutAsync(client, key, value, version);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task<List<(ExecutionSource Source, string Changes)>> ViewsAsync(Guid tenantId, Guid recordId)
    {
        using var scope = factory.OpenScope(tenantId);
        return (await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().AuditLog.AsNoTracking()
                .Where(a => a.RecordId == recordId && a.Action == AuditAction.Viewed)
                .Select(a => new { a.Source, a.Changes })
                .ToListAsync())
            .Select(a => (a.Source, a.Changes))
            .ToList();
    }

    private async Task<List<AuditAction>> SignInEventsAsync(Guid tenantId, Guid userId)
    {
        using var scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().AuditLog.AsNoTracking()
            .Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.Account && a.RecordId == userId)
            .OrderBy(a => a.OccurredAt).ThenBy(a => a.Id)
            .Select(a => a.Action)
            .ToListAsync();
    }
}

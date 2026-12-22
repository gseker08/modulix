using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Automation;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Customization;
using Modulix.Core.Files;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Core.Contracts.Authorization;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Settings;
using Modulix.Shared.Usage;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Firma kullanım ve plan uçları (/api/usage): mutlu yol, plansız firma, istisna limiti, modül durumları, tenant izolasyonu (platform
/// tabloları RLS dışıdır), yetki ve platform iç notlarının yanıtta olmaması.
/// </summary>
public sealed class TenantUsageTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/usage";
    private const string SubscriptionReason = "GIZLI-ABONELIK-GEREKCESI-7741";
    private const string OverrideReason = "GIZLI-ISTISNA-GEREKCESI-7742";
    private const string EntitlementNote = "GIZLI-MODUL-NOTU-7743";

    private sealed record Setup(Guid TenantId, ModulixUser Admin, HttpClient Client);

    [Fact]
    public async Task Summary_and_modules_match_the_prepared_data_without_internal_notes()
    {
        Setup s = await SetUpAsync();
        await CreateCompanyAsync(s.Client);
        await AssignPlanAsync(s.TenantId, seats: 5);
        await AddOverrideAsync(s.TenantId, 1);
        await SetNoteAsync(s.TenantId);
        await SeedUsageAsync(s);

        TenantUsageSummaryDto summary = await SummaryAsync(s.Client);
        Assert.StartsWith("Plan ", summary.Plan!.Name);
        Assert.NotNull(summary.Plan.ValidUntil);
        Assert.Equal(1, summary.ModuleCount);
        // İstisna plan değerinin (5) yerine geçer; tek yönetici 1 koltukta sınıra ulaşır.
        Assert.Equal((1L, (long?)1, UsageLevelDto.Reached), Metric(summary, "seats"));
        Assert.Equal((1500L, (long?)null, UsageLevelDto.Normal), Metric(summary, "storage"));
        // Geçen aydan gönderilen ve bekleyen iletiler sayılmaz.
        Assert.Equal(1L, Metric(summary, "emails").Value);
        Assert.Equal((1L, (long?)5), (Metric(summary, "mailboxes").Value, Metric(summary, "mailboxes").Limit));
        Assert.Equal((1L, (long?)10), (Metric(summary, "webhooks").Value, Metric(summary, "webhooks").Limit));
        Assert.Equal(1L, Metric(summary, "customFields").Value);
        Assert.Equal(1L, Metric(summary, "automationRules").Value);

        UsageModuleDto module = Assert.Single(await ModulesAsync(s.Client));
        Assert.Equal(("crm", UsageModuleStatusDto.Active, UsageModuleSourceDto.Additional), (module.Key, module.Status, module.Source));

        List<UsageRecordCountDto> records = await RecordsAsync(s.Client);
        Assert.Equal(1, Assert.Single(records, r => r.EntityKey == "crm.company").Count);

        foreach (string path in new[] { "summary", "modules", "records" })
        {
            string json = await s.Client.GetStringAsync($"{Api}/{path}");
            Assert.DoesNotContain(SubscriptionReason, json);
            Assert.DoesNotContain(OverrideReason, json);
            Assert.DoesNotContain(EntitlementNote, json);
        }
    }

    [Fact]
    public async Task Tenant_without_a_plan_gets_200_with_unlimited_seats()
    {
        Setup s = await SetUpAsync();

        TenantUsageSummaryDto summary = await SummaryAsync(s.Client);
        Assert.Null(summary.Plan);
        Assert.Equal((1L, (long?)null, UsageLevelDto.Normal), Metric(summary, "seats"));
    }

    [Fact]
    public async Task Module_phases_are_reported()
    {
        Setup s = await SetUpAsync();

        await factory.SetEntitlementEndAsync(s.TenantId, "crm", DateTimeOffset.UtcNow.AddDays(10).AddHours(-1));
        UsageModuleDto expiring = Assert.Single(await ModulesAsync(s.Client));
        Assert.Equal((UsageModuleStatusDto.Expiring, (int?)10), (expiring.Status, expiring.DaysLeft));

        await factory.SetEntitlementEndAsync(s.TenantId, "crm", DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Equal(UsageModuleStatusDto.Grace, Assert.Single(await ModulesAsync(s.Client)).Status);

        await factory.SetEntitlementEndAsync(s.TenantId, "crm", DateTimeOffset.UtcNow.AddDays(-60));
        Assert.Equal(UsageModuleStatusDto.ReadOnly, Assert.Single(await ModulesAsync(s.Client)).Status);
    }

    [Fact]
    public async Task Another_tenants_data_does_not_change_the_numbers()
    {
        Setup a = await SetUpAsync();
        TenantUsageSummaryDto before = await SummaryAsync(a.Client);
        List<UsageRecordCountDto> recordsBefore = await RecordsAsync(a.Client);

        Setup b = await SetUpAsync();
        await AddMemberAsync(b.TenantId, [CompaniesRead]);
        await CreateCompanyAsync(b.Client);
        await AssignPlanAsync(b.TenantId, seats: 2);
        await AddOverrideAsync(b.TenantId, 7);
        await SeedUsageAsync(b);

        TenantUsageSummaryDto after = await SummaryAsync(a.Client);
        Assert.Null(after.Plan);
        Assert.Equal(before.ModuleCount, after.ModuleCount);
        Assert.Equal(before.Metrics, after.Metrics);
        Assert.Equal(recordsBefore, await RecordsAsync(a.Client));
        Assert.Single(await ModulesAsync(a.Client));
    }

    [Fact]
    public async Task Permission_is_required_and_record_counts_follow_the_callers_access()
    {
        Setup s = await SetUpAsync();
        await CreateCompanyAsync(s.Client);
        HttpClient none = await AddMemberAsync(s.TenantId, [CompaniesRead]);
        HttpClient settingsOnly = await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ManageSettings]);
        HttpClient anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        foreach (string path in new[] { "summary", "modules", "records" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Api}/{path}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Api}/{path}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await settingsOnly.GetAsync($"{Api}/{path}")).StatusCode);
        }

        List<UsageRecordCountDto> records = await RecordsAsync(settingsOnly);
        Assert.NotEmpty(records);
        Assert.All(records, r => Assert.Null(r.Count));
    }

    [Fact]
    public async Task Record_counts_of_an_own_scoped_user_are_narrower()
    {
        Setup s = await SetUpAsync();
        await CreateCompanyAsync(s.Client);
        await CreateCompanyAsync(s.Client);
        HttpClient own = await AddMemberAsync(
            s.TenantId, [CoreModule.Permissions.ManageSettings, CompaniesRead, CompaniesWrite], RecordScope.Own);
        await CreateCompanyAsync(own);

        Assert.Equal(3, Assert.Single(await RecordsAsync(s.Client), r => r.EntityKey == "crm.company").Count);
        Assert.Equal(1, Assert.Single(await RecordsAsync(own), r => r.EntityKey == "crm.company").Count);
    }

    [Fact]
    public async Task Email_month_starts_in_the_tenants_time_zone()
    {
        Setup s = await SetUpAsync();
        // Varsayılan (İstanbul) ve UTC dışında bir dilim: her ikisine göre de "ay başından bir saniye önce" bu ayda sayılırdı.
        const string zoneId = "America/New_York";
        HttpResponseMessage saved = await s.Client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [CoreModule.SettingKeys.TimeZone] = new(zoneId, 0) }));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        DateTime local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime;
        DateTime first = new(local.Year, local.Month, 1);
        DateTimeOffset monthStart = new(first, zone.GetUtcOffset(first));
        long before = Metric(await SummaryAsync(s.Client), "emails").Value;

        await AddSentEmailAsync(s.TenantId, monthStart.AddSeconds(-1));
        Assert.Equal(before, Metric(await SummaryAsync(s.Client), "emails").Value);

        await AddSentEmailAsync(s.TenantId, monthStart);
        Assert.Equal(before + 1, Metric(await SummaryAsync(s.Client), "emails").Value);
    }

    // ---------- yardımcılar ----------

    private async Task AddSentEmailAsync(Guid tenantId, DateTimeOffset sentAt)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        QueuedEmail mail = new(new EmailMessage($"{Guid.NewGuid():N}@test.modulix", "Konu", "<p>Gövde</p>"), tenantId, sentAt);
        mail.MarkSent(sentAt);
        db.EmailMessages.Add(mail);
        await db.SaveChangesAsync();
    }

    private static (long Value, long? Limit, UsageLevelDto Level) Metric(TenantUsageSummaryDto summary, string key)
    {
        UsageMetricDto metric = Assert.Single(summary.Metrics, m => m.Key == key);
        return (metric.Value, metric.Limit, metric.Level);
    }

    private static async Task<TenantUsageSummaryDto> SummaryAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<TenantUsageSummaryDto>($"{Api}/summary"))!;

    private static async Task<List<UsageModuleDto>> ModulesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<UsageModuleDto>>($"{Api}/modules"))!;

    private static async Task<List<UsageRecordCountDto>> RecordsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<UsageRecordCountDto>>($"{Api}/records"))!;

    private static async Task CreateCompanyAsync(HttpClient client) =>
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Veri {Guid.NewGuid():N}"))).StatusCode);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, admin, await LoginAsync(admin));
    }

    private async Task<HttpClient> AddMemberAsync(
        Guid tenantId, IReadOnlyCollection<string> permissions, RecordScope recordScope = RecordScope.All)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenantId, permissions, recordScope, user);
        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private async Task AssignPlanAsync(Guid tenantId, int seats)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string key = $"u-{Guid.NewGuid():N}"[..20];
        Plan plan = new(key, $"Plan {key}", ["crm"], new Dictionary<string, int> { [LimitKeys.Seats] = seats });
        db.Plans.Add(plan);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        db.TenantSubscriptions.Add(new TenantSubscription(tenantId, plan.Id, now, now.AddDays(90), SubscriptionReason));
        await db.SaveChangesAsync();
    }

    private async Task AddOverrideAsync(Guid tenantId, int seats)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        db.LimitOverrides.Add(new LimitOverride(tenantId, LimitKeys.Seats, seats, now.AddDays(5), OverrideReason, now));
        await db.SaveChangesAsync();
    }

    private async Task SetNoteAsync(Guid tenantId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.ModuleEntitlements.Where(e => e.TenantId == tenantId && e.ModuleKey == "crm")
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.Note, EntitlementNote)));
    }

    // Her göstergeden birer kayıt; e-postada ayrıca geçen aydan gönderilmiş ve bekleyen iletiler.
    private async Task SeedUsageAsync(Setup s)
    {
        Guid membershipId = await factory.GetMembershipIdAsync(s.Admin.Id, s.TenantId);
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        db.StoredFiles.Add(new StoredFile("crm.company", Guid.NewGuid(), "a.txt", "text/plain", 1500, new string('A', 64), s.Admin.Id));
        db.InboundMailboxes.Add(new InboundMailbox
        {
            Id = Guid.CreateVersion7(), TenantId = s.TenantId, Name = "Destek", Address = $"{Guid.NewGuid():N}@test.modulix", ImapHost = "imap.example.com",
            ImapPort = 993, UserName = "destek", PasswordProtected = "x", TargetKey = "support.ticket", ResponsibleMembershipId = membershipId,
            Security = InboundMailboxSecurity.Ssl, State = InboundMailboxState.Draft,
        });
        db.WebhookEndpoints.Add(WebhookEndpoint.Create("Kanca", "https://example.com/kanca", ["crm.company.created"], false, "x", s.Admin.Id, now));
        db.CustomFields.Add(new CustomField("crm.company", "alan1", "Alan", CustomFieldType.Text, 1));
        CustomField archived = new("crm.company", "alan2", "Eski alan", CustomFieldType.Text, 2);
        archived.Archive();
        db.CustomFields.Add(archived);
        db.AutomationRules.Add(AutomationRule.Create("Kural", "crm", "crm.company", s.Admin.Id, now));

        foreach (DateTimeOffset? sentAt in new DateTimeOffset?[] { now, now.AddDays(-45), null })
        {
            QueuedEmail mail = new(new EmailMessage($"{Guid.NewGuid():N}@test.modulix", "Konu", "<p>Gövde</p>"), s.TenantId, sentAt ?? now);
            if (sentAt is { } at)
            {
                mail.MarkSent(at);
            }

            db.EmailMessages.Add(mail);
        }

        await db.SaveChangesAsync();
    }
}

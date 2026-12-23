using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Jobs;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sistem işleri "Bekleyen işler" (GET /api/system-jobs/pending): mutlu yol (zamanlı toplu silme, e-posta kuyruğu), tenant izolasyonu, kapalı modülün
/// satırlarının düşmesi, yetki (okuma ya da yönetim) ve hatalı sağlayıcının uç noktayı bozmaması. Yanıtta kayıt verisi bulunmaz.
/// </summary>
public sealed class SystemJobsPendingTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Pending = "/api/system-jobs/pending";
    private const string BulkJobs = "/api/crm/bulk-deletes";
    private const string AllActivities = "createdBefore=2099-01-01T00:00:00Z;";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string[] AdminPermissions =
    [
        ManageJobs, BulkDeletesRun, BulkDeletesRead, ActivitiesRead, ActivitiesWrite,
    ];

    // ---- Mutlu yol ----

    [Fact]
    public async Task Scheduled_bulk_delete_and_queued_email_are_listed_without_record_data()
    {
        (Tenant tenant, HttpClient client) = await NewEnvAsync();
        await ActivityAsync(client, "Gizli konu");
        await CreateScheduledAsync(client, "Gizli iş adı");
        await QueueEmailAsync(tenant.Id);

        string raw = await (await client.GetAsync(Pending)).Content.ReadAsStringAsync();
        IReadOnlyList<PendingWorkDto> items = JsonSerializer.Deserialize<List<PendingWorkDto>>(raw, Json)!;

        PendingWorkDto bulk = Assert.Single(items, i => i.Key == "crm.bulk-delete.scheduled");
        Assert.Equal(1, bulk.Count);
        Assert.Equal(PendingWorkStates.Scheduled, bulk.State);
        Assert.Equal("sysjobs.pending.crm.bulk-delete.scheduled", bulk.LabelKey);
        Assert.StartsWith("/", bulk.LinkPath);
        Assert.NotNull(bulk.OldestAt);

        PendingWorkDto mail = Assert.Single(items, i => i.Key == "core.email-queue");
        Assert.Equal(1, mail.Count);
        Assert.Equal(PendingWorkStates.Queued, mail.State);

        Assert.DoesNotContain("Gizli", raw);
        Assert.DoesNotContain("@", raw);
    }

    [Fact]
    public async Task A_due_scheduled_job_is_reported_as_overdue()
    {
        (Tenant tenant, HttpClient client) = await NewEnvAsync();
        await ActivityAsync(client, "A1");
        BulkDeleteJobDto job = await CreateScheduledAsync(client, "Gecikmiş");
        Assert.Equal(1, await factory.ScalarAsync<int>(tenant.Id,
            "UPDATE [crm].[BulkDeleteJobs] SET [NextRunAt] = @t WHERE [Id] = @j; SELECT @@ROWCOUNT", ("@t", DateTimeOffset.UtcNow.AddMinutes(-5)), ("@j", job.Id)));

        IReadOnlyList<PendingWorkDto> items = await GetAsync(client);

        Assert.Equal(PendingWorkStates.Overdue, Assert.Single(items, i => i.Key == "crm.bulk-delete.overdue").State);
        Assert.DoesNotContain(items, i => i.Key == "crm.bulk-delete.scheduled");
    }

    [Fact]
    public async Task Nothing_pending_returns_an_empty_list()
    {
        (_, HttpClient client) = await NewEnvAsync();

        Assert.Empty(await GetAsync(client));
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task Tenant_never_sees_another_tenants_pending_work()
    {
        (Tenant a, HttpClient clientA) = await NewEnvAsync();
        (_, HttpClient clientB) = await NewEnvAsync();
        await ActivityAsync(clientA, "A1");
        await CreateScheduledAsync(clientA, "A işi");
        await QueueEmailAsync(a.Id);

        Assert.NotEmpty(await GetAsync(clientA));
        Assert.Empty(await GetAsync(clientB));
    }

    // ---- Modül kapalı ----

    [Fact]
    public async Task Closed_module_rows_are_absent_but_core_rows_remain()
    {
        (Tenant tenant, HttpClient client) = await NewEnvAsync();
        await ActivityAsync(client, "A1");
        await CreateScheduledAsync(client, "Kapanacak");
        await QueueEmailAsync(tenant.Id);
        Assert.Contains(await GetAsync(client), i => i.Key.StartsWith("crm.", StringComparison.Ordinal));

        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: false);

        IReadOnlyList<PendingWorkDto> items = await GetAsync(client);
        Assert.DoesNotContain(items, i => i.Key.StartsWith("crm.", StringComparison.Ordinal));
        Assert.Contains(items, i => i.Key == "core.email-queue");
    }

    // ---- Yetki ----

    [Fact]
    public async Task Without_jobs_permission_the_endpoint_returns_403_and_read_or_manage_returns_200()
    {
        (Tenant tenant, _) = await NewEnvAsync();
        using HttpClient none = await LoginAsync(factory, tenant, ["core.settings.manage"]);
        using HttpClient reader = await LoginAsync(factory, tenant, [ReadJobs]);
        using HttpClient manager = await LoginAsync(factory, tenant, [ManageJobs]);

        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(Pending)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(Pending)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(Pending)).StatusCode);
        // Bekleyen işler salt okunurdur: yazma yolu yoktur.
        HttpStatusCode write = (await manager.PostAsync(Pending, null)).StatusCode;
        Assert.True(write is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"Beklenmeyen durum: {write}");
    }

    // ---- Hatalı sağlayıcı ----

    [Fact]
    public async Task A_throwing_provider_does_not_break_the_endpoint()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped<IPendingWorkProvider, ThrowingProvider>()));
        using HttpClient client = await LoginAsync(host, tenant, [ManageJobs]);
        await QueueEmailAsync(tenant.Id);

        IReadOnlyList<PendingWorkDto> items = await GetAsync(client);

        Assert.Contains(items, i => i.Key == "core.email-queue");
    }

    private sealed class ThrowingProvider : IPendingWorkProvider
    {
        public string ModuleKey => "core";

        public Task<IReadOnlyList<PendingWorkItem>> ListAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Sağlayıcı bozuk (test).");
    }

    // ---- Yardımcılar ----

    private async Task<(Tenant Tenant, HttpClient Client)> NewEnvAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        return (tenant, await LoginAsync(factory, tenant, AdminPermissions));
    }

    private async Task QueueEmailAsync(Guid tenantId)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.EmailMessages.Add(new QueuedEmail(new EmailMessage("alici@example.com", "Konu", "<p>x</p>"), tenantId, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
    }

    private async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> host, Tenant tenant, string[] permissions)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, user);
        HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task<IReadOnlyList<PendingWorkDto>> GetAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.GetAsync(Pending);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<PendingWorkDto>>(Json))!;
    }

    private static async Task ActivityAsync(HttpClient client, string subject)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(subject));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<BulkDeleteJobDto> CreateScheduledAsync(HttpClient client, string name)
    {
        HttpResponseMessage previewResponse = await client.PostAsJsonAsync($"{BulkJobs}/preview", new BulkDeletePreviewRequest("activity", AllActivities, null));
        Assert.True(previewResponse.StatusCode == HttpStatusCode.OK, $"{previewResponse.StatusCode}: {await previewResponse.Content.ReadAsStringAsync()}");
        BulkDeletePreviewDto preview = (await previewResponse.Content.ReadFromJsonAsync<BulkDeletePreviewDto>())!;
        var request = new CreateBulkDeleteRequest(
            name, preview.EntityType, preview.Criteria, preview.AgeMonths, 10, 10, preview.CriteriaHash, true, "Scheduled", "None", DateTimeOffset.UtcNow.AddMinutes(10));
        HttpResponseMessage response = await client.PostAsJsonAsync(BulkJobs, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<BulkDeleteJobDto>())!;
    }
}

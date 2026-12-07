using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Tenancy;
using Modulix.Core.Authorization;
using Modulix.Core.Platform;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Müşteri takip e-postası: durum değişince (yola çıktı, teslim, kısmi, teslim edilemedi) adrese tam bir e-posta, tekrar yok, yenileme/iptal,
/// adres doğrulama ve değiştirme, kapalı ayar, tenant izolasyonu, yetki ve denetim kaydında adres sızıntısı yok.
/// Bağlantı genel adresle kurulduğu için sunucu <c>App:PublicUrl</c> ayarlı ayrı bir host olarak açılır.
/// </summary>
public sealed class ShipmentTrackingNotifyTests : IClassFixture<ModulixApiFactory>, IDisposable
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Shipments = "/api/records/logistics.shipment";
    private const string Parties = "/api/records/core.party";

    private static readonly Regex TrackingUrl = new(@"takip/(?<slug>[^#\s""]+)#(?<token>[A-Za-z0-9_-]+)", RegexOptions.Compiled);

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public ShipmentTrackingNotifyTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.WithWebHostBuilder(builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    public void Dispose() => host.Dispose();

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string NewAddress() => $"musteri-{Guid.NewGuid():N}@example.com";

    [Fact]
    public async Task Departure_sends_exactly_one_email_with_a_distinct_working_token()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        string address = NewAddress();
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);
        var issued = await IssueOkAsync(admin, loading.Id, address);

        await ActAsync(admin, "shipments", loading, "depart");
        await DrainAsync(s.TenantId);

        var mails = await MailsAsync(address);
        var mail = Assert.Single(mails);
        Assert.Contains("inTransit", mail.Reference!);
        Match match = TrackingUrl.Match(mail.TextBody!);
        Assert.True(match.Success, mail.TextBody);
        Assert.Equal(s.Tenant.Slug, match.Groups["slug"].Value);
        string emailToken = match.Groups["token"].Value;
        Assert.NotEqual(issued.Token, emailToken);

        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, emailToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, issued.Token)).StatusCode);

        foreach (string body in new[] { mail.TextBody!, mail.HtmlBody, mail.Subject })
        {
            Assert.DoesNotContain(loading.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(loading.Id.ToString("N"), body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("24 palet", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("plaka", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("navlun", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Delivery_sends_a_second_email_for_the_delivered_status()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        string address = NewAddress();
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);
        await IssueOkAsync(admin, loading.Id, address);
        var inTransit = await ActAsync(admin, "shipments", loading, "depart");
        await DrainAsync(s.TenantId);
        Assert.Single(await MailsAsync(address));

        await DeliverAsync(admin, inTransit, "delivered");
        await DrainAsync(s.TenantId);

        var mails = await MailsAsync(address);
        Assert.Equal(2, mails.Count);
        Assert.Single(mails, m => m.Reference!.EndsWith(":delivered", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("failed")]
    public async Task Partial_and_failed_delivery_each_send_one_email(string outcome)
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        string address = NewAddress();
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);
        await IssueOkAsync(admin, loading.Id, address);
        var inTransit = await ActAsync(admin, "shipments", loading, "depart");

        await DeliverAsync(admin, inTransit, outcome);
        await DrainAsync(s.TenantId);

        var mails = await MailsAsync(address);
        Assert.Single(mails, m => m.Reference!.EndsWith($":{outcome}", StringComparison.Ordinal));
        Assert.All(mails, m => Assert.True(TrackingUrl.IsMatch(m.TextBody!), m.TextBody));
    }

    [Fact]
    public async Task Same_status_is_not_emailed_again_when_another_field_changes_or_events_are_redrained()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        string address = NewAddress();
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);
        await IssueOkAsync(admin, loading.Id, address);
        var inTransit = await ActAsync(admin, "shipments", loading, "depart");
        await DrainAsync(s.TenantId);
        Assert.Single(await MailsAsync(address));

        // Yüklemesi başlamış sevkiyatın alanı değişmez; bu yüzden aynı durum olayı teslim satırları sıfırlanarak yeniden işletilir.
        await ReplayDeliveriesAsync(s.TenantId);
        await DrainAsync(s.TenantId);
        await DrainAsync(s.TenantId);

        Assert.Single(await MailsAsync(address));
    }

    [Fact]
    public async Task Renewing_revokes_the_emailed_token_and_does_not_resend_the_same_status()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var anonymous = host.CreateClient();
        string address = NewAddress();
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);
        await IssueOkAsync(admin, loading.Id, address);
        var inTransit = await ActAsync(admin, "shipments", loading, "depart");
        await DrainAsync(s.TenantId);
        string oldToken = TrackingUrl.Match((await MailsAsync(address)).Single().TextBody!).Groups["token"].Value;
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, oldToken)).StatusCode);

        await IssueOkAsync(admin, inTransit.Id, address);
        Assert.Equal(HttpStatusCode.NotFound, (await ViewAsync(anonymous, s.Tenant.Slug, oldToken)).StatusCode);
        await ReplayDeliveriesAsync(s.TenantId);
        await DrainAsync(s.TenantId);
        Assert.Single(await MailsAsync(address));

        // Yenilenen bağlantı adresi korur: sonraki durum için e-posta yine gider.
        var current = await admin.GetFromJsonAsync<RecordResponse>($"{Shipments}/{inTransit.Id}");
        await DeliverAsync(admin, current!, "delivered");
        await DrainAsync(s.TenantId);
        Assert.Equal(2, (await MailsAsync(address)).Count);
    }

    [Fact]
    public async Task Revoked_link_sends_no_email_when_the_status_changes()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        string address = NewAddress();
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);
        await IssueOkAsync(admin, loading.Id, address);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(LinkUrl(loading.Id))).StatusCode);

        await ActAsync(admin, "shipments", loading, "depart");
        await DrainAsync(s.TenantId);

        Assert.Empty(await MailsAsync(address));
    }

    [Fact]
    public async Task Invalid_and_too_long_addresses_are_rejected_with_422_and_valid_change_redirects_the_email()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        string tooLong = new string('a', 250) + "@example.com";
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);

        foreach (string bad in new[] { "gecersiz-adres", tooLong })
        {
            var post = await admin.PostAsJsonAsync(LinkUrl(loading.Id), new TrackingLinkIssueRequest(bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, post.StatusCode);
        }

        Assert.False((await admin.GetFromJsonAsync<TrackingLinkStatusDto>(LinkUrl(loading.Id)))!.Active);

        // Etkin bağlantı yokken adres değiştirme 409.
        var noLink = await admin.PutAsJsonAsync(NotifyUrl(loading.Id), new TrackingNotifyRequest(NewAddress()));
        Assert.Equal(HttpStatusCode.Conflict, noLink.StatusCode);

        string first = NewAddress();
        string second = NewAddress();
        await IssueOkAsync(admin, loading.Id, first);
        foreach (string bad in new[] { "gecersiz-adres", tooLong })
        {
            var put = await admin.PutAsJsonAsync(NotifyUrl(loading.Id), new TrackingNotifyRequest(bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, put.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(NotifyUrl(loading.Id), new TrackingNotifyRequest(second))).StatusCode);
        var inTransit = await ActAsync(admin, "shipments", loading, "depart");
        await DrainAsync(s.TenantId);
        Assert.Empty(await MailsAsync(first));
        Assert.Single(await MailsAsync(second));

        // Adres kaldırılınca sonraki durum için e-posta gitmez.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(NotifyUrl(loading.Id), new TrackingNotifyRequest(null))).StatusCode);
        Assert.False((await admin.GetFromJsonAsync<TrackingLinkStatusDto>(LinkUrl(loading.Id)))!.NotifyEnabled);
        await DeliverAsync(admin, inTransit, "delivered");
        await DrainAsync(s.TenantId);
        Assert.Single(await MailsAsync(second));
        Assert.Empty(await MailsAsync(first));
    }

    [Fact]
    public async Task Disabled_setting_or_link_without_address_sends_no_email()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        string address = NewAddress();
        var withAddress = await LoadingShipmentAsync(admin, s.CustomerId);
        await IssueOkAsync(admin, withAddress.Id, address);
        var withoutAddress = await LoadingShipmentAsync(admin, s.CustomerId);
        var plain = await admin.PostAsync(LinkUrl(withoutAddress.Id), null);
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);

        await ActAsync(admin, "shipments", withoutAddress, "depart");
        await DrainAsync(s.TenantId);
        Assert.Equal(0, await CountEmailsAsync(s.TenantId));

        await SetSettingAsync(admin, "logistics.tracking.enabled", "false");
        await ActAsync(admin, "shipments", withAddress, "depart");
        await DrainAsync(s.TenantId);

        Assert.Empty(await MailsAsync(address));
    }

    [Fact]
    public async Task Email_goes_only_to_the_own_tenants_address_and_other_tenant_cannot_change_it()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        string addressA = NewAddress();
        string addressB = NewAddress();
        var shipmentA = await LoadingShipmentAsync(adminA, a.CustomerId);
        var shipmentB = await LoadingShipmentAsync(adminB, b.CustomerId);
        await IssueOkAsync(adminA, shipmentA.Id, addressA);
        await IssueOkAsync(adminB, shipmentB.Id, addressB);

        await ActAsync(adminB, "shipments", shipmentB, "depart");
        await DrainAsync(b.TenantId);

        Assert.Single(await MailsAsync(addressB));
        Assert.Empty(await MailsAsync(addressA));
        Assert.Equal(0, await CountEmailsAsync(a.TenantId));
        var statusA = await adminA.GetFromJsonAsync<TrackingLinkStatusDto>(LinkUrl(shipmentA.Id));
        Assert.True(statusA!.Active);
        Assert.Equal(addressA, statusA.NotifyEmail);

        var put = await adminB.PutAsJsonAsync(NotifyUrl(shipmentA.Id), new TrackingNotifyRequest(NewAddress()));
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(addressA, (await adminA.GetFromJsonAsync<TrackingLinkStatusDto>(LinkUrl(shipmentA.Id)))!.NotifyEmail);
    }

    [Fact]
    public async Task Reader_cannot_change_the_address_or_see_it_and_audit_never_holds_it()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        string address = NewAddress();
        string changed = NewAddress();
        var loading = await LoadingShipmentAsync(admin, s.CustomerId);
        await IssueOkAsync(admin, loading.Id, address);

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(NotifyUrl(loading.Id), new TrackingNotifyRequest(changed))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(LinkUrl(loading.Id), new TrackingLinkIssueRequest(changed))).StatusCode);

        var readerView = await reader.GetFromJsonAsync<TrackingLinkStatusDto>(LinkUrl(loading.Id));
        Assert.True(readerView!.NotifyEnabled);
        Assert.Null(readerView.NotifyEmail);
        var adminView = await admin.GetFromJsonAsync<TrackingLinkStatusDto>(LinkUrl(loading.Id));
        Assert.Equal(address, adminView!.NotifyEmail);

        // Adres değişir ve e-posta gider; hiçbir denetim kaydı adresi taşımaz.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(NotifyUrl(loading.Id), new TrackingNotifyRequest(changed))).StatusCode);
        await ActAsync(admin, "shipments", loading, "depart");
        await DrainAsync(s.TenantId);
        Assert.Single(await MailsAsync(changed));

        var response = await admin.GetAsync("/api/audit?entityKey=logistics.tracking-link");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Contains("logistics.tracking-link", body);
        foreach (string secret in new[] { address, changed })
        {
            Assert.DoesNotContain(secret, body, StringComparison.OrdinalIgnoreCase);
        }

        using var scope = OpenScope(s.TenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Guid tenantId = s.TenantId;
        int leaks = await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND ([Changes] LIKE {"%" + address + "%"} OR [Changes] LIKE {"%" + changed + "%"} OR [Changes] LIKE {"%@example.com%"})").SingleAsync();
        Assert.Equal(0, leaks);
    }

    // --- yardımcılar ---

    private sealed record Setup(Tenant Tenant, Guid CustomerId, ModulixUser Admin, ModulixUser Reader)
    {
        public Guid TenantId => Tenant.Id;
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [ShipmentsRead], Scope.All, reader);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant, customer.Id, admin, reader);
    }

    private IServiceScope OpenScope(Guid tenantId)
    {
        var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(tenantId, Guid.NewGuid(), Guid.NewGuid());
        return scope;
    }

    // Paylaşımlı veritabanında başka testlerin teslim kuyruğu birikebilir; dağıtıcı turları iş bitene kadar sürer.
    private async Task DrainAsync(Guid tenantId)
    {
        for (int i = 0; i < 30; i++)
        {
            using IServiceScope scope = OpenScope(tenantId);
            var round = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
            if (round.Dispatched == 0 && round.Delivered == 0)
            {
                return;
            }
        }
    }

    // Abonenin teslim satırlarını bekliyor durumuna döndürür (aynı olayın yeniden işlenmesi).
    private async Task ReplayDeliveriesAsync(Guid tenantId)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        DateTimeOffset now = DateTimeOffset.UtcNow.AddMinutes(-1);
        int rows = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [platform].[EventDeliveries] SET [Status] = 1, [CompletedAt] = NULL, [NextAttemptAt] = {now} WHERE [TenantId] = {tenantId} AND [Subscription] LIKE {"%tracking-notify%"}");
        Assert.True(rows >= 1);
    }

    private async Task<List<QueuedEmail>> MailsAsync(string address)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
            .Where(e => e.ToAddress == address).ToListAsync();
    }

    private async Task<int> CountEmailsAsync(Guid tenantId)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
            .CountAsync(e => e.TenantId == tenantId && e.Reference != null && e.Reference.StartsWith("logistics.tracking:"));
    }

    private static string LinkUrl(Guid shipmentId) => $"/api/logistics/shipments/{shipmentId}/tracking-link";

    private static string NotifyUrl(Guid shipmentId) => $"/api/logistics/shipments/{shipmentId}/tracking-link/notify";

    private static Task<HttpResponseMessage> ViewAsync(HttpClient client, string slug, string? token) =>
        client.PostAsJsonAsync($"/api/public/logistics-tracking/{slug}/view", new TrackingViewRequest(token));

    private static async Task<TrackingLinkIssuedDto> IssueOkAsync(HttpClient admin, Guid shipmentId, string? email)
    {
        var response = await admin.PostAsJsonAsync(LinkUrl(shipmentId), new TrackingLinkIssueRequest(email));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<TrackingLinkIssuedDto>())!;
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    // Onaylı sevkiyat sefere atanır ve yüklemeye alınır; "depart" testin kendisinde yapılır.
    private static async Task<RecordResponse> LoadingShipmentAsync(HttpClient manager, Guid customerId)
    {
        var request = await PostAsync(manager, Requests, new JsonObject
        {
            ["customerPartyId"] = customerId.ToString(),
            ["pickupCity"] = "Ankara",
            ["deliveryCity"] = "İzmir",
            ["pickupDate"] = Iso(Today.AddDays(1)),
            ["cargoDescription"] = "24 palet gıda",
            ["weightKg"] = 12_000,
        });
        var approved = await ActAsync(manager, "requests", request, "approve");
        var shipment = await manager.GetFromJsonAsync<RecordResponse>($"{Shipments}/{approved.Values["shipmentId"]!.GetValue<string>()}");
        var trip = await PostAsync(manager, "/api/records/logistics.trip", new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        var assigned = await manager.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(shipment!.Id));
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        shipment = (await assigned.Content.ReadFromJsonAsync<RecordResponse>())!;
        return await ActAsync(manager, "shipments", shipment, "startLoading");
    }

    private static async Task DeliverAsync(HttpClient client, RecordResponse shipment, string outcome)
    {
        var request = outcome switch
        {
            "failed" => new RecordDeliveryRequest(shipment.Version, outcome, null, false, false, "Alıcı bulunamadı", null),
            "partial" => new RecordDeliveryRequest(shipment.Version, outcome, "Ali Yılmaz", false, true, null, "Bir palet eksik"),
            _ => new RecordDeliveryRequest(shipment.Version, outcome, "Ali Yılmaz", false, false, null, null),
        };
        var response = await client.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/delivery", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<RecordResponse> ActAsync(HttpClient client, string kind, RecordResponse record, string action)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/{kind}/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}

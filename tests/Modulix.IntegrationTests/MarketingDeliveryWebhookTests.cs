using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modulix.Core.Hosting;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Marketing;
using Modulix.Shared.Auth;
using Modulix.Shared.Communication;
using static Modulix.Core.Modules.CoreModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0060 dilim b: sağlayıcı teslim olayı webhook'u. Dört test türü: mutlu yol (kalıcı geri dönüş engele döner, tekrar güvenli), hata/doğrulama (imza, gövde, tür, bilinmeyen sağlayıcı),
/// tenant izolasyonu (olay yalnızca referanstaki tenant'a yazılır), yetki (oturumsuz uç: yalnızca geçerli imzayla; engel oturumlu kullanıcının izniyle okunur).
/// </summary>
public class MarketingDeliveryWebhookTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;

    [Fact]
    public async Task A_hard_bounce_becomes_a_suppression_for_that_tenant_and_a_repeat_is_safe()
    {
        var (client, tenantId) = await ManagerAsync();
        var address = $"geri-{Guid.NewGuid():N}@a.test";

        var first = await WebhookAsync(Payload(tenantId, "hard-bounce", address));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Payload(tenantId, "hard-bounce", address))).StatusCode);

        var page = (await client.GetFromJsonAsync<SuppressionPageDto>($"/api/communication/suppressions?address={Uri.EscapeDataString(address)}"))!;
        var suppression = Assert.Single(page.Items);
        Assert.Equal(("Email", "HardBounce", "provider"), (suppression.Channel, suppression.Reason, suppression.Source));
        Assert.True(suppression.IsActive);

        var complaint = await WebhookAsync(Payload(tenantId, "complaint", address));
        Assert.Equal(HttpStatusCode.OK, complaint.StatusCode);
        Assert.Equal(2, (await client.GetFromJsonAsync<SuppressionPageDto>($"/api/communication/suppressions?address={Uri.EscapeDataString(address)}"))!.Items.Count);
    }

    [Fact]
    public async Task Invalid_signature_body_type_channel_and_unknown_provider_are_rejected_without_writing()
    {
        var (client, tenantId) = await ManagerAsync();
        var address = $"red-{Guid.NewGuid():N}@a.test";
        var ok = Payload(tenantId, "hard-bounce", address);

        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync(ok, secret: "yanlis-anahtar")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync(ok, sign: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync(ok, timestamp: DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync(ok, tamper: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WebhookAsync(ok, provider: "bilinmeyen")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await WebhookAsync(Payload(tenantId, "soft-bounce", address))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await WebhookAsync(Payload(tenantId, "hard-bounce", address, channel: "fax"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await WebhookAsync(Payload(tenantId, "hard-bounce", "gecersiz-adres"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await WebhookAsync(new { type = "hard-bounce", channel = "email", address, reference = "tenant-yok" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WebhookAsync(Payload(Guid.NewGuid(), "hard-bounce", address))).StatusCode);

        Assert.Empty((await client.GetFromJsonAsync<SuppressionPageDto>($"/api/communication/suppressions?address={Uri.EscapeDataString(address)}"))!.Items);
    }

    [Fact]
    public async Task An_event_is_written_only_to_the_tenant_in_its_reference()
    {
        var (a, tenantA) = await ManagerAsync();
        var (b, _) = await ManagerAsync();
        var address = $"ortak-{Guid.NewGuid():N}@a.test";

        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Payload(tenantA, "complaint", address))).StatusCode);

        Assert.Single((await a.GetFromJsonAsync<SuppressionPageDto>($"/api/communication/suppressions?address={Uri.EscapeDataString(address)}"))!.Items);
        Assert.Empty((await b.GetFromJsonAsync<SuppressionPageDto>($"/api/communication/suppressions?address={Uri.EscapeDataString(address)}"))!.Items);
    }

    [Fact]
    public async Task The_webhook_is_anonymous_but_a_user_without_the_read_permission_cannot_see_the_suppressions()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ReadAudit], reader);
        var address = $"yetki-{Guid.NewGuid():N}@a.test";

        // Oturum açmadan, yalnızca geçerli imzayla çalışır.
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Payload(tenant.Id, "invalid-address", address))).StatusCode);

        var client = await LoginAsync(reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/communication/suppressions?address={Uri.EscapeDataString(address)}")).StatusCode);
    }

    [Fact]
    public async Task A_tenant_without_the_marketing_module_gets_not_found_and_nothing_is_written()
    {
        var tenant = await factory.CreateTenantAsync();
        var address = $"kapali-{Guid.NewGuid():N}@a.test";
        Assert.Equal(HttpStatusCode.NotFound, (await WebhookAsync(Payload(tenant.Id, "hard-bounce", address))).StatusCode);
    }

    private static object Payload(Guid tenantId, string type, string address, string channel = "email") =>
        new { type, channel, address, reference = $"{tenantId:N}.{Guid.NewGuid():N}", note = "Sağlayıcı bildirimi" };

    private async Task<HttpResponseMessage> WebhookAsync(
        object payload, string? secret = null, long? timestamp = null, bool tamper = false, bool sign = true, string provider = "test")
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, Web);
        var stamp = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        var signature = WebhookSignature.Compute(secret ?? ModulixApiFactory.DeliveryWebhookSecret, stamp, body);
        if (tamper)
        {
            body = body.Concat(" "u8.ToArray()).ToArray();
        }

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/public/marketing/delivery/{provider}/events") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Modulix-Timestamp", stamp);
        if (sign)
        {
            request.Headers.Add("X-Modulix-Signature", signature);
        }

        return await factory.CreateClient().SendAsync(request);
    }

    private async Task<(HttpClient Client, Guid TenantId)> ManagerAsync()
    {
        var tenant = await factory.CreateTenantAsync();

        // Webhook yalnızca Pazarlama modülü açık (lisanslı) tenant için çalışır (IPublicTenantScopes lisansı denetler).
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        var manager = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ReadCommunication, ManageCommunication, SuppressCommunication, ReadAudit], manager);
        return (await LoginAsync(manager), tenant.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}

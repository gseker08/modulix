using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Entegrasyon örnek verisi: giden webhook uç noktaları (biri etkin, biri kapalı; adresler ayrılmış <c>example.com</c> alanındadır,
/// seed sırasında olay işleyicisi kapalı olduğundan teslim denenmez) ve CRM açıksa yönetici ile satış temsilcisinin takvim aboneliği.
/// </summary>
public sealed class IntegrationsDemoPart : IDemoSeedPart
{
    private const string Webhooks = "/api/webhooks";
    private const string CalendarFeed = "/api/crm/calendar-feed";

    public string Name => "Entegrasyonlar (webhook uç noktaları, takvim aboneliği)";

    public string? ModuleKey => null;

    public int Order => 92;

    public bool AppliesTo(DemoSeedContext context) => true;

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        (await context.Api.GetAsync(Webhooks, cancellationToken))!.AsArray().Count > 0;

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        CancellationToken ct = cancellationToken;
        if (context.HasModule("crm"))
        {
            await SupportMarketingDemoTools.SetSettingAsync(context.Api, "crm.calendar-feed.enabled", "true", ct);
            foreach (string key in new[] { "ayse", "can" })
            {
                DemoApi api = await context.AsAsync(context.UserOrAdmin(key).Key);
                if (!(await api.GetAsync(CalendarFeed, ct))!["active"]!.GetValue<bool>())
                {
                    await api.PostAsync(CalendarFeed, null, ct);
                }
            }
        }

        // Uç nokta en son yazılır: "dolu" denetimi buna bakar, yarıda kalan çalıştırma yeniden denenir.
        string[] events = [.. (await context.Api.GetAsync($"{Webhooks}/events", ct))!.AsArray().Select(e => e!["eventType"]!.GetValue<string>())];
        if (events.Length == 0)
        {
            return;
        }

        await context.Api.PostAsync(Webhooks, new
        {
            name = "ERP entegrasyonu", url = "https://erp.example.com/modulix/olaylar", eventTypes = events.Take(3).ToArray(), isEnabled = true,
        }, ct);
        await context.Api.PostAsync(Webhooks, new
        {
            name = "Muhasebe bürosu bildirimi (deneme)", url = "https://muhasebe.example.com/webhook", eventTypes = events.TakeLast(1).ToArray(), isEnabled = false,
        }, ct);
    }
}

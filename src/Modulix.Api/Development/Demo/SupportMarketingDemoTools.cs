using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Modulix.Infrastructure.Users;

namespace Modulix.Api.Development.Demo;

/// <summary>Destek ve Pazarlama örnek veri bölümlerinin ortak yardımcıları: firma ayarı yazma, genel adres ve demo kişisi arama.</summary>
internal static class SupportMarketingDemoTools
{
    /// <summary>Geliştirme profilindeki uygulama adresi; e-postalardaki anket ve abonelik bağlantıları yerelde açılabilsin diye.</summary>
    private const string LocalPublicUrl = "https://localhost:7026";

    /// <summary>
    /// Anket ve abonelikten çıkma bağlantıları uygulamanın genel adresiyle kurulur; adres ayarlı değilken anket e-postası yazılmaz ve
    /// pazarlama gönderimi başlamaz. Seed çalıştırması adres ayarlamadığı için boşsa bu çalıştırma boyunca yerel adres kullanılır.
    /// </summary>
    public static void EnsurePublicUrl(DemoSeedContext context)
    {
        PublicLinkOptions options = context.Services.GetRequiredService<IOptions<PublicLinkOptions>>().Value;
        if (string.IsNullOrWhiteSpace(options.PublicUrl))
        {
            options.PublicUrl = LocalPublicUrl;
        }
    }

    /// <summary>Firma ayarını güncel sürümüyle yazar (Ayarlar ekranındaki kaydetme ile aynı uç).</summary>
    public static async Task SetSettingAsync(DemoApi api, string key, string value, CancellationToken ct)
    {
        JsonNode? current = await api.GetAsync("/api/settings", ct);
        JsonNode? setting = current!["settings"]!.AsArray().FirstOrDefault(s => s!["key"]!.GetValue<string>() == key);
        long version = setting?["version"]?.GetValue<long>() ?? 0;
        JsonObject values = new() { [key] = new JsonObject { ["value"] = value, ["version"] = version } };
        await api.PutAsync("/api/settings", new JsonObject { ["values"] = values }, ct);
    }

    public static DemoCompany Company(string name) =>
        DemoMasterData.Acme.FirstOrDefault(c => c.Name == name) ?? throw new DemoSeedException($"Örnek veri: '{name}' demo firması tanımlı değil.");

    public static Guid Id(JsonNode? node, string field = "id") =>
        node?[field]?.GetValue<Guid>() ?? throw new DemoSeedException($"Örnek veri: yanıtta '{field}' yok.");

    public static Guid? OptionalId(JsonNode? node, string field) =>
        node?[field] is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out Guid id) ? id : null;

    public static string Text(JsonNode? node, string field) => node?[field]?.GetValue<string>() ?? string.Empty;
}

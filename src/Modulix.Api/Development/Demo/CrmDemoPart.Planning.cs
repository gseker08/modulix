using System.Globalization;
using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

// Satış planlama: hedefler (bir revizyonla), sürümlü satış tahminleri (kilitli, sunulmuş, taslak) ve tahmin düzeltmeleri.
internal sealed partial class CrmDemoRun
{
    public async Task SeedPlanningAsync()
    {
        DemoApi api = await As("ayse");
        DateOnly month = new(Today.Year, Today.Month, 1);
        DateOnly quarter = new(Today.Year, ((Today.Month - 1) / 3 * 3) + 1, 1);

        // Firma geneli aylık ciro hedefleri: geçen üç ay, bu ay ve gelecek ay.
        decimal[] monthly = [4_500_000m, 5_000_000m, 5_000_000m, 5_500_000m, 5_000_000m];
        Guid currentTarget = Guid.Empty;
        for (int i = 0; i < monthly.Length; i++)
        {
            DateOnly start = month.AddMonths(i - 3);
            Guid id = await TargetAsync(api, "WonAmount", null, "TRY", start, start.AddMonths(1).AddDays(-1), monthly[i],
                i == 3 ? "Yıl sonu sözleşme yenilemeleri bu aya denk geliyor." : null);
            currentTarget = i == 3 ? id : currentTarget;
        }

        // Kişi hedefleri (çeyrek) ve adet hedefleri.
        DateOnly quarterEnd = quarter.AddMonths(3).AddDays(-1);
        await TargetAsync(api, "WonAmount", "can", "TRY", quarter, quarterEnd, 8_000_000m, "Yeni müşteri kazanımı ağırlıklı.");
        await TargetAsync(api, "WonAmount", "ayse", "TRY", quarter, quarterEnd, 7_500_000m, "Kilit müşteri yenilemeleri.");
        await TargetAsync(api, "WonAmount", null, "EUR", quarter, quarterEnd, 400_000m, "Uluslararası taşıma (EUR) ciro hedefi.");
        await TargetAsync(api, "WonCount", null, null, quarter, quarterEnd, 8m, "Çeyrekte kazanılan fırsat adedi.");
        await TargetAsync(api, "WonCount", "can", null, month, month.AddMonths(1).AddDays(-1), 3m, null);

        // Dönem içi hedef değişimi sürümlenir: bu ayın hedefi gerekçeyle yükseltildi.
        await api.UpdateRecordAsync("crm.sales-target", currentTarget, new JsonObject
        {
            ["value"] = 6_000_000m, ["changeReason"] = "Bosfor Kimya ve Marmara Otomotiv anlaşmaları sonrası yıl sonu hedefi yukarı çekildi.",
        }, ct);

        // Bu ayın firma tahmini: düzeltmelerle sunuldu, kilitlendi ve yeni gelişme üzerine yeniden açıldı (ikinci sürüm taslak).
        JsonNode locked = await ForecastAsync(api, "Month", "Tenant", null);
        locked = await AdjustAsync(api, locked, 0, "Category", "Müşteri sözlü onay verdi; kapanış bu ay bekleniyor.");
        locked = await AdjustAsync(api, locked, 1, "Amount", "Kapsamdan sigorta kalemi çıkarılacağı için tutar düşürüldü.");
        locked = await AdjustAsync(api, locked, 2, "Probability", "Satın alma süreci beklenenden hızlı ilerliyor.");
        locked = await ForecastActionAsync(api, locked, HttpMethod.Put, "note", new JsonObject { ["note"] = "Aylık tahmin: dönem sonu sözleşme yenilemeleri dahil." });
        locked = await ForecastActionAsync(api, locked, HttpMethod.Post, "submit");
        locked = await ForecastActionAsync(api, locked, HttpMethod.Post, "lock");
        await api.PostAsync($"/api/crm/sales/forecasts/{Id(locked)}/reopen", new JsonObject
        {
            ["reason"] = "Anka Gıda sözleşme görüşmesi bu aya çekildi; tahmin güncellenecek.",
        }, ct);

        // Çeyrek tahmini: sunuldu, kilit bekliyor.
        JsonNode submitted = await ForecastAsync(api, "Quarter", "Tenant", null);
        submitted = await AdjustAsync(api, submitted, 0, "Probability", "Rakip teklifin geri çekildiği öğrenildi.");
        await ForecastActionAsync(api, submitted, HttpMethod.Post, "submit");

        // Satış temsilcisinin kendi aylık tahmini: taslak.
        DemoApi can = await As("can");
        JsonNode draft = await ForecastAsync(can, "Month", "User", "can");
        draft = await AdjustAsync(can, draft, 0, "Category", "Müşteri kararını gelecek aya erteleyebilir.");
        await ForecastActionAsync(can, draft, HttpMethod.Put, "note", new JsonObject { ["note"] = "Toroslar teklifinin onayı bekleniyor." });
    }

    private Task<Guid> TargetAsync(
        DemoApi api, string metric, string? userKey, string? currency, DateOnly start, DateOnly end, decimal value, string? note) =>
        CreateAsync(api, "crm.sales-target", new JsonObject
        {
            ["metric"] = metric,
            ["scopeType"] = userKey is null ? "Tenant" : "User",
            ["scopeUserId"] = userKey is null ? null : UserId(userKey).ToString(),
            ["currency"] = currency,
            ["periodStart"] = Day(start),
            ["periodEnd"] = Day(end),
            ["value"] = value,
            ["note"] = note,
        });

    private static Guid Id(JsonNode forecast) => forecast["header"]!["id"]!.GetValue<Guid>();

    private async Task<JsonNode> ForecastAsync(DemoApi api, string kind, string scopeType, string? userKey) =>
        (await api.PostAsync("/api/crm/sales/forecasts", Clean(new JsonObject
        {
            ["kind"] = kind, ["anchor"] = Day(Today), ["scopeType"] = scopeType,
            ["scopeUserId"] = userKey is null ? null : UserId(userKey).ToString(), ["currency"] = "TRY",
        }), ct))!;

    private async Task<JsonNode> ForecastActionAsync(DemoApi api, JsonNode forecast, HttpMethod method, string action, JsonObject? body = null)
    {
        JsonObject payload = body ?? [];
        payload["version"] = forecast["header"]!["version"]!.GetValue<long>();
        string url = $"/api/crm/sales/forecasts/{Id(forecast)}/{action}";
        return (method == HttpMethod.Put ? await api.PutAsync(url, payload, ct) : await api.PostAsync(url, payload, ct))!;
    }

    /// <summary>
    /// Tahminin <paramref name="index"/>. satırında düzeltme yapar (satır yoksa dokunmaz): kategori bir üst/alt kategoriye, tutar %10 aşağı,
    /// olasılık 85'e çekilir. Her düzeltme gerekçesiyle düzeltme geçmişine yazılır.
    /// </summary>
    private async Task<JsonNode> AdjustAsync(DemoApi api, JsonNode forecast, int index, string kind, string reason)
    {
        JsonArray items = forecast["items"]!.AsArray();
        if (items.Count <= index)
        {
            return forecast;
        }

        JsonNode item = items[index]!;
        string? value = kind switch
        {
            "Category" => item["category"]!.GetValue<string>() == "Commit" ? "BestCase" : "Commit",
            "Amount" => item["baseAmount"]?.GetValue<decimal>() is { } amount and > 0m
                ? (-decimal.Round(amount * 0.10m, 0)).ToString(CultureInfo.InvariantCulture)
                : null,
            _ => "85",
        };
        if (value is null)
        {
            return forecast;
        }

        return await ForecastActionAsync(api, forecast, HttpMethod.Post, "adjust", new JsonObject
        {
            ["itemId"] = item["id"]!.GetValue<Guid>().ToString(), ["kind"] = kind, ["value"] = value, ["reason"] = reason,
        });
    }
}

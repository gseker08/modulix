using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Teklif kalemi. <see cref="Kind"/>: Product (teslimatla izlenir) ya da Service (hizmet başlangıcıyla izlenir).
/// <see cref="Period"/> yinelenen kalemin dönemidir (Monthly …).
/// </summary>
public sealed record DemoQuoteLine(string Kind, string Name, decimal Quantity, string Unit, decimal UnitPrice, string? Period = null, decimal TaxRate = 20m);

/// <summary>
/// Sipariş ve sözleşme bölümlerinin ortak yardımcısı: sipariş ve "tekliften sözleşme" yalnızca kabul edilmiş tekliften oluştuğu için
/// CRM uçlarından teklif açar, kalemlerini ekler, sunar ve kabulü kaydeder. Kalemler katalog dışı (serbest) kalemdir; birimler
/// katalogda varsa kullanılır, yoksa açılır.
/// </summary>
internal static class DemoAcceptedQuotes
{
    private static readonly (string Code, string Name, string Group)[] Units =
    [
        ("ADET", "Adet", "count"), ("SEFER", "Sefer", "count"), ("PALET", "Palet", "count"), ("KOLI", "Koli", "count"), ("DOSYA", "Dosya", "count"),
        ("AY", "Ay", "time"),
    ];

    /// <summary>Kabul edilmiş teklif açar; kimliğini döner. İstekler teklif sahibinin oturumuyla yapılır.</summary>
    public static async Task<Guid> CreateAsync(
        DemoSeedContext context, string ownerKey, string company, string title, string currency, IReadOnlyList<DemoQuoteLine> lines,
        string paymentTerms, string deliveryTerms, CancellationToken ct)
    {
        DemoApi api = await context.AsAsync(ownerKey);
        Guid companyId = await api.RequireRecordAsync("crm.company", company, ct);
        Dictionary<string, Guid> units = await UnitsAsync(api, ct);

        Guid quoteId = await api.CreateAsync("/api/crm/quotes", new
        {
            title,
            companyId,
            currency,
            validUntil = context.Now.AddDays(30),
            paymentTerms,
            deliveryTerms,
        }, ct);

        foreach (DemoQuoteLine line in lines)
        {
            await api.PostAsync("/api/crm/quote-lines", new
            {
                quoteId,
                name = line.Name,
                kind = line.Kind,
                quantity = line.Quantity,
                unitPrice = line.UnitPrice,
                unitId = units[line.Unit],
                discountKind = "None",
                taxRatePercent = line.TaxRate,
                role = "Standard",
                recurringPeriod = line.Period,
            }, ct);
        }

        await PresentAsync(context, api, ownerKey, quoteId, ct);
        await TransitionAsync(api, quoteId, "record-accepted", "Müşteri teklifi e-postayla onayladı.", ct);
        return quoteId;
    }

    /// <summary>Teklifi sunar. Firmada teklif onay kuralı varsa önce iç onaydan geçirir (onayı sahibi dışındaki üyeler verir).</summary>
    private static async Task PresentAsync(DemoSeedContext context, DemoApi api, string ownerKey, Guid quoteId, CancellationToken ct)
    {
        try
        {
            await TransitionAsync(api, quoteId, "present", null, ct);
            return;
        }
        catch (DemoSeedException)
        {
            await TransitionAsync(api, quoteId, "submit-for-approval", null, ct);
        }

        foreach (DemoUser approver in context.Users.Where(u => !u.Is(ownerKey)))
        {
            JsonNode quote = (await api.GetAsync($"/api/crm/quotes/{quoteId}", ct))!;
            if (quote["approvalStatus"]!.GetValue<string>() != "Pending")
            {
                break;
            }

            try
            {
                await TransitionAsync(await context.AsAsync(approver.Key), quoteId, "approve", null, ct);
            }
            catch (DemoSeedException)
            {
                // Bu üye bu adımın onaylayanı değil; sıradaki denenir.
            }
        }

        await TransitionAsync(api, quoteId, "present", null, ct);
    }

    private static async Task TransitionAsync(DemoApi api, Guid quoteId, string action, string? reason, CancellationToken ct)
    {
        JsonNode quote = (await api.GetAsync($"/api/crm/quotes/{quoteId}", ct))!;
        await api.PostAsync($"/api/crm/quotes/{quoteId}/{action}", new { version = quote["version"]!.GetValue<long>(), reason }, ct);
    }

    /// <summary>Birim adı → kimlik. Katalogda (koda ya da ada göre) olmayan birim açılır.</summary>
    private static async Task<Dictionary<string, Guid>> UnitsAsync(DemoApi api, CancellationToken ct)
    {
        JsonArray existing = (await api.GetAsync("/api/crm/units?pageSize=200", ct))!["items"]!.AsArray();
        Dictionary<string, Guid> result = new(StringComparer.Ordinal);
        foreach ((string code, string name, string group) in Units)
        {
            JsonNode? match = existing.FirstOrDefault(u =>
                string.Equals(u!["code"]!.GetValue<string>(), code, StringComparison.OrdinalIgnoreCase)
                || string.Equals(u["name"]!.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase));
            result[name] = match is not null
                ? match["id"]!.GetValue<Guid>()
                : await api.CreateAsync("/api/crm/units", new { code, name, groupKey = group }, ct);
        }

        // Firmanın kendi kataloğundaki diğer birimler de (ör. Kilogram, Ton) adıyla kullanılabilir.
        foreach (JsonNode? unit in existing)
        {
            result.TryAdd(unit!["name"]!.GetValue<string>(), unit["id"]!.GetValue<Guid>());
        }

        return result;
    }
}

using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Platform verisi (<c>/api/platform</c>, platform yöneticisinin oturumuyla): planlar ve sınırları, lojistik faaliyet kataloğu
/// (başlangıç paketi), demo firmasının planı, bir sınır istisnası, faturalama kayıtları ve bir destek erişimi. Planlar ve katalog
/// bütün firmalar için ortaktır ("varsa dokunma"); gerisi firma başınadır.
/// </summary>
public sealed class PlatformDemoPart : IDemoSeedPart
{
    private const string StarterPlan = "baslangic";
    private const string ProfessionalPlan = "profesyonel";
    private const string EnterprisePlan = "kurumsal";

    public string Name => "Platform (plan, faturalama, sektör kataloğu)";

    public string? ModuleKey => null;

    public int Order => 4;

    public bool AppliesTo(DemoSeedContext context) => true;

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        DemoApi platform = await context.PlatformAsync();
        JsonNode? plan = await platform.GetAsync($"/api/platform/tenants/{context.Tenant.Id}/plan", cancellationToken);
        return plan?["subscription"] is not null;
    }

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        DemoApi platform = await context.PlatformAsync();
        Guid tenantId = context.Tenant.Id;
        bool enterprise = context.Modules.Count > 1;

        await EnsurePlansAsync(platform, cancellationToken);

        // Lojistik faaliyet kataloğu (faaliyet düğümleri ve yetenekler): firmalar faaliyet seçimini bu katalogdan yapar.
        await platform.PostAsync("/api/platform/sectors/starter-packages/logistics/install", new { }, cancellationToken);

        await platform.PutAsync($"/api/platform/tenants/{tenantId}/plan", new
        {
            planKey = enterprise ? EnterprisePlan : StarterPlan,
            reason = enterprise ? "Yıllık kurumsal sözleşme (bütün modüller)" : "Başlangıç paketi: yalnızca Lojistik",
        }, cancellationToken);

        await SeedLimitOverrideAsync(platform, tenantId, enterprise, context, cancellationToken);
        await SeedBillingAsync(platform, tenantId, enterprise, context, cancellationToken);

        // Kayıt görünürlük tavanı (ADR-0030, TenantScopeLimits) bilerek tanımlanmaz: tavan, "tüm kayıtlar" kapsamlı rolleri (rol
        // şablonları, destek erişimi rolü) reddettirir ve demo firmasında rol denemelerini kısıtlar.

        // Destek erişimi: platform ekibi gerekçeyle, süreli ve kayıt altında firmaya girer.
        await platform.PostAsync($"/api/platform/tenants/{tenantId}/support-access", new
        {
            reason = enterprise
                ? "Destek talebi: teklif onay akışında vekâlet tanımının incelenmesi"
                : "Destek talebi: sefer masrafı listesinin dışa aktarımı açılmıyor",
            minutes = 60,
        }, cancellationToken);
    }

    private static async Task EnsurePlansAsync(DemoApi platform, CancellationToken ct)
    {
        JsonNode plans = (await platform.GetAsync("/api/platform/plans", ct))!;
        HashSet<string> existing = [.. plans["plans"]!.AsArray().Select(p => p!["key"]!.GetValue<string>())];
        string[] limitKeys = [.. plans["limits"]!.AsArray().Select(l => l!["key"]!.GetValue<string>())];

        (string Key, string Name, string[] Modules, int Scale)[] definitions =
        [
            (StarterPlan, "Başlangıç", ["logistics"], 1),
            (ProfessionalPlan, "Profesyonel", ["crm", "orders", "contracts", "support", "logistics", "fleet"], 5),
            (EnterprisePlan, "Kurumsal", ["crm", "logistics", "contracts", "orders", "support", "marketing", "warehouse", "customs", "fleet", "hr", "accounting"], 25),
        ];

        foreach ((string key, string name, string[] modules, int scale) in definitions)
        {
            if (existing.Contains(key))
            {
                continue;
            }

            // Sınır anahtarları katalogdan gelir; her plana ölçeğiyle orantılı bir değer verilir.
            Dictionary<string, int> limits = limitKeys.ToDictionary(k => k, k => LimitFor(k, scale));
            await platform.PostAsync("/api/platform/plans", new { key, name, modules, limits, isActive = true }, ct);
        }
    }

    private static int LimitFor(string limitKey, int scale) => limitKey switch
    {
        _ when limitKey.Contains("user", StringComparison.OrdinalIgnoreCase) => 10 * scale,
        _ when limitKey.Contains("storage", StringComparison.OrdinalIgnoreCase) => 5 * scale,
        _ when limitKey.Contains("email", StringComparison.OrdinalIgnoreCase) => 2000 * scale,
        _ => 1000 * scale,
    };

    private static async Task SeedLimitOverrideAsync(DemoApi platform, Guid tenantId, bool enterprise, DemoSeedContext context, CancellationToken ct)
    {
        JsonNode plan = (await platform.GetAsync($"/api/platform/tenants/{tenantId}/plan", ct))!;
        JsonNode? limit = plan["limits"]?.AsArray().FirstOrDefault();
        if (limit is null)
        {
            return;
        }

        string key = limit["key"]!.GetValue<string>();
        await platform.PutAsync($"/api/platform/tenants/{tenantId}/limits/{key}", new
        {
            value = LimitFor(key, enterprise ? 40 : 2),
            validUntil = context.Now.AddMonths(3),
            reason = enterprise ? "Sezonluk yoğunluk için geçici artış (satış onaylı)" : "Deneme süresince geçici artış",
        }, ct);
    }

    private static async Task SeedBillingAsync(DemoApi platform, Guid tenantId, bool enterprise, DemoSeedContext context, CancellationToken ct)
    {
        decimal monthly = enterprise ? 48_500m : 6_900m;
        DateOnly thisMonth = new(context.Today.Year, context.Today.Month, 1);

        // Son dört dönem: en eski ikisi ödendi, biri iptal edilip yeniden kesildi, içinde bulunulan dönem ödeme bekliyor.
        for (int back = 3; back >= 0; back--)
        {
            DateOnly start = thisMonth.AddMonths(-back);
            DateOnly end = start.AddMonths(1).AddDays(-1);
            string reference = $"MDX-{start:yyyyMM}-{(enterprise ? "ACM" : "BET")}";
            Guid id = await platform.CreateAsync($"/api/platform/tenants/{tenantId}/billing", new
            {
                periodStart = start.ToString("yyyy-MM-dd"),
                periodEnd = end.ToString("yyyy-MM-dd"),
                amount = monthly,
                currency = "TRY",
                dueDate = start.AddDays(14).ToString("yyyy-MM-dd"),
                reference,
                note = $"{start:MM.yyyy} dönemi abonelik bedeli (KDV hariç)",
            }, ct);

            if (back >= 2)
            {
                await platform.PostAsync($"/api/platform/billing/{id}/paid", new
                {
                    paidAt = new DateTimeOffset(start.AddDays(9).ToDateTime(new TimeOnly(10, 30)), TimeSpan.Zero),
                    reference = $"EFT-{start:yyyyMM}-{(enterprise ? "4471" : "2093")}",
                }, ct);
            }
            else if (back == 1 && enterprise)
            {
                await platform.PostAsync($"/api/platform/billing/{id}/cancel", new { reason = "Tutar hatalı girildi; dönem yeniden faturalandı." }, ct);
                await platform.PostAsync($"/api/platform/tenants/{tenantId}/billing", new
                {
                    periodStart = start.ToString("yyyy-MM-dd"),
                    periodEnd = end.ToString("yyyy-MM-dd"),
                    amount = monthly + 2_500m,
                    currency = "TRY",
                    dueDate = start.AddDays(20).ToString("yyyy-MM-dd"),
                    reference = reference + "-R1",
                    note = $"{start:MM.yyyy} dönemi abonelik bedeli + ek kullanıcı paketi (KDV hariç)",
                }, ct);
            }
        }
    }
}

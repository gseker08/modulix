using System.Text.Json;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Quotes;

namespace Modulix.Modules.Crm.Records;

/// <summary>Teklife kopyalanmış indirim politikası; yüzde ya da tutardan biri doludur.</summary>
/// <param name="CustomerGroup">Politikanın seçim anındaki müşteri grubu; boş (ve eski kopya) genel sayılır.</param>
/// <param name="AutoApplied">Kullanıcı seçmeden, müşteri grubuna göre kendiliğinden eklendi.</param>
internal sealed record QuoteDiscountSnapshot(
    Guid PolicyId, string Name, decimal? Percent, decimal? Amount, string? Currency, int Priority, bool Stackable, decimal? MaxTotalPercent,
    decimal? ApprovalAbovePercent, string? CustomerGroup = null, bool AutoApplied = false);

/// <summary>Teklifte saklanan politika kopyaları ve son hesabın sonucu.</summary>
/// <param name="CapApplied">Azami toplam yüzdesi indirimi kıstı.</param>
/// <param name="AmountShortfall">Tutarlı politikaların uygulanamayan kısmı.</param>
internal sealed record QuoteDiscountState(IReadOnlyList<QuoteDiscountSnapshot> Items, bool CapApplied = false, decimal AmountShortfall = 0m);

/// <summary>
/// İndirim politikalarının teklif hesabına girişi (saf mantık; veritabanı yok). Yüzdeliler satır bazında, hacim indirimi sonrası tutara öncelik
/// sırasıyla ardışık uygulanır; tutarlı politikaların toplamı <see cref="QuoteCalculator"/>'a belge indirimi olarak verilir. Azami toplam yüzdesi
/// (seçilenlerin en küçüğü) yalnız politika indirimlerini sınırlar. Paket bileşeni, ek ücret ve masraf satırı politika indirimi almaz.
/// </summary>
internal static class QuotePolicyDiscount
{
    public const int MaxPolicies = 10;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly System.Globalization.NumberFormatInfo Numbers = new() { NumberDecimalSeparator = "," };

    /// <param name="PercentShares">Satırın kararlı anahtarına göre yüzdeli politika indirimi.</param>
    /// <param name="RequestedAmount">Tutarlı politikaların toplamı.</param>
    /// <param name="AllowedAmount">Azami yüzde sonrası hesaba verilecek tutar (kalan tutar sınırını ayrıca hesaplayıcı uygular).</param>
    /// <param name="CapApplied">Azami yüzde indirimi kıstı.</param>
    internal sealed record Result(IReadOnlyDictionary<Guid, decimal> PercentShares, decimal RequestedAmount, decimal AllowedAmount, bool CapApplied);

    public static QuoteDiscountState Read(string? stored) =>
        string.IsNullOrEmpty(stored) ? new QuoteDiscountState([]) : JsonSerializer.Deserialize<QuoteDiscountState>(stored, Json)!;

    public static string? Write(QuoteDiscountState state) => state.Items.Count == 0 ? null : JsonSerializer.Serialize(state, Json);

    public static QuoteDiscountSnapshot Copy(DiscountPolicy p) => new(
        p.Id, p.Name, p.Percent, p.Amount, p.Currency, p.Priority, p.Stackable, p.MaxTotalPercent, p.ApprovalAbovePercent, p.CustomerGroup);

    /// <summary>Grubu boş politika her firmaya uyar; grubu olan yalnız grubu aynı (büyük/küçük harf duyarsız) firmaya.</summary>
    public static bool MatchesGroup(string? policyGroup, string? companyGroup) =>
        string.IsNullOrEmpty(policyGroup) || string.Equals(policyGroup, companyGroup, StringComparison.OrdinalIgnoreCase);

    /// <summary>İstekteki kimlik dizisi (tekrarlar ayıklanır); geçersiz öğe varsa null.</summary>
    public static List<Guid>? ParseIds(JsonArray array)
    {
        var ids = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (JsonNode? node in array)
        {
            if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String || !Guid.TryParse(value.GetValue<string>(), out Guid id))
            {
                return null;
            }

            if (seen.Add(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>Salt okunur sistem alanı: kopyaların okunabilir izdüşümü. Onay eşiği ve azami yüzde yanıta ve denetim farkına çıkmaz.</summary>
    public static RecordField<Quote> PoliciesField(string name) => new RecordField<Quote>(name, required: false, nullable: true,
        node => ParsedValue.Of(null),
        quote =>
        {
            var items = Read(quote.DiscountPolicies).Items;
            return items.Count == 0
                ? null
                : new JsonArray([.. items.Select(i => (JsonNode?)new JsonObject
                {
                    ["policyId"] = i.PolicyId.ToString(),
                    ["name"] = i.Name,
                    ["percent"] = i.Percent,
                    ["amount"] = i.Amount,
                    ["currency"] = i.Currency,
                    ["priority"] = i.Priority,
                    ["stackable"] = i.Stackable,
                    ["customerGroup"] = i.CustomerGroup,
                    ["autoApplied"] = i.AutoApplied,
                })]);
        },
        (_, _) => { }).AsSystem();

    /// <summary>
    /// Verilen tanımlardan bugün birlikte seçilebilecek olanlar: etkin, geçerli ve (tutarlıysa) teklif para biriminde; öncelik sırasıyla alınır,
    /// birleşemeyen politika başkasıyla bir araya gelmez.
    /// </summary>
    public static List<DiscountPolicy> Eligible(IEnumerable<DiscountPolicy> policies, DateOnly today, string currency)
    {
        var result = new List<DiscountPolicy>();
        foreach (DiscountPolicy policy in policies
            .Where(p => IsCurrent(p, today) && (p.Amount is null || p.Currency == currency))
            .OrderBy(p => p.Priority).ThenBy(p => p.Id))
        {
            if (result.Count < MaxPolicies && (result.Count == 0 || (policy.Stackable && result.TrueForAll(p => p.Stackable))))
            {
                result.Add(policy);
            }
        }

        return result;
    }

    public static bool IsCurrent(DiscountPolicy policy, DateOnly today) =>
        policy.IsActive && !(policy.ValidFrom > today) && !(policy.ValidTo < today);

    /// <summary>
    /// İç onay gerekçesi: kopyalardaki en küçük onay eşiği toplam indirim yüzdesiyle aşılmışsa politika adlarıyla metin, aşılmamışsa (eşitlik dahil)
    /// null. Eşik değeri metne yazılmaz; teklifi okuyan herkese açılmaz.
    /// </summary>
    public static string? ApprovalReason(QuoteDiscountState state, decimal discountPercent)
    {
        if (state.Items.Min(i => i.ApprovalAbovePercent) is not { } limit || discountPercent <= limit)
        {
            return null;
        }

        string names = string.Join(", ", state.Items.Where(i => i.ApprovalAbovePercent == limit).Select(i => i.Name));
        return $"İndirim politikası ({names}): indirim %{discountPercent.ToString("0.##", Numbers)} onay eşiğini aşıyor";
    }

    public static bool Applies(QuoteLine line) =>
        line.Role != QuotePackageLines.ChildRole && line.SourceRuleId is null && line.Kind != QuoteLineKind.Expense;

    public static Result Evaluate(QuoteDiscountState state, IReadOnlyList<QuoteLine> lines)
    {
        var shares = new Dictionary<Guid, decimal>();
        if (state.Items.Count == 0)
        {
            return new Result(shares, 0m, 0m, false);
        }

        decimal? cap = state.Items.Min(i => i.MaxTotalPercent);
        var rules = state.Items.Where(i => i.Percent is not null)
            .Select(i => new DiscountRule(i.PolicyId, i.Name, i.Priority, i.Percent, null, i.Stackable)).ToList();
        bool capped = false;
        decimal oneTimeBase = 0m;
        decimal oneTimePercent = 0m;
        foreach (QuoteLine line in lines.Where(Applies))
        {
            // Geçersiz miktar ve fiyat hatasını hesaplayıcı kendi alanında bildirir; burada taban eksiye düşmez.
            decimal list = Math.Max(0m, MoneyRounding.Round(line.Quantity * line.UnitPrice));
            decimal amount = list - MoneyRounding.Round(Math.Clamp(line.VolumeDiscount, 0m, list));
            DiscountResult result = DiscountEngine.Apply(amount, rules, cap);
            decimal share = amount - result.Final;
            shares[line.StableKey] = share;

            bool included = line.Role == nameof(QuoteLineRole.Standard) || line.IsSelected;
            if (!included)
            {
                continue;
            }

            capped |= result.CapApplied;
            if (line.RecurringPeriod is null)
            {
                oneTimeBase += amount;
                oneTimePercent += share;
            }
        }

        decimal requested = state.Items.Sum(i => i.Amount ?? 0m);
        decimal allowed = requested;
        if (cap is { } max && requested > 0m)
        {
            decimal room = Math.Max(0m, MoneyRounding.Round(oneTimeBase * max / 100m) - oneTimePercent);
            if (room < requested)
            {
                allowed = room;
                capped |= oneTimeBase > 0m;
            }
        }

        return new Result(shares, requested, allowed, capped);
    }

    /// <summary>Hesap girdisi: hacim indirimine yüzdeli politika payı eklenir (hacim kolonu değişmez).</summary>
    public static QuoteLineInput ToInput(QuoteLine line, Result discount)
    {
        QuoteLineInput input = QuoteTotals.ToInput(line);
        return input with { SystemDiscount = input.SystemDiscount + discount.PercentShares.GetValueOrDefault(line.StableKey) };
    }
}

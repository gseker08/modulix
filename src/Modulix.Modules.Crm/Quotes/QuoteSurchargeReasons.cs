using System.Globalization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>
/// Uygulanmayan ek ücretin nedenini okunur yazar: motorun <c>quantity.&lt;kod&gt;</c> / <c>line.&lt;kod&gt;</c> anahtarı yerine ürünün adı geçer.
/// Yalnızca iletiyi değiştirir; hangi kuralın uygulandığına ve tutara dokunmaz. Adı bilinmeyen ürün anahtarındaki kodla yazılır.
/// </summary>
internal static class QuoteSurchargeReasons
{
    private const string QuantityPrefix = "quantity.";
    private const string AmountPrefix = "line.";

    private static readonly HashSet<string> KeyedReasons =
        [.. new[] { ServerMessages.Surcharge.ConditionFailed("", "", ""), ServerMessages.Surcharge.MissingValue(""), ServerMessages.Surcharge.MissingBase("") }.Select(m => m.Key!)];

    /// <summary>Nedeni bir ürün anahtarına dayanan kuralların ürün kodları (anahtar biçiminde).</summary>
    public static IReadOnlyCollection<string> ProductSlugs(SurchargeResult result) =>
        [.. result.Skipped.Select(s => ProductKey(s.Reason)?.Slug).OfType<string>().Distinct(StringComparer.Ordinal)];

    public static SurchargeResult WithProductNames(SurchargeResult result, IReadOnlyCollection<QuoteLine> lines, IReadOnlyDictionary<string, string> names) =>
        result with { Skipped = [.. result.Skipped.Select(s => s with { Reason = Describe(s.Reason, lines, names) })] };

    private static ServerMessage Describe(ServerMessage reason, IReadOnlyCollection<QuoteLine> lines, IReadOnlyDictionary<string, string> names)
    {
        if (ProductKey(reason) is not { } key)
        {
            return reason;
        }

        string name = names.GetValueOrDefault(key.Slug, key.Slug);
        var ofProduct = lines.Where(l => l.SourceRuleId is null && QuoteSurchargeContextBuilder.Slug(l.ProductCode) == key.Slug).ToList();
        if (ofProduct.Count == 0)
        {
            return ServerMessages.Surcharge.ProductNotInQuote(name);
        }

        if (!ofProduct.Any(l => l.Included))
        {
            return ServerMessages.Surcharge.ProductNotInTotal(name);
        }

        // Ürün toplamda: koşul gerçekten karşılaştırılmış ve sağlanmamıştır.
        string symbol = Convert.ToString(reason.Args.ElementAtOrDefault(1), CultureInfo.InvariantCulture) ?? string.Empty;
        string value = Convert.ToString(reason.Args.ElementAtOrDefault(2), CultureInfo.InvariantCulture) ?? string.Empty;
        return key.IsQuantity
            ? ServerMessages.Surcharge.ProductQuantityCondition(name, symbol, value)
            : ServerMessages.Surcharge.ProductAmountCondition(name, symbol, value);
    }

    private static (string Slug, bool IsQuantity)? ProductKey(ServerMessage reason)
    {
        if (reason.Key is null || !KeyedReasons.Contains(reason.Key) || reason.Args.ElementAtOrDefault(0) is not string key)
        {
            return null;
        }

        bool quantity = key.StartsWith(QuantityPrefix, StringComparison.Ordinal);
        if (!quantity && !key.StartsWith(AmountPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        // Kod biçiminde olmayan anahtar (büyük harf, boşluk, % gibi) hiçbir ürünle eşleşmez: "ürün teklifte yok" denmez, ham neden kalır ki kuraldaki yazım görülsün.
        string slug = key[(quantity ? QuantityPrefix : AmountPrefix).Length..];
        return slug.Length > 0 && slug == QuoteSurchargeContextBuilder.Slug(slug) ? (slug, quantity) : null;
    }
}

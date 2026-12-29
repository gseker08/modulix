using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Teklifteki indirim politikası seçiminin ekran kuralları. Kesin denetim sunucudadır.</summary>
public static class QuotePolicySelection
{
    private const int MaxPolicies = 10;

    /// <summary>Seçim listesi: seçilebilir politikalar ve teklifte kopyası olup listede artık olmayanlar. Kopyası olanda teklifteki değer gösterilir.</summary>
    public static IReadOnlyList<QuoteDiscountPolicyOptionDto> Choices(
        IReadOnlyCollection<QuoteDiscountPolicyDto> copies, IEnumerable<QuoteDiscountPolicyOptionDto> options)
    {
        var copied = copies.Select(c => new QuoteDiscountPolicyOptionDto(c.PolicyId, c.Name, c.Percent, c.Amount, c.Currency, c.Priority, c.Stackable, c.CustomerGroup)).ToList();
        return [.. copied.Concat(options.Where(o => copies.All(c => c.PolicyId != o.Id))).OrderBy(p => p.Priority).ThenBy(p => p.Name)];
    }

    /// <summary>Seçim listesinin bölümleri: önce müşteri grubuna özel politikalar, sonra geneller; boş bölüm verilmez.</summary>
    public static IReadOnlyList<(string Title, IReadOnlyList<QuoteDiscountPolicyOptionDto> Items)> Sections(IReadOnlyList<QuoteDiscountPolicyOptionDto> choices)
    {
        (string Title, IReadOnlyList<QuoteDiscountPolicyOptionDto> Items)[] sections =
        [
            (Texts.Get("crm.quoteDetail.policy.groupSection"), [.. choices.Where(c => !string.IsNullOrEmpty(c.CustomerGroup))]),
            (Texts.Get("crm.quoteDetail.policy.generalSection"), [.. choices.Where(c => string.IsNullOrEmpty(c.CustomerGroup))]),
        ];
        return [.. sections.Where(s => s.Items.Count > 0)];
    }

    /// <summary>Teklife kendiliğinden eklenen politikaların bildirimi; yoksa null.</summary>
    public static string? AutoAppliedNotice(QuoteDto quote)
    {
        var names = (quote.DiscountPolicies ?? []).Where(p => p.AutoApplied).Select(p => p.Name).ToList();
        return names.Count == 0 ? null : Texts.Get("crm.quoteDetail.policy.autoAppliedNotice", string.Join(", ", names));
    }

    /// <summary>Firma değişince düşen grup politikalarının bildirimi; firma aynıysa ya da düşen yoksa null.</summary>
    public static string? DroppedNotice(QuoteDto before, QuoteDto after)
    {
        if (before.CompanyId == after.CompanyId)
        {
            return null;
        }

        var names = (before.DiscountPolicies ?? [])
            .Where(p => !string.IsNullOrEmpty(p.CustomerGroup) && (after.DiscountPolicies ?? []).All(a => a.PolicyId != p.PolicyId))
            .Select(p => p.Name).ToList();
        return names.Count == 0 ? null : Texts.Get("crm.quoteDetail.policy.droppedNotice", string.Join(", ", names));
    }

    /// <summary>Seçili olmayan politika, birleşemeyen bir seçimle bir araya geliyorsa ya da üst sınır dolduysa işaretlenemez.</summary>
    public static bool Blocked(
        QuoteDiscountPolicyOptionDto choice, IReadOnlyCollection<QuoteDiscountPolicyOptionDto> choices, IReadOnlySet<Guid> selected) =>
        !selected.Contains(choice.Id) && selected.Count > 0
        && (selected.Count >= MaxPolicies || !choice.Stackable || choices.Any(c => !c.Stackable && selected.Contains(c.Id)));

    /// <summary>Oran ("%5") ya da tutar ("750,00 USD").</summary>
    public static string Value(decimal? percent, decimal? amount, string? currency) =>
        percent is { } rate ? $"%{rate.ToString("0.##", Regional.Numbers)}" : $"{amount.GetValueOrDefault().ToString("N2", Regional.Numbers)} {currency}";

    /// <summary>Seçim listesinde öğenin alt satırı.</summary>
    public static string Note(QuoteDiscountPolicyOptionDto choice, bool blocked)
    {
        string rule = (blocked, choice.Stackable) switch
        {
            (true, false) => Texts.Get("crm.quoteDetail.policy.blockedExclusive"),
            (true, true) => Texts.Get("crm.quoteDetail.policy.blockedBySelected"),
            (false, true) => Texts.Get("crm.quoteDetail.policy.stackable"),
            _ => Texts.Get("crm.quoteDetail.policy.exclusive"),
        };
        string note = $"{Texts.Get("crm.quoteDetail.policy.priority", choice.Priority)} · {rule}";
        return choice.Amount is null ? note : $"{note} · {Texts.Get("crm.quoteDetail.policy.oneTimeOnly")}";
    }
}

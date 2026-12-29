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
        var copied = copies.Select(c => new QuoteDiscountPolicyOptionDto(c.PolicyId, c.Name, c.Percent, c.Amount, c.Currency, c.Priority, c.Stackable)).ToList();
        return [.. copied.Concat(options.Where(o => copies.All(c => c.PolicyId != o.Id))).OrderBy(p => p.Priority).ThenBy(p => p.Name)];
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

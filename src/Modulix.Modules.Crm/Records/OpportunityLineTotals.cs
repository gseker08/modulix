using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Fırsat ürün satırı matematiği: satır tutarı = miktar × birim fiyat − hacim indirimi − elle indirim. Yuvarlama teklif hesabıyla aynıdır
/// (<see cref="MoneyRounding"/>, 2 hane, sıfırdan uzağa). İstemciden gelen satır tutarı hiçbir zaman kaynak değildir.
/// </summary>
internal static class OpportunityLineMath
{
    public const string None = "None";
    public const string Percent = "Percent";
    public const string Amount = "Amount";

    public static readonly IReadOnlyList<string> DiscountKinds = [None, Percent, Amount];

    /// <summary>Satır tutarını hesaplar; geçersizse hatalı alan ve ileti döner (Total anlamsızdır).</summary>
    public static (decimal Total, string? ErrorField, ServerMessage? Error) Calculate(
        decimal quantity, decimal unitPrice, string discountKind, decimal discountValue, decimal volumeDiscount = 0m)
    {
        if (quantity <= 0m)
        {
            return (0m, "quantity", CrmMessages.Opportunity.LineQuantityInvalid);
        }

        if (unitPrice < 0m)
        {
            return (0m, "unitPrice", CrmMessages.Opportunity.LinePriceNegative);
        }

        decimal list = MoneyRounding.Round(quantity * unitPrice);
        // Elle indirim, hacim indirimi düşülmüş tutar üzerinden uygulanır (teklif hesabıyla aynı sıra).
        decimal volume = MoneyRounding.Round(Math.Clamp(volumeDiscount, 0m, list));
        decimal discounted = list - volume;
        decimal discount;
        switch (discountKind)
        {
            case None:
                discount = 0m;
                break;
            case Percent:
                if (discountValue is < 0m or > 100m)
                {
                    return (0m, "discountValue", CrmMessages.Opportunity.LineDiscountPercentInvalid);
                }

                discount = MoneyRounding.Round(discounted * discountValue / 100m);
                break;
            case Amount:
                if (discountValue < 0m || discountValue > discounted)
                {
                    return (0m, "discountValue", CrmMessages.Opportunity.LineDiscountExceeds);
                }

                discount = MoneyRounding.Round(discountValue);
                break;
            default:
                return (0m, "discountKind", CrmMessages.Opportunity.LineDiscountPercentInvalid);
        }

        return (discounted - discount, null, null);
    }
}

/// <summary>
/// Fırsat tutarının satır toplamından sunucu tarafı yeniden hesabı. Toplam artımlı değil, veritabanındaki satırlardan her seferinde
/// yeniden hesaplanır; kayıt boru hattı üst fırsat güncellemesini satırla aynı işlemde, tek seferde kaydeder.
/// </summary>
internal static class OpportunityLineTotals
{
    /// <summary>Satırların (bekleyen satır dahil, silinecekler hariç) toplamı.</summary>
    public static async Task<decimal> SumAsync(
        IModuleData data, Guid opportunityId, OpportunityLine? pending, Guid? removedId, CancellationToken cancellationToken)
    {
        var excluded = new List<Guid>();
        if (pending is not null)
        {
            excluded.Add(pending.Id);
        }

        if (removedId is { } removed)
        {
            excluded.Add(removed);
        }

        decimal sum = await data.Set<OpportunityLine>().AsNoTracking()
            .Where(l => l.OpportunityId == opportunityId && !excluded.Contains(l.Id))
            .SumAsync(l => (decimal?)l.LineTotal, cancellationToken) ?? 0m;
        return sum + (pending?.LineTotal ?? 0m);
    }

    /// <summary>
    /// Tutar kaynağı "Lines" ise fırsat tutarını satır toplamına eşitler (ve sürümü artırır); "Manual" iken fırsata dokunmaz.
    /// Eşitleme yapıldıysa true döner.
    /// </summary>
    public static async Task<bool> RecalculateAsync(
        IModuleData data, Opportunity parent, OpportunityLine? pending, Guid? removedId, CancellationToken cancellationToken)
    {
        if (parent.AmountSource != OpportunityAmountSource.Lines)
        {
            return false;
        }

        decimal total = await SumAsync(data, parent.Id, pending, removedId, cancellationToken);
        // Toplam değişmese de sürüm artar: eşzamanlı iki satır yazımından ikincisi sürüm çakışmasıyla reddedilir (toplam yarışı olmaz).
        parent.Amount = total;
        parent.Touch();

        return true;
    }
}

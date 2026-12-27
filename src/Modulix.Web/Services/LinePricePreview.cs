using System.Net;
using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>
/// Fırsat ve teklif satırı formlarında ürün seçilince birim fiyatın fiyat listesinden hemen gösterilmesi. Yalnızca önizlemedir:
/// geçerli fiyatı kayıtta sunucu belirler. Kural: elle yazılan fiyat ezilmez; yalnızca boş alan ya da son otomatik fiyat yenilenir.
/// </summary>
public sealed class LinePricePreview
{
    private int sequence;
    private string? currency;
    private string? message;

    /// <summary>Son hesaplanan liste birim fiyatı; fiyat yoksa ya da henüz hesaplanmadıysa null.</summary>
    public decimal? LastAuto { get; private set; }

    /// <summary>Yeni satır, iptal ya da başka satıra geçiş: durum sıfırlanır, yoldaki yanıtlar yok sayılır.</summary>
    public void Reset()
    {
        sequence++;
        LastAuto = null;
        currency = null;
        message = null;
    }

    /// <summary>Yeni hesap isteğinin sıra numarası; daha eski isteklerin yanıtı artık uygulanmaz.</summary>
    public int Begin() => ++sequence;

    /// <summary>Hesap yapılamayan durum (ürün yok, liste yok, fiyat yok): otomatik yazılmış fiyat geri alınır.</summary>
    public decimal? Clear(decimal? unitPrice, string? hint = null)
    {
        sequence++;
        decimal? next = unitPrice == LastAuto ? null : unitPrice;
        LastAuto = null;
        currency = null;
        message = hint;
        return next;
    }

    /// <summary>Hesap yanıtını uygular ve alanda görünecek birim fiyatı döner.</summary>
    public decimal? Apply(int ticket, decimal? unitPrice, decimal quantity, ApiResult<PriceCalculationDto> result)
    {
        if (ticket != sequence)
        {
            return unitPrice;
        }

        if (result.IsSuccess && result.Value is { } calculation)
        {
            // Sunucudaki fiyat çözümüyle aynı formül.
            decimal auto = decimal.Round(calculation.ListTotal / (quantity <= 0m ? 1m : quantity), 6, MidpointRounding.AwayFromZero);
            decimal? next = unitPrice is null || unitPrice == LastAuto ? auto : unitPrice;
            LastAuto = auto;
            currency = calculation.Currency;
            message = null;
            return next;
        }

        if (result.Status == HttpStatusCode.UnprocessableEntity)
        {
            return Clear(unitPrice, string.IsNullOrWhiteSpace(result.Error) ? Texts.Get("crm.linePrice.notInList") : result.Error);
        }

        // Yetki (403) ve diğer hatalar sessizdir; yine de eski otomatik fiyat (ör. önceki ürünün fiyatı) alanda bırakılmaz.
        return Clear(unitPrice);
    }

    /// <summary>Alanın altındaki ipucu; elle yazılan fiyat liste fiyatından farklıysa liste fiyatını gösterir.</summary>
    public string? Hint(decimal? unitPrice)
    {
        if (message is not null)
        {
            return message;
        }

        return LastAuto is { } auto && currency is not null && unitPrice is { } typed && typed != auto
            ? Texts.Get("crm.linePrice.listPrice", CrmLabels.Amount(auto, currency))
            : null;
    }
}

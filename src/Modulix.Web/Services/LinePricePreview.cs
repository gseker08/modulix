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
    private PriceCalculationDto? volume;

    /// <summary>Son hesaplanan liste birim fiyatı; fiyat yoksa ya da henüz hesaplanmadıysa null.</summary>
    public decimal? LastAuto { get; private set; }

    /// <summary>Yeni satır, iptal ya da başka satıra geçiş: durum sıfırlanır, yoldaki yanıtlar yok sayılır.</summary>
    public void Reset()
    {
        sequence++;
        LastAuto = null;
        currency = null;
        message = null;
        volume = null;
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
        volume = null;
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
            volume = calculation.VolumeDiscountTotal > 0m ? calculation : null;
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

    /// <summary>
    /// Hesapta hacim indirimi varsa formdaki açıklaması; yoksa null. Kayıtlı ve elle verilmemiş fiyat, liste fiyatı sonradan
    /// değiştiyse de elle yazılmış sayılmaz (sunucu saklı indirimi korur); bu durumda bir şey gösterilmez.
    /// </summary>
    public VolumeDiscountHint? Volume(decimal? unitPrice, decimal? storedPrice = null, bool? storedOverridden = null)
    {
        if (volume is not { } calculation || LastAuto is not { } auto || unitPrice is not { } price)
        {
            return null;
        }

        bool stored = price == storedPrice;
        if (stored && storedOverridden == true)
        {
            return new VolumeDiscountHint(Texts.Get("crm.volume.manualHint"), price != auto);
        }

        if (price == auto)
        {
            return new VolumeDiscountHint(Texts.Get("crm.volume.hint",
                VolumeDiscountText.Rate(calculation.VolumeDiscountPercent, calculation.VolumeDiscountAmount),
                CrmLabels.Amount(calculation.ListTotal - calculation.VolumeDiscountTotal, calculation.Currency)), false);
        }

        return stored && storedOverridden == false ? null : new VolumeDiscountHint(Texts.Get("crm.volume.manualHint"), true);
    }
}

/// <summary>Kalem formundaki hacim indirimi ipucu; <paramref name="CanReset"/> "Liste fiyatına dön" düğmesini açar.</summary>
public sealed record VolumeDiscountHint(string Text, bool CanReset);

/// <summary>Hacim indiriminin ekran yazımı.</summary>
public static class VolumeDiscountText
{
    /// <summary>Oran ("%5") ya da birim başına tutar ("2,00/birim").</summary>
    public static string Rate(decimal percent, decimal unitAmount) =>
        percent > 0m ? $"%{percent.ToString("0.##")}" : Texts.Get("crm.volume.perUnit", unitAmount.ToString("N2"));

    /// <summary>Satır hücresi: tutar ve parantez içinde oran; indirim yoksa "—".</summary>
    public static string Cell(decimal amount, decimal percent, decimal unitAmount) =>
        amount > 0m ? $"{amount.ToString("N2")} ({Rate(percent, unitAmount)})" : "—";
}

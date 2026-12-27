using System.Net;
using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Satır formunda birim fiyat önizlemesi: elle yazılan fiyat ezilmez, otomatik yazılan yenilenir.</summary>
public class LinePricePreviewTests
{
    private static ApiResult<PriceCalculationDto> Priced(decimal listTotal) => ApiResult<PriceCalculationDto>.Ok(new PriceCalculationDto(
        Guid.NewGuid(), "P1", "Ürün", 1m, Guid.NewGuid(), 1m, "USD", Guid.NewGuid(), 1, "Liste", listTotal, false, listTotal, 0m,
        false, false, 20m, false, listTotal, 0m, listTotal, [], [], null, DateTimeOffset.UtcNow, []));

    private static ApiResult<PriceCalculationDto> Failed(HttpStatusCode status, string error) =>
        ApiResult<PriceCalculationDto>.Fail(status, error);

    [Fact]
    public void Bos_alan_liste_fiyatiyla_dolar()
    {
        LinePricePreview preview = new();

        decimal? price = preview.Apply(preview.Begin(), null, 3m, Priced(10m));

        Assert.Equal(3.333333m, price);
        Assert.Equal(3.333333m, preview.LastAuto);
        Assert.Null(preview.Hint(price));
    }

    [Fact]
    public void Elle_yazilan_fiyat_ezilmez_ve_liste_fiyati_ipucu_olur()
    {
        LinePricePreview preview = new();

        decimal? price = preview.Apply(preview.Begin(), 7m, 1m, Priced(10m));

        Assert.Equal(7m, price);
        Assert.NotNull(preview.Hint(price));
        Assert.Null(preview.Hint(10m));
    }

    [Fact]
    public void Otomatik_fiyat_yeniden_hesapta_yenilenir()
    {
        LinePricePreview preview = new();
        decimal? price = preview.Apply(preview.Begin(), null, 1m, Priced(10m));

        price = preview.Apply(preview.Begin(), price, 5m, Priced(40m));

        Assert.Equal(8m, price);
    }

    [Fact]
    public void Fiyat_yoksa_otomatik_deger_bosaltilir_ve_ipucu_gosterilir()
    {
        LinePricePreview preview = new();
        decimal? price = preview.Apply(preview.Begin(), null, 1m, Priced(10m));

        price = preview.Apply(preview.Begin(), price, 1m, Failed(HttpStatusCode.UnprocessableEntity, "Fiyat yok."));

        Assert.Null(price);
        Assert.Null(preview.LastAuto);
        Assert.Equal("Fiyat yok.", preview.Hint(price));
    }

    [Fact]
    public void Yetki_hatasi_sessizdir()
    {
        LinePricePreview preview = new();

        decimal? price = preview.Apply(preview.Begin(), 7m, 1m, Failed(HttpStatusCode.Forbidden, "Yetki yok."));

        Assert.Equal(7m, price);
        Assert.Null(preview.Hint(price));
    }

    [Fact]
    public void Yetki_hatasinda_eski_otomatik_fiyat_alanda_kalmaz()
    {
        LinePricePreview preview = new();
        decimal? price = preview.Apply(preview.Begin(), null, 1m, Priced(10m));

        price = preview.Apply(preview.Begin(), price, 1m, Failed(HttpStatusCode.Forbidden, "Yetki yok."));

        Assert.Null(price);
        Assert.Null(preview.LastAuto);
        Assert.Null(preview.Hint(price));
    }

    [Fact]
    public void Eskiyen_yanit_yok_sayilir()
    {
        LinePricePreview preview = new();
        int stale = preview.Begin();
        preview.Reset();

        decimal? price = preview.Apply(stale, null, 1m, Priced(10m));

        Assert.Null(price);
        Assert.Null(preview.LastAuto);
    }
}

using System.Text.Json.Nodes;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Güzergâh etiketi (ADR-0043): Türkiye dışındaki uç ülke koduyla yazılır; eski kayıt (ülke alanı yok) şehir adıyla kalır. Ülke kataloğu da burada denenir.</summary>
public class LogisticsRouteLabelTests
{
    private static RecordResponse Record(string from, string? fromCountry, string to, string? toCountry)
    {
        var values = new JsonObject { ["pickupCity"] = from, ["deliveryCity"] = to };
        if (fromCountry is not null) { values["pickupCountry"] = fromCountry; }
        if (toCountry is not null) { values["deliveryCountry"] = toCountry; }
        return new RecordResponse("logistics.shipment", Guid.NewGuid(), 1, values);
    }

    [Theory]
    [InlineData("Ankara", "TR", "İzmir", "TR", "Ankara → İzmir")]
    [InlineData("İstanbul", "TR", "Hamburg", "DE", "İstanbul → Hamburg (DE)")]
    [InlineData("Sofya", "BG", "Gebze", "TR", "Sofya (BG) → Gebze")]
    [InlineData("Ankara", null, "İzmir", null, "Ankara → İzmir")]
    public void Route_shows_the_country_code_only_outside_Turkey(string from, string? fromCountry, string to, string? toCountry, string expected) =>
        Assert.Equal(expected, LogisticsLabels.Route(Record(from, fromCountry, to, toCountry)));

    [Fact]
    public void Country_catalog_resolves_names_by_language_and_keeps_unknown_codes()
    {
        Assert.Equal("Almanya", CountryCatalog.NameOf("DE"));
        Assert.Equal("Germany", CountryCatalog.NameOf("DE", "en"));
        Assert.Equal("Türkiye", CountryCatalog.NameOf("TR", "tr"));
        Assert.Equal("ZZ", CountryCatalog.NameOf("ZZ"));
        Assert.Equal(string.Empty, CountryCatalog.NameOf(null));
        Assert.True(CountryCatalog.IsValid("US"));
        Assert.False(CountryCatalog.IsValid("us"));
        Assert.Equal(CountryCatalog.All.Count, CountryCatalog.All.Select(c => c.Code).Distinct().Count());
    }

    [Theory]
    [InlineData("TR", "tr", "Türkiye")]
    [InlineData("TR", "en", "Türkiye")]
    [InlineData("TR", "az", "Türkiyə")]
    [InlineData("DE", "tr", "Almanya")]
    [InlineData("DE", "en", "Germany")]
    [InlineData("DE", "az", "Almaniya")]
    [InlineData("US", "tr", "Amerika Birleşik Devletleri")]
    [InlineData("US", "en", "United States")]
    [InlineData("US", "az", "Amerika Birləşmiş Ştatları")]
    [InlineData("DE", "fr", "Almanya")]
    [InlineData("DE", null, "Almanya")]
    public void Country_names_follow_the_ui_language_and_fall_back_to_turkish(string code, string? language, string expected)
    {
        Assert.Equal(expected, CountryCatalog.NameOf(code, language));
        Assert.Equal(code, CountryCatalog.Find(code)!.Code);
    }

    [Fact]
    public void Every_country_has_all_three_names()
    {
        Assert.All(CountryCatalog.All, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.NameTr), c.Code);
            Assert.False(string.IsNullOrWhiteSpace(c.NameEn), c.Code);
            Assert.False(string.IsNullOrWhiteSpace(c.NameAz), c.Code);
        });
    }
}

/// <summary>Yanıt süresi parçalama kuralı (saf kısım; metinler sözlükten gelir).</summary>
public class LogisticsDurationPartsTests
{
    [Theory]
    [InlineData(-5, 0, 0, 0)]
    [InlineData(45, 0, 0, 45)]
    [InlineData(200, 0, 3, 20)]
    [InlineData(180, 0, 3, 0)]
    [InlineData(2 * 1440 + 4 * 60 + 30, 2, 4, 0)]
    [InlineData(2 * 1440, 2, 0, 0)]
    public void Splits_minutes_into_short_parts(int minutes, int days, int hours, int rest)
    {
        Assert.Equal((days, hours, rest), LogisticsLabels.DurationParts(TimeSpan.FromMinutes(minutes)));
    }
}

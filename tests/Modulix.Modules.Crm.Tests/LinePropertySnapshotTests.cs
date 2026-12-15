using System.Text.Json;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Quotes;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Satır özellik anlık kopyası: JSON dönüşümü, ayıklama kuralları, gösterim ve belge verisine bağlama (veritabanı gerektirmez).</summary>
public class LinePropertySnapshotTests
{
    private static LinePropertyCopyDto Copy(string key, string? value, string dataType = "Text", string? label = null) =>
        new(key, key.ToUpperInvariant(), dataType, value, label);

    [Fact]
    public void Serialize_drops_empty_values_and_returns_null_when_nothing_is_left()
    {
        string? json = LinePropertySnapshot.Serialize([Copy("renk", "kirmizi", "Choice", "Kırmızı"), Copy("not", ""), Copy("bos", null), Copy("bosluk", "  ")]);

        IReadOnlyList<LinePropertyCopyDto> parsed = LinePropertySnapshot.Parse(json);
        LinePropertyCopyDto only = Assert.Single(parsed);
        Assert.Equal(("renk", "kirmizi", "Kırmızı"), (only.Key, only.Value, only.OptionLabel));

        Assert.Null(LinePropertySnapshot.Serialize([Copy("a", ""), Copy("b", null)]));
        Assert.Null(LinePropertySnapshot.Serialize([]));
        Assert.Null(LinePropertySnapshot.Serialize(null));
    }

    [Fact]
    public void Duplicate_keys_keep_the_first_and_the_count_is_capped()
    {
        IReadOnlyList<LinePropertyCopyDto> parsed = LinePropertySnapshot.Parse(LinePropertySnapshot.Serialize([Copy("a", "ilk"), Copy("a", "ikinci"), Copy("b", "x")]));
        Assert.Equal(["ilk", "x"], parsed.Select(p => p.Value));

        IEnumerable<LinePropertyCopyDto> many = Enumerable.Range(0, LinePropertySnapshot.MaxCount + 20).Select(i => Copy($"k{i}", "v"));
        Assert.Equal(LinePropertySnapshot.MaxCount, LinePropertySnapshot.Parse(LinePropertySnapshot.Serialize(many)).Count);
        Assert.Equal(LinePropertySnapshot.MaxCount, LinePropertySnapshot.Normalize(many).Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{bozuk")]
    [InlineData("{\"a\":1}")]
    [InlineData("\"metin\"")]
    [InlineData("[1,2]")]
    public void Broken_or_empty_json_parses_to_an_empty_list(string? json)
    {
        Assert.Empty(LinePropertySnapshot.Parse(json));
    }

    [Fact]
    public void Display_value_uses_the_option_label_yes_no_text_and_the_plain_value()
    {
        Assert.Equal("Kırmızı", LinePropertySnapshot.DisplayValue("Choice", "kirmizi", "Kırmızı", "Evet", "Hayır"));
        Assert.Equal("kirmizi", LinePropertySnapshot.DisplayValue("Choice", "kirmizi", null, "Evet", "Hayır"));
        Assert.Equal("Evet", LinePropertySnapshot.DisplayValue("YesNo", "true", null, "Evet", "Hayır"));
        Assert.Equal("Evet", LinePropertySnapshot.DisplayValue("YesNo", "1", null, "Evet", "Hayır"));
        Assert.Equal("Hayır", LinePropertySnapshot.DisplayValue("YesNo", "false", null, "Evet", "Hayır"));
        Assert.Equal("12,5", LinePropertySnapshot.DisplayValue("Decimal", "12,5", null, "Evet", "Hayır"));
        Assert.Equal(string.Empty, LinePropertySnapshot.DisplayValue("Text", null, null, "Evet", "Hayır"));
    }

    [Fact]
    public void Legacy_snapshot_json_without_properties_reads_with_null_properties()
    {
        const string legacy = "{\"groupName\":null,\"code\":\"X\",\"name\":\"Kalem\",\"description\":null,\"quantity\":1,\"unit\":null,\"unitPrice\":10,"
            + "\"discountKind\":\"None\",\"discountValue\":0,\"taxRatePercent\":20,\"role\":\"Standard\",\"isSelected\":true,\"included\":true,\"recurringPeriod\":null,"
            + "\"listAmount\":10,\"lineDiscount\":0,\"net\":10,\"tax\":2,\"gross\":12}";

        QuoteSnapshotLine? line = JsonSerializer.Deserialize<QuoteSnapshotLine>(legacy, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(line);
        Assert.Equal("Kalem", line.Name);
        Assert.Null(line.Properties);
    }

    [Fact]
    public void Worst_case_snapshot_fits_the_stored_length_limit()
    {
        // 50 özellik x 2000 denetim karakteri: JSON kaçışı her karakteri 6 karaktere çıkarır; sınır bunu da taşımalıdır (aktarım uzunluk hatasıyla kesilmez).
        string value = new('\u0001', 2000);
        string? json = LinePropertySnapshot.Serialize(Enumerable.Range(0, 60).Select(n => new LinePropertyCopyDto($"k{n}", new string('a', 200), "Text", value, null)));

        Assert.NotNull(json);
        Assert.True(json!.Length <= LinePropertySnapshot.MaxJsonLength, json.Length.ToString());
        Assert.Equal(LinePropertySnapshot.MaxCount, LinePropertySnapshot.Parse(json).Count);
    }

    [Fact]
    public void Composer_binds_property_values_to_their_line_only_and_skips_surcharges_and_empty_values()
    {
        QuoteLine withValues = new() { Name = "Cihaz", Position = 1, Quantity = 1m, UnitPrice = 10m, Net = 10m, ListAmount = 10m };
        QuoteLine without = new() { Name = "Düz", Position = 2, Quantity = 1m, UnitPrice = 5m, Net = 5m, ListAmount = 5m };
        QuoteLine charge = new() { Name = "Ek ücret", Position = 3, Quantity = 1m, UnitPrice = 1m, Net = 1m, ListAmount = 1m, Included = true, SourceRuleId = Guid.NewGuid(), SurchargePresentation = Pricing.SurchargeRules.SeparateLine };
        QuoteLine onlyEmpty = new() { Name = "Boş değerli", Position = 4, Quantity = 1m, UnitPrice = 1m, Net = 1m, ListAmount = 1m };

        QuoteLinePropertyValue Value(QuoteLine line, string key, string? value, string dataType = "Text", string? label = null) =>
            new() { QuoteLineId = line.Id, PropertyKey = key, PropertyName = key, DataType = dataType, Value = value, OptionLabel = label };

        ILookup<Guid, QuoteLinePropertyValue> values = new[]
        {
            Value(withValues, "renk", "mavi", "Choice", "Mavi"), Value(withValues, "agirlik", "5"), Value(withValues, "not", ""),
            Value(charge, "x", "y"), Value(onlyEmpty, "z", null),
        }.ToLookup(v => v.QuoteLineId);

        ComposedQuoteLines result = QuoteDocumentComposer.Compose([withValues, without, charge, onlyEmpty], values);

        QuoteSnapshotLine device = result.Lines.Single(l => l.Name == "Cihaz");
        Assert.Equal(["agirlik", "renk"], device.Properties!.Select(p => p.Key));
        Assert.Equal("Mavi", device.Properties!.Single(p => p.Key == "renk").OptionLabel);
        Assert.Null(result.Lines.Single(l => l.Name == "Düz").Properties);
        Assert.Null(result.Lines.Single(l => l.Name == "Ek ücret").Properties);
        Assert.Null(result.Lines.Single(l => l.Name == "Boş değerli").Properties);

        // Değer sözlüğü verilmeyen çağrı eskisi gibi özelliksiz kalır.
        Assert.All(QuoteDocumentComposer.Compose([withValues]).Lines, l => Assert.Null(l.Properties));
    }
}

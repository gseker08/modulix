using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Ürün ailesi özellik kalıtımı, çakışma ve değer kuralları (veritabanı gerektirmez).</summary>
public class FamilyPropertyResolverTests
{
    private static readonly Guid Root = Guid.NewGuid();
    private static readonly Guid Mid = Guid.NewGuid();
    private static readonly Guid Leaf = Guid.NewGuid();
    private static readonly Guid Sibling = Guid.NewGuid();

    private static readonly FamilyNode[] Nodes =
    [
        new(Root, null, "Kök"),
        new(Mid, Root, "Orta"),
        new(Leaf, Mid, "Yaprak"),
        new(Sibling, Root, "Kardeş"),
    ];

    private static FamilyPropertyRow Prop(Guid familyId, string key, string? def = null, bool required = false, bool hidden = false, int sort = 0, bool active = true)
    {
        return new FamilyPropertyRow(Guid.NewGuid(), familyId, key, key, FamilyPropertyRules.Text, def, required, hidden, null, null, null, sort, active);
    }

    [Fact]
    public void Chain_kokten_aileye_siralar_dongude_durur()
    {
        Assert.Equal([Root, Mid, Leaf], FamilyPropertyResolver.Chain(Leaf, Nodes).Select(n => n.Id));

        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        FamilyNode[] cycle = [new(a, b, "A"), new(b, a, "B")];
        Assert.Equal(2, FamilyPropertyResolver.Chain(a, cycle).Count);
        Assert.Empty(FamilyPropertyResolver.Chain(Guid.NewGuid(), Nodes));
    }

    [Fact]
    public void En_yakin_ata_kazanir_null_devralir()
    {
        FamilyPropertyRow color = Prop(Root, "renk", def: "kirmizi", required: false);
        FamilyPropertyOverrideRow midOverride = new(Guid.NewGuid(), Mid, color.Id, "mavi", true, null);
        FamilyPropertyOverrideRow leafOverride = new(Guid.NewGuid(), Leaf, color.Id, "yesil", null, null);

        IReadOnlyList<EffectiveFamilyProperty> result = FamilyPropertyResolver.Effective(Leaf, Nodes, [color], [midOverride, leafOverride], []);

        EffectiveFamilyProperty effective = Assert.Single(result);
        Assert.Equal("yesil", effective.DefaultValue);
        Assert.True(effective.IsRequired);
        Assert.False(effective.IsHidden);
        Assert.True(effective.IsInherited);
        Assert.True(effective.IsOverridden);
        Assert.Equal(leafOverride.Id, effective.OverrideId);
        Assert.Equal(Root, effective.SourceFamilyId);
        Assert.Equal("Kök", effective.SourceFamilyName);
    }

    [Fact]
    public void Ust_aile_kendi_gorunumunde_alt_override_etkilemez()
    {
        FamilyPropertyRow color = Prop(Root, "renk", def: "kirmizi");
        FamilyPropertyOverrideRow leafOverride = new(Guid.NewGuid(), Leaf, color.Id, "yesil", null, null);

        EffectiveFamilyProperty onMid = Assert.Single(FamilyPropertyResolver.Effective(Mid, Nodes, [color], [leafOverride], []));
        Assert.Equal("kirmizi", onMid.DefaultValue);
        Assert.False(onMid.IsOverridden);
        Assert.Null(onMid.OverrideId);
    }

    [Fact]
    public void Torun_kendi_ozelligini_ekler_sira_kokten_baslar()
    {
        FamilyPropertyRow rootProp = Prop(Root, "a", sort: 5);
        FamilyPropertyRow leafProp = Prop(Leaf, "b", sort: 1);

        IReadOnlyList<EffectiveFamilyProperty> result = FamilyPropertyResolver.Effective(Leaf, Nodes, [leafProp, rootProp], [], []);

        Assert.Equal(["a", "b"], result.Select(p => p.Key));
        Assert.False(result[1].IsInherited);
        Assert.False(result[1].IsOverridden);
    }

    [Fact]
    public void Pasif_ozellik_bayrakli_doner()
    {
        FamilyPropertyRow inactive = Prop(Root, "eski", active: false);

        EffectiveFamilyProperty effective = Assert.Single(FamilyPropertyResolver.Effective(Leaf, Nodes, [inactive], [], []));
        Assert.False(effective.IsActive);
    }

    [Fact]
    public void Anahtar_cakismasi_ata_ve_torunda_var_kardeste_yok()
    {
        FamilyPropertyRow rootProp = Prop(Root, "renk");
        FamilyPropertyRow leafProp = Prop(Leaf, "agirlik", active: false);
        FamilyPropertyRow siblingProp = Prop(Sibling, "boy");
        FamilyPropertyRow[] props = [rootProp, leafProp, siblingProp];

        Assert.Equal(["Kök"], FamilyPropertyResolver.FindKeyConflicts(Mid, "RENK", Nodes, props, null));
        Assert.Equal(["Yaprak"], FamilyPropertyResolver.FindKeyConflicts(Mid, "agirlik", Nodes, props, null));
        Assert.Empty(FamilyPropertyResolver.FindKeyConflicts(Mid, "boy", Nodes, props, null));
        Assert.Empty(FamilyPropertyResolver.FindKeyConflicts(Mid, "renk", Nodes, props, rootProp.Id));
    }

    [Fact]
    public void Tasima_cakismasi_alt_agac_anahtarlarini_yeni_atalarla_karsilastirir()
    {
        FamilyPropertyRow leafProp = Prop(Leaf, "boy");
        FamilyPropertyRow siblingProp = Prop(Sibling, "Boy");
        FamilyPropertyRow midProp = Prop(Mid, "renk");
        FamilyPropertyRow[] props = [leafProp, siblingProp, midProp];

        Assert.Equal(["boy"], FamilyPropertyResolver.FindMoveConflicts(Mid, Sibling, Nodes, props));
        Assert.Empty(FamilyPropertyResolver.FindMoveConflicts(Mid, Root, Nodes, props));
        Assert.Empty(FamilyPropertyResolver.FindMoveConflicts(Mid, null, Nodes, props));
    }

    [Fact]
    public void FindOrphanedOverrides_sahibi_yeni_zincirde_olmayan_kilmayi_bulur()
    {
        FamilyPropertyRow rootProp = Prop(Root, "boy");
        FamilyPropertyRow midProp = Prop(Mid, "renk");
        FamilyPropertyRow[] props = [rootProp, midProp];
        FamilyPropertyOverrideRow[] overrides =
        [
            new(Guid.NewGuid(), Mid, rootProp.Id, "1", null, null),
            new(Guid.NewGuid(), Leaf, midProp.Id, null, true, null),
        ];

        // Köke taşınınca kökteki özelliğin kılması sahipsiz kalır; alt ağaç içindeki kılma etkilenmez.
        Assert.Equal([rootProp.Name], FamilyPropertyResolver.FindOrphanedOverrides(Mid, null, Nodes, props, overrides));
        // Sahibi yeni zincirde kalıyorsa sorun yok.
        Assert.Empty(FamilyPropertyResolver.FindOrphanedOverrides(Mid, Sibling, Nodes, props, overrides));
        Assert.Equal([midProp.Name], FamilyPropertyResolver.FindOrphanedOverrides(Leaf, Root, Nodes, props, overrides));
    }

    [Fact]
    public void IsDescendant_kendisi_icin_yanlis_alt_icin_dogru()
    {
        Assert.True(FamilyPropertyResolver.IsDescendant(Leaf, Root, Nodes));
        Assert.False(FamilyPropertyResolver.IsDescendant(Root, Leaf, Nodes));
        Assert.False(FamilyPropertyResolver.IsDescendant(Leaf, Leaf, Nodes));
        Assert.False(FamilyPropertyResolver.IsDescendant(Leaf, Sibling, Nodes));
    }

    [Theory]
    [InlineData("Choice", "kirmizi", null, null, null, null)]
    [InlineData("Choice", "mor", null, null, null, FamilyValueError.NotInOptions)]
    [InlineData("Text", "abc", null, null, 3, null)]
    [InlineData("Text", "abcd", null, null, 3, FamilyValueError.TextLength)]
    [InlineData("Integer", "10", 1, 10, null, null)]
    [InlineData("Integer", "11", 1, 10, null, FamilyValueError.OutOfRange)]
    [InlineData("Integer", "0", 1, 10, null, FamilyValueError.OutOfRange)]
    [InlineData("Integer", "1.5", null, null, null, FamilyValueError.NotInteger)]
    [InlineData("Decimal", "1.2345", 0, 10, null, null)]
    [InlineData("Decimal", "1.23456", 0, 10, null, FamilyValueError.TooManyDecimals)]
    [InlineData("Decimal", "1,5", null, null, null, FamilyValueError.NotDecimal)]
    [InlineData("Decimal", "-0.5", 0, 10, null, FamilyValueError.OutOfRange)]
    [InlineData("YesNo", "true", null, null, null, null)]
    [InlineData("YesNo", "evet", null, null, null, FamilyValueError.NotYesNo)]
    [InlineData("Text", "", null, null, null, null)]
    [InlineData("Integer", null, 1, 2, null, null)]
    [InlineData("Bilinmeyen", "x", null, null, null, FamilyValueError.UnknownType)]
    public void ValidateValue_matrisi(string dataType, string? value, int? min, int? max, int? maxLength, FamilyValueError? expected)
    {
        FamilyValueError? actual = FamilyPropertyResolver.ValidateValue(dataType, value, min, max, maxLength, ["kirmizi", "mavi"]);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ValidateValue_metin_varsayilan_uzunlugu_uygular()
    {
        Assert.Null(FamilyPropertyResolver.ValidateValue("Text", new string('a', FamilyPropertyRules.DefaultMaxLength), null, null, null, []));
        Assert.Equal(FamilyValueError.TextLength, FamilyPropertyResolver.ValidateValue("Text", new string('a', FamilyPropertyRules.DefaultMaxLength + 1), null, null, null, []));
    }

    [Theory]
    [InlineData("Text", null, null, 100, null)]
    [InlineData("Text", null, null, 0, FamilyDefinitionError.MaxLengthRange)]
    [InlineData("Text", null, null, 2001, FamilyDefinitionError.MaxLengthRange)]
    [InlineData("Integer", null, null, 10, FamilyDefinitionError.MaxLengthNotAllowed)]
    [InlineData("Text", 1, null, null, FamilyDefinitionError.RangeNotAllowed)]
    [InlineData("YesNo", null, 5, null, FamilyDefinitionError.RangeNotAllowed)]
    [InlineData("Integer", 1, 5, null, null)]
    [InlineData("Integer", 5, 1, null, FamilyDefinitionError.MinGreaterThanMax)]
    [InlineData("Decimal", 1, 1, null, null)]
    [InlineData("Choice", null, null, null, null)]
    [InlineData("Bilinmeyen", null, null, null, FamilyDefinitionError.UnknownType)]
    public void ValidateDefinition_matrisi(string dataType, int? min, int? max, int? maxLength, FamilyDefinitionError? expected)
    {
        Assert.Equal(expected, FamilyPropertyResolver.ValidateDefinition(dataType, min, max, maxLength));
    }

    [Fact]
    public void ValidateDefinition_tam_sayida_kesirli_sinir_reddedilir()
    {
        Assert.Equal(FamilyDefinitionError.IntegerBoundNotWhole, FamilyPropertyResolver.ValidateDefinition("Integer", 1.5m, null, null));
        Assert.Null(FamilyPropertyResolver.ValidateDefinition("Decimal", 1.5m, 2.5m, null));
    }

    [Fact]
    public void Normalize_saklama_bicimini_uretir()
    {
        Assert.Equal("true", FamilyPropertyResolver.Normalize("YesNo", " TRUE "));
        Assert.Equal("12", FamilyPropertyResolver.Normalize("Integer", " 12 "));
        Assert.Equal("1.5", FamilyPropertyResolver.Normalize("Decimal", "1.5000"));
        Assert.Equal("abc", FamilyPropertyResolver.Normalize("Text", "  abc "));
    }
}

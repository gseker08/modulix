using Modulix.Core.Contracts.Modules;
using Modulix.Core.Modules;

namespace Modulix.Core.Tests.Modules;

/// <summary>ADR-0062: bölüm beyanının açılış doğrulaması ve kapatma kuralı (bilinmeyen anahtar, bağımlılık, bozuk değer).</summary>
public class ModuleFeatureTests
{
    private static readonly ModuleFeature Base = new("demo.base", "Temel", ["demo.a"], ["demo.a.read"], []);
    private static readonly ModuleFeature Extra = new("demo.extra", "Ek", ["demo.b"], ["demo.b.read"], ["demo.base"]);

    private static ModuleCatalog Catalog(params ModuleFeature[] features) => ModuleCatalog.Create(new DemoModule(features));

    [Fact]
    public void Entities_and_permissions_resolve_to_their_feature()
    {
        var catalog = Catalog(Base, Extra);
        Assert.Equal("demo.extra", catalog.FeatureOfEntity("demo.b"));
        Assert.Equal("demo.base", catalog.FeatureOfPermission("demo.a.read"));
        Assert.Null(catalog.FeatureOfEntity("demo.core"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_value_closes_nothing(string? value)
    {
        Assert.Empty(FeatureDependencyRules.Parse(value));
        Assert.Null(FeatureDependencyRules.Validate(Catalog(Base, Extra), "demo", value));
    }

    [Fact]
    public void An_unknown_feature_is_rejected()
    {
        Assert.NotNull(FeatureDependencyRules.Validate(Catalog(Base), "demo", "demo.nope"));
    }

    [Fact]
    public void Closing_a_feature_that_an_open_feature_needs_is_rejected_but_closing_both_is_fine()
    {
        var catalog = Catalog(Base, Extra);
        Assert.NotNull(FeatureDependencyRules.Validate(catalog, "demo", "demo.base"));
        Assert.Null(FeatureDependencyRules.Validate(catalog, "demo", "demo.base,demo.extra"));
        Assert.Null(FeatureDependencyRules.Validate(catalog, "demo", "demo.extra"));
    }

    [Fact]
    public void Invalid_declarations_stop_startup()
    {
        Assert.Throws<InvalidOperationException>(() => Catalog(Base, Base));
        Assert.Throws<InvalidOperationException>(() => Catalog(Base with { Key = "other.base" }));
        Assert.Throws<InvalidOperationException>(() => Catalog(Base, Extra with { EntityKeys = ["demo.a"] }));
        Assert.Throws<InvalidOperationException>(() => Catalog(Base with { Permissions = ["demo.unknown"] }));
        Assert.Throws<InvalidOperationException>(() => Catalog(Base with { DependsOn = ["demo.missing"] }));
        Assert.Throws<InvalidOperationException>(() => Catalog(Base with { DependsOn = ["demo.extra"] }, Extra));
    }

    [Fact]
    public void Format_is_sorted_and_distinct()
    {
        Assert.Equal("a,b", FeatureDependencyRules.Format(["b", "a", "b"]));
        Assert.Equal("demo", FeatureDependencyRules.ModuleOfSettingKey("demo.features.disabled"));
        Assert.Null(FeatureDependencyRules.ModuleOfSettingKey("demo.other"));
    }

    private sealed class DemoModule(params ModuleFeature[] features) : IModule
    {
        public string Key => "demo";

        public string DisplayName => "Demo";

        public IReadOnlyList<PermissionDefinition> Permissions { get; } =
            [new("demo.a.read", "A"), new("demo.b.read", "B")];

        public IReadOnlyList<ModuleFeature> OptionalFeatures => features;

        public IReadOnlyList<SettingDefinition> Settings { get; } =
            [new(FeatureDependencyRules.SettingKey("demo"), "Kapalı", "Demo", SettingType.Text)];
    }
}

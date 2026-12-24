using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Customization;
using Modulix.Core.Modules;
using Modulix.Core.Records;

namespace Modulix.Core.Tests.Modules;

/// <summary>
/// ADR-0062 dilim 3: kapalı bölümün türüne referans veren alanlar metadata'dan (lookup + bölüm beyanı) bulunur; form düzeninden ve
/// yazma değerlerinden süzülür. Test modülü kullanılır: kodda modüle özel koşul yoktur.
/// </summary>
public class FeatureFieldTests
{
    private static readonly ModuleFeature Base = new("demo.base", "Temel", ["demo.a"], ["demo.a.read"], []);
    private static readonly ModuleFeature Extra = new("demo.extra", "Ek", ["demo.b"], ["demo.b.read"], ["demo.base"]);

    private static ModuleCatalog Catalog() => ModuleCatalog.Create(new DemoModule());

    private static IReadOnlySet<string> Closed(params string[] features) => new HashSet<string>(features, StringComparer.Ordinal);

    [Fact]
    public void A_field_resolves_to_the_feature_of_the_entity_it_references()
    {
        var catalog = Catalog();
        Assert.Equal("demo.extra", catalog.FeatureOfField("demo.a", "bId"));
        Assert.Equal("demo.extra", catalog.FeatureOfField("demo.a", "BID"));
        Assert.Null(catalog.FeatureOfField("demo.a", "title"));
        Assert.Null(catalog.FeatureOfField("demo.a", "ownerId"));
        Assert.Null(catalog.FeatureOfField("demo.a", "coreId"));
        Assert.Null(catalog.FeatureOfField("demo.b", "bId"));
    }

    [Fact]
    public void Closed_field_keys_follow_the_closed_features()
    {
        var catalog = Catalog();
        Assert.Empty(catalog.ClosedFieldKeys("demo.a", Closed()));
        Assert.Empty(catalog.ClosedFieldKeys("demo.a", Closed("demo.other")));
        Assert.Equal(["bId"], catalog.ClosedFieldKeys("demo.a", Closed("demo.extra")));
        Assert.Empty(catalog.ClosedFieldKeys("demo.b", Closed("demo.extra")));
    }

    [Fact]
    public void A_field_with_targets_in_different_sections_is_not_tied_to_one_of_them()
    {
        var catalog = Catalog();
        Assert.Null(catalog.FeatureOfField("demo.a", "targetId"));
        Assert.DoesNotContain("targetId", catalog.ClosedFieldKeys("demo.a", Closed("demo.extra")));
    }

    [Fact]
    public void Layout_without_fields_drops_only_the_given_keys_case_insensitively()
    {
        var layout = new FormLayoutInfo(
            "demo.a", "A", [new FormTabLayout("genel", "Genel")], [new FormSectionLayout("temel", "Temel", null, "genel")],
            [Field("title"), Field("bId"), Field("coreId")], Customized: true, Version: 3);

        var result = FormLayoutRules.WithoutFields(layout, Closed("BID"));
        Assert.Equal(["title", "coreId"], result.Fields.Select(f => f.Key));
        Assert.Equal(3, result.Version);
        Assert.Same(layout, FormLayoutRules.WithoutFields(layout, Closed()));
    }

    [Fact]
    public void A_closed_required_field_drops_out_of_the_required_set()
    {
        var layout = new FormLayoutInfo(
            "demo.a", "A", [new FormTabLayout("genel", "Genel")], [new FormSectionLayout("temel", "Temel", null, "genel")],
            [Field("title"), Field("bId", required: true)], Customized: true, Version: 1);
        Assert.Contains("bId", FormLayoutRules.ExtraRequired(layout));
        Assert.DoesNotContain("bId", FormLayoutRules.ExtraRequired(FormLayoutRules.WithoutFields(layout, Closed("bId"))));
    }

    [Fact]
    public void Strip_removes_closed_keys_and_keeps_the_rest()
    {
        var values = new JsonObject { ["title"] = "x", ["bId"] = Guid.NewGuid().ToString(), ["coreId"] = Guid.NewGuid().ToString() };
        var kept = ClosedFeatureFields.Strip(values, Closed("bId"));
        Assert.False(kept.ContainsKey("bId"));
        Assert.True(kept.ContainsKey("title"));
        Assert.True(kept.ContainsKey("coreId"));
        Assert.True(values.ContainsKey("bId"));
        Assert.Same(values, ClosedFeatureFields.Strip(values, Closed()));
        Assert.Same(values, ClosedFeatureFields.Strip(values, Closed("other")));
    }

    [Theory]
    [InlineData(ExecutionSource.Api, true)]
    [InlineData(ExecutionSource.Import, true)]
    [InlineData(ExecutionSource.BackgroundJob, false)]
    public void Only_user_driven_sources_are_filtered(ExecutionSource source, bool applies) =>
        Assert.Equal(applies, ClosedFeatureFields.Applies(source));

    [Fact]
    public async Task The_write_filter_uses_the_catalog_and_the_closed_features_of_the_tenant()
    {
        var filter = new ClosedFeatureFields(Catalog(), new FakeFeatures("demo.extra"));
        var values = new JsonObject { ["title"] = "x", ["bId"] = "1" };

        var api = await filter.StripAsync("demo.a", ExecutionSource.Api, values, CancellationToken.None);
        Assert.False(api.ContainsKey("bId"));
        Assert.True(api.ContainsKey("title"));

        var system = await filter.StripAsync("demo.a", ExecutionSource.BackgroundJob, values, CancellationToken.None);
        Assert.True(system.ContainsKey("bId"));

        var open = new ClosedFeatureFields(Catalog(), new FakeFeatures());
        Assert.True((await open.StripAsync("demo.a", ExecutionSource.Api, values, CancellationToken.None)).ContainsKey("bId"));
    }

    private static FormFieldLayout Field(string key, bool required = false) =>
        new(key, key, "temel", 6, required, Visible: true, Fixed: false, IsCustom: false, DefaultRequired: false);

    private sealed class FakeFeatures(params string[] closed) : IFeatureAccess
    {
        private readonly HashSet<string> set = [.. closed];

        public Task<IReadOnlySet<string>> ClosedFeaturesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(set);

        public Task<bool> IsEntityOpenAsync(string entityKey, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> IsFeatureOpenAsync(string featureKey, CancellationToken cancellationToken) => Task.FromResult(!set.Contains(featureKey));

        public Task<IReadOnlySet<string>> UnlicensedFeaturesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

        public Task<IReadOnlySet<string>> ClosedPermissionsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    }

    private sealed class DemoModule : IModule
    {
        public string Key => "demo";

        public string DisplayName => "Demo";

        public IReadOnlyList<PermissionDefinition> Permissions { get; } = [new("demo.a.read", "A"), new("demo.b.read", "B")];

        public IReadOnlyList<ModuleFeature> OptionalFeatures => [Base, Extra];

        public IReadOnlyList<SettingDefinition> Settings { get; } =
            [new(FeatureDependencyRules.SettingKey("demo"), "Kapalı", "Demo", SettingType.Text)];

        public IReadOnlyList<LookupDefinition> Lookups { get; } =
        [
            new("demo.a.b", "demo.a", "bId", "B", LookupTargetKind.Record, "demo.b") { LabelFields = ["name"] },
            new("demo.a.core", "demo.a", "coreId", "Çekirdek", LookupTargetKind.Record, "demo.core") { LabelFields = ["name"] },
            new("demo.a.owner", "demo.a", "ownerId", "Sorumlu", LookupTargetKind.Member),
            new("demo.a.target-core", "demo.a", "targetId", "Hedef", LookupTargetKind.Record, "demo.core") { LabelFields = ["name"] },
            new("demo.a.target-b", "demo.a", "targetId", "Hedef", LookupTargetKind.Record, "demo.b") { LabelFields = ["name"] },
        ];
    }
}

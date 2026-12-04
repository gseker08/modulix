using Modulix.Core.Contracts.Modules;
using Modulix.Core.Modules;
using Modulix.Core.Platform;

namespace Modulix.Core.Tests.Modules;

/// <summary>ADR-0062 dilim 2: bölüm lisansının çözümü (istisna > plan > izinli), bağımlılık yayılımı ve tutarlılık denetimi.</summary>
public class FeatureLicenseRulesTests
{
    private static readonly ModuleFeature Base = new("demo.base", "Temel", ["demo.a"], ["demo.a.read"], []);
    private static readonly ModuleFeature Extra = new("demo.extra", "Ek", ["demo.b"], ["demo.b.read"], ["demo.base"]);
    private static readonly ModuleFeature Top = new("demo.top", "Üst", ["demo.c"], ["demo.c.read"], ["demo.extra"]);

    private static readonly ModuleCatalog Catalog = ModuleCatalog.Create(new DemoModule(Base, Extra, Top));

    private static readonly IReadOnlyDictionary<string, bool> NoOverrides = new Dictionary<string, bool>();

    private static IReadOnlySet<string> Set(params string[] keys) => keys.ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Plan_exclusion_makes_a_feature_unlicensed_only_with_a_subscription()
    {
        Assert.Equal(Set("demo.top"), FeatureLicenseRules.ResolveUnlicensed(Catalog, Set("demo.top"), true, NoOverrides));
        Assert.Empty(FeatureLicenseRules.ResolveUnlicensed(Catalog, Set("demo.top"), false, NoOverrides));
    }

    [Fact]
    public void Empty_inputs_leave_everything_licensed()
    {
        Assert.Empty(FeatureLicenseRules.ResolveUnlicensed(Catalog, Set(), true, NoOverrides));
    }

    [Fact]
    public void An_override_beats_the_plan_in_both_directions()
    {
        var allow = new Dictionary<string, bool> { ["demo.top"] = true };
        Assert.Empty(FeatureLicenseRules.ResolveUnlicensed(Catalog, Set("demo.top"), true, allow));

        var deny = new Dictionary<string, bool> { ["demo.top"] = false };
        Assert.Equal(Set("demo.top"), FeatureLicenseRules.ResolveUnlicensed(Catalog, Set(), true, deny));
    }

    [Fact]
    public void An_override_applies_even_without_a_subscription()
    {
        var deny = new Dictionary<string, bool> { ["demo.top"] = false };
        Assert.Equal(Set("demo.top"), FeatureLicenseRules.ResolveUnlicensed(Catalog, Set(), false, deny));
    }

    [Fact]
    public void An_unlicensed_dependency_propagates_along_the_chain()
    {
        Assert.Equal(
            Set("demo.base", "demo.extra", "demo.top"),
            FeatureLicenseRules.ResolveUnlicensed(Catalog, Set("demo.base"), true, NoOverrides));
        Assert.Equal(
            Set("demo.extra", "demo.top"),
            FeatureLicenseRules.ResolveUnlicensed(Catalog, Set("demo.extra"), true, NoOverrides));
    }

    [Fact]
    public void Allowing_a_feature_whose_dependency_is_unlicensed_still_resolves_to_unlicensed()
    {
        var allow = new Dictionary<string, bool> { ["demo.extra"] = true };
        Assert.Contains("demo.extra", FeatureLicenseRules.ResolveUnlicensed(Catalog, Set("demo.base"), true, allow));
    }

    [Fact]
    public void Unknown_keys_are_ignored()
    {
        Assert.Empty(FeatureLicenseRules.ResolveUnlicensed(Catalog, Set("demo.gone"), true, new Dictionary<string, bool> { ["demo.gone"] = false }));
    }

    [Fact]
    public void FindViolation_reports_a_licensed_feature_whose_dependency_is_unlicensed()
    {
        var violation = FeatureLicenseRules.FindViolation(Catalog, Set("demo.base"));
        Assert.NotNull(violation);
        Assert.Equal("demo.extra", violation.Feature.Key);
        Assert.Equal("demo.base", violation.Dependency.Key);
        Assert.Contains("Temel", FeatureLicenseRules.Describe(violation));
    }

    [Fact]
    public void FindViolation_accepts_a_consistent_set_and_a_pre_existing_violation()
    {
        Assert.Null(FeatureLicenseRules.FindViolation(Catalog, Set("demo.base", "demo.extra", "demo.top")));
        Assert.Null(FeatureLicenseRules.FindViolation(Catalog, Set()));

        var existing = FeatureLicenseRules.ViolatingFeatures(Catalog, Set("demo.base"));
        Assert.Equal(Set("demo.extra"), existing);
        Assert.Null(FeatureLicenseRules.FindViolation(Catalog, Set("demo.base"), existing));
    }

    [Fact]
    public void Validate_treats_unlicensed_features_as_closed()
    {
        // base kapatılıyor, extra açık kalıyor: normalde red; extra lisanssızsa kapalı sayılır ve kabul edilir.
        Assert.NotNull(FeatureDependencyRules.Validate(Catalog, "demo", "demo.base"));
        Assert.Null(FeatureDependencyRules.Validate(Catalog, "demo", "demo.base", Set("demo.extra", "demo.top")));
        // Tercihte lisanssız anahtar sessizce kabul edilir.
        Assert.Null(FeatureDependencyRules.Validate(Catalog, "demo", "demo.top", Set("demo.top")));
    }

    [Fact]
    public void Plan_excluded_features_are_replaced_and_limited_to_plan_modules()
    {
        var plan = new Plan("starter", "Başlangıç", ["demo"], null);
        plan.SetExcludedFeatures(["demo.top", "demo.extra", "other.x"], k => k.StartsWith("demo.", StringComparison.Ordinal));
        Assert.Equal(["demo.extra", "demo.top"], plan.ExcludedFeatures.Select(f => f.FeatureKey).Order(StringComparer.Ordinal));

        plan.SetExcludedFeatures(["demo.top"], _ => true);
        Assert.Equal(["demo.top"], plan.ExcludedFeatures.Select(f => f.FeatureKey));

        plan.SetExcludedFeatures(["demo.top"], _ => false);
        Assert.Empty(plan.ExcludedFeatures);
    }

    [Fact]
    public void An_override_needs_a_reason_within_the_limit_and_revoke_needs_one_too()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<ArgumentException>(() => new TenantFeatureOverride(Guid.NewGuid(), "demo.top", true, "  ", now));
        Assert.Throws<ArgumentException>(() => new TenantFeatureOverride(Guid.NewGuid(), "demo.top", true, new string('x', 501), now));

        var created = new TenantFeatureOverride(Guid.NewGuid(), "demo.top", false, " gerekçe ", now);
        Assert.Equal("gerekçe", created.Reason);
        Assert.Throws<ArgumentException>(() => created.Revoke(now, ""));
        created.Revoke(now, "bitti");
        Assert.NotNull(created.RevokedAt);
        Assert.Equal("bitti", created.RevokeReason);
    }

    private sealed class DemoModule(params ModuleFeature[] features) : IModule
    {
        public string Key => "demo";

        public string DisplayName => "Demo";

        public IReadOnlyList<PermissionDefinition> Permissions { get; } =
            [new("demo.a.read", "A"), new("demo.b.read", "B"), new("demo.c.read", "C")];

        public IReadOnlyList<ModuleFeature> OptionalFeatures => features;

        public IReadOnlyList<SettingDefinition> Settings { get; } =
            [new(FeatureDependencyRules.SettingKey("demo"), "Kapalı", "Demo", SettingType.Text)];
    }
}

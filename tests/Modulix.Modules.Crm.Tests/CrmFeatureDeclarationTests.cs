using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Crm;

namespace Modulix.Modules.Crm.Tests;

/// <summary>ADR-0062: CRM'in bölüm beyanı eksiksiz ve çekirdeği kapsamıyor; teklif fırsata sert bağlı değil.</summary>
public class CrmFeatureDeclarationTests
{
    private static readonly IModule Module = new CrmModule();

    [Fact]
    public void Three_features_are_declared_and_the_catalog_accepts_them()
    {
        Assert.Equal(["crm.leads", "crm.opportunities", "crm.quotes"], Module.OptionalFeatures.Select(f => f.Key).Order());
    }

    [Fact]
    public void Core_records_are_never_part_of_a_feature()
    {
        var entities = Module.OptionalFeatures.SelectMany(f => f.EntityKeys).ToHashSet();
        foreach (var core in new[]
        {
            CrmModule.Entities.Company, CrmModule.Entities.Contact, CrmModule.Entities.Activity, CrmModule.Entities.Product,
            CrmModule.Entities.PriceList, CrmModule.Entities.DiscountPolicy,
        })
        {
            Assert.DoesNotContain(core, entities);
        }
    }

    [Fact]
    public void Every_lead_opportunity_and_quote_permission_belongs_to_exactly_one_feature()
    {
        var owned = Module.OptionalFeatures.SelectMany(f => f.Permissions).ToList();
        Assert.Equal(owned.Count, owned.Distinct().Count());
        foreach (var permission in Module.Permissions.Select(p => p.Key).Where(k =>
                     k.StartsWith("crm.leads.") || k.StartsWith("crm.lead-") || k.StartsWith("crm.opportunities.") || k.StartsWith("crm.opportunity-")
                     || k.StartsWith("crm.quotes.") || k.StartsWith("crm.quote-")))
        {
            Assert.Contains(permission, owned);
        }
    }

    [Fact]
    public void Quotes_do_not_depend_on_opportunities_and_no_feature_has_a_hard_dependency()
    {
        Assert.All(Module.OptionalFeatures, f => Assert.Empty(f.DependsOn));
    }

    [Fact]
    public void The_preference_setting_is_declared()
    {
        Assert.Contains(Module.Settings, s => s.Key == "crm.features.disabled" && s.Key == CrmModule.SettingKeys.FeaturesDisabled);
    }
}

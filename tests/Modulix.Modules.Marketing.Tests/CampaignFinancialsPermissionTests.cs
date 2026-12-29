using Modulix.Core.Contracts.Modules;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Tests;

/// <summary>Kampanya bütçesi ve gerçekleşen maliyet "marketing.financials.read" iznine bağlıdır (siparişteki finans izni deseni).</summary>
public class CampaignFinancialsPermissionTests
{
    private static IModule Module => new MarketingModule();

    [Fact]
    public void Permission_is_defined_and_matches_the_shared_constant()
    {
        Assert.Equal("marketing.financials.read", MarketingModule.Permissions.FinancialsRead);
        Assert.Equal(MarketingAccess.FinancialsRead, MarketingModule.Permissions.FinancialsRead);
        Assert.Contains(Module.Permissions, p => p.Key == MarketingModule.Permissions.FinancialsRead);
    }

    [Fact]
    public void Every_role_template_that_reads_campaigns_also_gets_the_financial_permission()
    {
        Assert.All(
            Module.RoleTemplates.Where(t => t.Permissions.Contains(MarketingModule.Permissions.CampaignsRead)),
            t => Assert.Contains(MarketingModule.Permissions.FinancialsRead, t.Permissions));
    }

    [Fact]
    public void Budget_and_actual_cost_are_sensitive_but_the_currency_is_not()
    {
        // Kampanya ve kampanya etkinliği (planlama, dilim 6a) aynı izin ve alanlarla hassastır.
        // Üçüncü kayıt kampanya yanıtıdır: kayıtsız kişinin iletişim bilgisi alıcıları görme iznine bağlıdır.
        Assert.Equal(3, Module.SensitiveFields.Count);
        SensitiveFields response = Module.SensitiveFields.Single(f => f.EntityKey == MarketingModule.Entities.CampaignResponse);
        Assert.Equal(MarketingModule.Permissions.RecipientsRead, response.Permission);
        Assert.Equal(["guestEmail", "guestPhone"], response.Fields.Order(StringComparer.Ordinal));
        Assert.Equal(["actualCost", "budget"], Module.SensitiveFields.Single(f => f.EntityKey == MarketingModule.Entities.CampaignActivity).Fields.Order(StringComparer.Ordinal));
        var sensitive = Module.SensitiveFields.Single(f => f.EntityKey == MarketingModule.Entities.Campaign);

        Assert.Equal(MarketingModule.Entities.Campaign, sensitive.EntityKey);
        Assert.Equal(MarketingModule.Permissions.FinancialsRead, sensitive.Permission);
        Assert.Equal(["actualCost", "budget", "expectedRevenue", "miscCost"], sensitive.Fields.Order(StringComparer.Ordinal));
    }
}

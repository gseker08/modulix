using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Crm;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Hazır rol şablonları: şablonun verdiği bir yetenek, o yeteneğin ayrıca aradığı izni de taşır.</summary>
public class CrmRoleTemplateTests
{
    private static readonly IModule Module = new CrmModule();

    [Fact]
    public void A_template_that_runs_quick_campaigns_can_also_write_activities()
    {
        // Hızlı kampanya çalıştırmak aktivite yazma iznini de ister; yalnız çalıştırma izni veren şablon 403 alırdı.
        Assert.All(
            Module.RoleTemplates.Where(t => t.Permissions.Contains(CrmModule.Permissions.QuickCampaignsRun)),
            template => Assert.Contains(CrmModule.Permissions.ActivitiesWrite, template.Permissions));
    }

    [Fact]
    public void Sales_manager_writes_and_assigns_activities_but_not_core_records()
    {
        RoleTemplate manager = Assert.Single(Module.RoleTemplates, t => t.Key == "crm.sales-manager");
        Assert.Contains(CrmModule.Permissions.ActivitiesWrite, manager.Permissions);
        // Yönetici ekibine aktivite atar; temsilci yalnız kendine alır (atama izni temsilci şablonunda yoktur).
        Assert.Contains(CrmModule.Permissions.ActivitiesAssign, manager.Permissions);
        RoleTemplate rep = Assert.Single(Module.RoleTemplates, t => t.Key == "crm.sales-rep");
        Assert.DoesNotContain(CrmModule.Permissions.ActivitiesAssign, rep.Permissions);
        Assert.DoesNotContain(CrmModule.Permissions.CompaniesWrite, manager.Permissions);
        Assert.DoesNotContain(CrmModule.Permissions.OpportunitiesWrite, manager.Permissions);
        Assert.DoesNotContain(CrmModule.Permissions.ActivitiesViewPrivate, manager.Permissions);
    }
}

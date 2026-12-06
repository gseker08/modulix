using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>Güzergâh beyanları (veritabanı gerektirmez).</summary>
public class LogisticsLaneModuleTests
{
    private static readonly IModule Module = new LogisticsModule();

    [Fact]
    public void The_lane_form_is_multi_tabbed_with_required_fixed_fields_declared()
    {
        FormDefinition form = Assert.Single(LogisticsForms.All, f => f.EntityKey == LogisticsModule.Entities.Lane);

        Assert.True(form.Tabs.Count >= 3);
        Assert.Equal("genel", form.Tabs[0].Key);
        Assert.All(form.Tabs, tab => Assert.Contains(form.Sections, s => s.Tab == tab.Key));
        Assert.Contains(form.Sections, s => s.Key == FormDefinition.ExtrasSection);
        Assert.All(form.Fields, f => Assert.Contains(f.Span, FormSpans.Allowed));
        Assert.Contains(form.Fields, f => f.Key == "originCity" && f.Required);
        Assert.Contains(form.EntityKey, Module.CustomizableEntities.Select(c => c.EntityKey));
    }

    [Fact]
    public void Lanes_use_their_own_permissions_audit_and_party_reference()
    {
        AuditedEntity audited = Assert.Single(Module.AuditedEntities, a => a.EntityKey == LogisticsModule.Entities.Lane);

        Assert.Equal(LogisticsModule.Permissions.LanesRead, audited.ReadPermission);
        Assert.Contains(Module.SharedRecordAccess, a => a.EntityKey == SharedEntities.Party && a.ReadPermission == LogisticsModule.Permissions.LanesRead);
        Assert.Contains(Module.SharedRecordReferences, r => r.EntityKey == LogisticsModule.Entities.Lane && r.Field == "partyId");
        Assert.All(new[] { "logistics.operations", "logistics.manager" }, key =>
        {
            RoleTemplate template = Assert.Single(Module.RoleTemplates, t => t.Key == key);
            Assert.Contains(LogisticsModule.Permissions.LanesRead, template.Permissions);
            Assert.Contains(LogisticsModule.Permissions.LanesWrite, template.Permissions);
        });
        Assert.Contains(LogisticsLookupDefinitions.All, l => l.Key == LogisticsLookupDefinitions.LaneParty);
    }
}

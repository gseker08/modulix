using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;

namespace Modulix.Modules.Warehouse.Tests;

/// <summary>Rampa ve rampa randevusu tanımları: formlar, firma bağı ve rol şablonu (veritabanı gerektirmez).</summary>
public class DockDefinitionsTests
{
    private static readonly IModule Module = new WarehouseModule();

    [Fact]
    public void Dock_forms_are_tabbed_and_keep_required_fields_on_the_first_tab()
    {
        Assert.Equal(
            [WarehouseModule.Entities.Dock, WarehouseModule.Entities.DockAppointment],
            DockForms.All.Select(f => f.EntityKey));
        foreach (FormDefinition form in DockForms.All)
        {
            Assert.Contains(form, Module.Forms);
            Assert.Contains(Module.CustomizableEntities, c => c.EntityKey == form.EntityKey);
            Assert.True(form.Tabs.Count >= 2);
            Assert.Equal(FormDefinition.DefaultTab, form.Tabs[0].Key);
            Assert.All(form.Tabs, tab => Assert.Contains(form.Sections, s => s.Tab == tab.Key));
            Assert.Contains(form.Sections, s => s.Key == FormDefinition.ExtrasSection);
            Assert.All(form.Fields, f => Assert.Contains(f.Span, FormSpans.Allowed));
            Assert.All(form.Fields, f => Assert.Contains(form.Sections, s => s.Key == f.Section));

            HashSet<string> first = form.Sections.Where(s => s.Tab == form.Tabs[0].Key).Select(s => s.Key).ToHashSet();
            Assert.All(form.Fields.Where(f => f.Required), f => Assert.Contains(f.Section, first));
        }
    }

    [Fact]
    public void Form_fields_are_known_audited_fields_without_server_written_values()
    {
        foreach (FormDefinition form in DockForms.All)
        {
            AuditedEntity audited = Assert.Single(Module.AuditedEntities, a => a.EntityKey == form.EntityKey);
            Assert.All(form.Fields, f => Assert.Contains(f.Key, audited.Fields.Keys));
            Assert.DoesNotContain(form.Fields, f => f.Key is "status" or "endsAt" or "arrivedAt" or "dockedAt" or "completedAt");
        }
    }

    [Fact]
    public void Appointment_party_is_protected_and_readable_and_the_manager_role_has_the_permissions()
    {
        Assert.Contains(Module.SharedRecordReferences, r => r is { SharedEntityKey: SharedEntities.Party, Field: "partyId" }
            && r.EntityKey == WarehouseModule.Entities.DockAppointment);
        Assert.Contains(Module.SharedRecordAccess, a => a.ReadPermission == WarehouseModule.Permissions.AppointmentsRead && a.WritePermission is null);

        RoleTemplate manager = Assert.Single(Module.RoleTemplates, r => r.Key == "warehouse.manager");
        Assert.All(DockDefinitions.ManagerPermissions, p => Assert.Contains(p, manager.Permissions));

        // Şoför bilgisi kişisel veridir: yapay zekâ asistanına açılmaz.
        Assert.DoesNotContain(Module.AiReadableRecords, r => r.EntityKey == WarehouseModule.Entities.DockAppointment);
    }
}

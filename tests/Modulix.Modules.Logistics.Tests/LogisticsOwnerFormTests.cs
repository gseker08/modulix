using Modulix.Core.Contracts.Modules;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>Talep, sevkiyat ve sefer formunda sorumlu alanı (ADR-0078) ilk sekmededir ve aynı kayıt için üye lookup'ı vardır.</summary>
public class LogisticsOwnerFormTests
{
    [Theory]
    [InlineData(LogisticsModule.Entities.TransportRequest)]
    [InlineData(LogisticsModule.Entities.Shipment)]
    [InlineData(LogisticsModule.Entities.Trip)]
    public void The_form_places_the_owner_on_the_first_of_several_tabs(string entity)
    {
        var form = Assert.Single(LogisticsForms.All, f => f.EntityKey == entity);
        var field = Assert.Single(form.Fields, f => f.Key == "ownerId");

        Assert.True(form.Tabs.Count >= 2);
        Assert.Equal(form.Tabs[0].Key, form.Sections.Single(s => s.Key == field.Section).Tab);
        var lookup = Assert.Single(LogisticsLookupDefinitions.All, l => l.Key == entity + ".owner");
        Assert.Equal(LookupTargetKind.Member, lookup.Kind);
    }
}

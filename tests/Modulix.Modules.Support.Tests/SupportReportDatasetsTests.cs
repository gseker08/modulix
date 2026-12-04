using System.Reflection;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Modules;
using Modulix.Modules.Support.Records;
using Modulix.Modules.Support.Reporting;

namespace Modulix.Modules.Support.Tests;

/// <summary>ADR-0054 dilim 4b: destek talepleri veri kümesi katalog doğrulamasından geçer; türetilmiş sütunlar ve depo süzgeçleri tutarlıdır.</summary>
public class SupportReportDatasetsTests
{
    private static DatasetDefinition Dataset => SupportReportDatasets.Reporting.Datasets.Single();

    [Fact]
    public void Catalog_accepts_the_dataset_with_its_ready_reports_and_link()
    {
        var catalog = ModuleCatalog.Create(new SupportModule());

        var (moduleKey, dataset) = catalog.FindDataset("support.tickets")!.Value;

        Assert.Equal("support", moduleKey);
        Assert.Equal(SupportModule.Entities.Ticket, dataset.EntityKey);
        Assert.Equal(3, dataset.ReadyReports.Count);
        Assert.Contains(catalog.ReportLinks, l => l.Link.Permission == SupportModule.Permissions.ReportsRead);
    }

    [Fact]
    public void Owner_breakdown_columns_derive_from_the_owner_column()
    {
        foreach (var field in new[] { "ownerUnit", "ownerTopUnit", "ownerTeam" })
        {
            Assert.Equal("ownerId", Dataset.Columns.Single(c => c.Field == field).DerivedFrom);
        }

        Assert.Equal(1, Dataset.Columns.Single(c => c.Field == "ownerTopUnit").RollUpToDepth);
        Assert.Equal(DatasetColumnKind.Team, Dataset.Columns.Single(c => c.Field == "ownerTeam").Kind);
    }

    [Fact]
    public void Every_store_filter_exists_in_the_ticket_record_stores_filters_and_every_column_is_a_store_field_or_derived()
    {
        var store = new SupportTicketRecordStore(null!);
        var filters = (System.Collections.IDictionary)store.GetType().GetProperty("Filters", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!;
        var fields = ((System.Collections.IEnumerable)store.GetType().GetProperty("Fields", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!)
            .Cast<object>().Select(f => (string)f.GetType().GetProperty("Name")!.GetValue(f)!).ToHashSet();

        foreach (var column in Dataset.Columns)
        {
            foreach (var name in new[] { column.StoreFilter, column.StoreFilterFrom, column.StoreFilterTo }.OfType<string>())
            {
                Assert.True(filters.Contains(name), $"'{name}' süzgeci ({column.Field}) depoda yok.");
            }

            Assert.True(column.DerivedFrom is not null || fields.Contains(column.Field), $"'{column.Field}' kayıt alanı değil.");
        }
    }

    [Fact]
    public void Status_priority_and_channel_options_cover_every_domain_value()
    {
        var options = (string field) => Dataset.Columns.Single(c => c.Field == field).Options!.Select(o => o.Key).ToList();

        Assert.Equal(Lifecycle.TicketStatus.All.Order(), options("status").Order());
        Assert.Equal(Lifecycle.TicketPriority.All.Order(), options("priority").Order());
        Assert.Equal(Lifecycle.TicketChannels.All.Order(), options("channel").Order());
        Assert.Equal(Lifecycle.TicketLevel.All.Order(), options("impact").Order());
    }

    [Fact]
    public void Open_status_filter_matches_the_domain_rule()
    {
        var open = Dataset.ReadyReports.Single(r => r.Key == "support.tickets.open-by-unit").Spec.Filters.Single().Values!;

        Assert.Equal(Lifecycle.TicketStatus.All.Where(Lifecycle.TicketStatus.IsOpen).Order(), open.Order());
    }
}

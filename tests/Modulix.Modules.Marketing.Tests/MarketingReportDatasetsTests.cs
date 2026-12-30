using System.Reflection;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Records;
using Modulix.Modules.Marketing.Reporting;

namespace Modulix.Modules.Marketing.Tests;

/// <summary>ADR-0054 dilim 4b: kampanyalar ve etkinlikler veri kümesi katalog doğrulamasından geçer; türetilmiş sütunlar, depo süzgeçleri ve seçenekler tutarlıdır.</summary>
public class MarketingReportDatasetsTests
{
    private static DatasetDefinition Dataset => MarketingReportDatasets.Reporting.Datasets.Single(d => d.Key == MarketingReportDatasets.Campaigns);

    // Tam katalog doğrulaması (CRM modülü gerekir) mimari ve entegrasyon testlerinde, ana makinede yapılır; burada modülün beyanı denetlenir.
    [Fact]
    public void Module_declares_the_dataset_with_its_ready_reports()
    {
        var dataset = ((IModule)new MarketingModule()).Reports.Datasets.Single(d => d.Key == MarketingReportDatasets.Campaigns);

        Assert.Equal("marketing.campaigns", dataset.Key);
        Assert.Equal(MarketingModule.Entities.Campaign, dataset.EntityKey);
        Assert.Equal(3, dataset.ReadyReports.Count);
        Assert.All(dataset.ReadyReports, r => Assert.Equal(dataset.Key, r.Spec.Dataset));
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
    public void Every_store_filter_exists_in_the_campaign_record_stores_filters_and_every_column_is_a_store_field_or_derived()
    {
        var store = new CampaignRecordStore(null!, null!);
        var filters = (System.Collections.IDictionary)store.GetType().GetProperty("Filters", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!;
        var fields = ((System.Collections.IEnumerable)store.GetType().GetProperty("Fields", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!)
            .Cast<object>().Select(f => (string)f.GetType().GetProperty("Name")!.GetValue(f)!).ToHashSet();

        foreach (var column in Dataset.Columns)
        {
            foreach (var name in new[] { column.StoreFilter, column.StoreFilterFrom, column.StoreFilterTo }.OfType<string>())
            {
                Assert.True(filters.Contains(name), $"'{name}' süzgeci ({column.Field}) depoda yok.");
            }

            // "actualCost" saklanmaz: depo okumada toplam maliyet olarak hesaplayıp ekler.
            Assert.True(column.DerivedFrom is not null || column.Field == "actualCost" || fields.Contains(column.Field), $"'{column.Field}' kayıt alanı değil.");
        }
    }

    [Fact]
    public void Status_and_target_options_cover_every_domain_value()
    {
        var options = (string field) => Dataset.Columns.Single(c => c.Field == field).Options!.Select(o => o.Key).ToList();

        Assert.Equal(CampaignStatuses.All.Order(), options("status").Order());
        Assert.Equal(SegmentTargets.All.Order(), options("target").Order());
        Assert.Equal(["Email", "Phone", "Sms", "WhatsApp"], options("channel").Order());
    }

    [Fact]
    public void Activity_dataset_filters_exist_and_amounts_are_never_aggregated()
    {
        var dataset = MarketingReportDatasets.Reporting.Datasets.Single(d => d.Key == MarketingReportDatasets.CampaignActivities);
        var store = new CampaignActivityRecordStore(null!);
        var filters = (System.Collections.IDictionary)store.GetType().GetProperty("Filters", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!;
        var fields = ((System.Collections.IEnumerable)store.GetType().GetProperty("Fields", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!)
            .Cast<object>().Select(f => (string)f.GetType().GetProperty("Name")!.GetValue(f)!).ToHashSet();

        Assert.Equal(MarketingModule.Entities.CampaignActivity, dataset.EntityKey);
        Assert.All(dataset.Columns, c => Assert.Contains(c.Field, fields));
        Assert.All(dataset.Columns.Where(c => c.StoreFilter is not null), c => Assert.True(filters.Contains(c.StoreFilter!)));
        Assert.All(dataset.Columns.Where(c => c.Field is "budget" or "actualCost"), c => Assert.False(c.Use.HasFlag(ColumnUse.Measure)));
        Assert.Equal(CampaignActivityStatuses.All.Order(), dataset.Columns.Single(c => c.Field == "status").Options!.Select(o => o.Key).Order());
        Assert.Equal(CampaignActivityChannels.All.Order(), dataset.Columns.Single(c => c.Field == "channel").Options!.Select(o => o.Key).Order());
    }

    [Fact]
    public void Money_columns_use_the_cost_currency()
    {
        Assert.All(Dataset.Columns.Where(c => c.Kind == DatasetColumnKind.Money), c => Assert.Equal("costCurrency", c.CurrencyField));
    }
}

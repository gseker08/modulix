using System.Reflection;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Modules;
using Modulix.Modules.Contracts.Lifecycle;
using Modulix.Modules.Contracts.Records;
using Modulix.Modules.Contracts.Reporting;

namespace Modulix.Modules.Contracts.Tests;

/// <summary>ADR-0054 dilim 4b: sözleşmeler veri kümesi katalog doğrulamasından geçer; türetilmiş sütunlar, depo süzgeçleri ve hassas alanlar tutarlıdır.</summary>
public class ContractsReportDatasetsTests
{
    private static DatasetDefinition Dataset => ContractsReportDatasets.Reporting.Datasets.Single();

    [Fact]
    public void Catalog_accepts_the_dataset_with_its_ready_reports()
    {
        var catalog = ModuleCatalog.Create(new ContractsModule());

        var (moduleKey, dataset) = catalog.FindDataset("contracts.contracts")!.Value;

        Assert.Equal("contracts", moduleKey);
        Assert.Equal(ContractsModule.Entities.Contract, dataset.EntityKey);
        Assert.Equal(3, dataset.ReadyReports.Count);
    }

    [Fact]
    public void Owner_breakdown_columns_derive_from_the_owner_column()
    {
        foreach (var field in new[] { "ownerUnit", "ownerTopUnit", "ownerTeam" })
        {
            Assert.Equal("ownerId", Dataset.Columns.Single(c => c.Field == field).DerivedFrom);
        }

        Assert.Equal(1, Dataset.Columns.Single(c => c.Field == "ownerTopUnit").RollUpToDepth);
    }

    [Fact]
    public void Every_store_filter_exists_in_the_contract_record_stores_filters_and_every_column_is_a_store_field_or_derived()
    {
        var store = new ContractRecordStore(null!);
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
    public void Status_options_cover_every_domain_value_and_money_columns_are_the_sensitive_fields()
    {
        var options = (string field) => Dataset.Columns.Single(c => c.Field == field).Options!.Select(o => o.Key).Order().ToList();

        Assert.Equal(PreparationStatus.All.Order(), options("preparationStatus"));
        Assert.Equal(ApprovalStatus.All.Order(), options("approvalStatus"));
        Assert.Equal(SignatureStatus.All.Order(), options("signatureStatus"));
        Assert.Equal(EffectiveStatus.All.Order(), options("effectiveStatus"));
        Assert.Equal(RenewalMode.All.Order(), options("renewalMode"));
        Assert.Equal(Confidentiality.All.Order(), options("confidentiality"));
        Assert.Equal(RiskLevel.All.Order(), options("riskLevel"));

        // Hassas alanlar boru hattınca gizlenir; veri kümesi bunları ek bir bildirimle taşımaz, yalnız sütun olarak sunar.
        var sensitive = ((Modulix.Core.Contracts.Modules.IModule)new ContractsModule()).SensitiveFields.Single(f => f.EntityKey == ContractsModule.Entities.Contract).Fields;
        Assert.All(Dataset.Columns.Where(c => c.Kind == DatasetColumnKind.Money), c => Assert.Contains(c.Field, sensitive));
    }

    [Fact]
    public void Binding_status_filter_matches_the_domain_rule()
    {
        var binding = Dataset.ReadyReports.Single(r => r.Key == "contracts.contracts.active-by-unit").Spec.Filters.Single().Values!;

        Assert.Equal(EffectiveStatus.All.Where(EffectiveStatus.IsBinding).Order(), binding.Order());
    }
}

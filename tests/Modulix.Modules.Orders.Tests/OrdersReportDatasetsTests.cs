using System.Reflection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Modules;
using Modulix.Modules.Orders.Lifecycle;
using Modulix.Modules.Orders.Records;
using Modulix.Modules.Orders.Reporting;

namespace Modulix.Modules.Orders.Tests;

/// <summary>ADR-0054 dilim 4b: siparişler veri kümesi katalog doğrulamasından geçer; türetilmiş sütunlar, depo süzgeçleri ve seçenekler tutarlıdır.</summary>
public class OrdersReportDatasetsTests
{
    private static DatasetDefinition Dataset => OrdersReportDatasets.Reporting.Datasets.Single();

    [Fact]
    public void Catalog_accepts_the_dataset_with_its_ready_reports()
    {
        // Sipariş modülü Lojistik iş olaylarına abonedir (ADR-0039): katalog yayıncı modülün taslağını da ister.
        var catalog = ModuleCatalog.Create(new OrdersModule(), new LogisticsStub(), new WarehouseStub());

        var (moduleKey, dataset) = catalog.FindDataset("orders.orders")!.Value;

        Assert.Equal("orders", moduleKey);
        Assert.Equal(OrdersModule.Entities.Order, dataset.EntityKey);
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
        Assert.Equal(DatasetColumnKind.Team, Dataset.Columns.Single(c => c.Field == "ownerTeam").Kind);
    }

    [Fact]
    public void Every_store_filter_exists_in_the_order_record_stores_filters_and_every_column_is_a_store_field_or_derived()
    {
        var store = new OrderRecordStore(null!);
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
    public void Status_options_cover_every_domain_value()
    {
        var options = (string field) => Dataset.Columns.Single(c => c.Field == field).Options!.Select(o => o.Key).ToList();

        Assert.Equal(OrderStatus.All.Order(), options("status").Order());
        Assert.Equal(HandoverStatus.All.Order(), options("handoverStatus").Order());
        Assert.Equal(FulfillmentStatus.All.Order(), options("fulfillmentStatus").Order());
        Assert.Equal(ConversionMode.All.Order(), options("conversionMode").Order());
    }

    [Fact]
    public void Quote_source_columns_are_not_part_of_the_dataset_and_money_columns_use_the_order_currency()
    {
        Assert.DoesNotContain(Dataset.Columns, c => c.Field.StartsWith("sourceQuote", StringComparison.Ordinal));
        Assert.All(Dataset.Columns.Where(c => c.Kind == DatasetColumnKind.Money), c => Assert.Equal("currency", c.CurrencyField));
    }

    private sealed class WarehouseStub : IModule
    {
        public string Key => "warehouse";

        public string DisplayName => "Depo";

        IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
            [new("warehouse.stock-movement", "Stok hareketi", "warehouse.movements.read", new Dictionary<string, string> { ["quantity"] = "Miktar" })];

        IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } = [new("warehouse.movements.read", "Stok hareketi", "Depo")];

        IReadOnlyList<BusinessEventDefinition> IModule.BusinessEvents { get; } =
        [
            new("warehouse.stock.order-issued", 1, "warehouse.stock-movement", "Çıkış", ["quantity"]),
            new("warehouse.stock.order-issue-reversed", 1, "warehouse.stock-movement", "Geri alma", ["quantity"]),
        ];

        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
        {
        }
    }

    private sealed class LogisticsStub : IModule
    {
        public string Key => "logistics";

        public string DisplayName => "Lojistik";

        IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
            [new("logistics.shipment", "Sevkiyat", "logistics.shipments.read", new Dictionary<string, string> { ["status"] = "Durum" })];

        IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } = [new("logistics.shipments.read", "Sevkiyat", "Lojistik")];

        IReadOnlyList<BusinessEventDefinition> IModule.BusinessEvents { get; } =
        [
            new("logistics.shipment.delivered", 1, "logistics.shipment", "Teslim", ["outcome"]),
            new("logistics.shipment.delivery-failed", 1, "logistics.shipment", "Teslim edilemedi", ["outcome"]),
        ];

        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
        {
        }
    }
}

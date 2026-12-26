using Modulix.Modules.Orders.Domain;
using Modulix.Modules.Orders.Lifecycle;

namespace Modulix.Modules.Orders.Tests;

/// <summary>Teslimata göre faturalanabilecek en çok miktarın saf hesabı.</summary>
public class DeliveredBillingLimitsTests
{
    private static SalesOrderLine Line(string kind, decimal quantity, decimal delivered = 0m, decimal cancelled = 0m, Guid? parent = null) => new()
    {
        Kind = kind,
        Quantity = quantity,
        DeliveredQuantity = delivered,
        CancelledQuantity = cancelled,
        IsCancelled = cancelled >= quantity,
        SourceQuoteLineKey = Guid.NewGuid(),
        ParentSourceLineKey = parent,
    };

    [Fact]
    public void Product_line_is_limited_by_delivered_quantity_and_other_kinds_are_not_limited()
    {
        SalesOrderLine product = Line(LineKinds.Product, 10m, delivered: 4m);
        SalesOrderLine[] others = [Line(LineKinds.Service, 1m), Line(LineKinds.Expense, 1m), Line(LineKinds.Free, 1m), Line(LineKinds.Package, 1m)];

        var limits = DeliveredBillingLimits.Calculate([product, .. others]);

        Assert.Equal(4m, Assert.Single(limits).Value);
        Assert.True(limits.ContainsKey(product.Id));
    }

    [Fact]
    public void Package_limit_follows_the_least_delivered_product_component_rounded_down()
    {
        SalesOrderLine package = Line(LineKinds.Package, 3m);
        Guid key = package.SourceQuoteLineKey;

        // Oranlar 2/3 ve 5/9: en düşüğü 3 x 5/9 = 1,6666...; hizmet bileşeni ve tamamen iptal edilen ürün bileşeni sayılmaz.
        var limits = DeliveredBillingLimits.Calculate(
        [
            package,
            Line(LineKinds.Product, 3m, delivered: 2m, parent: key),
            Line(LineKinds.Product, 9m, delivered: 5m, parent: key),
            Line(LineKinds.Service, 3m, parent: key),
            Line(LineKinds.Product, 3m, cancelled: 3m, parent: key),
        ]);

        Assert.Equal(1.6666m, limits[package.Id]);
    }

    [Fact]
    public void Package_limit_uses_effective_quantities()
    {
        SalesOrderLine package = Line(LineKinds.Package, 10m, cancelled: 5m);

        var limits = DeliveredBillingLimits.Calculate([package, Line(LineKinds.Product, 20m, delivered: 10m, cancelled: 10m, parent: package.SourceQuoteLineKey)]);

        Assert.Equal(5m, limits[package.Id]);
    }

    [Theory]
    [InlineData(4, 0, 4)] // Üst kalem tek başına teslim edildi.
    [InlineData(3, 10, 5)] // İkisi de kısmi: bileşen oranı büyük.
    [InlineData(7, 10, 7)] // İkisi de kısmi: üst kalemin teslimi büyük.
    public void Deliverable_parent_takes_the_greater_of_its_own_delivery_and_the_component_ratio(int parentDelivered, int componentDelivered, int expected)
    {
        SalesOrderLine parent = Line(LineKinds.Product, 10m, delivered: parentDelivered);

        var limits = DeliveredBillingLimits.Calculate([parent, Line(LineKinds.Product, 20m, delivered: componentDelivered, parent: parent.SourceQuoteLineKey)]);

        Assert.Equal(expected, limits[parent.Id]);
    }
}

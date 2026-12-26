using Modulix.Modules.Accounting.Records;
using Modulix.Modules.Orders.Contracts.Billing;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>Siparişten faturada teslim sınırının saf hesabı.</summary>
public class DeliveredOnlyBillingTests
{
    private static BillableOrderLine Line(decimal quantity, decimal? delivered) =>
        new(Guid.NewGuid(), 1, "Kalem", null, null, quantity, 100m, 20m, null, true) { DeliveredLimit = delivered };

    [Theory]
    [InlineData(false, 10, 4, 10)]
    [InlineData(true, 10, 4, 4)]
    [InlineData(true, 10, 0, 0)]
    [InlineData(true, 10, 12, 10)]
    [InlineData(true, 10, null, 10)]
    public void Limit_is_the_smaller_of_ordered_and_delivered_only_when_the_setting_is_on(bool deliveredOnly, int quantity, int? delivered, int expected)
    {
        BillableOrderLine line = Line(quantity, delivered);

        Assert.Equal(expected, DeliveredOnlyBilling.Limits([line], deliveredOnly)[line.Id]);
    }
}

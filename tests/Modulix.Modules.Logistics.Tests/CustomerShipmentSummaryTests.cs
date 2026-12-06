using Modulix.Modules.Logistics.Customers;
using Modulix.Modules.Logistics.Dashboard;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>Müşteri sevkiyat özetinin saf kuralları: yüzde yuvarlaması ve panoyla ortak açık sevkiyat durumları.</summary>
public class CustomerShipmentSummaryTests
{
    [Theory]
    [InlineData(3, 5, 60.0)]
    [InlineData(1, 2, 50.0)]
    [InlineData(1, 3, 33.3)]
    [InlineData(2, 3, 66.7)]
    [InlineData(0, 4, 0.0)]
    public void Success_percent_is_rounded_to_one_decimal(int delivered, int total, double expected) =>
        Assert.Equal((decimal)expected, CustomerShipmentSummaryService.SuccessPercent(delivered, total));

    [Fact]
    public void Open_statuses_are_shared_with_the_dashboard() =>
        Assert.Equal(
            [Shipment.Statuses.Pending, Shipment.Statuses.Planned, Shipment.Statuses.Loading, Shipment.Statuses.InTransit],
            LogisticsDashboardService.OpenShipments);
}

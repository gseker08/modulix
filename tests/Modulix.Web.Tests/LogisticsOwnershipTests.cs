using System.Text.Json.Nodes;
using Modulix.Shared.Records;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Lojistik kayıt kapsamı ekran yardımcıları: "Benim" görünümünün sorgusu ve seferde gizli sevkiyat satırı.</summary>
public class LogisticsOwnershipTests
{
    private static RecordResponse Shipment(string status) =>
        new("logistics.shipment", Guid.NewGuid(), 1, new JsonObject { ["status"] = status });

    [Fact]
    public void Query_asks_for_the_current_users_records_only_in_the_mine_view()
    {
        Assert.Equal("&ownerId=me", LogisticsOwnership.Query(true));
        Assert.Equal(string.Empty, LogisticsOwnership.Query(false));
    }

    [Fact]
    public void Hidden_shipments_are_the_checked_count_minus_visible_ones_that_are_not_cancelled()
    {
        Assert.Equal(2, LogisticsOwnership.HiddenShipments(3, [Shipment("planned"), Shipment("cancelled")]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    public void Hidden_shipments_are_zero_without_a_positive_difference(int? total)
    {
        Assert.Equal(0, LogisticsOwnership.HiddenShipments(total, [Shipment("planned")]));
    }
}

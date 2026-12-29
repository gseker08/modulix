using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Ana sayfa: depo doluluğu kartının oran kuralları ve satış hunisinin çubuk tonları.</summary>
public class HomeDashboardTests
{
    [Theory]
    [InlineData(84, 100, false)]
    [InlineData(85, 100, true)]
    [InlineData(0, 0, false)]
    public void HighOccupancy_StartsAtThreshold(int occupied, int locations, bool expected)
    {
        Assert.Equal(expected, WarehouseLabels.IsHighOccupancy(occupied, locations));
    }

    [Fact]
    public void Occupancy_WithoutLocations_IsDashAndEmpty()
    {
        Assert.Equal("—", WarehouseLabels.Percent(0, 0));
        Assert.Equal(0m, WarehouseLabels.FillHeight(0, 0, 72m));
    }

    [Fact]
    public void FillHeight_IsProportional()
    {
        Assert.Equal(36m, WarehouseLabels.FillHeight(5, 10, 72m));
        Assert.Equal("%50", WarehouseLabels.Percent(5, 10));
    }

    [Fact]
    public void FunnelTones_FollowStageCategory()
    {
        IReadOnlyList<string> tones = FunnelTones.For(
            [null, null, null, CrmLists.StageCategories.Won, CrmLists.StageCategories.Lost]);

        Assert.Equal(["chart-bg-c1", "chart-bg-c1", "chart-bg-c0", "bar-fill-won", "chart-bg-c5"], tones);
    }
}

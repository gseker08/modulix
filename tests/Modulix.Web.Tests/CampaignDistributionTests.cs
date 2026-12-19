using Modulix.Shared.Marketing;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

public sealed class CampaignDistributionTests
{
    [Theory]
    [InlineData("Company", "company")]
    [InlineData("Person", "contact")]
    [InlineData("Lead", "lead")]
    [InlineData("Product", null)]
    [InlineData(null, null)]
    public void QuickTargetType_MapsSegmentTarget(string? target, string? expected)
        => Assert.Equal(expected, CampaignDistribution.QuickTargetType(target));

    [Theory]
    [InlineData("Proposed", true)]
    [InlineData("InProgress", true)]
    [InlineData("Done", false)]
    [InlineData("Cancelled", false)]
    public void CanDistribute_ExcludesFinished(string status, bool expected)
        => Assert.Equal(expected, CampaignDistribution.CanDistribute(status));

    [Fact]
    public void FirstErrors_LimitsCount()
    {
        DistributeResult result = new(0, 0, 0, 7, Enumerable.Range(1, 7).Select(i => $"e{i}").ToList(), DateTimeOffset.UtcNow);
        Assert.Equal(3, CampaignDistribution.FirstErrors(result, 3).Count);
    }
}

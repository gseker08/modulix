using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Tests;

/// <summary>Kampanya durumunun neye izin verdiği: kapalı durumlar çalıştırmayı, dondurmayı ve dağıtımı engeller; düzenleme yalnız arşivde kilitlidir.</summary>
public class CampaignStatusRulesTests
{
    [Theory]
    [InlineData("Proposed", true, true, true)]
    [InlineData("ReadyToLaunch", true, true, true)]
    [InlineData("Launched", true, true, true)]
    [InlineData("Suspended", false, true, false)]
    [InlineData("Completed", false, false, false)]
    [InlineData("Cancelled", false, false, false)]
    [InlineData("Archived", false, false, false)]
    public void Status_decides_running_freezing_and_distribution(string status, bool run, bool freeze, bool distribute)
    {
        Assert.Equal(run, CampaignStatusRules.CanRun(status, isTemplate: false));
        Assert.Equal(freeze, CampaignStatusRules.CanFreeze(status, isTemplate: false));
        Assert.Equal(distribute, CampaignStatusRules.CanDistribute(status, isTemplate: false));
        Assert.False(CampaignStatusRules.CanRun(status, isTemplate: true));
        Assert.False(CampaignStatusRules.CanFreeze(status, isTemplate: true));
        Assert.False(CampaignStatusRules.CanDistribute(status, isTemplate: true));
        Assert.Equal(status == "Archived", CampaignStatusRules.IsLocked(status));
        Assert.Equal(status != "Archived", CampaignStatusRules.IsOpen(status));
    }

    [Fact]
    public void Legacy_draft_counts_as_proposed()
    {
        Assert.Equal("Proposed", CampaignStatusRules.Normalize("Draft"));
        Assert.True(CampaignStatusRules.IsOpen("Draft"));
        Assert.DoesNotContain("Draft", CampaignStatuses.All);
        Assert.DoesNotContain("Archived", CampaignStatusRules.Open);
    }
}

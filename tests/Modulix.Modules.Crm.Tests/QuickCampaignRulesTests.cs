using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Hızlı kampanya saf kuralları: tür eşlemesi, kip/hedef türü kümeleri ve sınırlar (veritabanı gerektirmez).</summary>
public class QuickCampaignRulesTests
{
    [Theory]
    [InlineData("call", "Call")]
    [InlineData("task", "Task")]
    [InlineData("meeting", "Meeting")]
    [InlineData("email", "Email")]
    public void Valid_types_map_to_activity_types(string type, string expected) =>
        Assert.Equal(expected, QuickCampaignActivityType.ToActivityType(type));

    [Theory]
    [InlineData("")]
    [InlineData("Call")]
    [InlineData("sms")]
    public void Unknown_types_are_rejected(string type) =>
        Assert.Null(QuickCampaignActivityType.ToActivityType(type));

    [Fact]
    public void Owner_modes_and_target_types_are_closed_sets()
    {
        Assert.Equal(["me", "record-owner", "user"], QuickCampaignOwnerMode.All);
        Assert.Equal(["company", "contact", "lead"], QuickCampaignTargetType.All);
        Assert.Equal(["Completed", "Partial"], QuickCampaignStatus.All);
        Assert.Equal(200, QuickCampaign.MaxTargets);
    }
}

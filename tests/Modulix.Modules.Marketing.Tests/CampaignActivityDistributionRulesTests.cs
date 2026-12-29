using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Modules.Marketing.Distribution;
using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Tests;

/// <summary>Etkinlik dağıtımının saf kuralları (dilim 6b): kanal eşlemesi ve sözleşme varsayılanları.</summary>
public class CampaignActivityDistributionRulesTests
{
    [Theory]
    [InlineData(CampaignActivityChannels.Phone, "Call")]
    [InlineData(CampaignActivityChannels.Email, "Email")]
    [InlineData(CampaignActivityChannels.Appointment, "Meeting")]
    [InlineData(CampaignActivityChannels.Letter, "Task")]
    [InlineData(CampaignActivityChannels.Other, null)]
    [InlineData(null, null)]
    public void Activity_channel_maps_to_the_crm_activity_type(string? channel, string? expected) =>
        Assert.Equal(expected, CampaignActivityDistributor.ActivityTypeFor(channel));

    [Fact]
    public void Follow_up_request_activity_type_defaults_to_null()
    {
        var request = new FollowUpRequest("Konu", null, new DateOnly(2026, 12, 20), null, "crm.company", Guid.NewGuid());
        Assert.Null(request.ActivityType);
        Assert.False(request.AssignToLinkedRecordOwner);
    }
}

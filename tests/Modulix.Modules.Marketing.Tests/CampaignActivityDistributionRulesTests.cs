using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Modules.Marketing.Distribution;
using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Tests;

/// <summary>Etkinlik dağıtımının saf kuralları (dilim 6b): tür eşlemesi ve sözleşme varsayılanı.</summary>
public class CampaignActivityDistributionRulesTests
{
    [Theory]
    [InlineData(CampaignActivityTypes.PhoneRound, "Call")]
    [InlineData(CampaignActivityTypes.Mail, "Email")]
    [InlineData(CampaignActivityTypes.Event, "Meeting")]
    [InlineData(CampaignActivityTypes.Other, null)]
    [InlineData(null, null)]
    public void Marketing_activity_type_maps_to_the_crm_activity_type(string? type, string? expected) =>
        Assert.Equal(expected, CampaignActivityDistributor.ActivityTypeFor(type));

    [Fact]
    public void Follow_up_request_activity_type_defaults_to_null()
    {
        var request = new FollowUpRequest("Konu", null, new DateOnly(2026, 12, 20), null, "crm.company", Guid.NewGuid());
        Assert.Null(request.ActivityType);
    }
}

using Modulix.Core.Contracts.Communication;
using Modulix.Modules.Marketing.Delivery;

namespace Modulix.Modules.Marketing.Tests;

public class DeliveryEventsTests
{
    [Theory]
    [InlineData("hard-bounce", SuppressionReason.HardBounce)]
    [InlineData(" Complaint ", SuppressionReason.Complaint)]
    [InlineData("INVALID-ADDRESS", SuppressionReason.InvalidAddress)]
    public void Known_types_map_to_a_suppression_reason(string type, SuppressionReason expected)
    {
        Assert.True(DeliveryEventTypes.TryReason(type, out var reason));
        Assert.Equal(expected, reason);
    }

    [Theory]
    [InlineData("soft-bounce")]
    [InlineData("opt-out")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_types_are_not_applied(string? type) => Assert.False(DeliveryEventTypes.TryReason(type, out _));

    [Theory]
    [InlineData("email", CommunicationChannel.Email)]
    [InlineData(" SMS ", CommunicationChannel.Sms)]
    public void Known_channels_map(string channel, CommunicationChannel expected)
    {
        Assert.True(DeliveryEventTypes.TryChannel(channel, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("fax")]
    [InlineData(null)]
    public void Unknown_channels_are_rejected(string? channel) => Assert.False(DeliveryEventTypes.TryChannel(channel, out _));
}

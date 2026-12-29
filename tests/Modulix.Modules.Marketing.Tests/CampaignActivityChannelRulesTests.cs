using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Tests;

public class CampaignActivityChannelRulesTests
{
    [Theory]
    [InlineData("PhoneRound", "Phone")]
    [InlineData("Event", "Appointment")]
    [InlineData("Mail", "Letter")]
    [InlineData("Other", "Other")]
    public void Legacy_type_maps_to_channel_and_back(string type, string channel)
    {
        Assert.Equal(channel, CampaignActivityChannelRules.FromType(type));
        Assert.Equal(type, CampaignActivityChannelRules.ToType(channel));
    }

    [Theory]
    [InlineData("Other", "PhoneRound", "Phone")]
    [InlineData("Other", "Other", "Other")]
    [InlineData("Email", "Mail", "Email")]
    public void Reading_derives_the_channel_only_when_it_is_other(string channel, string type, string expected) =>
        Assert.Equal(expected, CampaignActivityChannelRules.Effective(channel, type));

    [Theory]
    // Kanal verildiyse kazanır.
    [InlineData("Email", "PhoneRound", true, true, "Email", "Mail")]
    // Eski istemci: aynı türü yollarsa kanal korunur, farklıysa güncellenir.
    [InlineData("Email", "Mail", false, true, "Email", "Mail")]
    [InlineData("Email", "Event", false, true, "Appointment", "Event")]
    [InlineData("Phone", "Other", false, true, "Other", "Other")]
    [InlineData("Other", "PhoneRound", false, true, "Phone", "PhoneRound")]
    // İkisi de verilmediyse dokunulmaz.
    [InlineData("Phone", "PhoneRound", false, false, "Phone", "PhoneRound")]
    public void Writing_keeps_channel_and_type_together(
        string channel, string type, bool channelGiven, bool typeGiven, string expectedChannel, string expectedType) =>
        Assert.Equal((expectedChannel, expectedType), CampaignActivityChannelRules.Resolve(channel, type, channelGiven, typeGiven));
}

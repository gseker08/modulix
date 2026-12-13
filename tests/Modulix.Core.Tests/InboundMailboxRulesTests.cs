using Modulix.Core.Email;

namespace Modulix.Core.Tests;

public sealed class InboundMailboxRulesTests
{
    [Theory]
    [InlineData(143, true)]
    [InlineData(993, true)]
    [InlineData(25, false)]
    [InlineData(587, false)]
    [InlineData(0, false)]
    public void Port_allows_only_143_and_993(int port, bool valid) =>
        Assert.Equal(valid, InboundMailboxRules.ValidatePort(port) is null);

    [Fact]
    public void Port_is_required() => Assert.NotNull(InboundMailboxRules.ValidatePort(null));

    [Theory]
    [InlineData("imap.musteri.example", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("localhost", false)]
    [InlineData("192.168.1.5", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("imap", false)]
    [InlineData("https://imap.example.com", false)]
    [InlineData("", false)]
    public void Host_blocks_private_and_malformed_names(string host, bool valid) =>
        Assert.Equal(valid, InboundMailboxRules.ValidateHost(host) is null);

    [Fact]
    public void Host_allows_private_network_only_when_enabled()
    {
        Assert.NotNull(InboundMailboxRules.ValidateHost("192.168.1.5"));
        Assert.Null(InboundMailboxRules.ValidateHost("192.168.1.5", allowPrivateNetworks: true));
        Assert.NotNull(InboundMailboxRules.ValidateHost("127.0.0.1", allowPrivateNetworks: true));
    }

    [Theory]
    [InlineData("destek@musteri.example", true)]
    [InlineData("Ad <destek@musteri.example>", false)]
    [InlineData("a@b.example, c@d.example", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Address_must_be_a_single_bare_address(string? address, bool valid) =>
        Assert.Equal(valid, InboundMailboxRules.ValidateAddress(address) is null);

    [Fact]
    public void Name_user_password_and_target_limits()
    {
        Assert.Null(InboundMailboxRules.ValidateName(new string('a', InboundMailboxRules.NameMaxLength)));
        Assert.NotNull(InboundMailboxRules.ValidateName(new string('a', InboundMailboxRules.NameMaxLength + 1)));
        Assert.NotNull(InboundMailboxRules.ValidateName(" "));
        Assert.NotNull(InboundMailboxRules.ValidateUserName(null));
        Assert.Null(InboundMailboxRules.ValidatePassword(null));
        Assert.NotNull(InboundMailboxRules.ValidatePassword(new string('p', InboundMailboxRules.PasswordMaxLength + 1)));
        Assert.Null(InboundMailboxRules.ValidateTargetKey("support.ticket"));
        Assert.NotNull(InboundMailboxRules.ValidateTargetKey(" "));
        Assert.NotNull(InboundMailboxRules.ValidateTargetKey(new string('k', InboundMailboxRules.TargetKeyMaxLength + 1)));
    }

    [Fact]
    public void Target_options_must_be_short_valid_json_or_empty()
    {
        Assert.Null(InboundMailboxRules.ValidateTargetOptions(null));
        Assert.Null(InboundMailboxRules.ValidateTargetOptions("{\"a\":1}"));
        Assert.NotNull(InboundMailboxRules.ValidateTargetOptions("{bozuk"));
        Assert.NotNull(InboundMailboxRules.ValidateTargetOptions("\"" + new string('x', InboundMailboxRules.TargetOptionsMaxLength) + "\""));
    }

    [Fact]
    public void Fingerprint_changes_with_connection_details_and_ignores_case_and_spaces()
    {
        string baseline = InboundMailboxRules.Fingerprint("imap.example.com", 993, "Ssl", "kullanici", "a@b.example");
        Assert.Equal(baseline, InboundMailboxRules.Fingerprint(" IMAP.example.com ", 993, "ssl", "Kullanici", "A@b.example"));
        Assert.NotEqual(baseline, InboundMailboxRules.Fingerprint("imap.example.com", 143, "Ssl", "kullanici", "a@b.example"));
        Assert.NotEqual(baseline, InboundMailboxRules.Fingerprint("imap.example.com", 993, "StartTls", "kullanici", "a@b.example"));
        Assert.NotEqual(baseline, InboundMailboxRules.Fingerprint("imap.example.com", 993, "Ssl", "baska", "a@b.example"));
        Assert.NotEqual(baseline, InboundMailboxRules.Fingerprint("imap.example.com", 993, "Ssl", "kullanici", "c@b.example"));
    }

    [Fact]
    public void Limits_match_the_agreed_values()
    {
        Assert.Equal(5, InboundMailboxRules.MaxPerTenant);
        Assert.Equal(3, InboundMailboxRules.TestPerMinute);
        Assert.Equal(20, InboundMailboxRules.TestPerHour);
        Assert.Equal(3, InboundMailboxRules.ConsecutiveFailureThreshold);
    }
}

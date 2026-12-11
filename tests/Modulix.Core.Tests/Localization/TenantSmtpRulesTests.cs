using Modulix.Core.Email;

namespace Modulix.Core.Tests.Localization;

/// <summary>Firma SMTP kuralları (dilim d2a-1): sunucu adı, port, gönderen adresi, parmak izi, genel hata.</summary>
public sealed class TenantSmtpRulesTests
{
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("mail")]
    [InlineData("smtp.internal")]
    [InlineData("http://x.com")]
    [InlineData("a b.com")]
    [InlineData("")]
    [InlineData("x.com/path")]
    public void Forbidden_hosts_are_rejected(string host)
    {
        Assert.NotNull(TenantSmtpRules.ValidateHost(host));
    }

    [Fact]
    public void Public_host_is_accepted()
    {
        Assert.Null(TenantSmtpRules.ValidateHost("smtp.acme.com.tr"));
    }

    [Fact]
    public void Too_long_host_is_rejected()
    {
        Assert.NotNull(TenantSmtpRules.ValidateHost(new string('a', 260) + ".com"));
    }

    [Fact]
    public void Allow_private_networks_accepts_private_but_not_loopback_or_metadata()
    {
        Assert.Null(TenantSmtpRules.ValidateHost("10.0.0.5", allowPrivateNetworks: true));
        Assert.Null(TenantSmtpRules.ValidateHost("mail", allowPrivateNetworks: true));
        Assert.NotNull(TenantSmtpRules.ValidateHost("127.0.0.1", allowPrivateNetworks: true));
        Assert.NotNull(TenantSmtpRules.ValidateHost("169.254.169.254", allowPrivateNetworks: true));
        Assert.NotNull(TenantSmtpRules.ValidateHost("localhost", allowPrivateNetworks: true));
    }

    [Theory]
    [InlineData(25, true)]
    [InlineData(465, true)]
    [InlineData(587, true)]
    [InlineData(2525, true)]
    [InlineData(22, false)]
    [InlineData(0, false)]
    public void Ports_are_limited(int port, bool ok)
    {
        Assert.Equal(ok, TenantSmtpRules.ValidatePort(port) is null);
        Assert.NotNull(TenantSmtpRules.ValidatePort(null));
    }

    [Fact]
    public void From_address_rules()
    {
        Assert.Null(TenantSmtpRules.ValidateFromAddress("info@acme.com.tr", "noreply@modulix.example"));
        Assert.Null(TenantSmtpRules.ValidateFromAddress("info@acme.com.tr", null));
        Assert.NotNull(TenantSmtpRules.ValidateFromAddress("", null));
        Assert.NotNull(TenantSmtpRules.ValidateFromAddress("Ad <info@acme.com.tr>", null));
        Assert.NotNull(TenantSmtpRules.ValidateFromAddress("a@x.com, b@y.com", null));
        Assert.NotNull(TenantSmtpRules.ValidateFromAddress("yok", null));
        Assert.NotNull(TenantSmtpRules.ValidateFromAddress(new string('a', 320) + "@x.com", null));

        ServerMessage_Key("email.server.smtp.from-platform-domain", TenantSmtpRules.ValidateFromAddress("ceo@Modulix.Example", "noreply@modulix.example"));
    }

    [Fact]
    public void User_name_and_password_limits()
    {
        Assert.Null(TenantSmtpRules.ValidateUserName(null));
        Assert.Null(TenantSmtpRules.ValidateUserName("user@acme.com"));
        Assert.NotNull(TenantSmtpRules.ValidateUserName(new string('u', 321)));
        Assert.NotNull(TenantSmtpRules.ValidateUserName("u\nx"));
        Assert.Null(TenantSmtpRules.ValidatePassword(new string('p', 500)));
        Assert.NotNull(TenantSmtpRules.ValidatePassword(new string('p', 501)));
        Assert.NotNull(TenantSmtpRules.ValidatePassword("p\r\nx"));
    }

    [Fact]
    public void Fingerprint_ignores_case_and_whitespace_but_tracks_fields()
    {
        string a = TenantSmtpRules.Fingerprint("SMTP.Acme.com", 587, "StartTls", "Info@Acme.com", "user");
        Assert.Equal(a, TenantSmtpRules.Fingerprint(" smtp.acme.com ", 587, "starttls", " info@acme.com", "USER "));
        Assert.Equal(64, a.Length);
        Assert.NotEqual(a, TenantSmtpRules.Fingerprint("smtp.acme.com", 465, "StartTls", "info@acme.com", "user"));
        Assert.NotEqual(a, TenantSmtpRules.Fingerprint("smtp.acme.com", 587, "Ssl", "info@acme.com", "user"));
        Assert.NotEqual(a, TenantSmtpRules.Fingerprint("smtp.acme.com", 587, "StartTls", "x@acme.com", "user"));
        Assert.NotEqual(a, TenantSmtpRules.Fingerprint("smtp.acme.com", 587, "StartTls", "info@acme.com", "other"));
    }

    private static void ServerMessage_Key(string key, Modulix.Core.Contracts.Localization.ServerMessage? message)
    {
        Assert.NotNull(message);
        Assert.Equal(key, message.Key);
    }
}

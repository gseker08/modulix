using System.Reflection;
using MimeKit;
using Modulix.Infrastructure.Email;

namespace Modulix.IntegrationTests;

/// <summary>SMTP iletisinin gönderen adı ve yanıt adresi kuralları (ADR-0066 d1); veritabanı gerekmez.</summary>
public class EmailTransportMessageTests
{
    private static readonly EmailOptions Settings = new() { FromAddress = "noreply@modulix.test", FromName = "Modülix" };

    // SmtpEmailTransport ve BuildMessage internal olduğundan yansıma ile çağrılır.
    private static MimeMessage Build(OutgoingEmail email)
    {
        Type transport = typeof(QueuedEmail).Assembly.GetType("Modulix.Infrastructure.Email.SmtpEmailTransport", throwOnError: true)!;
        MethodInfo method = transport.GetMethod("BuildMessage", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        return (MimeMessage)method.Invoke(null, [email, Settings])!;
    }

    private static OutgoingEmail Email(string? fromName = null, string? replyTo = null) =>
        new(Guid.NewGuid(), "ali@example.com", "Ali", "Konu", "<p>x</p>", null, false, fromName, replyTo);

    [Fact]
    public void Tenant_from_name_and_reply_to_are_applied_but_from_address_stays()
    {
        MimeMessage message = Build(Email("Acme Ltd.", "destek@acme.example"));

        MailboxAddress from = Assert.IsType<MailboxAddress>(Assert.Single(message.From));
        Assert.Equal("Acme Ltd.", from.Name);
        Assert.Equal("noreply@modulix.test", from.Address);
        Assert.Equal("destek@acme.example", Assert.IsType<MailboxAddress>(Assert.Single(message.ReplyTo)).Address);
    }

    [Fact]
    public void Without_tenant_identity_the_platform_defaults_are_used()
    {
        MimeMessage message = Build(Email());

        Assert.Equal("Modülix", Assert.IsType<MailboxAddress>(Assert.Single(message.From)).Name);
        Assert.Empty(message.ReplyTo);
    }

    [Fact]
    public void Unparseable_reply_to_is_ignored()
    {
        MimeMessage message = Build(Email(replyTo: "gecersiz adres <"));

        Assert.Empty(message.ReplyTo);
    }
}

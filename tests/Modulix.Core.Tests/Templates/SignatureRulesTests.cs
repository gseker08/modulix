using Modulix.Core.Templates;

namespace Modulix.Core.Tests.Templates;

/// <summary>İmza kuralları (ADR-0066 d1b): gönderen alanları kodlanarak dolar, bilinmeyen alan boş kalır, sonuç temizlenir; konuda tüm denetim karakterleri atılır.</summary>
public sealed class SignatureRulesTests
{
    [Fact]
    public void Sender_fields_are_filled_and_html_encoded()
    {
        string result = SignatureRules.Fill("<p>{{gonderen.ad}} - {{gonderen.eposta}}</p>", "<b>Ayşe</b>", "ayse@example.com");

        Assert.Contains("&lt;b&gt;Ayşe&lt;/b&gt;", result);
        Assert.Contains("ayse@example.com", result);
    }

    [Fact]
    public void Unknown_and_signature_fields_stay_empty_and_scripts_are_removed()
    {
        string result = SignatureRules.Fill("<p>{{gonderen.imza}}{{alan.x}}</p><script>alert(1)</script>", "A", "a@b.c");

        Assert.Equal("<p></p>", result);
    }

    [Fact]
    public void Allowed_fields_are_only_the_sender_name_and_email()
    {
        Assert.Equal([TemplateRules.SenderName, TemplateRules.SenderEmail], SignatureRules.AllowedFields);
    }

    [Fact]
    public async Task Subject_loses_every_control_and_line_separator_character()
    {
        TemplateFiller filler = new();
        TemplateFillResult result = await filler.FillAsync("tr",
            "A\u0001B\u0085C\u2028D\u2029E\tF", "<p>x</p>", _ => null, new TemplateSender(Guid.NewGuid(), "x", "x@y.z"), CancellationToken.None);

        Assert.Equal("A B C D E F", result.Subject);
    }

    [Fact]
    public void Signature_messages_have_distinct_keys_and_turkish_text()
    {
        Assert.Equal("templates.server.signature-too-many", SignatureMessages.TooMany(10).Key);
        Assert.Contains("10", SignatureMessages.TooMany(10).Text);
    }
}

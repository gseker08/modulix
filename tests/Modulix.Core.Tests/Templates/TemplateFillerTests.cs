using Modulix.Core.Templates;

namespace Modulix.Core.Tests.Templates;

/// <summary>Şablon doldurma (ADR-0066): gövdede HtmlEncode, boş ve bilinmeyen alan boş metin, konuda satır sonu yok.</summary>
public sealed class TemplateFillerTests
{
    private static readonly TemplateSender Sender = new(Guid.NewGuid(), "Ayşe Yılmaz", "ayse@example.com");

    private sealed class FixedSignature(string html) : ITemplateSignatureProvider
    {
        public Task<string?> GetSignatureHtmlAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<string?>(html);
    }

    private static Task<TemplateFillResult> FillAsync(string subject, string body, Dictionary<string, string?> values, TemplateFiller? filler = null) =>
        (filler ?? new TemplateFiller()).FillAsync("tr", subject, body, key => values.GetValueOrDefault(key), Sender, CancellationToken.None);

    [Fact]
    public async Task Record_value_is_html_encoded_in_the_body()
    {
        TemplateFillResult result = await FillAsync("Konu", "<p>{{alan.ad}}</p>", new() { ["ad"] = "<script>alert(1)</script>" });

        Assert.DoesNotContain("<script", result.BodyHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", result.BodyHtml);
    }

    [Fact]
    public async Task Line_break_in_the_template_subject_itself_is_removed()
    {
        TemplateFillResult result = await FillAsync("Merhaba\r\nBcc: x@evil.test", "<p>x</p>", new());

        Assert.DoesNotContain('\n', result.Subject);
        Assert.DoesNotContain('\r', result.Subject);
    }

    [Fact]
    public async Task Empty_and_unknown_values_become_empty_text()
    {
        TemplateFillResult result = await FillAsync("A{{alan.bos}}B{{alan.yok}}C{{baska.sey}}", "<p>[{{alan.bos}}][{{alan.yok}}]</p>", new() { ["bos"] = null });

        Assert.Equal("ABC", result.Subject);
        Assert.Contains("[][]", result.BodyHtml);
    }

    [Fact]
    public async Task Sender_fields_are_filled_and_encoded()
    {
        TemplateFillResult result = await FillAsync("{{gonderen.ad}}", "<p>{{gonderen.eposta}}</p>", []);

        Assert.Equal("Ayşe Yılmaz", result.Subject);
        Assert.Contains("ayse@example.com", result.BodyHtml);
    }

    [Fact]
    public async Task Subject_is_plain_text_without_line_breaks()
    {
        TemplateFillResult result = await FillAsync("Merhaba {{alan.ad}}", "<p>x</p>", new() { ["ad"] = "Ali\r\nBcc: x@evil.test" });

        Assert.DoesNotContain('\n', result.Subject);
        Assert.DoesNotContain('\r', result.Subject);
    }

    [Fact]
    public async Task Subject_value_is_not_html_encoded()
    {
        TemplateFillResult result = await FillAsync("{{alan.ad}}", "<p>x</p>", new() { ["ad"] = "A & B" });

        Assert.Equal("A & B", result.Subject);
    }

    [Fact]
    public async Task Body_markup_in_the_template_is_sanitized_after_filling()
    {
        TemplateFillResult result = await FillAsync("K", "<p>x</p><script>alert(1)</script>", []);

        Assert.DoesNotContain("script", result.BodyHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Signature_replaces_the_placeholder_or_is_appended()
    {
        TemplateFiller filler = new(new FixedSignature("<p>İMZA</p>"));

        TemplateFillResult placed = await FillAsync("K", "<p>a</p>{{gonderen.imza}}<p>b</p>", [], filler);
        TemplateFillResult appended = await FillAsync("K", "<p>a</p>", [], filler);

        Assert.True(placed.BodyHtml.IndexOf("İMZA", StringComparison.Ordinal) < placed.BodyHtml.IndexOf("<p>b</p>", StringComparison.Ordinal));
        Assert.EndsWith("İMZA</p>", appended.BodyHtml);
    }

    [Fact]
    public async Task Without_a_signature_provider_the_placeholder_is_empty()
    {
        TemplateFillResult result = await FillAsync("K", "<p>a{{gonderen.imza}}</p>", []);

        Assert.Equal("<p>a</p>", result.BodyHtml);
    }

    [Fact]
    public void Format_renders_values_independent_of_culture()
    {
        Assert.Equal("Metin", TemplateFiller.Format(System.Text.Json.Nodes.JsonValue.Create("Metin"), "tr"));
        Assert.Equal("1234.5", TemplateFiller.Format(System.Text.Json.Nodes.JsonValue.Create(1234.5m), "tr"));
        Assert.Equal("Evet", TemplateFiller.Format(System.Text.Json.Nodes.JsonValue.Create(true), "tr"));
        Assert.Equal("Yes", TemplateFiller.Format(System.Text.Json.Nodes.JsonValue.Create(true), "en"));
        Assert.Null(TemplateFiller.Format(new System.Text.Json.Nodes.JsonObject(), "tr"));
    }
}

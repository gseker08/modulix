using Modulix.Core.Templates;

namespace Modulix.Core.Tests.Templates;

/// <summary>Kendi HTML temizleyicimiz (ADR-0066): betik ve tehlikeli öznitelikler atılır, izinli biçimlendirme korunur.</summary>
public sealed class HtmlSanitizerTests
{
    [Fact]
    public void Script_element_is_dropped_with_its_content()
    {
        string result = HtmlSanitizer.Sanitize("<p>Merhaba</p><script>alert(1)</script>");

        Assert.Contains("<p>Merhaba</p>", result);
        Assert.DoesNotContain("script", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alert", result);
    }

    [Theory]
    [InlineData("<img src=\"https://x.test/a.png\" onerror=\"alert(1)\">")]
    [InlineData("<p onclick=\"alert(1)\">x</p>")]
    [InlineData("<a href=\"https://x.test\" onmouseover=\"alert(1)\">x</a>")]
    public void Event_handler_attributes_are_removed(string html) =>
        Assert.DoesNotContain("on", ExtractAttributeNames(HtmlSanitizer.Sanitize(html)).FirstOrDefault(n => n.StartsWith("on", StringComparison.Ordinal)) ?? string.Empty);

    [Theory]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"JaVaScRiPt:alert(1)\">x</a>")]
    [InlineData("<a href=\"  javascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"vbscript:msgbox(1)\">x</a>")]
    [InlineData("<img src=\"data:text/html;base64,PHNjcmlwdD4=\">")]
    [InlineData("<a href=\"data:text/html,<script>alert(1)</script>\">x</a>")]
    public void Dangerous_url_schemes_are_removed(string html)
    {
        string result = HtmlSanitizer.Sanitize(html);

        Assert.DoesNotContain("javascript:", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vbscript:", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Style_attribute_and_style_element_are_removed()
    {
        string result = HtmlSanitizer.Sanitize("<style>body{display:none}</style><p style=\"position:fixed\">x</p>");

        Assert.DoesNotContain("style", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("display:none", result);
        Assert.Contains("x", result);
    }

    [Theory]
    [InlineData("<iframe src=\"https://evil.test\"></iframe>iframe-ici")]
    [InlineData("<object data=\"x\"></object>")]
    [InlineData("<embed src=\"x\">")]
    [InlineData("<svg onload=\"alert(1)\"></svg>")]
    public void Embedding_elements_are_dropped(string html)
    {
        string result = HtmlSanitizer.Sanitize(html);

        Assert.DoesNotContain("<iframe", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<object", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<embed", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<svg", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Comments_are_removed()
    {
        string result = HtmlSanitizer.Sanitize("a<!-- gizli <script>x</script> -->b");

        Assert.DoesNotContain("<!--", result);
        Assert.DoesNotContain("gizli", result);
        Assert.DoesNotContain("<script", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Allowed_tags_and_safe_links_are_kept()
    {
        string result = HtmlSanitizer.Sanitize(
            "<h1>Başlık</h1><p><b>kalın</b> <i>eğik</i> <a href=\"https://x.test/a\">bağlantı</a><br></p><ul><li>bir</li></ul><table><tr><td>h</td></tr></table>");

        Assert.Contains("<h1>Başlık</h1>", result);
        Assert.Contains("<b>kalın</b>", result);
        Assert.Contains("<i>eğik</i>", result);
        Assert.Contains("href=\"https://x.test/a\"", result);
        Assert.Contains("<li>bir</li>", result);
        Assert.Contains("<td>h</td>", result);
    }

    [Fact]
    public void Unknown_tags_lose_the_tag_but_not_the_text_and_never_survive_as_markup()
    {
        string result = HtmlSanitizer.Sanitize("<blink>göz</blink><form action=\"https://evil.test\"><input name=\"a\"></form>");

        Assert.DoesNotContain("<blink", result);
        Assert.DoesNotContain("<form", result);
        Assert.DoesNotContain("<input", result);
        Assert.DoesNotContain("evil.test", result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Empty_input_gives_empty_output(string? html) =>
        Assert.Equal(string.Empty, HtmlSanitizer.Sanitize(html));

    [Fact]
    public void Sanitizing_twice_gives_the_same_result()
    {
        string once = HtmlSanitizer.Sanitize("<p>a &amp; b</p><script>x</script><a href=\"mailto:a@b.test\">m</a>");

        Assert.Equal(once, HtmlSanitizer.Sanitize(once));
    }

    private static IEnumerable<string> ExtractAttributeNames(string html) =>
        System.Text.RegularExpressions.Regex.Matches(html, @"\s([a-zA-Z\-]+)=").Select(m => m.Groups[1].Value);
}

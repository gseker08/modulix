using Modulix.Core.Templates;

namespace Modulix.Core.Tests.Templates;

/// <summary>Temizlenmiş HTML'in düz metin karşılığı (ADR-0066 dilim d2).</summary>
public sealed class HtmlTextTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("<p><br></p>", "")]
    [InlineData("<p>Merhaba   Ali,</p><p>nasılsın?</p>", "Merhaba Ali,\n\nnasılsın?")]
    [InlineData("a<br>b", "a\nb")]
    [InlineData("<div>bir</div><div>iki</div>", "bir\n\niki")]
    [InlineData("<ul><li>bir</li><li>iki</li></ul>", "- bir\n- iki")]
    [InlineData("<a href=\"https://x.test/a\">Aç</a>", "Aç (https://x.test/a)")]
    [InlineData("<a href=\"mailto:a@x.test\">a@x.test</a>", "a@x.test")]
    [InlineData("<a href=\"https://x.test\">https://x.test</a>", "https://x.test")]
    [InlineData("<img src=\"https://x.test/l.png\" alt=\"Logo\">", "Logo")]
    [InlineData("&lt;script&gt; &amp; &#350;", "<script> & Ş")]
    [InlineData("<table><tr><td>a</td><td>b</td></tr></table>", "a b")]
    public void Html_is_converted_to_readable_text(string? html, string expected) => Assert.Equal(expected, HtmlText.FromHtml(html));
}

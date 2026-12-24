using System.Text.RegularExpressions;
using Modulix.Shared.Templates;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Belge şablonu zengin metin düzenleyicisinin saf mantığı ve JS temizleyicisinin sunucuyla uyumu (ADR-0066 dilim d4).</summary>
public class DocumentEditorTextTests
{
    [Theory]
    [InlineData("İndirim tutarı", "alan.discount", "indirim", true)]
    [InlineData("Işık", "alan.light", "IŞIK", true)]
    [InlineData("Teklif no", "alan.quoteNumber", "QUOTENUM", true)]
    [InlineData("Teklif no", "alan.quoteNumber", "  ", true)]
    [InlineData("Teklif no", "alan.quoteNumber", "tutar", false)]
    public void Matches_EtiketVeAnahtardaTurkceHarflerleArar(string label, string key, string term, bool expected) =>
        Assert.Equal(expected, DocumentEditorText.Matches(label, key, term));

    [Theory]
    [InlineData(null, true)]
    [InlineData("<br>", true)]
    [InlineData("<p><br></p>\n<p>&nbsp;</p>", true)]
    [InlineData("<div align=\"center\"><b></b></div><!-- not -->", true)]
    [InlineData("<p>{{alan.title}}</p>", false)]
    [InlineData("<table><tbody><tr><td><br></td></tr></tbody></table>", false)]
    [InlineData("<hr>", false)]
    public void IsVisuallyEmpty_GorunenIcerigiArar(string? html, bool expected) =>
        Assert.Equal(expected, DocumentEditorText.IsVisuallyEmpty(html));

    [Theory]
    [InlineData("texts", true)]
    [InlineData("marginMm", true)]
    [InlineData("name", false)]
    public void IsContentError_MetinVeSayfaAyariniIcerikSekmesineSayar(string key, bool expected) =>
        Assert.Equal(expected, DocumentEditorText.IsContentError(key));

    [Fact]
    public void LineTableColumns_IlkDortKalemAlaniniAlir()
    {
        TemplateFieldDto[] fields = [new("a", "A", "Text"), new("b", "B", "Text"), new("c", "C", "Text"), new("d", "D", "Text"), new("e", "E", "Text")];

        Assert.Equal(["satir.a", "satir.b", "satir.c", "satir.d"], DocumentEditorText.LineTableColumns(fields).Select(c => c.Key));
    }

    private static string Source(string relative)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "Modulix.Web", "wwwroot", "js", "document-editor.js")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, relative));
    }

    private static string Block(string source, string start, string end)
    {
        int from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        from += start.Length;
        return source[from..source.IndexOf(end, from, StringComparison.Ordinal)];
    }

    private static string[] Names(string block, char quote) =>
        [.. Regex.Matches(block, $"{quote}([a-z0-9]+){quote}").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal)];

    [Fact]
    public void Js_IzinListesiSunucuTemizleyicisiyleAynidir()
    {
        string server = Source("src/Modulix.Core/Templates/HtmlSanitizer.cs");
        string script = Source("src/Modulix.Web/wwwroot/js/document-editor.js");

        // img belge gövdesinde desteklenmez.
        Assert.Equal(
            Names(Block(server, "AllowedTags = new(StringComparer.Ordinal)", "};"), '"').Where(t => t != "img"),
            Names(Block(script, "const ALLOWED_TAGS = [", "];"), '\''));

        Dictionary<string, string[]> serverAttributes = Regex.Matches(server, "\\[\"(\\w+)\"\\] = new\\(StringComparer\\.Ordinal\\) \\{([^}]*)\\}")
            .Where(m => m.Groups[1].Value != "img")
            .ToDictionary(m => m.Groups[1].Value, m => Names(m.Groups[2].Value, '"'));
        Dictionary<string, string[]> scriptAttributes = Regex.Matches(Block(script, "const ALLOWED_ATTRIBUTES = {", "};"), "(\\w+): \\[([^\\]]*)\\]")
            .ToDictionary(m => m.Groups[1].Value, m => Names(m.Groups[2].Value, '\''));
        Assert.Equal(serverAttributes.Keys.Order(), scriptAttributes.Keys.Order());
        Assert.All(serverAttributes, pair => Assert.Equal(pair.Value, scriptAttributes[pair.Key]));

        Assert.Subset(
            Names(Block(script, "const DROPPED_TAGS = [", "];"), '\'').ToHashSet(),
            Names(Block(server, "DroppedWithContent = new(StringComparer.Ordinal)", "};"), '"').ToHashSet());
    }

    [Fact]
    public void Js_CanliDomaHamHtmlYazmaz()
    {
        string script = Source("src/Modulix.Web/wwwroot/js/document-editor.js");

        Assert.DoesNotMatch(@"(inner|outer)HTML\s*\+?=[^=]|insertAdjacentHTML|document\.write|importNode", script);
    }
}

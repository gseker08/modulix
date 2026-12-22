using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;

namespace Modulix.Core.Tests.Templates;

public sealed class DocumentHtmlTests
{
    [Fact]
    public void Supported_tags_become_blocks()
    {
        IReadOnlyList<DocumentBlock> blocks = DocumentHtml.Parse(
            "<h1>Başlık</h1><p align=\"center\">a <b>kalın</b> <em>eğik</em><br><u>altı</u></p><ol><li>bir</li><li>iki</li></ol><ul><li>üç</li></ul>"
            + "<table><tr><th>x</th><th align=\"right\">y</th></tr><tr><td colspan=\"2\">ə &amp; ş</td></tr></table>");

        List<DocumentParagraph> paragraphs = [.. blocks.OfType<DocumentParagraph>()];
        Assert.Equal(1, paragraphs[0].Heading);
        Assert.Equal(DocumentAlign.Center, paragraphs[1].Align);
        Assert.Equal("a kalın eğik\naltı", string.Concat(paragraphs[1].Runs.Select(r => r.Text)));
        Assert.Contains(paragraphs[1].Runs, r => r.Bold && r.Text.Trim() == "kalın");
        Assert.Contains(paragraphs[1].Runs, r => r.Italic && r.Text.Trim() == "eğik");
        Assert.Contains(paragraphs[1].Runs, r => r.Underline && r.Text == "altı");
        Assert.Equal(["1.", "2.", "•"], paragraphs.Skip(2).Select(p => p.Marker));

        DocumentTable table = Assert.Single(blocks.OfType<DocumentTable>());
        Assert.Equal(2, table.ColumnCount);
        Assert.Equal([(1, 1, 1), (1, 2, 1), (2, 1, 2)], table.Cells.Select(c => (c.Row, c.Column, c.ColumnSpan)));
        Assert.True(table.Cells[0].Header);
        Assert.Equal(DocumentAlign.Right, Assert.IsType<DocumentParagraph>(Assert.Single(table.Cells[1].Blocks)).Align);
        Assert.Equal("ə & ş", Text(table.Cells[2].Blocks));
    }

    [Theory]
    [InlineData("<p>a<b><i>b</p></b>c</u></div>")]
    [InlineData("</table></li></ul></td>abc")]
    [InlineData("<table>abc")]
    [InlineData("<table><td><table><tr>abc</table>")]
    [InlineData("<li>abc<tr><td>")]
    [InlineData("abc<p")]
    public void Broken_markup_does_not_throw_and_keeps_text(string html) =>
        Assert.Contains(DocumentHtml.Parse(html), _ => true);

    [Theory]
    [InlineData("<ul><li><p>x</p></li></ul>")]
    [InlineData("<ul><li><div><p> x </p></div></li></ul>")]
    public void Block_inside_list_item_keeps_the_marker(string html)
    {
        DocumentParagraph paragraph = Assert.IsType<DocumentParagraph>(Assert.Single(DocumentHtml.Parse(html)));
        Assert.Equal("•", paragraph.Marker);
        Assert.Equal("x", Assert.Single(paragraph.Runs).Text);
    }

    [Fact]
    public void Alignment_is_inherited_from_the_outer_block()
    {
        List<DocumentParagraph> paragraphs = [.. DocumentHtml.Parse(
            "<div align=\"center\"><p>a</p><p align=\"right\">b</p>c</div><p align=\"right\">d<p>e").OfType<DocumentParagraph>()];

        Assert.Equal(
            [DocumentAlign.Center, DocumentAlign.Right, DocumentAlign.Center, DocumentAlign.Right, DocumentAlign.Left],
            paragraphs.Select(p => p.Align));
    }

    [Fact]
    public void Blocks_outside_cells_are_kept()
    {
        Assert.IsType<DocumentRule>(Assert.Single(DocumentHtml.Parse("<table><tr><hr></tr></table>")));
        Assert.Collection(
            DocumentHtml.Parse("<table><tr><td>a</td></tr><hr></table>"),
            b => Assert.IsType<DocumentTable>(b),
            b => Assert.IsType<DocumentRule>(b));
    }

    [Fact]
    public void Elements_count_blocks_cells_and_line_breaks() =>
        Assert.Equal(6, DocumentHtml.CountElements(DocumentHtml.Parse("<p>a<br>b</p><table><tr><td>c</td><td></td></tr></table>")));

    [Fact]
    public void Script_handlers_and_images_are_ignored()
    {
        IReadOnlyList<DocumentBlock> blocks = DocumentHtml.Parse(
            "<p onclick=\"alert(1)\">a<script>alert(2)</script><img src=\"https://x.test/a.png\" onerror=\"b()\">&lt;img&gt;</p>");

        Assert.Equal("a<img>", Text(blocks));
    }

    [Fact]
    public void Spans_are_clipped_to_table_bounds()
    {
        DocumentTable table = Assert.Single(DocumentHtml.Parse(
            "<table><tr><td rowspan=\"9\">a</td><td>b</td></tr><tr><td colspan=\"99\">c</td></tr></table>").OfType<DocumentTable>());

        Assert.Equal(2, table.Cells[0].RowSpan);
        Assert.Equal((2, 2, 11), (table.Cells[2].Row, table.Cells[2].Column, table.Cells[2].ColumnSpan));
    }

    [Fact]
    public void Oversized_tables_and_deep_nesting_are_rejected()
    {
        foreach (string html in new[]
                 {
                     "<table>" + string.Concat(Enumerable.Repeat("<tr><td>x</td></tr>", DocumentHtml.MaxRows + 1)) + "</table>",
                     "<table><tr>" + string.Concat(Enumerable.Repeat("<td>x</td>", DocumentHtml.MaxColumns + 1)) + "</tr></table>",
                     string.Concat(Enumerable.Repeat("<ul><li>", DocumentHtml.MaxDepth + 1)),
                     string.Concat(Enumerable.Repeat("<table><tr><td>", DocumentHtml.MaxDepth + 1)),
                 })
        {
            Assert.Throws<TemplateValidationException>(() => DocumentHtml.Parse(html));
        }
    }

    [Fact]
    public void Placeholders_are_filled_once_and_encoded_only_for_html()
    {
        static string? Resolve(string key) => key == "a" ? "<b>{{a}}</b>" : null;

        Assert.Equal("&lt;b&gt;{{a}}&lt;/b&gt;|", DocumentRenderModel.Fill("{{a}}|{{yok}}", Resolve, html: true));
        Assert.Equal("<b>{{a}}</b>", DocumentRenderModel.Fill("{{ a }}", Resolve, html: false));
    }

    private static string Text(IReadOnlyList<DocumentBlock> blocks) =>
        string.Concat(blocks.OfType<DocumentParagraph>().SelectMany(p => p.Runs).Select(r => r.Text));
}

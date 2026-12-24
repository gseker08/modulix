using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;

namespace Modulix.Core.Tests.Templates;

/// <summary>Belge gövdesinde yinelenen kalem satırı (ADR-0066 dilim d4).</summary>
public sealed class DocumentLineRowsTests
{
    private static readonly Func<string, string?> Resolve = key => key == "alan.title" ? "Teklif" : null;

    private static List<IReadOnlyDictionary<string, string>> Lines(params string[] names) =>
        [.. names.Select(n => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal) { ["urun"] = n })];

    private static string Expand(string body, List<IReadOnlyDictionary<string, string>> lines, string? note = null) =>
        DocumentLineRows.Expand(body, lines, Resolve, note);

    [Fact]
    public void Marked_row_is_repeated_in_order_with_other_fields_filled_in_every_copy()
    {
        string body = "<p>{{alan.title}}</p><table><tr><th>Ad</th></tr><tr><td>{{ satir.urun }} - {{alan.title}}</td></tr></table>";

        Assert.True(DocumentLineRows.HasRows(body));
        Assert.Equal(
            "<p>Teklif</p><table><tr><th>Ad</th></tr><tr><td>A - Teklif</td></tr><tr><td>B - Teklif</td></tr></table>",
            Expand(body, Lines("A", "B")));
    }

    [Fact]
    public void Each_marked_row_is_repeated_on_its_own_and_is_removed_without_lines()
    {
        string body = "<table><tr><td>a {{satir.urun}}</td></tr><tr><td>b {{satir.urun}}</td></tr></table>";

        Assert.Equal(
            "<table><tr><td>a 1</td></tr><tr><td>a 2</td></tr><tr><td>b 1</td></tr><tr><td>b 2</td></tr></table>",
            Expand(body, Lines("1", "2")));
        Assert.Equal("<table></table>", Expand(body, []));
    }

    [Fact]
    public void Values_are_encoded_and_never_filled_again()
    {
        string result = Expand("<table><tr><td>{{satir.urun}}</td></tr></table>", Lines("{{alan.title}} <script>x</script>\nalt"));

        Assert.Equal("<table><tr><td>{{alan.title}} &lt;script&gt;x&lt;/script&gt;<br>alt</td></tr></table>", result);
    }

    [Fact]
    public void Note_follows_the_table_that_holds_the_last_marked_row_and_only_when_there_is_one()
    {
        string body = "<table><tr><td>{{satir.urun}}</td></tr></table><p>son</p>";

        Assert.Equal("<table><tr><td>A</td></tr></table><p>not &lt;1&gt;</p><p>son</p>", Expand(body, Lines("A"), "not <1>"));
        Assert.Equal("<p>Teklif</p>", Expand("<p>{{alan.title}}</p>", Lines("A"), "not"));
    }

    [Fact]
    public void A_body_without_marked_rows_is_filled_as_before()
    {
        string body = "<table><tr><td>{{alan.title}}</td></tr></table>";

        Assert.False(DocumentLineRows.HasRows(body));
        Assert.Equal(DocumentRenderModel.Fill(body, Resolve, html: true), Expand(body, Lines("A")));
    }

    [Theory]
    [InlineData("<p>{{satir.urun}}</p>", DocumentLineIssue.Placement)]
    [InlineData("<tr><td>{{satir.urun}}</td></tr>", DocumentLineIssue.Placement)]
    [InlineData("<table>{{satir.urun}}<tr><td>x</td></tr></table>", DocumentLineIssue.Placement)]
    [InlineData("<table><tr><td><a href=\"{{satir.urun}}\">x</a></td></tr></table>", DocumentLineIssue.Placement)]
    [InlineData("<table><tr><td>{{satir.urun}}</td></table>", DocumentLineIssue.Placement)]
    [InlineData("<table><tr><td>{{satir.urun}}</td><tr><td>x</td></tr></table>", DocumentLineIssue.Placement)]
    [InlineData("<table><tr><td>{{satir.urun}}</td>", DocumentLineIssue.Placement)]
    [InlineData("<table><tr><td>{{satir.urun}}</td></tr>", DocumentLineIssue.Placement)]
    [InlineData("<table><tr><td>{{satir.urun}}</td></tr><p>son</p>", DocumentLineIssue.Placement)]
    [InlineData("<table><tr><td rowspan=\"2\">x</td></tr><tr><td>{{satir.urun}}</td></tr></table>", DocumentLineIssue.RowSpan)]
    [InlineData("<table><tr><td>{{satir.urun}}<table><tr><td>y</td></tr></table></td></tr></table>", DocumentLineIssue.NestedTable)]
    [InlineData("<table><tr><td colspan=\"2\" rowspan=\"1\">{{satir.urun}}</td></tr></table>", DocumentLineIssue.None)]
    [InlineData("<table><tr><td rowspan=\"2\"><table><tbody><tr><td>{{satir.urun}}</td></tr></tbody></table></td></tr></table>", DocumentLineIssue.None)]
    public void Placement_rules_are_enforced(string body, DocumentLineIssue expected) => Assert.Equal(expected, DocumentLineRows.Check(body));

    [Fact]
    public void Row_length_and_element_limits_apply_while_repeating()
    {
        string row = "<table><tr><td>{{satir.urun}}</td></tr></table>";
        List<IReadOnlyDictionary<string, string>> Many(int count, string value) => Lines([.. Enumerable.Repeat(value, count)]);

        Expand(row, Many(DocumentHtml.MaxRows, "x"));
        Assert.Throws<TemplateValidationException>(() => Expand(row, Many(DocumentHtml.MaxRows + 1, "x")));
        // Başlık satırı da sayılır: 500 kalem + 1 başlık sınırı aşar.
        Assert.Throws<TemplateValidationException>(
            () => Expand("<table><tr><th>b</th></tr><tr><td>{{satir.urun}}</td></tr></table>", Many(DocumentHtml.MaxRows, "x")));
        Assert.Throws<TemplateValidationException>(() => Expand(row, Many(300, new string('x', 1000))));
        Assert.Throws<TemplateValidationException>(() => Expand(row, Many(400, new string('\n', 100))));
    }
}

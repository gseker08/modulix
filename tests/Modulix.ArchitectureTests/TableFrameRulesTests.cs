using System.Text.RegularExpressions;

namespace Modulix.ArchitectureTests;

/// <summary>
/// Arayüz tasarım kuralı (CLAUDE.md, "Aşağı uzamayan ekran"): sayfalı liste tablosu sayfayı uzatmaz, <c>table-frame</c> içinde kayar.
/// Sayfalaması olmayan küçük tablolar ve oturumsuz (Public) sayfalar kapsam dışıdır.
/// </summary>
public sealed partial class TableFrameRulesTests
{
    [Fact]
    public void Paged_record_tables_scroll_inside_a_table_frame()
    {
        var web = new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "Modulix.Web"));
        var violations = web.EnumerateFiles("*.razor", SearchOption.AllDirectories)
            .Select(file => (File: Path.GetRelativePath(web.FullName, file.FullName), Markup: File.ReadAllText(file.FullName)))
            .Where(p => !p.File.Contains("Public", StringComparison.Ordinal) && HasUnframedPagedTable(p.Markup))
            .Select(p => p.File)
            .ToList();

        Assert.True(
            violations.Count == 0,
            "Çerçevesiz sayfalı tablo var:" + Environment.NewLine + string.Join(Environment.NewLine, violations)
            + Environment.NewLine + "Tabloyu <div class=\"table-frame\"> ile sarın.");
    }

    [Theory]
    [InlineData("<table class=\"table record-table\">\n</table>\n<Pager Page=\"1\" />", true)]
    [InlineData("<div class=\"table-frame\">\n    <table class=\"table record-table\">\n    </table>\n</div>\n<Pager Page=\"1\" />", false)]
    [InlineData("<table class=\"table record-table\">\n</table>", false)]
    public void The_scanner_finds_unframed_paged_tables(string markup, bool expected)
    {
        Assert.Equal(expected, HasUnframedPagedTable(markup));
    }

    private static bool HasUnframedPagedTable(string markup) =>
        markup.Contains("<Pager ", StringComparison.Ordinal)
        && Tables().Matches(markup).Any(table => !table.Groups["frame"].Success);

    [GeneratedRegex(@"(?<frame><div class=""table-frame[^\n]*\n\s*)?<table class=""[^""]*record-table")]
    private static partial Regex Tables();
}

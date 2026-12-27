using System.Text.RegularExpressions;

namespace Modulix.ArchitectureTests;

/// <summary>
/// Arayüz tasarım kuralı (CLAUDE.md, liste ekranları): satıra çift tıklama menüdeki "Düzenle" eylemini açar. Bunun için "Düzenle"
/// düğmesi olan <c>RowMenu</c> <c>RowOpen</c> taşır. <c>record-table</c> içermeyen dosyalar (kart listeleri) kapsam dışıdır.
/// </summary>
public sealed partial class RowOpenRulesTests
{
    [Fact]
    public void Row_menus_with_an_edit_button_declare_row_open()
    {
        var web = new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "Modulix.Web"));
        var violations = web.EnumerateFiles("*.razor", SearchOption.AllDirectories)
            .Select(file => (File: Path.GetRelativePath(web.FullName, file.FullName), Markup: File.ReadAllText(file.FullName)))
            .Where(p => p.Markup.Contains("record-table", StringComparison.Ordinal) && CountMissing(p.Markup) > 0)
            .Select(p => p.File)
            .ToList();

        Assert.True(
            violations.Count == 0,
            "RowOpen'sız \"Düzenle\" satır menüsü var:" + Environment.NewLine + string.Join(Environment.NewLine, violations)
            + Environment.NewLine + "RowMenu'ya menüdeki düzenle eylemini (aynı yetki koşuluyla) RowOpen olarak verin.");
    }

    [Theory]
    [InlineData("<RowMenu Label=\"x\">\n<button role=\"menuitem\" @onclick=\"() => Edit(a)\">@Texts.Get(\"common.edit\")</button>\n</RowMenu>", 1)]
    [InlineData("<RowMenu RowOpen=\"() => Edit(a)\">\n<button role=\"menuitem\">@Texts.Get(\"common.edit\")</button>\n</RowMenu>", 0)]
    [InlineData("<RowMenu Label=\"x\">\n<a role=\"menuitem\" href=\"x\">@Texts.Get(\"common.edit\")</a>\n</RowMenu>", 0)]
    public void The_scanner_finds_edit_buttons_without_row_open(string markup, int expected)
    {
        Assert.Equal(expected, CountMissing(markup));
    }

    private static int CountMissing(string markup) =>
        RowMenus().Matches(markup).Count(menu =>
            !menu.Groups["open"].Value.Contains("RowOpen=", StringComparison.Ordinal)
            && Buttons().Matches(menu.Value).Any(button =>
                button.Value.Contains("role=\"menuitem\"", StringComparison.Ordinal)
                && button.Value.Contains("common.edit", StringComparison.Ordinal)));

    // Açılış etiketi tek satırdır (öznitelik ifadelerindeki ">" etiketi erken bitirmesin diye satır sonuna kadar alınır).
    [GeneratedRegex(@"(?<open><RowMenu(?=[\s>])[^\n]*)\n.*?</RowMenu>", RegexOptions.Singleline)]
    private static partial Regex RowMenus();

    [GeneratedRegex(@"<button\b.*?</button>", RegexOptions.Singleline)]
    private static partial Regex Buttons();
}

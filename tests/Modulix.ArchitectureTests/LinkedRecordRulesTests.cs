using System.Text.RegularExpressions;

namespace Modulix.ArchitectureTests;

/// <summary>
/// Kayda doğrudan bağlantı (<c>?ac={id}</c>, ADR-0053): arayüzde bu biçimde bağlanan her yolun sayfası parametreyi okuyup kaydı açmalıdır; yoksa
/// bağlantı sessizce düz listeye gider. Sayfa bunu kendisi yapar (<c>SupplyParameterFromQuery</c>) ya da çizdiği ortak liste bileşeni yapar
/// (sorgu dizesinden okur; ör. <c>CargoList</c>).
/// </summary>
public sealed partial class LinkedRecordRulesTests
{
    [Fact]
    public void Every_page_linked_with_ac_opens_the_linked_record()
    {
        var web = new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "Modulix.Web"));
        var separator = Path.DirectorySeparatorChar;
        var files = web.EnumerateFiles("*.razor", SearchOption.AllDirectories)
            .Where(f => !f.FullName.Contains($"{separator}obj{separator}") && !f.FullName.Contains($"{separator}bin{separator}"))
            .ToDictionary(f => f.FullName, f => File.ReadAllText(f.FullName));
        var components = files.ToLookup(f => Path.GetFileNameWithoutExtension(f.Key), f => f.Value);
        var links = files.Values.SelectMany(text => Link().Matches(text).Select(m => m.Groups["path"].Value)).Distinct().ToList();

        // Desen bozulursa test boş yere geçmesin.
        Assert.NotEmpty(links);
        var violations = new List<string>();
        foreach (var path in links)
        {
            var page = files.Values.SingleOrDefault(text => Page().Matches(text).Any(m => m.Groups["path"].Value == path));
            if (page is null)
            {
                violations.Add($"{path}: bu yolda sayfa yok");
                continue;
            }

            var candidates = ComponentTag().Matches(page).SelectMany(m => components[m.Groups["name"].Value]).Prepend(page);
            if (!candidates.Any(text => ReadsParameter().IsMatch(text) && text.Contains("await OpenLinkedAsync()", StringComparison.Ordinal)))
            {
                violations.Add($"{path}: sayfa \"ac\" parametresini okuyup OpenLinkedAsync çağırmalı");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    // href="yol?ac=…" ve kodda üretilen $"yol?ac=…".
    [GeneratedRegex(@"""/?(?<path>[a-z0-9/-]+)\?ac=")]
    private static partial Regex Link();

    [GeneratedRegex(@"^@page\s+""/(?<path>[^""]*)""", RegexOptions.Multiline)]
    private static partial Regex Page();

    [GeneratedRegex(@"<(?<name>[A-Z]\w*)\b")]
    private static partial Regex ComponentTag();

    [GeneratedRegex(@"SupplyParameterFromQuery\(Name = ""ac""\)|ParseQueryString\([^;]*\[""ac""\]")]
    private static partial Regex ReadsParameter();
}

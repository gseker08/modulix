using System.Text.Json;
using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>
/// ADR-0034: ek ücret kuralı türü/görünüm/işleç adları ve müşteri adayı puan alanı/işleç adları dinamik anahtarlarla (<c>{grup}.{anahtar küçük harf}</c>)
/// çözülür; kullanım yeri statik taramayla bulunamadığı için her kaynak satırının üç sözlükte karşılığı burada denetlenir.
/// </summary>
public class CrmTextMigrationLabelsTests
{
    private static Dictionary<string, string> Dictionary(string language)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "Modulix.Core", "Localization", "Texts", "tr.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(directory!.FullName, "src", "Modulix.Core", "Localization", "Texts", $"{language}.json")))!;
    }

    private static IEnumerable<(string Key, string Source)> Rows()
    {
        foreach (var (key, label) in SurchargeLabels.Kinds) { yield return ($"{SurchargeLabels.KindGroup}.{key.ToLowerInvariant()}", label); }
        foreach (var (key, label) in SurchargeLabels.Presentations) { yield return ($"{SurchargeLabels.PresentationGroup}.{key.ToLowerInvariant()}", label); }
        foreach (var (key, label) in SurchargeLabels.Operators) { yield return ($"{SurchargeLabels.OperatorGroup}.{key.ToLowerInvariant()}", label); }
        foreach (var field in LeadScoreCatalog.Fields) { yield return ($"{CrmText.LeadScoreFieldGroup}.{field.Key.ToLowerInvariant()}", field.Label); }
        foreach (var op in new[] { LeadScoreCatalog.EqualsTo, LeadScoreCatalog.NotEquals, LeadScoreCatalog.Contains, LeadScoreCatalog.IsSet, LeadScoreCatalog.IsEmpty, LeadScoreCatalog.AtLeast })
        {
            yield return ($"{CrmText.LeadScoreOperatorGroup}.{op.ToLowerInvariant()}", LeadScoreCatalog.OperatorLabel(op));
        }
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("en")]
    [InlineData("az")]
    public void Every_row_has_a_text_in_each_language(string language)
    {
        var texts = Dictionary(language);
        var missing = Rows().Where(r => !texts.TryGetValue(r.Key, out var text) || string.IsNullOrWhiteSpace(text)).Select(r => $"{language}: {r.Key}").ToList();
        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Turkish_dictionary_matches_the_source_labels()
    {
        // Sözlük yüklü değilken etiketler kaynak metindir; Türkçe sözlük bunlarla aynı olmalı (görünür değişiklik yok).
        var texts = Dictionary("tr");
        var different = Rows().Where(r => texts[r.Key] != r.Source).Select(r => $"{r.Key}: '{texts[r.Key]}' != '{r.Source}'").ToList();
        Assert.True(different.Count == 0, string.Join(Environment.NewLine, different));
    }

    [Fact]
    public void Summary_sentences_keep_their_placeholders_in_every_language()
    {
        foreach (var language in new[] { "tr", "en", "az" })
        {
            var texts = Dictionary(language);
            Assert.Contains("{0}", texts["crm.surcharge.summary.fixed"]);
            Assert.Contains("{1}", texts["crm.surcharge.summary.percent"]);
            Assert.Contains("{1}", texts["crm.surcharge.summary.minimum"]);
            Assert.Contains("{2}", texts["crm.surcharge.summary.duration"]);
        }
    }

    [Fact]
    public void Condition_text_keeps_the_source_format_without_a_loaded_dictionary()
    {
        Assert.Equal("Ülke eşittir \"TR\"", CrmText.LeadScoreCondition("country", LeadScoreCatalog.EqualsTo, "TR"));
        Assert.Equal("Hareketsiz gün sayısı en az 30", CrmText.LeadScoreCondition("inactiveDays", LeadScoreCatalog.AtLeast, "30"));
        Assert.Equal("E-posta dolu", CrmText.LeadScoreCondition("email", LeadScoreCatalog.IsSet, null));
    }
}

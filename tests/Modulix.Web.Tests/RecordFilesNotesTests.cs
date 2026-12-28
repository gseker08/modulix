using System.Text.Json;

namespace Modulix.Web.Tests;

/// <summary>Kayıt dosya ve notları tek paneli (RecordFilesNotes): yazma düğmeleri yazma yetkisine bağlıdır, dosya ve notlar yetkisizde de listelenir,
/// boş ve özet metinleri doğru, AttachmentPanel varsayılan (tablo) görünümü geriye uyumludur.
/// Test projesinde bUnit yoktur; bileşen render edilmez, kaynak metni ve sözlük anahtarları denetlenir.</summary>
public class RecordFilesNotesTests
{
    private static string RepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        return directory!.FullName;
    }

    private static string Component(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "src", "Modulix.Web", "Components", file)).ReplaceLineEndings("\n");

    private static string Between(string source, string start, string end)
    {
        int from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Başlangıç bulunamadı: {start}");
        int to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(to >= 0, $"Bitiş bulunamadı: {end}");
        return source[from..to];
    }

    // AttachmentPanel'in Compact dalı: "@if (Compact)" ile tablo dalının "else" satırı arasındaki kısım.
    private static string CompactBranch() => Between(Component("AttachmentPanel.razor"), "@if (Compact)", "else\n{");

    [Fact]
    public void CanWrite_DosyaEkleVeNotEkleCizilirVeDosyaHapindaOnayliSilmeVardir()
    {
        string compact = CompactBranch();
        string bar = Between(compact, "@if (CanWrite)", "@BarEnd");
        Assert.Contains("Texts.Get(\"files.add\")", bar);
        Assert.Contains("<InputFile", bar);

        string razor = Component("RecordFilesNotes.razor");
        Assert.Contains("Texts.Get(\"notes.panel.add\")", Between(razor, "<BarEnd>", "</BarEnd>"));
        Assert.Contains("@if (CanWrite)", Between(razor, "<BarEnd>", "</BarEnd>"));

        int confirm = compact.IndexOf("<ConfirmAction", StringComparison.Ordinal);
        Assert.True(confirm > 0, "Dosya hapında ConfirmAction yok.");
        int guard = compact.LastIndexOf("@if (CanWrite)", confirm, StringComparison.Ordinal);
        Assert.True(guard > compact.IndexOf("<ul class=\"file-pills\"", StringComparison.Ordinal), "Silme düğmesi CanWrite korumasında değil.");
        Assert.Contains("Texts.Get(\"common.delete\")", compact[confirm..]);
    }

    [Fact]
    public void CanWriteFalse_DosyaVeNotListesiYetkisizdeDeCizilir_YazmaDugmeleriCizilmez()
    {
        string compact = CompactBranch();
        int list = compact.IndexOf("<ul class=\"file-pills\"", StringComparison.Ordinal);
        int link = compact.IndexOf("<a href=\"@($\"/api/files/{file.Id}/content\")\"", StringComparison.Ordinal);
        Assert.True(list > 0 && link > list, "Dosya listesi yok.");

        // Dosya bağlantısı ile listenin başı arasında yazma korumasının olmaması: liste yetkisiz kullanıcıya da gösterilir.
        Assert.DoesNotContain("@if (CanWrite)", compact[list..link]);

        string notes = Component("NotesPanel.razor");
        string noteList = Between(notes, "<div class=\"note-list\">", "</section>");
        Assert.True(noteList.IndexOf("<p class=\"note-body\">", StringComparison.Ordinal) > noteList.IndexOf("@foreach (var note in items)", StringComparison.Ordinal));
        Assert.DoesNotContain("@if (CanWrite)", noteList);

        // Not düğmeleri ve silme yalnızca yazma yetkisi (ve yazar) ile çizilir.
        Assert.Contains("var mine = IsMine(note) && CanWrite;", notes);
    }

    [Fact]
    public void Ozet_BosDurumdaTekSatirBosMetni_DoluDurumdaSayiOzeti()
    {
        string razor = Component("RecordFilesNotes.razor");
        Assert.Contains("(0, 0) => Texts.Get(\"files-notes.empty\")", razor);
        Assert.Contains("({ } files, { } count) => Texts.Get(\"files-notes.summary\", files, count)", razor);
        Assert.Contains("<span class=\"files-notes-summary\" aria-live=\"polite\">@Summary</span>", razor);
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("en")]
    [InlineData("az")]
    public void Metin_Anahtarlari_UcSozlukteDeVardir(string language)
    {
        string path = Path.Combine(RepoRoot(), "src", "Modulix.Core", "Localization", "Texts", $"{language}.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));

        foreach (string key in new[] { "files-notes.empty", "files-notes.summary", "files.add", "notes.panel.add", "common.delete" })
        {
            Assert.True(document.RootElement.TryGetProperty(key, out _), $"{language}.json içinde anahtar yok: {key}");
        }
    }

    [Fact]
    public void AttachmentPanel_CompactVarsayilanDegilTabloGorunumuKorunur()
    {
        string source = Component("AttachmentPanel.razor");
        Assert.Contains("[Parameter] public bool Compact { get; set; }", source);

        // Tablo ve boş durum yalnızca Compact olmayan (else) dalda.
        int elseBranch = source.IndexOf("else\n{", StringComparison.Ordinal);
        int table = source.IndexOf("<table class=\"table record-table\">", StringComparison.Ordinal);
        Assert.True(elseBranch > 0 && table > elseBranch, "Tablo görünümü Compact olmayan dalda değil.");
        Assert.Contains("<EmptyState Compact=\"true\" Title=\"@(EmptyText ?? Texts.Get(\"files.empty\"))\" />", source[elseBranch..]);
    }
}

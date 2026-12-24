using Modulix.Shared.Templates;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Belge şablonu ekranlarının istemci mantığı (ADR-0066 dilim d4): süzme, sıralama, alan işareti ve kaydetme isteği.</summary>
public class DocumentTemplateScreenTests
{
    private static DocumentTemplateDto Template(string name, string entity, string status, string? kind = null, int day = 0) =>
        new(Guid.NewGuid(), name, entity, kind, "Organization", null, Guid.NewGuid(), status, 20, true, true,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(day), 1, [new DocumentTemplateTextDto("tr", "<p>Gövde</p>")]);

    private static readonly DocumentTemplateDto[] Items =
    [
        Template("Üst yazı", "crm.quote", "Active", "Mektup", 2),
        Template("Fiyat teyidi", "crm.opportunity", "Draft", day: 1),
    ];

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void CanOfferGenerate_IkiIzniDeIster(bool canGenerate, bool canRead, bool expected) =>
        Assert.Equal(expected, TemplateText.CanOfferGenerate(canGenerate, canRead));

    [Theory]
    [InlineData(null, "Teklif.pdf")]
    [InlineData("  ", "Teklif.pdf")]
    [InlineData(" Üst yazı ", "Üst yazı.pdf")]
    [InlineData("mektup.PDF", "mektup.PDF")]
    public void PdfFileName_BosAdiVeUzantiyiTamamlar(string? typed, string expected) =>
        Assert.Equal(expected, TemplateText.PdfFileName(typed, "Teklif.pdf"));

    [Fact]
    public void FilterDocuments_AramaVeSuzgecleriUygular()
    {
        Assert.Equal(2, TemplateText.FilterDocuments(Items, null, null, null, null, k => k ?? "").Count);
        Assert.Equal(["Üst yazı"], TemplateText.FilterDocuments(Items, "mektup", null, null, null, k => k ?? "").Select(t => t.Name));
        Assert.Equal(["Fiyat teyidi"], TemplateText.FilterDocuments(Items, null, "crm.opportunity", null, "Draft", k => k ?? "").Select(t => t.Name));
        Assert.Empty(TemplateText.FilterDocuments(Items, null, null, "Personal", null, k => k ?? ""));
    }

    [Fact]
    public void SortDocuments_AnahtaraGoreSiralar()
    {
        Assert.Equal(["Üst yazı", "Fiyat teyidi"], TemplateText.SortDocuments(Items, "-updated", k => k ?? "").Select(t => t.Name));
        Assert.Equal(["Fiyat teyidi", "Üst yazı"], TemplateText.SortDocuments(Items, "updated", k => k ?? "").Select(t => t.Name));
    }

    [Fact]
    public void RecordFieldTag_AlanOnekiEkler() => Assert.Equal("{{alan.title}}", TemplateText.RecordFieldTag("title"));

    [Fact]
    public void DocumentRequest_BosDilSatiriniGondermezVeMetinleriKirpar()
    {
        DocumentTextRow[] rows =
        [
            new() { Language = "tr", BodyHtml = "<p align=\"right\">A</p>", HeaderText = " Üst ", FooterText = "" },
            new() { Language = "en", BodyHtml = "  " },
            new() { Language = "az", FooterText = "Alt" },
        ];

        SaveDocumentTemplateRequest request = TemplateText.DocumentRequest(
            " Ad ", "crm.quote", " ", "Organization", Guid.NewGuid().ToString(), "Draft", 25, false, true, rows, 3);

        Assert.Equal("Ad", request.Name);
        Assert.Null(request.DocumentKind);
        Assert.Null(request.TeamId);
        Assert.Equal(25, request.MarginMm);
        Assert.False(request.ShowLogo);
        Assert.Equal(3, request.Version);
        Assert.Equal(["tr", "az"], request.Texts!.Select(t => t.Language));
        Assert.Equal("Üst", request.Texts![0].HeaderText);
        Assert.Equal("<p align=\"right\">A</p>", request.Texts![0].BodyHtml);
    }

    [Fact]
    public void DocumentRequest_GorunurdeBosGovdeyiGondermez()
    {
        DocumentTextRow[] rows =
        [
            new() { Language = "tr", BodyHtml = "<p><br></p>" },
            new() { Language = "en", BodyHtml = "<br>", HeaderText = "Üst" },
        ];

        SaveDocumentTemplateRequest request = TemplateText.DocumentRequest("A", "crm.quote", "", "Personal", "", "Draft", 20, true, true, rows, 0);

        DocumentTemplateTextDto text = Assert.Single(request.Texts!);
        Assert.Equal("en", text.Language);
        Assert.Equal(string.Empty, text.BodyHtml);
    }

    [Fact]
    public void DocumentRequest_EkipKapsamindaEkibiGonderir()
    {
        Guid team = Guid.NewGuid();
        Assert.Equal(team, TemplateText.DocumentRequest("A", "", "", "Team", team.ToString(), "Draft", 20, true, true, [], 0).TeamId);
    }

    [Fact]
    public void SamplePdfUrl_DiliSorguyaEkler()
    {
        Guid id = Guid.NewGuid();
        Assert.Equal($"/api/templates/documents/{id}/sample-pdf?language=az", TemplateText.SamplePdfUrl(id, "az"));
        Assert.Equal($"/api/templates/documents/{id}/sample-pdf", TemplateText.SamplePdfUrl(id, ""));
    }
}

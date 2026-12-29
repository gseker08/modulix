using Modulix.Shared.Templates;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Şablon ekranlarının istemci mantığı (ADR-0066): arama, süzme, sıralama, alan işareti ve kapsam seçenekleri.</summary>
public class TemplateScreenTests
{
    private static TemplateDto Template(string name, string? entity, string scope, string status, DateTimeOffset? updated = null, string? usage = null) =>
        new(Guid.NewGuid(), name, entity, usage, scope, null, Guid.NewGuid(), status, DateTimeOffset.UnixEpoch, updated ?? DateTimeOffset.UnixEpoch, 1,
            [new TemplateTextDto("tr", "Konu", "<p>Gövde</p>")]);

    private static readonly TemplateDto[] Items =
    [
        Template("Teklif gönderimi", "crm.quote", "Organization", "Active", DateTimeOffset.UnixEpoch.AddDays(2), "Teklif"),
        Template("Hoş geldiniz", null, "Personal", "Draft", DateTimeOffset.UnixEpoch.AddDays(1)),
        Template("Şikâyet yanıtı", "support.ticket", "Team", "Active", DateTimeOffset.UnixEpoch.AddDays(3), "Destek"),
    ];

    [Fact]
    public void Filter_AramaVeSuzgecleriUygular()
    {
        Assert.Equal(3, TemplateText.Filter(Items, null, null, null, null).Count);
        Assert.Equal(["Teklif gönderimi"], TemplateText.Filter(Items, "teklif", null, null, null).Select(t => t.Name));
        Assert.Equal(["Şikâyet yanıtı"], TemplateText.Filter(Items, "destek", null, null, null).Select(t => t.Name));
        Assert.Equal(["Teklif gönderimi", "Şikâyet yanıtı"], TemplateText.Filter(Items, null, null, null, "Active").Select(t => t.Name));
        Assert.Equal(["Hoş geldiniz"], TemplateText.Filter(Items, null, null, "Personal", null).Select(t => t.Name));
        Assert.Equal(["Şikâyet yanıtı"], TemplateText.Filter(Items, null, "support.ticket", null, null).Select(t => t.Name));
        Assert.Empty(TemplateText.Filter(Items, "yok böyle", null, null, null));
    }

    [Fact]
    public void Sort_AnahtaraGoreSiralar()
    {
        Assert.Equal(["Şikâyet yanıtı", "Teklif gönderimi", "Hoş geldiniz"], TemplateText.Sort(Items, "-updated", k => k ?? "").Select(t => t.Name));
        Assert.Equal(["Hoş geldiniz", "Şikâyet yanıtı", "Teklif gönderimi"], TemplateText.Sort(Items, "name", k => k ?? "").Select(t => t.Name));
    }

    [Fact]
    public void ForUse_YalnizEtkinGenelVeKayitTuruSablonlariniVerir()
    {
        Assert.Equal(["Teklif gönderimi"], TemplateText.ForUse(Items, "crm.quote").Select(t => t.Name));
        Assert.Empty(TemplateText.ForUse(Items, null));
        Assert.Single(TemplateText.ForUse([Template("Genel", null, "Organization", "Active")], null));
    }

    [Fact]
    public void ForAutomation_YalnizEtkinKurulusVeUyumluTurSablonlariniVerir()
    {
        TemplateDto[] items =
        [
            Template("Genel", null, "Organization", "Active"),
            Template("Teklif", "crm.quote", "Organization", "Active"),
            Template("Kişisel", "crm.quote", "Personal", "Active"),
            Template("Ekip", "crm.quote", "Team", "Active"),
            Template("Taslak", "crm.quote", "Organization", "Draft"),
            Template("Talep", "support.ticket", "Organization", "Active"),
        ];

        Assert.Equal(["Genel", "Teklif"], TemplateText.ForAutomation(items, "crm.quote").Select(t => t.Name));
        Assert.Equal(["Genel"], TemplateText.ForAutomation(items, null).Select(t => t.Name));
    }

    [Fact]
    public void Akis_SablonKimligiYerineAdiniGosterir()
    {
        string id = Guid.NewGuid().ToString();
        System.Text.Json.JsonElement definition = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            trigger = new { type = "manual" },
            actions = new[] { new { id = "eposta", action = "core.email-template.send", parameters = new { templateId = id } } },
        });

        FlowNode named = AutomationFlow.Build(definition, null, [], new Dictionary<string, string> { [id] = "Teklif gönderimi" })[^1];
        Assert.Equal(["templateId: Teklif gönderimi"], named.Lines);
        Assert.Equal([$"templateId: {id}"], AutomationFlow.Build(definition, null, [])[^1].Lines);
    }

    [Fact]
    public void Imza_SecenekleriVeVarsayilani()
    {
        SignatureDto Signature(string kind, bool isDefault) =>
            new(Guid.NewGuid(), kind, null, kind, "<p>x</p>", isDefault, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1);

        var other = Signature("User", false);
        var preferred = Signature("User", true);
        var organization = Signature("Organization", false);

        var choices = TemplateText.SignatureChoices([other, preferred], organization, true);
        Assert.Equal([preferred, other, organization], choices);
        Assert.Equal(preferred.Id, TemplateText.DefaultSignature(choices));
        Assert.Equal(organization.Id, TemplateText.DefaultSignature(TemplateText.SignatureChoices([preferred], organization, false)));
        Assert.Null(TemplateText.DefaultSignature(TemplateText.SignatureChoices([other], null, true)));
    }

    [Theory]
    [InlineData("", "şablon", 100, "şablon")]
    [InlineData("yazı\n", "şablon", 100, "yazı\n\nşablon")]
    [InlineData("yazı", "şablon", 8, null)]
    public void AppendToReply_YazilaniSilmez_SiniriAsmaz(string body, string text, int max, string? expected) =>
        Assert.Equal(expected, TemplateText.AppendToReply(body, text, max));

    [Theory]
    // İlk şablon: boş yanıta konur, yazılanın sonuna eklenir.
    [InlineData("", null, "yeni", 100, "yeni")]
    [InlineData("yazı", null, "yeni", 100, "yazı\n\nyeni")]
    // Şablon değişince öncekinin yerine geçer; aynı şablon ikinci kez seçilince çoğalmaz.
    [InlineData("eski", "eski", "yeni", 100, "yeni")]
    [InlineData("eski", "eski", "eski", 100, "eski")]
    [InlineData("yazı\n\neski\n\nsonra", "eski", "yeni", 100, "yazı\n\nyeni\n\nsonra")]
    // Satır sonu farkı (sunucu "\r\n", metin kutusu "\n") eşleşmeyi bozmaz.
    [InlineData("bir\niki", "bir\r\niki", "yeni", 100, "yeni")]
    // Kullanıcı şablon metnini düzenlediyse silinmez, yenisi sona eklenir.
    [InlineData("eski, düzenlendi", "eski metin", "yeni", 100, "eski, düzenlendi\n\nyeni")]
    // Şablon metni yanıtta iki kez geçiyorsa (kullanıcı aynısını yazdıysa) hiçbiri silinmez.
    [InlineData("eski\n\neski", "eski", "yeni", 100, "eski\n\neski\n\nyeni")]
    [InlineData("eski", "eski", "çok uzun şablon", 8, null)]
    public void PlaceInReply_OncekiSablonunYerineKoyar_YazilaniSilmez(string body, string? previous, string text, int max, string? expected) =>
        Assert.Equal(expected, TemplateText.PlaceInReply(body, previous, text, max));

    [Fact]
    public void Tag_AlanIsaretiniKurar()
    {
        Assert.Equal("{{firma.ad}}", TemplateText.Tag("firma.ad"));
    }

    [Fact]
    public void ScopeOptions_KurulusVeEkipYalnizYonetimIzniyle()
    {
        Assert.Equal(["Organization", "Team", "Personal"], TemplateText.ScopeOptions(true));
        Assert.Equal(["Personal"], TemplateText.ScopeOptions(false));
    }

    [Fact]
    public void Row_DtoyaDonusur()
    {
        TemplateTextRow row = TemplateTextRow.From(new TemplateTextDto("en", "Subject", "<p>x</p>"));
        row.Subject = "Changed";
        Assert.Equal(new TemplateTextDto("en", "Changed", "<p>x</p>"), row.ToDto());
    }

    [Theory]
    [InlineData(false, null, "templates.preview.unsaved")]
    [InlineData(true, "Draft", "templates.preview.draft")]
    [InlineData(true, "Active", null)]
    public void PreviewBlockKey_YeniVeTaslakSablonuEngeller(bool saved, string? status, string? expected) =>
        Assert.Equal(expected, TemplateText.PreviewBlockKey(saved ? Guid.NewGuid() : null, status));

    [Fact]
    public void PickerEntity_YalnizcaKatalogdakiTuruVerir()
    {
        var catalog = new TemplateCatalogDto([new TemplateEntityDto("crm.quote", "Teklif", "crm", [])], []);
        Assert.Equal("crm.quote", TemplateText.PickerEntity(catalog, "crm.quote"));
        Assert.Null(TemplateText.PickerEntity(catalog, "support.ticket"));
        Assert.Null(TemplateText.PickerEntity(catalog, null));
        Assert.Null(TemplateText.PickerEntity(null, "crm.quote"));
    }

    [Fact]
    public void CopyName_SonekEkler_UzunlukSiniriniAsmaz()
    {
        Assert.Equal("Teklif (kopya)", TemplateText.CopyName(" Teklif ", " (kopya)"));
        string copy = TemplateText.CopyName(new string('a', 150), " (kopya)");
        Assert.Equal(150, copy.Length);
        Assert.EndsWith(" (kopya)", copy);
    }

    [Fact]
    public void UserSignaturesEnabled_AyarDegerineBakar_YoksaAcik()
    {
        static Modulix.Shared.Settings.SettingDto Setting(string value) =>
            new(Modulix.Shared.Settings.SettingKeys.UserSignaturesEnabled, "core", "g", "l", null, default, 0, false, [], "true", value, 1);

        Assert.True(TemplateText.UserSignaturesEnabled([Setting("true")]));
        Assert.False(TemplateText.UserSignaturesEnabled([Setting("false")]));
        Assert.True(TemplateText.UserSignaturesEnabled([]));
    }

    [Theory]
    [InlineData(true, "Organization", false, true)]
    [InlineData(true, "Team", false, true)]
    [InlineData(true, "Personal", false, false)]
    [InlineData(true, "Organization", true, false)]
    [InlineData(false, "Organization", false, false)]
    public void IsReadOnly_YalnizYonetimIzniOlmayanKurulusVeEkipte(bool existing, string scope, bool canManage, bool expected) =>
        Assert.Equal(expected, TemplateText.IsReadOnly(existing, scope, canManage));

    [Theory]
    [InlineData("Organization", false, true, "Organization")]
    [InlineData("Team", false, true, "Team")]
    [InlineData("Personal", false, true, "Personal")]
    public void ScopeChoices_SaltOkunurdaYalnizMevcutKapsam(string scope, bool canManage, bool readOnly, string only) =>
        Assert.Equal([only], TemplateText.ScopeChoices(scope, canManage, readOnly));

    [Fact]
    public void ScopeChoices_YonetimIzniyleHepsi_IzinsizKisisel_MevcutKapsamEklenir()
    {
        Assert.Equal(["Organization", "Team", "Personal"], TemplateText.ScopeChoices("Team", true, false));
        Assert.Equal(["Personal"], TemplateText.ScopeChoices("Personal", false, false));
        Assert.Equal(["Personal", "Team"], TemplateText.ScopeChoices("Team", false, false));
    }

    [Theory]
    [InlineData("Organization", true, true, true)]
    [InlineData("Team", true, true, true)]
    [InlineData("Personal", true, true, true)]
    [InlineData("Organization", false, true, false)]
    [InlineData("Team", false, true, false)]
    [InlineData("Personal", false, true, true)]
    [InlineData("Personal", false, false, false)]
    [InlineData("Organization", true, false, true)]
    public void CanDelete_KisiseliOkuyanKurulusuYoneten(string scope, bool canManage, bool canRead, bool expected) =>
        Assert.Equal(expected, TemplateText.CanDelete(scope, canManage, canRead));

    [Theory]
    [InlineData("Personal", true)]
    [InlineData("Organization", false)]
    [InlineData("Team", false)]
    public void NeedsHandoverConfirm_YalnizKisiselDevirde(string scope, bool expected) =>
        Assert.Equal(expected, TemplateText.NeedsHandoverConfirm(scope));

    [Fact]
    public void CanCopy_VeCopyScope_IzneBaglidir()
    {
        Assert.True(TemplateText.CanCopy(true));
        Assert.False(TemplateText.CanCopy(false));
        Assert.Equal("Team", TemplateText.CopyScope("Team", true));
        Assert.Equal("Personal", TemplateText.CopyScope("Team", false));
        Assert.Equal("Personal", TemplateText.CopyScope("Organization", false));
    }
}

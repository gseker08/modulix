using System.Text.RegularExpressions;
using Modulix.Shared.Ai;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Yapay zekâ önerisi ekranlarının istemci mantığı: durum sekmeleri, eylemler, bağlantı ayrıştırma ve etiket geri düşüşü.</summary>
public class AiProposalScreenTests
{
    [Theory]
    [InlineData("Pending", AiProposalTab.Open, "Onay bekliyor")]
    [InlineData("Applying", AiProposalTab.Open, "Uygulanıyor")]
    [InlineData("Applied", AiProposalTab.Applied, "Uygulandı")]
    [InlineData("AppliedPartially", AiProposalTab.Applied, "Kısmen uygulandı")]
    [InlineData("Failed", AiProposalTab.Closed, "Uygulanamadı")]
    [InlineData("Rejected", AiProposalTab.Closed, "Reddedildi")]
    [InlineData("Expired", AiProposalTab.Closed, "Süresi doldu")]
    [InlineData("Unknown", AiProposalTab.Closed, "Sonuç belirsiz")]
    public void DurumSekmesiVeEtiketi(string status, AiProposalTab tab, string label)
    {
        Assert.Equal(tab, AiProposalText.TabOf(status));
        Assert.True(AiProposalText.InTab(AiProposalTab.All, status));
        Assert.True(AiProposalText.InTab(tab, status));
        Assert.Equal(label, AiProposalText.StatusLabel(status));
        Assert.NotEmpty(AiProposalText.StatusDescription(status));
    }

    [Theory]
    [InlineData("Pending", "Yapılacak değişiklik")]
    [InlineData("Applying", "Yapılacak değişiklik")]
    [InlineData("Applied", "Yapılan değişiklik")]
    [InlineData("AppliedPartially", "Yapılan değişiklik")]
    [InlineData("Rejected", "Önerilen değişiklik")]
    [InlineData("Failed", "Önerilen değişiklik")]
    [InlineData("Expired", "Önerilen değişiklik")]
    [InlineData("Unknown", "Önerilen değişiklik")]
    public void DegisiklikTablosuBasligi(string status, string title) => Assert.Equal(title, AiProposalText.ChangesTitle(status));

    [Theory]
    [InlineData("Pending", true, true, true, false)]
    [InlineData("Applying", true, true, false, true)]
    [InlineData("Applied", false, false, false, false)]
    [InlineData("AppliedPartially", false, false, false, false)]
    [InlineData("Failed", false, false, false, false)]
    [InlineData("Rejected", false, false, false, false)]
    [InlineData("Expired", false, false, false, false)]
    [InlineData("Unknown", false, false, false, false)]
    public void EylemMatrisi(string status, bool approve, bool reject, bool cancel, bool closeOnly) =>
        Assert.Equal(
            new AiProposalActions(approve, reject, cancel, closeOnly),
            AiProposalText.Actions(status, DateTimeOffset.UnixEpoch.AddSeconds(1), DateTimeOffset.UnixEpoch));

    [Theory]
    [InlineData("Pending", "Expired")]
    [InlineData("Applying", "Unknown")]
    [InlineData("Applied", "Applied")]
    public void SuresiGecenOnerideEylemYok(string status, string shown)
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        Assert.Equal(shown, AiProposalText.EffectiveStatus(status, now, now));
        Assert.Equal(status, AiProposalText.EffectiveStatus(status, now.AddSeconds(1), now));
        Assert.Equal(new AiProposalActions(false, false, false, false), AiProposalText.Actions(status, now, now));
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Applying")]
    public void GuncelHalYuklenemediyseEylemYok(string status) =>
        Assert.Equal(
            new AiProposalActions(false, false, false, false),
            AiProposalText.Actions(status, DateTimeOffset.UnixEpoch.AddSeconds(1), DateTimeOffset.UnixEpoch, stale: true));

    [Theory]
    [InlineData("Changed", true, true, false)]
    [InlineData("AlreadyDecided", true, false, false)]
    [InlineData("Expired", true, false, false)]
    [InlineData("Disabled", false, false, true)]
    [InlineData("KeyRevoked", false, false, true)]
    [InlineData("LimitReached", false, false, false)]
    [InlineData(null, false, false, false)]
    public void HataKodunaGoreYapilacaklar(string? code, bool reload, bool hint, bool blockApprove) =>
        Assert.Equal(new AiProposalFailure(reload, hint, blockApprove), AiProposalText.FailureOf(code));

    [Fact]
    public void KaliciUyari_IptalEdilmisAnahtardaKendiMetni()
    {
        Assert.Equal("anahtar iptal", AiProposalText.BlockedWarning("KeyRevoked", "anahtar iptal"));
        Assert.NotEqual("kapalı", AiProposalText.BlockedWarning("Disabled", "kapalı"));
    }

    [Fact]
    public void BaglantiAyristirma_GecerliBozukVeBilinmeyenTur()
    {
        Guid id = Guid.NewGuid();
        Assert.True(AiProposalText.TryParseLink($"crm.lead:{id}", out string entity, out Guid parsed));
        Assert.Equal(("crm.lead", id), (entity, parsed));
        Assert.Equal($"crm/leadler/{id}", AiProposalText.RecordPath(entity, parsed));
        Assert.Equal($"crm/firsatlar/{id}", AiProposalText.RecordPath("crm.opportunity", id));

        foreach (string? broken in new[] { null, "", "crm.lead", "crm.lead:", "crm.lead:abc", $":{id}" })
        {
            Assert.False(AiProposalText.TryParseLink(broken, out _, out _));
        }

        Assert.True(AiProposalText.TryParseLink($"x.y:{id}", out entity, out _));
        Assert.Null(AiProposalText.RecordPath(entity, id));
    }

    [Fact]
    public void BilinmeyenAksiyonVeAlanHamAnahtarlaGosterilir()
    {
        Assert.Equal("Takip aktivitesi oluştur", AiProposalText.ActionLabel("crm.follow-up.create"));
        Assert.Equal("x.y.create", AiProposalText.ActionLabel("x.y.create"));
        Assert.Equal("Atanan", AiProposalText.FieldLabel("assigneeId"));
        Assert.Equal("color", AiProposalText.FieldLabel("color"));
        Assert.Equal("Müşteri adayı", AiProposalText.EntityLabel("crm.lead"));
        Assert.Equal("x.y", AiProposalText.EntityLabel("x.y"));
    }

    [Fact]
    public void ListeAdi_KonuYoksaAksiyonEtiketi()
    {
        AiProposalDto proposal = new(
            Guid.NewGuid(), "crm.follow-up.create", "crm.lead", Guid.NewGuid(), [], "Pending",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, "v");

        Assert.Equal("Teklifi ara", AiProposalText.ProposalName(proposal with { Changes = [new("subject", "Eski", "Teklifi ara")] }));
        Assert.Equal("Takip aktivitesi oluştur", AiProposalText.ProposalName(proposal));
        Assert.Equal("Takip aktivitesi oluştur", AiProposalText.ProposalName(proposal with { Changes = [new("subject", "Eski", "  ")] }));
    }

    [Fact]
    public void DegerVeNotGosterimi()
    {
        Assert.Equal("—", AiProposalText.PlainValue("description", null));
        Assert.Equal("metin", AiProposalText.PlainValue("description", "metin"));
        Assert.Equal(CrmLabels.Date(new DateOnly(2026, 12, 31)), AiProposalText.PlainValue("dueDate", "2026-12-31"));
        Assert.Equal("yarın", AiProposalText.PlainValue("dueDate", "yarın"));

        AiProposalDto proposal = new(
            Guid.NewGuid(), "crm.follow-up.create", "crm.lead", Guid.NewGuid(), [], "Failed",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, "Not", "v");
        Assert.Equal("Not", AiProposalText.VisibleNote(proposal));
        Assert.Equal("Not", AiProposalText.VisibleNote(proposal with { Status = "AppliedPartially" }));
        Assert.Null(AiProposalText.VisibleNote(proposal with { Status = "Unknown" }));
    }

    [Fact]
    public void Ekran_YapayZekaMetniHamBasilmaz_BaglantilarSabitYol()
    {
        string web = WebRoot();
        string[] pages =
        [
            Path.Combine(web, "Pages", "AiProposals.razor"),
            Path.Combine(web, "Pages", "AiProposalDetail.razor"),
        ];

        foreach (string page in pages)
        {
            Assert.DoesNotContain("MarkupString", File.ReadAllText(page));
        }

        string detail = File.ReadAllText(pages[1]);
        Assert.Contains("new AiProposalDecisionRequest(proposal.Version)", detail);
        Assert.Contains("disabled=\"@(busy || !namesReady || approveWarning is not null)\"", detail);
        Assert.Contains("aria-busy=\"@(busy ? \"true\" : \"false\")\"", detail);
        Assert.Contains("approveWarning = AiProposalText.BlockedWarning(result.Code, message);", detail);
        Assert.Contains("failure.AddChangedHint", detail);
        Assert.Contains("ai.proposals.changed.hint", detail);

        string list = File.ReadAllText(pages[0]);
        Assert.Matches(new Regex("href=\"hesabim/yapay-zeka-onerileri/@proposal\\.Id\""), list);
    }

    [Fact]
    public void Onay_IstegiSurumTasir_VeRetSurumIleYapilir()
    {
        string detail = File.ReadAllText(Path.Combine(WebRoot(), "Pages", "AiProposalDetail.razor"));
        Assert.Contains("Api.PostAsync<AiProposalDto>($\"{Url}/{decision}\", new AiProposalDecisionRequest(proposal.Version))", detail);
        Assert.Contains("ConfirmAction @key=\"@proposal.Version\"", detail);
        Assert.Contains("OnConfirm=\"RejectAsync\"", detail);
    }

    private static string WebRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "Modulix.Web");
    }
}

using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Mükerrer taraması sekmesinin istemci mantığı: rozetler, kısmi neden metni, kayıt/birleştirme bağlantıları, izin kuralları.</summary>
public class DuplicateScanScreenTests
{
    private static DuplicateScanMemberDto Member(Guid id) => new(id, "Kayıt");

    [Theory]
    [InlineData("Completed", "stage-won")]
    [InlineData("Partial", "stage-proposal")]
    [InlineData("Failed", "stage-lost")]
    [InlineData("Running", "stage-negotiation")]
    public void StatusBadge_DurumuTonaCevirir(string status, string expected) => Assert.Equal(expected, DuplicateScanText.StatusBadge(status));

    [Fact]
    public void StrengthBadge_KesinKirmiziOlasiSari()
    {
        Assert.Equal("stage-lost", DuplicateScanText.StrengthBadge("Exact"));
        Assert.Equal("stage-negotiation", DuplicateScanText.StrengthBadge("Possible"));
    }

    [Fact]
    public void ReasonsText_NedenleriOkunurMetneCevirirBilinmeyeniOlduguGibiBirakir()
    {
        Assert.Equal(string.Empty, DuplicateScanText.ReasonsText([]));
        Assert.Equal(DuplicateScanText.ReasonLabel("time-limit") + "; yeni-neden", DuplicateScanText.ReasonsText(["time-limit", "yeni-neden"]));
        Assert.Equal("yeni-neden", DuplicateScanText.ReasonLabel("yeni-neden"));
    }

    [Theory]
    [InlineData("Completed", true)]
    [InlineData("Partial", true)]
    [InlineData("Running", false)]
    [InlineData("Failed", false)]
    public void HasGroups_YalnizBitenTaramadaGrupVardir(string status, bool expected) => Assert.Equal(expected, DuplicateScanText.HasGroups(status));

    [Fact]
    public void RecordHref_TureGoreKayitSayfasi()
    {
        Guid id = Guid.NewGuid();
        Assert.Equal($"crm/firmalar/{id}", DuplicateScanText.RecordHref("company", id));
        Assert.Equal($"crm/kisiler/{id}", DuplicateScanText.RecordHref("contact", id));
        Assert.Equal($"crm/leadler/{id}", DuplicateScanText.RecordHref("lead", id));
        Assert.Null(DuplicateScanText.RecordHref("x", id));
    }

    [Fact]
    public void MergeHref_IlkUyeHedefIkinciKaynak_MusteriAdayiIcinYok()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        DuplicateScanMemberDto[] members = [Member(first), Member(second), Member(Guid.NewGuid())];

        Assert.Equal($"crm/firmalar/{first}/birlestir?kaynak={second}", DuplicateScanText.MergeHref("company", members));
        Assert.Equal($"crm/kisiler/{first}/birlestir?kaynak={second}", DuplicateScanText.MergeHref("contact", members));
        Assert.Null(DuplicateScanText.MergeHref("lead", members));
        Assert.Null(DuplicateScanText.MergeHref("company", [Member(first)]));
    }

    [Fact]
    public void MergePermission_BirlestirmeIzniTureGore()
    {
        Assert.Equal(CrmAccess.CompaniesMerge, DuplicateScanText.MergePermission("company"));
        Assert.Equal(CrmAccess.ContactsMerge, DuplicateScanText.MergePermission("contact"));
        Assert.Null(DuplicateScanText.MergePermission("lead"));
    }

    [Fact]
    public void CanStart_YayinliKuralVeIzinGerektirir()
    {
        Assert.True(DuplicateScanText.CanStart(true, true, false));
        Assert.False(DuplicateScanText.CanStart(true, false, false));
        Assert.False(DuplicateScanText.CanStart(false, true, false));
        Assert.False(DuplicateScanText.CanStart(true, true, true));
    }

    [Fact]
    public void CanView_CalistirmaYaDaOkumaYeter()
    {
        Assert.True(DuplicateScanText.CanView(true, false));
        Assert.True(DuplicateScanText.CanView(false, true));
        Assert.False(DuplicateScanText.CanView(false, false));
        Assert.True(DuplicateScanText.CanExport(true));
        Assert.False(DuplicateScanText.CanExport(false));
    }

    [Fact]
    public void PageAccess_TaramaIzniOlanKullaniciSayfayiAcar()
    {
        Assert.Contains(Modulix.Shared.Crm.CrmAccess.DuplicateScansRun, DuplicateScanText.PageAccess);
        Assert.Contains(Modulix.Shared.Crm.CrmAccess.DuplicateScansRead, DuplicateScanText.PageAccess);
        Assert.Contains(Modulix.Shared.Crm.CrmAccess.DuplicateRulesRead, DuplicateScanText.PageAccess);
        Assert.Contains(Modulix.Shared.Crm.CrmAccess.BulkDeletesRun, DuplicateScanText.PageAccess);
        Assert.Contains(Modulix.Shared.Crm.CrmAccess.BulkDeletesRead, DuplicateScanText.PageAccess);
    }
}

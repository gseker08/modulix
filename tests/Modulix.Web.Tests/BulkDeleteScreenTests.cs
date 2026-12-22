using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Toplu silme sekmesinin istemci mantığı: ölçüt özeti, durum/neden metni, yazarak onay, zamanlama doğrulaması, izin ve sayfa erişimi.</summary>
public class BulkDeleteScreenTests
{
    private static BulkDeleteJobDto Job(string status, bool mine = true, string mode = "Now") => new(
        Guid.NewGuid(), "İş", "activity", "status=Completed;", 24, mode, "None", null, status, null, Guid.NewGuid(), 1000, 10, true, 0, 0, 0, null,
        DateTimeOffset.UtcNow, mine);

    [Fact]
    public void CriteriaSummary_SuzgecVeYasiOkunurMetneCevirir()
    {
        string summary = BulkDeleteText.CriteriaSummary("activity", "status=Completed;", 24);

        Assert.StartsWith(BulkDeleteText.FilterLabel("status") + ": ", summary);
        Assert.Contains(BulkDeleteText.AgeText(24), summary);
        Assert.Equal(2, BulkDeleteText.CriteriaParts("activity", "status=Completed;", 24).Count);
    }

    [Fact]
    public void CriteriaSummary_BilinmeyenAnahtarVeDegeriOlduguGibiGosterir()
    {
        Assert.Equal("yeni: x", BulkDeleteText.CriteriaSummary("lead", "yeni=x;", null));
        Assert.Equal(string.Empty, BulkDeleteText.CriteriaSummary("lead", "", null));
    }

    [Fact]
    public void CriteriaSummary_UyeVeListeAdlariniCozucuyleOkur()
    {
        Guid owner = Guid.NewGuid();
        string summary = BulkDeleteText.CriteriaSummary("lead", $"ownerId={owner};", null, (key, value) => key == "ownerId" ? "Ayşe" : null);
        Assert.EndsWith("Ayşe", summary);
    }

    [Fact]
    public void BuildCriteria_BosDegerliSatiriAtlarVeParseGeriCevirir()
    {
        string text = BulkDeleteText.BuildCriteria([new("status", "Completed"), new("priority", " "), new("open", "true")]);

        Assert.Equal("status=Completed;open=true;", text);
        Assert.Equal(2, BulkDeleteText.ParseCriteria(text).Count);
        Assert.Empty(BulkDeleteText.ParseCriteria("bozuk"));
    }

    [Theory]
    [InlineData("Completed", "stage-won")]
    [InlineData("Failed", "stage-lost")]
    [InlineData("Cancelled", "stage-cancelled")]
    [InlineData("Stopped", "stage-cancelled")]
    [InlineData("Draft", "stage-open")]
    public void StatusBadge_DurumuTonaCevirir(string status, string expected) => Assert.Equal(expected, BulkDeleteText.StatusBadge(status));

    [Theory]
    [InlineData("user")]
    [InlineData("criteria-grew")]
    [InlineData("owner-not-active-member")]
    [InlineData("tenant-not-operational")]
    [InlineData("module-not-writable")]
    [InlineData("permission-lost")]
    [InlineData("invalid-criteria")]
    public void ReasonLabel_SunucuKodlariniSozlukAnahtarinaBaglar(string code)
    {
        // Sözlük yüklenmediğinde kod olduğu gibi döner; anahtar adı değil.
        Assert.Equal(code, BulkDeleteText.ReasonLabel(code));
        Assert.Equal(string.Empty, BulkDeleteText.ReasonLabel(null));
    }

    [Fact]
    public void ConfirmTarget_HemendeOnizlenenSayi_ZamanliVeYinelenendeUstSinir()
    {
        Assert.Equal(412, BulkDeleteText.ConfirmTarget("Now", 412, 1000));
        Assert.Equal(1000, BulkDeleteText.ConfirmTarget("Scheduled", 412, 1000));
    }

    [Theory]
    [InlineData("Now", "412", true)]
    [InlineData("Now", " 412 ", true)]
    [InlineData("Now", "1000", false)]
    [InlineData("Now", "", false)]
    [InlineData("Now", "4l2", false)]
    [InlineData("Now", "-412", false)]
    [InlineData("Scheduled", "1000", true)]
    [InlineData("Scheduled", "412", false)]
    public void IsConfirmed_YazilanSayiHedefeEsitOlmali(string mode, string typed, bool expected) =>
        Assert.Equal(expected, BulkDeleteText.IsConfirmed(mode, 412, 1000, typed));

    [Fact]
    public void ValidateFirstRun_ZamanliIstaEnAzBesDakikaSonrasiGerekir()
    {
        DateTimeOffset now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

        Assert.Null(BulkDeleteText.ValidateFirstRun("Now", null, now));
        Assert.Equal("dedup.bulk.error.firstRunRequired", BulkDeleteText.ValidateFirstRun("Scheduled", null, now));
        Assert.Equal("dedup.bulk.error.firstRunSoon", BulkDeleteText.ValidateFirstRun("Scheduled", now.AddMinutes(4), now));
        Assert.Null(BulkDeleteText.ValidateFirstRun("Scheduled", now.AddMinutes(5), now));
    }

    [Fact]
    public void ValidateCriteria_BosOlcutYasVeSinirlariDenetler()
    {
        Assert.Equal("dedup.bulk.error.criteriaEmpty", BulkDeleteText.ValidateCriteria([], null));
        Assert.Null(BulkDeleteText.ValidateCriteria([], 12));
        Assert.Equal("dedup.bulk.error.age", BulkDeleteText.ValidateCriteria([], 0));
        Assert.Equal("dedup.bulk.error.age", BulkDeleteText.ValidateCriteria([], 121));
        Assert.Equal("dedup.bulk.error.filterValue", BulkDeleteText.ValidateCriteria([new("status", "")], null));
        Assert.Null(BulkDeleteText.ValidateCriteria([new("status", "Open")], null));
        KeyValuePair<string, string>[] many = [.. Enumerable.Range(0, 10).Select(i => new KeyValuePair<string, string>("k" + i, "v"))];
        Assert.Equal("dedup.bulk.error.tooMany", BulkDeleteText.ValidateCriteria(many, 1));
    }

    [Fact]
    public void ValidateNameVeMaxPerRun_SinirlariDenetler()
    {
        Assert.Equal("dedup.bulk.error.name", BulkDeleteText.ValidateName(" "));
        Assert.Equal("dedup.bulk.error.nameLong", BulkDeleteText.ValidateName(new string('a', 201)));
        Assert.Null(BulkDeleteText.ValidateName("Eski aktiviteler"));
        Assert.NotNull(BulkDeleteText.ValidateMaxPerRun(0));
        Assert.NotNull(BulkDeleteText.ValidateMaxPerRun(5001));
        Assert.Null(BulkDeleteText.ValidateMaxPerRun(5000));
    }

    [Fact]
    public void NormalizeRecurrence_YinelemeYalnizcaZamanlidaGecerli()
    {
        Assert.Equal("None", BulkDeleteText.NormalizeRecurrence("Now", "Daily"));
        Assert.Equal("Weekly", BulkDeleteText.NormalizeRecurrence("Scheduled", "Weekly"));
    }

    [Fact]
    public void AllowedTypes_YalnizcaSilmeIzniOlanTurleriGosterir()
    {
        Assert.Equal(CrmAccess.ActivitiesWrite, BulkDeleteText.DeletePermission("activity"));
        Assert.Equal(CrmAccess.LeadsDelete, BulkDeleteText.DeletePermission("lead"));
        Assert.Equal(["lead"], BulkDeleteText.AllowedTypes(p => p == CrmAccess.LeadsDelete));
        Assert.Empty(BulkDeleteText.AllowedTypes(_ => false));
    }

    [Fact]
    public void ChoiceValues_DonusturulmusMusteriAdayiSecilmez()
    {
        Assert.DoesNotContain("Converted", BulkDeleteText.ChoiceValues("lead", "status"));
        Assert.Contains("Completed", BulkDeleteText.ChoiceValues("activity", "status"));
        Assert.DoesNotContain(BulkDeleteText.Filters("lead"), f => f.Key == "createdBefore");
    }

    [Fact]
    public void JobActions_SahipVeDurumaGoreAcilir()
    {
        Assert.True(BulkDeleteText.CanRunJob(true, Job("Draft")));
        Assert.True(BulkDeleteText.CanRunJob(true, Job("Scheduled")));
        Assert.False(BulkDeleteText.CanRunJob(true, Job("Completed")));
        Assert.False(BulkDeleteText.CanRunJob(true, Job("Draft", mine: false)));
        Assert.False(BulkDeleteText.CanRunJob(false, Job("Draft")));
        Assert.True(BulkDeleteText.CanStopJob(true, Job("Running")));
        Assert.False(BulkDeleteText.CanStopJob(true, Job("Completed")));
        Assert.False(BulkDeleteText.CanDeleteJob(true, Job("Running")));
        Assert.True(BulkDeleteText.CanDeleteJob(true, Job("Completed", mine: false)));
        Assert.False(BulkDeleteText.CanDeleteJob(false, Job("Completed")));
    }

    [Fact]
    public void NextRunText_ZamanYoksaTireYinelemeVarsaEkler()
    {
        Assert.Equal("-", BulkDeleteText.NextRunText(null, "None"));
        Assert.Contains(BulkDeleteText.RecurrenceLabel("Daily"), BulkDeleteText.NextRunText(DateTimeOffset.UtcNow.AddDays(1), "Daily"));
        Assert.DoesNotContain("(", BulkDeleteText.NextRunText(DateTimeOffset.UtcNow.AddDays(1), "None"));
    }

    [Fact]
    public void SampleSplit_IlkBesiGosterirKalaniSayar()
    {
        Assert.Equal((5, 407), BulkDeleteText.SampleSplit(20, 412));
        Assert.Equal((3, 0), BulkDeleteText.SampleSplit(3, 3));
    }

    [Fact]
    public void CanView_VeSayfaErisimi_SilmeIzniSayfayiVeMenuyuAcar()
    {
        Assert.True(BulkDeleteText.CanView(true, false));
        Assert.True(BulkDeleteText.CanView(false, true));
        Assert.False(BulkDeleteText.CanView(false, false));
        Assert.Contains(CrmAccess.BulkDeletesRun, DuplicateScanText.PageAccess);
        Assert.Contains(CrmAccess.BulkDeletesRead, DuplicateScanText.PageAccess);
    }

    [Fact]
    public void AppCatalog_VeriYonetimiMenusuTaramaVeSilmeIzniylaAcilir()
    {
        AppDefinition entry = AppCatalog.All.First(a => a.Id == AppCatalog.DataManagement);

        Assert.NotNull(entry.AnyPermission);
        foreach (string permission in DuplicateScanText.PageAccess)
        {
            Assert.Contains(permission, entry.AnyPermission!);
        }
    }
}

using Modulix.Shared.Access;
using Modulix.Shared.Jobs;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Sistem işleri ekranının istemci mantığı: sıklık ve zaman metni, durum eşlemesi, eylem görünürlüğü, onay metinleri, sorgu adresleri, izin ve menü.</summary>
public class SystemJobsScreenTests
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 23, 15, 0, 0, DateTimeKind.Local));

    private static SystemJobDto Job(
        string key = "crm.quote-expiry", string status = SystemJobStatuses.Active, bool paused = false, bool platformOff = false,
        bool pausable = true, DateTimeOffset? next = null, string? lastStatus = null, int? processed = null, string? message = null) => new(
        key, "sysjobs.job." + key, "Ad", "crm", 3600, status, paused, platformOff, pausable, null, lastStatus, message, processed, null, next);

    [Theory]
    [InlineData(30, "sysjobs.ui.every.seconds", 30)]
    [InlineData(90, "sysjobs.ui.every.seconds", 90)]
    [InlineData(60, "sysjobs.ui.every.minutes", 1)]
    [InlineData(120, "sysjobs.ui.every.minutes", 2)]
    [InlineData(3600, "sysjobs.ui.every.hours", 1)]
    [InlineData(21600, "sysjobs.ui.every.hours", 6)]
    [InlineData(86400, "sysjobs.ui.every.days", 1)]
    [InlineData(0, "sysjobs.ui.every.none", 0)]
    public void IntervalParts_AraligiOkunurBirimeCevirir(int seconds, string key, int count)
    {
        (string actualKey, int actualCount) = SystemJobsText.IntervalParts(seconds);

        Assert.Equal(key, actualKey);
        Assert.Equal(count, actualCount);
    }

    [Theory]
    [InlineData(SystemJobStatuses.Active, "stage-won")]
    [InlineData(SystemJobStatuses.Paused, "stage-onhold")]
    [InlineData(SystemJobStatuses.LastFailed, "stage-lost")]
    [InlineData(SystemJobStatuses.PlatformOff, "stage-cancelled")]
    public void StatusBadge_DurumuTonaCevirir(string status, string expected) => Assert.Equal(expected, SystemJobsText.StatusBadge(status));

    [Theory]
    [InlineData(SystemJobRunValues.Completed, "stage-won")]
    [InlineData(SystemJobRunValues.Failed, "stage-lost")]
    [InlineData(SystemJobRunValues.Paused, "stage-onhold")]
    [InlineData(SystemJobRunValues.Locked, "stage-negotiation")]
    [InlineData(SystemJobRunValues.Skipped, "stage-open")]
    public void ResultBadge_SonucuTonaCevirir(string result, string expected) => Assert.Equal(expected, SystemJobsText.ResultBadge(result));

    [Fact]
    public void NextRunText_YaklasikOnekiVeBosDurumlar()
    {
        Assert.Equal("≈ 15:44", SystemJobsText.NextRunText(Job(next: Now.AddMinutes(44)), Now));
        Assert.Equal("≈ " + "sysjobs.ui.time.soon", SystemJobsText.NextRunText(Job(next: Now.AddMinutes(-1)), Now));
        Assert.Equal("—", SystemJobsText.NextRunText(Job(next: null), Now));
        Assert.Equal("—", SystemJobsText.NextRunText(Job(paused: true, next: Now.AddHours(1)), Now));
        Assert.Equal("—", SystemJobsText.NextRunText(Job(platformOff: true, next: Now.AddHours(1)), Now));
    }

    [Fact]
    public void TimeText_BugunSaatYoksaTireDigerGunlerdeGunBilgisiVerir()
    {
        Assert.Equal("—", SystemJobsText.TimeText(null, Now));
        Assert.Equal("14:30", SystemJobsText.TimeText(Now.AddMinutes(-30), Now));
        Assert.Equal("sysjobs.ui.time.yesterday", SystemJobsText.TimeText(Now.AddDays(-1), Now));
        Assert.Equal("sysjobs.ui.time.tomorrow", SystemJobsText.TimeText(Now.AddDays(1), Now));
        Assert.Equal("13.12.2026 15:00", SystemJobsText.TimeText(Now.AddDays(-10), Now));
    }

    [Fact]
    public void LastResultText_IletiVarsaOnuYoksaSonucuGosterir()
    {
        Assert.Equal("—", SystemJobsText.LastResultText(Job()));
        Assert.Equal("E-posta kuyruğu doldu", SystemJobsText.LastResultText(Job(lastStatus: SystemJobRunValues.Failed, message: " E-posta kuyruğu doldu ")));
        Assert.Equal("sysjobs.ui.result.processed", SystemJobsText.LastResultText(Job(lastStatus: SystemJobRunValues.Completed, processed: 12)));
        Assert.Equal(SystemJobRunValues.Completed, SystemJobsText.LastResultText(Job(lastStatus: SystemJobRunValues.Completed, processed: 0)));
    }

    [Fact]
    public void EylemGorunurlugu_YonetimIzniDuraklatilmisVeKapaliIsiGozetir()
    {
        SystemJobDto active = Job();
        Assert.True(SystemJobsText.CanPause(active, canManage: true));
        Assert.True(SystemJobsText.CanRun(active, canManage: true));
        Assert.False(SystemJobsText.CanResume(active, canManage: true));

        SystemJobDto paused = Job(status: SystemJobStatuses.Paused, paused: true);
        Assert.False(SystemJobsText.CanPause(paused, true));
        Assert.True(SystemJobsText.CanResume(paused, true));
        Assert.False(SystemJobsText.CanRun(paused, true));

        SystemJobDto off = Job(status: SystemJobStatuses.PlatformOff, platformOff: true);
        Assert.False(SystemJobsText.HasActions(off, true));

        SystemJobDto maintenance = Job(key: "core.job-history-cleanup", pausable: false);
        Assert.False(SystemJobsText.CanPause(maintenance, true));
        Assert.True(SystemJobsText.CanRun(maintenance, true));
    }

    [Fact]
    public void EylemGorunurlugu_YalnizOkumaIzniHicbirEylemiAcmaz()
    {
        foreach (SystemJobDto job in new[] { Job(), Job(paused: true, status: SystemJobStatuses.Paused) })
        {
            Assert.False(SystemJobsText.HasActions(job, canManage: false));
        }
    }

    [Fact]
    public void Izinler_OkumaVeYonetimEkraniAcarYazmaYalnizYonetimle()
    {
        Assert.True(SystemJobsText.CanView(p => p == CoreAccess.ReadJobs));
        Assert.True(SystemJobsText.CanView(p => p == CoreAccess.ManageJobs));
        Assert.False(SystemJobsText.CanView(p => p == CoreAccess.ReadEmail));
        Assert.False(SystemJobsText.CanManage(p => p == CoreAccess.ReadJobs));
        Assert.True(SystemJobsText.CanManage(p => p == CoreAccess.ManageJobs));
    }

    [Fact]
    public void PauseQuestion_KuyrukVeTopluSilmeNotlariniEkler()
    {
        string plain = SystemJobsText.PauseQuestion("crm.quote-expiry", "Ad");
        string queue = SystemJobsText.PauseQuestion("marketing.send", "Ad");
        string bulk = SystemJobsText.PauseQuestion(SystemJobsText.BulkDeleteJobKey, "Ad");

        Assert.DoesNotContain("sysjobs.ui.pause.queue", plain);
        Assert.Contains("sysjobs.ui.pause.queue", queue);
        Assert.DoesNotContain("sysjobs.ui.pause.queue", bulk);
        Assert.Contains("sysjobs.ui.pause.bulkDelete", bulk);
        Assert.DoesNotContain("sysjobs.ui.pause.bulkDelete", queue);
    }

    [Fact]
    public void RunOutcome_KabulEdilenHatalıVeBasariliTuruAyirir()
    {
        Assert.False(SystemJobsText.RunOutcome(new("k", SystemJobRunValues.Completed, 3, null, null, 10, true), "Ad").Failed);
        Assert.True(SystemJobsText.RunOutcome(new("k", SystemJobRunValues.Failed, null, "E1", "Hata", 10, false), "Ad").Failed);
        Assert.False(SystemJobsText.RunOutcome(new("k", SystemJobRunValues.Completed, 3, null, null, 10, false), "Ad").Failed);
    }

    [Fact]
    public void Adresler_SuzgecleriKodlarVeTarihOnAyariniUtcYazar()
    {
        string jobs = SystemJobsText.JobsUrl(" ara&x ", "crm", "paused", "-status", 2, 25);
        Assert.Equal("/api/system-jobs?q=ara%26x&module=crm&status=paused&sort=-status&page=2&pageSize=25", jobs);

        DateTimeOffset now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        string runs = SystemJobsText.RunsUrl("crm.bulk-delete", "failed", SystemJobsText.Range7Days, now, 1, 50);
        Assert.Contains("job=crm.bulk-delete&result=failed&from=2026-12-16T12%3A00%3A00.0000000%2B00%3A00", runs);
        Assert.EndsWith("&page=1&pageSize=50", runs);
        Assert.DoesNotContain("from=", SystemJobsText.RunsCsvUrl("", "", SystemJobsText.RangeAll, now));
        Assert.StartsWith("/api/system-jobs/runs.csv?", SystemJobsText.RunsCsvUrl("", "", SystemJobsText.RangeAll, now));
        Assert.Equal("sistem-isleri-gecmisi-2026-12-23.csv", SystemJobsText.RunsCsvFileName(now));
    }

    [Fact]
    public void AppCatalog_SistemIsleriMenusuOkumaVeYonetimIzniyleAcilir()
    {
        AppDefinition entry = AppCatalog.All.First(a => a.Id == AppCatalog.SystemJobs);

        Assert.Equal("yonetim/sistem-isleri", entry.Route);
        Assert.Null(entry.ModuleKey);
        Assert.NotNull(entry.AnyPermission);
        foreach (string permission in SystemJobsText.PageAccess)
        {
            Assert.Contains(permission, entry.AnyPermission!);
        }
    }
}

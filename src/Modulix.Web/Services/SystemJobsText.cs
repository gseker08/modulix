using System.Globalization;
using Modulix.Shared.Access;
using Modulix.Shared.Jobs;

namespace Modulix.Web.Services;

/// <summary>
/// Sistem işleri ekranının (Yönetim > Sistem işleri) etiketleri ve saf yardımcıları: sıklık ve zaman metinleri, durum/sonuç rozetleri,
/// satır eylemlerinin görünürlüğü, onay metinleri, sorgu adresleri ve izin kuralları. Görünürlük yalnızca kolaylıktır; yetkiyi sunucu denetler.
/// </summary>
public static class SystemJobsText
{
    public const string TabJobs = "jobs";
    public const string TabRuns = "runs";
    public const string TabPending = "pending";

    public const string RangeAll = "all";
    public const string Range24Hours = "24h";
    public const string Range7Days = "7d";
    public const string Range30Days = "30d";

    public const string DefaultJobSort = "name";

    /// <summary>Ekran okuma (ya da yönetme) izni ister; yönetim okumayı da kapsar (sunucuda aynı kural).</summary>
    public static IReadOnlyList<string> PageAccess { get; } = [CoreAccess.ReadJobs, CoreAccess.ManageJobs];

    public static IReadOnlyList<string> Ranges { get; } = [RangeAll, Range24Hours, Range7Days, Range30Days];

    /// <summary>Kuyruk niteliğindeki işler: duraklatılınca bekleyen iş birikir, gönderimler ertelenir.</summary>
    private static readonly HashSet<string> QueueJobs = new(StringComparer.Ordinal)
    {
        "core.webhooks-dispatch",
        "marketing.send",
        "marketing.journey-entry",
        "accounting.e-documents",
    };

    public const string BulkDeleteJobKey = "crm.bulk-delete";

    public static bool CanView(Func<string, bool> can) => PageAccess.Any(can);

    public static bool CanManage(Func<string, bool> can) => can(CoreAccess.ManageJobs);

    // ---- Sıklık ve zaman ----

    /// <summary>Aralığı okunur birime çevirir (sözlük anahtarı ve sayı); tam bölünmeyen değer saniye olarak kalır. Aralık yoksa sayı 0'dır.</summary>
    public static (string Key, int Count) IntervalParts(int seconds)
    {
        if (seconds <= 0)
        {
            return ("sysjobs.ui.every.none", 0);
        }

        if (seconds % 86400 == 0)
        {
            return ("sysjobs.ui.every.days", seconds / 86400);
        }

        if (seconds % 3600 == 0)
        {
            return ("sysjobs.ui.every.hours", seconds / 3600);
        }

        if (seconds % 60 == 0)
        {
            return ("sysjobs.ui.every.minutes", seconds / 60);
        }

        return ("sysjobs.ui.every.seconds", seconds);
    }

    public static string IntervalText(int seconds)
    {
        (string key, int count) = IntervalParts(seconds);
        return count == 0 ? Texts.Get(key) : Texts.Get(key, count);
    }

    /// <summary>Gün farkına göre "15:42", "dün 15:42", "yarın 15:42" ya da tam tarih; değer yoksa tire. Zamanlar yerel saate çevrilir.</summary>
    public static string TimeText(DateTimeOffset? value, DateTimeOffset now)
    {
        if (value is not { } moment)
        {
            return "—";
        }

        DateTime local = moment.ToLocalTime().DateTime;
        int dayDifference = (local.Date - now.ToLocalTime().Date).Days;
        string clock = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return dayDifference switch
        {
            0 => clock,
            -1 => Texts.Get("sysjobs.ui.time.yesterday", clock),
            1 => Texts.Get("sysjobs.ui.time.tomorrow", clock),
            _ => local.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>Sonraki çalışma yaklaşık olduğu için "≈" önekiyle; süresi geçmişse "birazdan"; duraklatılmış ya da kapalıysa tire.</summary>
    public static string NextRunText(SystemJobDto job, DateTimeOffset now)
    {
        if (job.NextRunApprox is not { } next || job.IsPaused || job.PlatformDisabled)
        {
            return "—";
        }

        return next <= now ? "≈ " + Texts.Get("sysjobs.ui.time.soon") : "≈ " + TimeText(next, now);
    }

    public static string DurationText(int milliseconds)
    {
        if (milliseconds < 1000)
        {
            return Texts.Get("sysjobs.ui.duration.ms", Math.Max(0, milliseconds));
        }

        if (milliseconds < 60_000)
        {
            return Texts.Get("sysjobs.ui.duration.seconds", (milliseconds / 1000.0).ToString("0.#", CultureInfo.CurrentCulture));
        }

        return Texts.Get("sysjobs.ui.duration.minutes", milliseconds / 60_000, milliseconds % 60_000 / 1000);
    }

    // ---- Etiketler ve rozetler ----

    /// <summary>İşin adı: API'nin sözlük anahtarından; sözlükte yoksa API'nin verdiği ad, o da yoksa iş anahtarı.</summary>
    public static string JobName(SystemJobDto job) => Texts.GetOr(job.DisplayNameKey, string.IsNullOrWhiteSpace(job.DisplayName) ? job.Key : job.DisplayName);

    public static string JobName(string jobKey, string? displayName) =>
        Texts.GetOr("sysjobs.job." + jobKey, string.IsNullOrWhiteSpace(displayName) ? jobKey : displayName);

    /// <summary>Modül adı: çekirdek "Yönetim", diğerleri uygulama adı; bilinmeyen anahtar olduğu gibi gösterilir.</summary>
    public static string ModuleLabel(string moduleKey) =>
        moduleKey == "core" ? Texts.Get("nav.app.admin") : Texts.GetOr("nav.app." + moduleKey, moduleKey);

    public static string StatusLabel(string status) => Texts.GetOr("sysjobs.ui.status." + status, status);

    public static string StatusBadge(string status) => status switch
    {
        SystemJobStatuses.Active => "stage-won",
        SystemJobStatuses.Paused => "stage-onhold",
        SystemJobStatuses.LastFailed => "stage-lost",
        _ => "stage-cancelled",
    };

    public static string ResultLabel(string result) => Texts.GetOr("sysjobs.ui.result." + result, result);

    public static string ResultBadge(string result) => result switch
    {
        SystemJobRunValues.Completed => "stage-won",
        SystemJobRunValues.Failed => "stage-lost",
        SystemJobRunValues.Paused => "stage-onhold",
        SystemJobRunValues.Locked => "stage-negotiation",
        _ => "stage-open",
    };

    // ---- Bekleyen işler ----

    public const string PendingUrl = "/api/system-jobs/pending";

    public static string PendingLabel(PendingWorkDto item) => Texts.GetOr(item.LabelKey, string.IsNullOrWhiteSpace(item.Label) ? item.Key : item.Label);

    public static string PendingStateLabel(string state) => Texts.GetOr("sysjobs.ui.pending.state." + state, state);

    public static string PendingStateBadge(string state) => state switch
    {
        "running" => "stage-negotiation",
        "overdue" => "stage-onhold",
        "failed" => "stage-lost",
        "queued" => "stage-open",
        _ => "stage-open",
    };

    /// <summary>Bağlantı yalnızca uygulama içi yoldur ("/" ile başlar, "//" ve şema içermez); dışarıya yönlendirme yapılmaz.</summary>
    public static bool IsInternalLink(string? path) =>
        !string.IsNullOrEmpty(path) && path[0] == '/' && !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('\\') && !path.Contains("://", StringComparison.Ordinal);

    public static string TriggerLabel(string trigger) => Texts.GetOr("sysjobs.ui.trigger." + trigger, trigger);

    public static string RangeLabel(string range) => Texts.GetOr("sysjobs.ui.range." + range, range);

    /// <summary>"Son sonuç" hücresi: sunucunun güvenli iletisi varsa o, yoksa sonuç ve işlenen sayısı; hiç çalışmamışsa tire.</summary>
    public static string LastResultText(SystemJobDto job)
    {
        if (job.LastStatus is null)
        {
            return "—";
        }

        return ResultText(job.LastStatus, job.LastProcessedCount, job.LastMessage);
    }

    public static string ResultText(string status, int? processed, string? message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            return message.Trim();
        }

        return status == SystemJobRunValues.Completed && processed is > 0
            ? Texts.Get("sysjobs.ui.result.processed", processed.Value)
            : ResultLabel(status);
    }

    public static string ProcessedText(int? processed) => processed is { } count ? count.ToString(CultureInfo.CurrentCulture) : "—";

    /// <summary>Geçmiş "Ayrıntı" hücresi: ileti yoksa tire.</summary>
    public static string DetailText(string? message) => string.IsNullOrWhiteSpace(message) ? "—" : message.Trim();

    // ---- Eylem görünürlüğü ----

    /// <summary>Duraklat: yönetim izni, duraklatılabilir (bakım işi değil), platformda kapalı değil ve zaten duraklatılmamış.</summary>
    public static bool CanPause(SystemJobDto job, bool canManage) => canManage && job.Pausable && !job.PlatformDisabled && !job.IsPaused;

    public static bool CanResume(SystemJobDto job, bool canManage) => canManage && job.IsPaused && !job.PlatformDisabled;

    /// <summary>Şimdi çalıştır: duraklatılmış iş çalıştırılamaz (sunucu da 409 verir), platformda kapalı iş de.</summary>
    public static bool CanRun(SystemJobDto job, bool canManage) => canManage && !job.PlatformDisabled && !job.IsPaused;

    public static bool HasActions(SystemJobDto job, bool canManage) => CanPause(job, canManage) || CanResume(job, canManage) || CanRun(job, canManage);

    public static bool IsQueueJob(string jobKey) => QueueJobs.Contains(jobKey);

    /// <summary>Duraklatma onayı: temel uyarıya kuyruk işi ve toplu silme işi notları eklenir.</summary>
    public static string PauseQuestion(string jobKey, string jobName)
    {
        string text = Texts.Get("sysjobs.ui.pause.question", jobName);
        if (IsQueueJob(jobKey))
        {
            text += " " + Texts.Get("sysjobs.ui.pause.queue");
        }

        if (jobKey == BulkDeleteJobKey)
        {
            text += " " + Texts.Get("sysjobs.ui.pause.bulkDelete");
        }

        return text;
    }

    /// <summary>"Şimdi çalıştır" sonucu: başarılı tur başarı iletisiyle, hatalı tur satır içi uyarıyla gösterilir.</summary>
    public static (bool Failed, string Text) RunOutcome(SystemJobRunResultDto result, string jobName)
    {
        if (result.Accepted)
        {
            return (false, Texts.Get("sysjobs.ui.run.accepted", jobName));
        }

        if (result.Status == SystemJobRunValues.Failed)
        {
            return (true, Texts.Get("sysjobs.ui.run.failed", jobName, DetailText(result.Message)));
        }

        return (false, Texts.Get("sysjobs.ui.run.done", jobName, ResultText(result.Status, result.ProcessedCount, result.Message)));
    }

    // ---- Sorgu adresleri ----

    public static string JobsUrl(string search, string module, string status, string sort, int page, int pageSize) =>
        $"/api/system-jobs?q={Uri.EscapeDataString(search.Trim())}&module={Uri.EscapeDataString(module)}&status={Uri.EscapeDataString(status)}" +
        $"&sort={Uri.EscapeDataString(sort)}&page={page}&pageSize={pageSize}";

    /// <summary>Tarih ön ayarının başlangıcı (UTC); "tümü" için <c>null</c>.</summary>
    public static DateTimeOffset? RangeStart(string range, DateTimeOffset now) => range switch
    {
        Range24Hours => now.AddHours(-24),
        Range7Days => now.AddDays(-7),
        Range30Days => now.AddDays(-30),
        _ => null,
    };

    private static string RunsFilter(string job, string result, string range, DateTimeOffset now)
    {
        string text = $"job={Uri.EscapeDataString(job)}&result={Uri.EscapeDataString(result)}";
        if (RangeStart(range, now) is { } from)
        {
            text += "&from=" + Uri.EscapeDataString(from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        }

        return text;
    }

    public static string RunsUrl(string job, string result, string range, DateTimeOffset now, int page, int pageSize) =>
        $"/api/system-jobs/runs?{RunsFilter(job, result, range, now)}&page={page}&pageSize={pageSize}";

    public static string RunsCsvUrl(string job, string result, string range, DateTimeOffset now) =>
        $"/api/system-jobs/runs.csv?{RunsFilter(job, result, range, now)}";

    public static string RunsCsvFileName(DateTimeOffset now) => $"sistem-isleri-gecmisi-{now.UtcDateTime:yyyy-MM-dd}.csv";
}

using System.Globalization;
using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Ölçüt süzgecinin giriş türü: sabit değer listesi, evet/hayır, tarih, kuruluş üyesi ya da firma seçim listesi.</summary>
public enum BulkFilterKind
{
    Choice,
    Bool,
    Date,
    Member,
    List,
}

/// <summary>Sihirbazdaki bir ölçüt süzgeci tanımı (sunucudaki beyaz listenin ekrana açılan alt kümesi).</summary>
public sealed record BulkFilterDef(string Key, BulkFilterKind Kind, string? ListKey = null);

/// <summary>
/// Toplu silme sekmesinin (Yönetim > Veri yönetimi) etiketleri ve saf yardımcıları: durum/neden metinleri, ölçüt özeti, süzgeç tanımları, zamanlama
/// doğrulaması ve yazarak onay kuralı. Kurallar sunucudaki <c>BulkDeleteRules</c> aynasıdır; sunucu yine doğrular.
/// </summary>
public static class BulkDeleteText
{
    public const string Activity = "activity";
    public const string Lead = "lead";

    public const string ModeNow = "Now";
    public const string ModeScheduled = "Scheduled";

    public const string RecurNone = "None";
    public const string RecurDaily = "Daily";
    public const string RecurWeekly = "Weekly";
    public const string RecurMonthly = "Monthly";

    public const string Draft = "Draft";
    public const string Scheduled = "Scheduled";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Stopped = "Stopped";
    public const string Cancelled = "Cancelled";
    public const string Failed = "Failed";

    public const string TabAll = "all";
    public const string TabRecurring = "recurring";
    public const string TabCompleted = "completed";

    public const int MaxFilters = 10;
    public const int MaxAgeMonths = 120;
    public const int MinPerRun = 1;
    public const int MaxPerRun = 5000;
    public const int DefaultPerRun = 1000;
    public const int MinFirstRunMinutes = 5;
    public const int NameMaxLength = 200;
    public const int SamplesShown = 5;

    public static IReadOnlyList<string> Types { get; } = [Activity, Lead];

    public static IReadOnlyList<string> Recurrences { get; } = [RecurNone, RecurDaily, RecurWeekly, RecurMonthly];

    public static string TypeLabel(string type) => Texts.GetOr("dedup.bulk.type." + type, type switch
    {
        Activity => "Aktivite",
        Lead => "Müşteri adayı",
        _ => type,
    });

    /// <summary>Türün silme izni (sunucuyla aynı: aktivitede yazma, müşteri adayında silme izni).</summary>
    public static string DeletePermission(string type) => type == Lead ? CrmAccess.LeadsDelete : CrmAccess.ActivitiesWrite;

    /// <summary>Kullanıcının silme izni olan türler (oturum izin bilgisi; sunucu yine denetler).</summary>
    public static IReadOnlyList<string> AllowedTypes(Func<string, bool> can) => [.. Types.Where(t => can(DeletePermission(t)))];

    /// <summary>Toplu silme sekmesi en az bir izinle açılır: çalıştırma ya da okuma.</summary>
    public static bool CanView(bool canRun, bool canRead) => canRun || canRead;

    public static string StatusLabel(string status) => Texts.GetOr("dedup.bulk.status." + status, status);

    /// <summary>Durum rozeti tonu (mevcut <c>badge stage-*</c> sınıfları).</summary>
    public static string StatusBadge(string status) => status switch
    {
        Completed => "stage-won",
        Failed => "stage-lost",
        Cancelled or Stopped => "stage-cancelled",
        Draft => "stage-open",
        Scheduled => "stage-qualified",
        _ => "stage-negotiation",
    };

    /// <summary>Durma nedeninin okunur metni; bilinmeyen kod olduğu gibi gösterilir, neden yoksa boş.</summary>
    public static string ReasonLabel(string? reason) =>
        string.IsNullOrEmpty(reason) ? string.Empty : Texts.GetOr("dedup.bulk.reason." + reason, reason);

    public static string RecurrenceLabel(string recurrence) => Texts.GetOr("dedup.bulk.recur." + recurrence, recurrence);

    /// <summary>"Sonraki çalışma" hücresi: tarih ve yineleme; zamanlanmış çalışma yoksa "-".</summary>
    public static string NextRunText(DateTimeOffset? next, string recurrence)
    {
        if (next is not { } at)
        {
            return "-";
        }

        string when = at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        return recurrence is RecurNone or "" ? when : $"{when} ({RecurrenceLabel(recurrence)})";
    }

    // --- Eylem kuralları (sunucu: yalnızca sahip; çalıştırma taslak/zamanlı, silme çalışmayan iş) ---

    public static bool CanRunJob(bool canRun, BulkDeleteJobDto job) =>
        canRun && job.IsMine && job.Status is Draft or Scheduled;

    public static bool CanStopJob(bool canRun, BulkDeleteJobDto job) =>
        canRun && job.IsMine && job.Status is Draft or Scheduled or Running;

    public static bool CanDeleteJob(bool canRun, BulkDeleteJobDto job) => canRun && job.Status != Running;

    // --- Süzgeçler ve ölçüt özeti ---

    private static readonly BulkFilterDef[] ActivityFilters =
    [
        new("status", BulkFilterKind.Choice),
        new("type", BulkFilterKind.List, CrmLists.ActivityType),
        new("priority", BulkFilterKind.Choice),
        new("open", BulkFilterKind.Bool),
        new("dueBefore", BulkFilterKind.Date),
        new("ownerId", BulkFilterKind.Member),
    ];

    private static readonly BulkFilterDef[] LeadFilters =
    [
        new("status", BulkFilterKind.Choice),
        new("source", BulkFilterKind.List, CrmLeadLists.Source),
        new("priority", BulkFilterKind.Choice),
        new("unassigned", BulkFilterKind.Bool),
        new("ownerId", BulkFilterKind.Member),
    ];

    /// <summary>Türde ekrandan seçilebilen süzgeçler; "oluşturulma" süzgeci yerine yaş ("N aydan eski") girilir.</summary>
    public static IReadOnlyList<BulkFilterDef> Filters(string type) => type == Lead ? LeadFilters : ActivityFilters;

    public static BulkFilterDef? FindFilter(string type, string key) => Filters(type).FirstOrDefault(f => f.Key == key);

    public static string FilterLabel(string key) => Texts.GetOr("dedup.bulk.filter." + key, key);

    /// <summary>Sabit değer listeli süzgeçin değerleri (dönüştürülmüş müşteri adayı silinmediği için seçilmez).</summary>
    public static IReadOnlyList<string> ChoiceValues(string type, string key) => (type, key) switch
    {
        (Activity, "status") =>
        [
            ActivityStatus.Open, ActivityStatus.InProgress, ActivityStatus.Blocked, ActivityStatus.Completed, ActivityStatus.NoAnswer,
            ActivityStatus.NoShow, ActivityStatus.Cancelled, ActivityStatus.Draft, ActivityStatus.Queued, ActivityStatus.Sent, ActivityStatus.Failed,
        ],
        (Lead, "status") => [.. LeadStatus.All.Where(s => s != LeadStatus.Converted)],
        (Activity, "priority") => [ActivityPriority.Low, ActivityPriority.Normal, ActivityPriority.High, ActivityPriority.Urgent],
        (Lead, "priority") => [.. LeadPriority.All],
        _ => [],
    };

    public static string ChoiceLabel(string type, string key, string value) => (type, key) switch
    {
        (Activity, "status") => ActivityLabels.Status(ActivityFamily.Task, value),
        (Lead, "status") => CrmText.LeadStatusName(value),
        (Activity, "priority") => ActivityLabels.Priority(value),
        (Lead, "priority") => CrmText.LeadPriorityName(value),
        _ => value,
    };

    /// <summary>
    /// Süzgeç değerinin okunur hali. <paramref name="resolve"/> üye ve seçim listesi adlarını (anahtar, değer) ile çözer; çözemezse değer gösterilir.
    /// </summary>
    public static string ValueLabel(string type, string key, string value, Func<string, string, string?>? resolve = null)
    {
        FilterKindOf(type, key, out BulkFilterKind? kind);
        return kind switch
        {
            BulkFilterKind.Choice => ChoiceLabel(type, key, value),
            BulkFilterKind.Bool => Texts.Get(value == "true" ? "common.yes" : "common.no"),
            BulkFilterKind.Date => FormatDate(value),
            _ => resolve?.Invoke(key, value) ?? value,
        };
    }

    private static void FilterKindOf(string type, string key, out BulkFilterKind? kind)
    {
        kind = FindFilter(type, key)?.Kind;
        if (kind is null && key is "createdBefore" or "overdue")
        {
            kind = BulkFilterKind.Date;
        }
    }

    private static string FormatDate(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at)
            ? at.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)
            : value;

    /// <summary>"anahtar=değer;" ölçütünü ayrıştırır; biçim bozuksa boş liste (özet için yeterli, doğrulama sunucudadır).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseCriteria(string? criteria)
    {
        List<KeyValuePair<string, string>> pairs = [];
        foreach (string segment in (criteria ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int at = segment.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0 || at == segment.Length - 1)
            {
                continue;
            }

            pairs.Add(new KeyValuePair<string, string>(segment[..at].Trim(), segment[(at + 1)..].Trim()));
        }

        return pairs;
    }

    /// <summary>İşe yazılacak "anahtar=değer;" metni; değeri boş satırlar atlanır.</summary>
    public static string BuildCriteria(IEnumerable<KeyValuePair<string, string>> rows) =>
        string.Concat(rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).Select(r => $"{r.Key.Trim()}={r.Value.Trim()};"));

    public static string AgeText(int months) => Texts.Get("dedup.bulk.age", months);

    /// <summary>Ölçüt parçaları okunur liste olarak ("Durum: Tamamlandı"; ardından "24 aydan eski").</summary>
    public static IReadOnlyList<string> CriteriaParts(string type, string? criteria, int? ageMonths, Func<string, string, string?>? resolve = null)
    {
        List<string> parts =
        [
            .. ParseCriteria(criteria).Select(p => $"{FilterLabel(p.Key)}: {ValueLabel(type, p.Key, p.Value, resolve)}"),
        ];
        if (ageMonths is { } months)
        {
            parts.Add(AgeText(months));
        }

        return parts;
    }

    /// <summary>Ölçüt özeti (liste sütunu): parçalar virgülle birleşir.</summary>
    public static string CriteriaSummary(string type, string? criteria, int? ageMonths, Func<string, string, string?>? resolve = null) =>
        string.Join(", ", CriteriaParts(type, criteria, ageMonths, resolve));

    // --- Sihirbaz doğrulamaları (hata iletisi sözlük anahtarı; geçerliyse null) ---

    public static string? ValidateName(string? name) => string.IsNullOrWhiteSpace(name)
        ? "dedup.bulk.error.name"
        : name.Trim().Length > NameMaxLength ? "dedup.bulk.error.nameLong" : null;

    /// <summary>Ölçüt satırları ve yaş: boş ölçüt, geçersiz yaş, değeri boş satır ve süzgeç sayısı sınırı.</summary>
    public static string? ValidateCriteria(IReadOnlyCollection<KeyValuePair<string, string>> rows, int? ageMonths)
    {
        if (rows.Any(r => string.IsNullOrWhiteSpace(r.Value)))
        {
            return "dedup.bulk.error.filterValue";
        }

        if (ageMonths is { } months && (months < 1 || months > MaxAgeMonths))
        {
            return "dedup.bulk.error.age";
        }

        if (rows.Count == 0 && ageMonths is null)
        {
            return "dedup.bulk.error.criteriaEmpty";
        }

        return rows.Count + (ageMonths is null ? 0 : 1) > MaxFilters ? "dedup.bulk.error.tooMany" : null;
    }

    public static string? ValidateMaxPerRun(int maxPerRun) => maxPerRun is < MinPerRun or > MaxPerRun ? "dedup.bulk.error.maxPerRun" : null;

    /// <summary>Zamanlı işte ilk çalışma verilmeli ve şimdiden en az 5 dakika sonra olmalı (iş durdurulabilsin).</summary>
    public static string? ValidateFirstRun(string mode, DateTimeOffset? firstRunAt, DateTimeOffset now)
    {
        if (mode != ModeScheduled)
        {
            return null;
        }

        if (firstRunAt is not { } at)
        {
            return "dedup.bulk.error.firstRunRequired";
        }

        return at < now.AddMinutes(MinFirstRunMinutes) ? "dedup.bulk.error.firstRunSoon" : null;
    }

    /// <summary>Yineleme yalnızca zamanlı işte seçilebilir.</summary>
    public static string NormalizeRecurrence(string mode, string recurrence) => mode == ModeScheduled ? recurrence : RecurNone;

    // --- Yazarak onay ---

    /// <summary>Yazılması beklenen sayı: hemen çalışmada önizlenen kayıt sayısı, zamanlı/yinelenen işte çalışma başına üst sınır.</summary>
    public static int ConfirmTarget(string mode, int previewCount, int maxPerRun) => mode == ModeNow ? previewCount : maxPerRun;

    public static bool IsConfirmed(string mode, int previewCount, int maxPerRun, string? typed) =>
        int.TryParse(typed?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
        && value == ConfirmTarget(mode, previewCount, maxPerRun);

    /// <summary>Son düğme: hemen çalışmada silinecek sayı, zamanlıda "zamanla".</summary>
    public static string FinalButtonText(string mode, int previewCount) =>
        mode == ModeNow ? Texts.Get("dedup.bulk.confirm.nowButton", previewCount) : Texts.Get("dedup.bulk.confirm.scheduleButton");

    /// <summary>Önizlemede gösterilecek örnek sayısı ve kalan ("ve N daha").</summary>
    public static (int Shown, int More) SampleSplit(int sampleCount, int totalCount)
    {
        int shown = Math.Min(sampleCount, SamplesShown);
        return (shown, Math.Max(0, totalCount - shown));
    }

    /// <summary>Hemen çalıştırma sonucunda kalan kayıt var mı (kalanı zamanlı iş sürdürür).</summary>
    public static bool HasRemaining(BulkDeleteRunDto run) => run.Remaining > 0;
}

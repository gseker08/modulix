namespace Modulix.Shared.Jobs;

/// <summary>Sistem işleri durumları (<see cref="SystemJobDto.Status"/>).</summary>
public static class SystemJobStatuses
{
    public const string Active = "active";
    public const string Paused = "paused";
    public const string LastFailed = "lastFailed";
    public const string PlatformOff = "platformOff";

    public static readonly IReadOnlyList<string> All = [Active, Paused, LastFailed, PlatformOff];
}

/// <summary>Tur sonucu değerleri (<see cref="SystemJobRunDto.Status"/>) ve çalıştıran (<see cref="SystemJobRunDto.Trigger"/>).</summary>
public static class SystemJobRunValues
{
    public const string Completed = "completed";
    public const string Skipped = "skipped";
    public const string Locked = "locked";
    public const string Paused = "paused";
    public const string Failed = "failed";

    public const string Scheduled = "scheduled";
    public const string Manual = "manual";

    public static readonly IReadOnlyList<string> Results = [Completed, Skipped, Locked, Paused, Failed];
}

/// <summary>
/// Firmanın zamanlanmış işlerinden biri. <see cref="DisplayNameKey"/> sözlük anahtarıdır (<c>sysjobs.job.&lt;anahtar&gt;</c>);
/// <see cref="DisplayName"/> isteğin dilindeki adıdır (sözlükte yoksa iş anahtarı). <see cref="NextRunApprox"/> yaklaşıktır
/// (son çalışma + aralık); duraklatılmış ya da platformda kapalı işte yoktur.
/// </summary>
public sealed record SystemJobDto(
    string Key,
    string DisplayNameKey,
    string DisplayName,
    string ModuleKey,
    int IntervalSeconds,
    string Status,
    bool IsPaused,
    bool PlatformDisabled,
    bool Pausable,
    DateTimeOffset? LastRunAt,
    string? LastStatus,
    string? LastMessage,
    int? LastProcessedCount,
    string? LastErrorCode,
    DateTimeOffset? NextRunApprox);

/// <summary>Çalışma geçmişi satırı.</summary>
public sealed record SystemJobRunDto(
    Guid Id,
    string JobKey,
    string JobName,
    DateTimeOffset StartedAt,
    int DurationMs,
    string Status,
    string Trigger,
    int? ProcessedCount,
    string? ErrorCode,
    string? Message);

/// <summary>
/// "Şimdi çalıştır" yanıtı. 200: tur bitti (<see cref="Status"/> completed ya da failed). 202: tur 30 sn içinde bitmedi,
/// arka planda sürüyor (<see cref="Accepted"/> true; sonuç çalışma geçmişinde görünür).
/// </summary>
public sealed record SystemJobRunResultDto(
    string JobKey,
    string Status,
    int? ProcessedCount,
    string? ErrorCode,
    string? Message,
    int DurationMs,
    bool Accepted);

/// <summary>Geçmiş temizleme sonucu.</summary>
public sealed record ClearJobHistoryResultDto(int Deleted);

/// <summary>
/// Bekleyen iş özeti (salt okunur): yalnızca sayı ve zaman; kayıt verisi taşımaz. <see cref="LabelKey"/> çeviri sözlüğü anahtarı,
/// <see cref="State"/> scheduled / running / overdue / queued / failed, <see cref="LinkPath"/> işin sahibi ekranın yoludur.
/// </summary>
public sealed record PendingWorkDto(string Key, string LabelKey, string Label, int Count, DateTimeOffset? OldestAt, string State, string LinkPath);

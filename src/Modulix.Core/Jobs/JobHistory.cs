namespace Modulix.Core.Jobs;

/// <summary>
/// Bir tur için sabit hata kodları (core.JobRuns.ErrorCode, core.JobStates.LastErrorCode). Ekranda kod + güvenli Türkçe metin gösterilir;
/// exception metni ya da iş özeti saklanmaz (kişisel veri ve iç ayrıntı sızmasın).
/// </summary>
public static class JobErrorCodes
{
    public const string Unknown = "job.unknown";
    public const string Timeout = "job.timeout";
    public const string Cancelled = "job.cancelled";
    public const string Database = "job.database";
    public const string Network = "job.network";
    public const string Permission = "job.permission";
    public const string Configuration = "job.configuration";

    public static IReadOnlyList<string> All { get; } = [Unknown, Timeout, Cancelled, Database, Network, Permission, Configuration];
}

/// <summary>Bir turun geçmişe yazılacak ham sonucu. <see cref="Message"/> güvenli metindir (<see cref="JobHistoryRules"/> üretir).</summary>
public sealed record JobRunReport(
    string JobKey,
    DateTimeOffset StartedAt,
    int DurationMs,
    JobRunStatus Status,
    ModuleJobTrigger Trigger,
    int? ProcessedCount,
    bool HasSummary,
    string? ErrorCode,
    string? Message);

/// <summary>İşin önceki durum satırından sıkıştırma kararı için gereken kısım.</summary>
public sealed record JobStateSnapshot(JobRunStatus? LastStatus, string? LastErrorCode, DateTimeOffset? LastRunAt);

/// <summary>Sıkıştırma kararı: tur satırı yazılsın mı, durum satırı güncellensin mi.</summary>
public readonly record struct JobHistoryDecision(bool WriteRun, bool UpdateState);

/// <summary>
/// Çalışma geçmişi sıkıştırma ve hata metni kuralları (saf işlevler). Amaç: boş başarılı turlar tabloyu şişirmez.
/// Satır yazılır: elle çalıştırmalarda her zaman; hatada ilk kez ve aynı hata sürerken en çok 10 dakikada bir; iş yapan turda (işlenen > 0 ya da
/// özet dolu); Atlandı/Kilitli/Duraklatıldı durumuna ilk geçişte. Durum satırı en çok dakikada bir güncellenir (durum ya da hata değişimi hemen).
/// </summary>
public static class JobHistoryRules
{
    public const int MessageMaxLength = 300;

    /// <summary>Aynı hata sürerken tur satırı en çok bu aralıkta bir yazılır.</summary>
    public static readonly TimeSpan RepeatedFailureInterval = TimeSpan.FromMinutes(10);

    /// <summary>Durum (kalp atışı) satırı en çok bu aralıkta bir güncellenir.</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(1);

    /// <summary>Geçmiş saklama süresi.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    /// <param name="report">Biten turun sonucu.</param>
    /// <param name="previous">İşin önceki durum satırı (yoksa null).</param>
    /// <param name="lastFailureRowAt">Son hatalı tur satırının zamanı (yoksa null); yalnızca aynı hata sürerken okunur.</param>
    /// <summary>Sürekli iş yapan (kuyruk) işte tamamlanan tur satırları arası en kısa süre; geçmiş örneklenir, her 5 sn'lik tur satır olmaz.</summary>
    public static readonly TimeSpan BusyRowInterval = TimeSpan.FromSeconds(30);

    public static JobHistoryDecision Decide(JobRunReport report, JobStateSnapshot? previous, DateTimeOffset? lastFailureRowAt)
    {
        bool statusChanged = previous?.LastStatus != report.Status;
        bool errorChanged = !string.Equals(previous?.LastErrorCode, report.ErrorCode, StringComparison.Ordinal);

        bool writeRun = report.Trigger == ModuleJobTrigger.Manual || report.Status switch
        {
            JobRunStatus.Failed => statusChanged || errorChanged || lastFailureRowAt is not { } at || report.StartedAt - at >= RepeatedFailureInterval,
            JobRunStatus.Completed => (report.ProcessedCount > 0 || report.HasSummary)
                && (statusChanged || previous?.LastRunAt is not { } lastRun || report.StartedAt - lastRun >= BusyRowInterval),
            _ => statusChanged,
        };

        bool updateState = writeRun || statusChanged || errorChanged
            || previous?.LastRunAt is not { } last || report.StartedAt - last >= HeartbeatInterval;
        return new JobHistoryDecision(writeRun, updateState);
    }

    /// <summary>Exception türünden sabit hata kodu. Exception metnine bakılmaz.</summary>
    public static string ErrorCodeFor(Exception exception) => exception switch
    {
        OperationCanceledException and TaskCanceledException => JobErrorCodes.Timeout,
        OperationCanceledException => JobErrorCodes.Cancelled,
        TimeoutException => JobErrorCodes.Timeout,
        UnauthorizedAccessException => JobErrorCodes.Permission,
        System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException or System.IO.IOException => JobErrorCodes.Network,
        _ when IsDatabase(exception) => JobErrorCodes.Database,
        _ => JobErrorCodes.Unknown,
    };

    /// <summary>Hata kodunun güvenli Türkçe metni (en çok <see cref="MessageMaxLength"/> karakter). Bilinmeyen kod genel metne düşer.</summary>
    public static string MessageForError(string? errorCode) => errorCode switch
    {
        JobErrorCodes.Timeout => "İşlem zaman aşımına uğradı. Bir sonraki turda yeniden denenecek.",
        JobErrorCodes.Cancelled => "İşlem iptal edildi.",
        JobErrorCodes.Database => "Veritabanı işlemi başarısız oldu. Bir sonraki turda yeniden denenecek.",
        JobErrorCodes.Network => "Dış sisteme ulaşılamadı. Bir sonraki turda yeniden denenecek.",
        JobErrorCodes.Permission => "İşin gerekli yetkisi yok.",
        JobErrorCodes.Configuration => "İşin ayarı eksik ya da geçersiz.",
        _ => "İş beklenmeyen bir hatayla durdu. Ayrıntı sunucu günlüğündedir.",
    };

    /// <summary>
    /// Tur durumunun güvenli Türkçe metni. Hatada <see cref="MessageForError"/>; diğerlerinde sabit metin (işlenen sayı varsa eklenir).
    /// İşin kendi özeti ya da exception metni buraya girmez.
    /// </summary>
    public static string? MessageFor(JobRunStatus status, int? processedCount, string? errorCode) => Limit(status switch
    {
        JobRunStatus.Failed => MessageForError(errorCode),
        JobRunStatus.Skipped => "Modül bu firma için kapalı ya da salt okunur; iş çalışmadı.",
        JobRunStatus.Locked => "İş başka yerde çalışıyordu; tur atlandı.",
        JobRunStatus.Paused => "İş duraklatılmış; tur atlandı.",
        _ => processedCount is > 0 ? $"Tur tamamlandı; {processedCount} kayıt işlendi." : "Tur tamamlandı.",
    });

    /// <summary>Metni sütun sınırına (300) keser.</summary>
    public static string? Limit(string? text) =>
        text is { Length: > MessageMaxLength } ? text[..MessageMaxLength] : text;

    private static bool IsDatabase(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            string name = current.GetType().Name;
            if (name is "SqlException" or "DbUpdateException" or "DbUpdateConcurrencyException")
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// İş çalışma geçmişi deposu (tenant bağlamında). Yazım ayrı küçük işlemdir: hata işi bozmaz (çağıran yutar). Uygulama Infrastructure'dadır.
/// </summary>
public interface IJobHistoryStore
{
    /// <summary>
    /// Turu sıkıştırma kurallarına göre geçmişe yazar (<see cref="JobHistoryRules.Decide"/>) ve kendi <c>SaveChanges</c>'ini çağırır.
    /// Durum satırında tekillik çakışırsa yeniden dener.
    /// </summary>
    Task RecordAsync(JobRunReport report, CancellationToken cancellationToken);

    /// <summary>Firma bu işi duraklatmış mı (durum satırı yoksa hayır).</summary>
    Task<bool> IsPausedAsync(string jobKey, CancellationToken cancellationToken);

    /// <summary>Verilen zamandan eski tur satırlarını (bu tenant'ın) parti parti siler.</summary>
    /// <returns>Silinen satır sayısı.</returns>
    Task<int> CleanupAsync(DateTimeOffset olderThan, int batchSize, CancellationToken cancellationToken);
}

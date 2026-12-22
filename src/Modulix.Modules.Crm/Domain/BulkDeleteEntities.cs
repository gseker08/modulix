using Modulix.Core.Contracts.Persistence;

namespace Modulix.Modules.Crm.Domain;

/// <summary>Toplu silme işinin kayıt türü.</summary>
public static class BulkDeleteEntityTypes
{
    public const string Activity = "activity";
    public const string Lead = "lead";

    public static IReadOnlyList<string> All { get; } = [Activity, Lead];
}

/// <summary>Toplu silme işinin çalışma kipi: hemen ya da zamanlı.</summary>
public static class BulkDeleteMode
{
    public const string Now = "Now";
    public const string Scheduled = "Scheduled";

    public static IReadOnlyList<string> All { get; } = [Now, Scheduled];
}

/// <summary>Zamanlı toplu silmenin yinelenme sıklığı.</summary>
public static class BulkDeleteRecurrence
{
    public const string None = "None";
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";
    public const string Monthly = "Monthly";

    public static IReadOnlyList<string> All { get; } = [None, Daily, Weekly, Monthly];
}

/// <summary>Toplu silme işinin durumu.</summary>
public static class BulkDeleteJobStatus
{
    public const string Draft = "Draft";
    public const string Scheduled = "Scheduled";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Stopped = "Stopped";
    public const string Cancelled = "Cancelled";
    public const string Failed = "Failed";

    public static IReadOnlyList<string> All { get; } = [Draft, Scheduled, Running, Completed, Stopped, Cancelled, Failed];
}

/// <summary>Bir çalışmanın durumu.</summary>
public static class BulkDeleteRunStatus
{
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Stopped = "Stopped";
    public const string Failed = "Failed";

    public static IReadOnlyList<string> All { get; } = [Running, Completed, Stopped, Failed];
}

/// <summary>Çalışmayı başlatan yol: kullanıcının isteği (Api) ya da zamanlanmış iş (Job).</summary>
public static class BulkDeleteRunMode
{
    public const string Api = "Api";
    public const string Job = "Job";

    public static IReadOnlyList<string> All { get; } = [Api, Job];
}

/// <summary>Tek kaydın sonucu.</summary>
public static class BulkDeleteOutcome
{
    public const string Deleted = "Deleted";
    public const string Skipped = "Skipped";
    public const string Failed = "Failed";

    public static IReadOnlyList<string> All { get; } = [Deleted, Skipped, Failed];
}

/// <summary>Toplu silmenin sınırları.</summary>
public static class BulkDeleteLimits
{
    public const int MinPerRun = 1;
    public const int MaxPerRun = 5000;

    /// <summary>Çalışma ve kayıt sonuçları bu kadar gün saklanır.</summary>
    public const int RetentionDays = 90;
}

/// <summary>
/// Toplu silme işi (ADR-0072 uzantısı): ölçüt, yaş, çalışma kipi ve sahibin kimliği. Kayıt boru hattından geçen bir kayıttır ("crm.bulk-delete"; yazma yalnızca toplu silme servisinin açtığı kapıyla, denetim ve olay dahil);
/// <see cref="OwnerMembershipId"/> modülden <c>platform.Memberships</c>'e yabancı anahtar kurulamadığı için (Core iç türü) yalnızca değer olarak tutulur.
/// </summary>
public sealed class BulkDeleteJob : CrmEntity
{
    public const int NameMaxLength = 200;
    public const int EntityTypeMaxLength = 20;

    /// <summary>"anahtar=değer;" biçimli ölçüt (GridView süzgeci gibi).</summary>
    public const int CriteriaMaxLength = 500;
    public const int ModeMaxLength = 20;
    public const int RecurrenceMaxLength = 20;
    public const int StatusMaxLength = 20;
    public const int StopReasonMaxLength = 50;
    public const int CriteriaHashLength = 64;

    public string Name { get; internal set; } = string.Empty;

    public string EntityType { get; internal set; } = BulkDeleteEntityTypes.Activity;

    public string Criteria { get; internal set; } = string.Empty;

    /// <summary>Göreli yaş (ay); her çalışmada tenant saatine göre yeniden hesaplanır.</summary>
    public int? AgeMonths { get; internal set; }

    public string Mode { get; internal set; } = BulkDeleteMode.Now;

    public string Recurrence { get; internal set; } = BulkDeleteRecurrence.None;

    public DateTimeOffset? NextRunAt { get; internal set; }

    public string Status { get; internal set; } = BulkDeleteJobStatus.Draft;

    /// <summary>Durma nedeni (kod, serbest metin değil).</summary>
    public string? StopReason { get; internal set; }

    public Guid OwnerUserId { get; internal set; }

    public Guid OwnerMembershipId { get; internal set; }

    public int MaxPerRun { get; internal set; } = 1000;

    /// <summary>Sahibin önizlemede onayladığı kayıt sayısı; yeniden sayımda fazlaysa iş durur.</summary>
    public int ConfirmedCount { get; internal set; }

    public string CriteriaHash { get; internal set; } = string.Empty;

    public bool NotifyOwner { get; internal set; } = true;

    public int TotalDeleted { get; internal set; }

    public int TotalSkipped { get; internal set; }

    public int TotalFailed { get; internal set; }

    public DateTimeOffset? LastRunAt { get; internal set; }
}

/// <summary>Bir işin tek çalışması (günlük satırı: <see cref="IJournalWriter"/> ile yazılır; sayaçları <c>ExecuteUpdate</c> günceller). Tenant başına aynı anda en çok bir çalışma Running olabilir (filtreli benzersiz dizin).</summary>
public sealed class BulkDeleteRun : CrmEntity, IJournalEntity
{
    public const int StatusMaxLength = 20;
    public const int StopReasonMaxLength = 50;
    public const int ModeMaxLength = 20;

    public Guid JobId { get; internal set; }

    /// <summary>Çalışma yuvası; (JobId, Slot) benzersizdir, aynı yuva iki kez çalışmaz.</summary>
    public DateTimeOffset Slot { get; internal set; }

    public string Status { get; internal set; } = BulkDeleteRunStatus.Running;

    public DateTimeOffset StartedAt { get; internal set; }

    public DateTimeOffset? FinishedAt { get; internal set; }

    /// <summary>Canlılık işareti; 15 dakika güncellenmeyen çalışma bayat sayılıp devralınır.</summary>
    public DateTimeOffset LastHeartbeatAt { get; internal set; }

    public int Matched { get; internal set; }

    public int Deleted { get; internal set; }

    public int Skipped { get; internal set; }

    public int Failed { get; internal set; }

    public int Remaining { get; internal set; }

    public string? StopReason { get; internal set; }

    public string Mode { get; internal set; } = BulkDeleteRunMode.Api;
}

/// <summary>Çalışmadaki tek kaydın sonucu (günlük satırı): yalnızca kimlik ve kod saklanır, kayıt verisi saklanmaz.</summary>
public sealed class BulkDeleteRunItem : CrmEntity, IJournalEntity
{
    public const int OutcomeMaxLength = 20;
    public const int ReasonCodeMaxLength = 50;

    public Guid RunId { get; internal set; }

    public Guid RecordId { get; internal set; }

    public string Outcome { get; internal set; } = BulkDeleteOutcome.Deleted;

    public string? ReasonCode { get; internal set; }
}

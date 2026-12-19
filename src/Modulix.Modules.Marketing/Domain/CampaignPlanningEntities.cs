namespace Modulix.Modules.Marketing.Domain;

// Kampanya planlaması: planlama görevi ve kampanya etkinliği. İkisi de kampanyaya bağlı çocuk kayıttır; görünürlük kampanyanın sorumlusuna göredir.

public static class CampaignTaskStatuses
{
    public const string Open = "Open";
    public const string InProgress = "InProgress";
    public const string Done = "Done";
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } = [Open, InProgress, Done, Cancelled];
}

public static class CampaignActivityTypes
{
    public const string PhoneRound = "PhoneRound";
    public const string Event = "Event";
    public const string Mail = "Mail";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [PhoneRound, Event, Mail, Other];
}

public static class CampaignActivityStatuses
{
    public const string Proposed = "Proposed";
    public const string Pending = "Pending";
    public const string InProgress = "InProgress";
    public const string Done = "Done";
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } = [Proposed, Pending, InProgress, Done, Cancelled];
}

/// <summary>Kampanyanın planlama görevi. Tamamlandı durumuna geçince <see cref="CompletedAt"/> sunucuda yazılır; durum serbestçe değişir.</summary>
public sealed class CampaignTask : MarketingEntity
{
    public const int SubjectMaxLength = 200;
    public const int DescriptionMaxLength = 2000;

    public Guid CampaignId { get; internal set; }

    public string Subject { get; internal set; } = string.Empty;

    public string? Description { get; internal set; }

    public Guid? AssigneeId { get; internal set; }

    public DateOnly? DueOn { get; internal set; }

    public string Status { get; internal set; } = CampaignTaskStatuses.Open;

    public DateTimeOffset? CompletedAt { get; internal set; }
}

/// <summary>Kampanya etkinliği (telefon turu, etkinlik, posta...). Bütçe ve maliyet kampanyanın para birimindedir; kampanyaya otomatik toplanmaz.</summary>
public sealed class CampaignActivity : MarketingEntity
{
    public const int SubjectMaxLength = 200;
    public const int NotesMaxLength = 2000;

    public Guid CampaignId { get; internal set; }

    public string Subject { get; internal set; } = string.Empty;

    public string Type { get; internal set; } = CampaignActivityTypes.Other;

    public DateTimeOffset? PlannedStart { get; internal set; }

    public DateTimeOffset? PlannedEnd { get; internal set; }

    public decimal? Budget { get; internal set; }

    public decimal? ActualCost { get; internal set; }

    public Guid? OwnerId { get; internal set; }

    public string Status { get; internal set; } = CampaignActivityStatuses.Proposed;

    public string? Notes { get; internal set; }

    /// <summary>Etkinlik CRM aktivitesi olarak dağıtıldığı son zaman; yalnızca dağıtım servisi yazar (istemci yazımına kapalı).</summary>
    public DateTimeOffset? DistributedAt { get; internal set; }

    /// <summary>Son dağıtımda oluşturulan ya da önceden var olan aktivite sayısı; yalnızca dağıtım servisi yazar.</summary>
    public int? DistributedCount { get; internal set; }
}

namespace Modulix.Shared.Announcements;

public enum SystemAnnouncementKindDto
{
    Info = 1,
    Release = 2,
    Maintenance = 3,
    Outage = 4,
}

public enum SystemAnnouncementTargetKindDto
{
    All = 1,
    Selected = 2,
    Module = 3,
}

public enum SystemAnnouncementAudienceDto
{
    AllUsers = 1,
    Administrators = 2,
}

public enum SystemAnnouncementStatusDto
{
    Draft = 1,
    Published = 2,
    Withdrawn = 3,
}

/// <summary>
/// Platform: duyuru oluşturma ve düzenleme (ADR-0073). <c>Version</c> düzenlemede zorunludur. Yayınlanan duyuruda hedef, kimler görsün,
/// başlangıç ve e-posta değiştirilemez (başlangıç null gönderilirse korunur).
/// </summary>
public sealed record SaveSystemAnnouncementRequest(
    string Title,
    string Body,
    SystemAnnouncementKindDto Kind,
    SystemAnnouncementTargetKindDto TargetKind,
    string? ModuleKey,
    IReadOnlyList<Guid>? TargetTenantIds,
    SystemAnnouncementAudienceDto Audience,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    bool ShowBanner,
    bool IsDismissible,
    bool SendEmail,
    int? Version = null);

/// <summary>Yayınlama ve geri çekme.</summary>
public sealed record SystemAnnouncementVersionRequest(int? Version);

public sealed record PlatformSystemAnnouncementDto(
    Guid Id,
    string Title,
    string Body,
    SystemAnnouncementKindDto Kind,
    SystemAnnouncementTargetKindDto TargetKind,
    string? ModuleKey,
    IReadOnlyList<Guid> TargetTenantIds,
    SystemAnnouncementAudienceDto Audience,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    bool ShowBanner,
    bool IsDismissible,
    bool SendEmail,
    SystemAnnouncementStatusDto Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? EmailQueuedAt,
    int Version);

public sealed record PlatformSystemAnnouncementPageResponse(
    IReadOnlyList<PlatformSystemAnnouncementDto> Items, int Total, int Page, int PageSize);

/// <summary>Firma listesi satırı. Firma yanıtlarında hedef bilgisi yoktur.</summary>
public sealed record SystemAnnouncementListItemDto(
    Guid Id, string Title, SystemAnnouncementKindDto Kind, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, bool IsRead);

/// <summary><c>UnreadCount</c>: güncel duyuruların okunmayanları.</summary>
public sealed record SystemAnnouncementPageResponse(
    IReadOnlyList<SystemAnnouncementListItemDto> Items, int Total, int Page, int PageSize, int UnreadCount);

public sealed record SystemAnnouncementDetailDto(
    Guid Id, string Title, string Body, SystemAnnouncementKindDto Kind, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, bool IsRead);

public sealed record SystemAnnouncementBannerDto(
    Guid Id, string Title, string Body, SystemAnnouncementKindDto Kind, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, bool IsDismissible);

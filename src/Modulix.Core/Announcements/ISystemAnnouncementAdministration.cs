namespace Modulix.Core.Announcements;

public enum SystemAnnouncementFailure
{
    /// <summary>Alan hatası (400).</summary>
    Invalid,
    NotFound,

    /// <summary>Eski sürümle kayıt (409).</summary>
    VersionConflict,

    /// <summary>Yalnızca taslak silinir ya da yayınlanır (409).</summary>
    NotDraft,

    /// <summary>Yalnızca yayındaki geri çekilir (409).</summary>
    NotPublished,

    /// <summary>Geri çekilen düzenlenemez (409).</summary>
    Withdrawn,
}

public sealed class SystemAnnouncementException(
    SystemAnnouncementFailure failure, IReadOnlyDictionary<string, SystemAnnouncementError>? errors = null)
    : Exception($"Sistem duyurusu işlemi başarısız: {failure}.")
{
    public SystemAnnouncementFailure Failure { get; } = failure;

    public IReadOnlyDictionary<string, SystemAnnouncementError> Errors { get; } =
        errors ?? new Dictionary<string, SystemAnnouncementError>();
}

public sealed record SystemAnnouncementDetail(SystemAnnouncement Announcement, IReadOnlyList<Guid> TargetTenantIds);

public sealed record SystemAnnouncementAdminPage(IReadOnlyList<SystemAnnouncementDetail> Items, int Total, int Page, int PageSize);

/// <summary>
/// Sistem duyurularının platform yönetimi (ADR-0073). Çağıran platform yöneticisi olmalıdır (API denetler). Her değişiklik platform
/// denetim kaydına aynı kaydetmede yazılır. Hatalar: <see cref="SystemAnnouncementException"/>.
/// </summary>
public interface ISystemAnnouncementAdministration
{
    Task<SystemAnnouncementAdminPage> ListAsync(
        SystemAnnouncementStatus? status, string? search, string? sort, int page, int pageSize, CancellationToken cancellationToken);

    Task<SystemAnnouncementDetail> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<SystemAnnouncementDetail> CreateAsync(SystemAnnouncementContent content, Guid actingUserId, CancellationToken cancellationToken);

    Task<SystemAnnouncementDetail> UpdateAsync(
        Guid id, SystemAnnouncementContent content, int? version, Guid actingUserId, CancellationToken cancellationToken);

    /// <summary>Yayınlar; istenmişse e-postalar yayınla aynı kaydetmede kuyruğa yazılır.</summary>
    Task<SystemAnnouncementDetail> PublishAsync(Guid id, int? version, Guid actingUserId, CancellationToken cancellationToken);

    Task<SystemAnnouncementDetail> WithdrawAsync(Guid id, int? version, Guid actingUserId, CancellationToken cancellationToken);

    /// <summary>Yalnızca taslak silinir.</summary>
    Task DeleteAsync(Guid id, int? version, Guid actingUserId, CancellationToken cancellationToken);
}

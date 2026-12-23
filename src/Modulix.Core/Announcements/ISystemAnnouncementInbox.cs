namespace Modulix.Core.Announcements;

public sealed record SystemAnnouncementItem(SystemAnnouncement Announcement, bool IsRead);

public sealed record SystemAnnouncementInboxPage(
    IReadOnlyList<SystemAnnouncementItem> Items, int Total, int Page, int PageSize, int UnreadCount);

public enum SystemAnnouncementDismissal
{
    Done,
    NotFound,
    NotDismissible,
}

/// <summary>
/// Aktif firmanın üyesine görünen sistem duyuruları (ADR-0073). Bütün işlemler aktif üyelikle sınırlıdır; destek oturumu okundu ve
/// kapatma satırı yazmaz. Liste, ayrıntı ve "tümünü okundu say" yönetim izni ister (API denetler); bant, tek okundu ve kapatma her
/// üyeye açıktır ve yönetim izni olmayan üye yalnızca bantta görebildiği duyuruda işlem yapar. <c>administrator</c>: üyenin yönetim
/// izinlerinden en az biri var (API çözer).
/// </summary>
public interface ISystemAnnouncementInbox
{
    /// <param name="past">false: güncel; true: bitişi geçmiş.</param>
    Task<SystemAnnouncementInboxPage> ListAsync(bool past, string? sort, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Görünmüyorsa null. Okundu yapmaz.</summary>
    Task<SystemAnnouncementItem?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>En çok üç duyuru: kapatılmamış, güncel, bantlı ve üyeye uygun; önem sırasıyla.</summary>
    Task<IReadOnlyList<SystemAnnouncement>> BannerAsync(bool administrator, CancellationToken cancellationToken);

    Task<bool> MarkReadAsync(Guid id, bool administrator, CancellationToken cancellationToken);

    /// <summary>Üyenin güncel duyurularının tümünü okundu yapar.</summary>
    Task MarkAllReadAsync(CancellationToken cancellationToken);

    Task<SystemAnnouncementDismissal> DismissAsync(Guid id, bool administrator, CancellationToken cancellationToken);
}

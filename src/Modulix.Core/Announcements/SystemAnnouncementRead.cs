using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Announcements;

/// <summary>Bir üyenin bir sistem duyurusundaki durumu (ADR-0073): okundu ve bandı kapattı ayrı tutulur. Tenant verisidir.</summary>
public sealed class SystemAnnouncementRead : ITenantEntity, ICompanyShared
{
    private SystemAnnouncementRead()
    {
        // EF Core için
    }

    public SystemAnnouncementRead(Guid membershipId, Guid announcementId)
    {
        Id = Guid.CreateVersion7();
        MembershipId = membershipId;
        AnnouncementId = announcementId;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MembershipId { get; private set; }

    public Guid AnnouncementId { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public DateTimeOffset? DismissedAt { get; private set; }

    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;

    public void Dismiss(DateTimeOffset now) => DismissedAt ??= now;
}

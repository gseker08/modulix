namespace Modulix.Core.Platform;

/// <summary>Platform denetim kaydındaki işlem anahtarları (ADR-0028).</summary>
public static class PlatformAuditActions
{
    public const string TenantCreated = "tenant.created";
    public const string TenantRenamed = "tenant.renamed";
    public const string TenantClosed = "tenant.closed";
    public const string TenantReopened = "tenant.reopened";
    public const string TenantSuspended = "tenant.suspended";
    public const string TenantActivated = "tenant.activated";
    public const string ModuleChanged = "tenant.module-changed";
    public const string ScopeLimitsChanged = "tenant.scope-limits-changed";
    public const string AdministratorInvited = "tenant.administrator-invited";
    public const string ProfileApplied = "tenant.profile-applied";
    public const string UserTwoFactorReset = "user.two-factor-reset";
    public const string PlanCreated = "plan.created";
    public const string PlanUpdated = "plan.updated";
    public const string PlanAssigned = "tenant.plan-assigned";
    public const string LimitOverridden = "tenant.limit-overridden";
    public const string LimitRevoked = "tenant.limit-revoked";
    public const string FeatureLicenseSet = "tenant.feature-license-set";
    public const string FeatureLicenseRevoked = "tenant.feature-license-revoked";
    public const string TeamChanged = "platform.team-changed";
    public const string SupportAccessGranted = "tenant.support-access-granted";
    public const string SupportAccessRevoked = "tenant.support-access-revoked";
    public const string LicenseApplied = "tenant.license-applied";
    public const string BillingCreated = "tenant.billing-created";
    public const string BillingPaid = "tenant.billing-paid";
    public const string BillingCancelled = "tenant.billing-cancelled";

    /// <summary>Komut satırından tenant verisinin dışa aktarılması / silinmesi (ADR-0020 Dilim 3); işleten kullanıcı bilinmez, ayrıntıda kaynak "cli"dir.</summary>
    public const string TenantExported = "tenant.exported";
    public const string TenantDeleted = "tenant.deleted";

    /// <summary>Sistem duyuruları (ADR-0073); firma hedeflemediği için <c>TargetTenantId</c> boştur.</summary>
    public const string SystemAnnouncementCreated = "system-announcement.created";
    public const string SystemAnnouncementUpdated = "system-announcement.updated";
    public const string SystemAnnouncementPublished = "system-announcement.published";
    public const string SystemAnnouncementWithdrawn = "system-announcement.withdrawn";
    public const string SystemAnnouncementDeleted = "system-announcement.deleted";
}

/// <summary>
/// Platform yöneticisinin işlemlerinin tenant'lar arası kaydı (ADR-0028). Platform geneli ve RLS dışıdır; ekleme-yalnızdır
/// (uygulama rolü UPDATE/DELETE yapamaz). Aynı işlem ayrıca ilgili firmanın kendi denetim kaydına yazılır (firma yöneticisi
/// kendi firmasında olanı görür); bu kayıt platform ekibinin firmalar arası görünümüdür.
///
/// Firma verisi değildir ve firma silinse de saklanır: bu yüzden sütun <c>TargetTenantId</c> adındadır ve yabancı anahtar
/// yoktur (tenant dışa aktarma/silme <c>TenantId</c> sütunlu tabloları süpürür; bu tablo kapsam dışıdır).
/// </summary>
public sealed class PlatformAuditEntry
{
    public const int ActionMaxLength = 100;
    public const int ReasonMaxLength = 500;
    public const int DetailsMaxLength = 4000;

    private PlatformAuditEntry()
    {
        // EF Core için
    }

    public PlatformAuditEntry(Guid actorUserId, string action, Guid? targetTenantId, string? reason, string? details, string? traceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        if (action.Length > ActionMaxLength)
        {
            throw new ArgumentException($"İşlem anahtarı en fazla {ActionMaxLength} karakter olabilir.", nameof(action));
        }

        Id = Guid.CreateVersion7();
        OccurredAt = DateTimeOffset.UtcNow;
        ActorUserId = actorUserId;
        Action = action;
        TargetTenantId = targetTenantId;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : Truncate(reason.Trim(), ReasonMaxLength);
        Details = string.IsNullOrWhiteSpace(details) ? null : Truncate(details, DetailsMaxLength);
        TraceId = traceId;
    }

    public Guid Id { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid ActorUserId { get; private set; }

    public string Action { get; private set; } = string.Empty;

    public Guid? TargetTenantId { get; private set; }

    /// <summary>İşlemin gerekçesi; askıya alma gibi kritik işlemlerde zorunludur.</summary>
    public string? Reason { get; private set; }

    /// <summary>Önce/sonra gibi ayrıntılar (JSON metni). Sır içermez.</summary>
    public string? Details { get; private set; }

    public string? TraceId { get; private set; }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

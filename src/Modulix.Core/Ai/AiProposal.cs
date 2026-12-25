using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Ai;

/// <summary>Önerinin durumu. Süre dolumu ayrı bir durum değildir: <see cref="AiProposal.ExpiresAt"/> okurken ve onayda hesaplanır.</summary>
public enum AiProposalStatus
{
    Pending = 1,

    /// <summary>Onaylandı, aksiyon çalışıyor; yarıda kalırsa yeniden onaylanabilir (aynı idempotency anahtarı).</summary>
    Applying = 2,
    Applied = 3,

    /// <summary>İş yapıldı ama bir parçası tamamlanamadı; neden <see cref="AiProposal.ResultNote"/>'tadır.</summary>
    AppliedPartially = 4,
    Failed = 5,
    Rejected = 6,

    /// <summary>
    /// Uygulama yarıda kaldı ve sahibi öneriyi kapattı: iş yapılmış da yapılmamış da olabilir. <see cref="Applying"/> satırı süresi dolunca da
    /// böyle gösterilir.
    /// </summary>
    Unknown = 7,
}

/// <summary>
/// Yapay zekâ önerisi (ADR-0047 dilim 4): asistanın bıraktığı, henüz uygulanmamış iş. Öneri bırakmak hiçbir iş kaydı yazmaz; aksiyon yalnızca
/// önerinin sahibi arayüzde onayladığında, onun yetkisiyle çalışır. Tenant verisidir ve yalnızca sahibi (üyelik) görür.
/// </summary>
public sealed class AiProposal : ITenantEntity, ICompanyShared
{
    public const int ActionKeyMaxLength = 100;
    public const int EntityKeyMaxLength = 100;
    public const int NoteMaxLength = 500;

    /// <summary>Öneri bu süre içinde onaylanmazsa geçersizdir.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private AiProposal()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MembershipId { get; private set; }

    /// <summary>Öneriyi bırakan erişim anahtarı.</summary>
    public Guid AccessKeyId { get; private set; }

    public string ActionKey { get; private set; } = string.Empty;

    public string ParametersJson { get; private set; } = string.Empty;

    public string TargetEntityKey { get; private set; } = string.Empty;

    public Guid TargetRecordId { get; private set; }

    /// <summary>Kişinin gördüğü plan hazırlanırken hedef kaydın sürümü.</summary>
    public long TargetVersion { get; private set; }

    /// <summary>Kişinin onayladığı alan alan plan (JSON).</summary>
    public string PlanJson { get; private set; } = string.Empty;

    public AiProposalStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? ResultEntityKey { get; private set; }

    public Guid? ResultRecordId { get; private set; }

    public string? ResultNote { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Henüz karar verilmemiş (bekleyen ya da yarıda kalmış) öneri.</summary>
    public bool IsOpen => Status is AiProposalStatus.Pending or AiProposalStatus.Applying;

    public static AiProposal Create(
        Guid membershipId, Guid accessKeyId, string actionKey, string parametersJson, string targetEntityKey, Guid targetRecordId, long targetVersion,
        string planJson, DateTimeOffset now) => new()
        {
            Id = Guid.CreateVersion7(),
            MembershipId = membershipId,
            AccessKeyId = accessKeyId,
            ActionKey = actionKey,
            ParametersJson = parametersJson,
            TargetEntityKey = targetEntityKey,
            TargetRecordId = targetRecordId,
            TargetVersion = targetVersion,
            PlanJson = planJson,
            Status = AiProposalStatus.Pending,
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
        };

    /// <summary>Hedef ya da plan değiştiyse güncel hali yazılır; kişi yeniden onaylar.</summary>
    public void Refresh(long targetVersion, string planJson)
    {
        TargetVersion = targetVersion;
        PlanJson = planJson;
    }

    public void BeginApplying() => Status = AiProposalStatus.Applying;

    public void Complete(AiProposalStatus status, string? resultEntityKey, Guid? resultRecordId, string? note, DateTimeOffset now)
    {
        Status = status;
        ResultEntityKey = resultEntityKey;
        ResultRecordId = resultRecordId;
        ResultNote = note is { Length: > NoteMaxLength } ? note[..NoteMaxLength] : note;
        DecidedAt = now;
    }

    /// <summary>Yarıda kalan öneriyi kapatır; reddedilmiş sayılmaz.</summary>
    public void Abandon(string note, DateTimeOffset now) => Complete(AiProposalStatus.Unknown, null, null, note, now);

    public void Reject(DateTimeOffset now)
    {
        Status = AiProposalStatus.Rejected;
        DecidedAt = now;
    }
}

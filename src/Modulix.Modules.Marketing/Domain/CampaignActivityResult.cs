using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Marketing.Domain;

/// <summary>Bir hedefin etkinlik dağıtımındaki sonucu.</summary>
public static class CampaignActivityOutcomes
{
    public const string Created = "Created";
    public const string LinkFailed = "LinkFailed";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";

    public static IReadOnlyList<string> All { get; } = [Created, LinkFailed, Failed, Skipped];
}

/// <summary>
/// Etkinlik dağıtım sonucu (günlük): etkinlik + hedef başına tek satır. Ad ve adres saklanmaz. Etkinliğe yabancı anahtar yoktur: etkinlik silinse de
/// "son X günde ulaşıldı" geçmişi kalır.
/// </summary>
public sealed class CampaignActivityResult : IJournalEntity, ICompanyShared
{
    public const int TargetMaxLength = 20;
    public const int OutcomeMaxLength = 20;
    public const int ReasonMaxLength = 60;

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TenantId { get; private set; }

    public Guid ActivityId { get; set; }

    /// <summary>Hedef türü (Company, Person, Lead).</summary>
    public string Target { get; set; } = string.Empty;

    public Guid TargetId { get; set; }

    public Guid? PersonId { get; set; }

    public string Outcome { get; set; } = CampaignActivityOutcomes.Skipped;

    public string? ReasonCode { get; set; }

    public Guid? CrmActivityId { get; set; }

    public Guid DistributedByUserId { get; set; }

    /// <summary>Bu hedef için CRM aktivitesinin ilk açıldığı zaman.</summary>
    public DateTimeOffset? FirstOpenedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

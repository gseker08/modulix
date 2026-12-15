using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Records;

/// <summary>
/// Kayıt paylaşımı (ADR-0069): bir kaydın tek üyeye ya da elle kurulan bir ekibe verilen hakları. Paylaşım ana kaydın
/// (<see cref="EntityKey"/> + <see cref="RecordId"/>) anahtarıyla tutulur. Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class RecordShare : ITenantEntity, ICompanyShared
{
    public const int EntityKeyMaxLength = 100;

    private RecordShare()
    {
        // EF Core için
    }

    private RecordShare(string entityKey, Guid recordId, RecordShareRights rights, Guid? grantedByMembershipId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);
        if (entityKey.Length > EntityKeyMaxLength)
        {
            throw new ArgumentException($"Kayıt türü en fazla {EntityKeyMaxLength} karakter olabilir.", nameof(entityKey));
        }

        Id = Guid.CreateVersion7();
        EntityKey = entityKey;
        RecordId = recordId;
        Rights = rights | RecordShareRights.Read;
        GrantedByMembershipId = grantedByMembershipId;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    public string EntityKey { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    public RecordShareTargetKind TargetKind { get; private set; }

    public Guid? TargetMembershipId { get; private set; }

    public Guid? TargetTeamId { get; private set; }

    public RecordShareRights Rights { get; private set; }

    public Guid? GrantedByMembershipId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Mevcut paylaşımın haklarını değiştirir (upsert); Okuma bayrağı örtük kalır.</summary>
    public void ChangeRights(RecordShareRights rights, Guid? grantedByMembershipId)
    {
        Rights = rights | RecordShareRights.Read;
        GrantedByMembershipId = grantedByMembershipId;
    }

    public static RecordShare ForMembership(string entityKey, Guid recordId, Guid membershipId, RecordShareRights rights, Guid? grantedByMembershipId) =>
        new(entityKey, recordId, rights, grantedByMembershipId)
        {
            TargetKind = RecordShareTargetKind.User,
            TargetMembershipId = membershipId,
        };

    public static RecordShare ForTeam(string entityKey, Guid recordId, Guid teamId, RecordShareRights rights, Guid? grantedByMembershipId) =>
        new(entityKey, recordId, rights, grantedByMembershipId)
        {
            TargetKind = RecordShareTargetKind.Team,
            TargetTeamId = teamId,
        };
}

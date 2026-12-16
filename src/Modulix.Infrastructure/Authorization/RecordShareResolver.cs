using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

/// <summary>
/// Kayıt paylaşımı çözücüsü (ADR-0069): etkin üyeye doğrudan verilen paylaşımlar ile üyenin ELLE kurulan ekipleri üzerinden gelen
/// paylaşımların birleşimi. Departmanın otomatik varsayılan ekibi sayılmaz (ADR-0068, kapsamla aynı kural); destek üyeliği hak almaz
/// (ADR-0028). Okuma bayrağı olmayan satır hiçbir hak vermez. İstek başına (scoped) saklanır; süreç önbelleği yoktur,
/// paylaşım ya da ekip değişikliği bir sonraki istekte geçerli olur.
/// </summary>
internal sealed class RecordShareResolver(ModulixDbContext db) : IRecordShareResolver
{
    /// <summary>Tek sorguda dönen en çok kimlik (en yeni paylaşımlar).</summary>
    public const int MaxSharedIds = 5000;

    private readonly Dictionary<(Guid MembershipId, string EntityKey, RecordShareRights Mask), IReadOnlyCollection<Guid>> cached = [];
    private readonly Dictionary<Guid, bool> activeMemberships = [];

    public async Task<IReadOnlyCollection<Guid>> SharedRecordIdsAsync(
        TenantContext tenant, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);

        // Okuma bayrağı olmayan satır hiçbir hak vermez; süzgeç sorguda uygulanır ki üst sınır yalnız ilgili satırları saysın.
        RecordShareRights mask = RecordShareRights.Read | ToRight(operation);
        (Guid, string, RecordShareRights) key = (tenant.MembershipId, entityKey, mask);
        if (cached.TryGetValue(key, out IReadOnlyCollection<Guid>? hit))
        {
            return hit;
        }

        if (!await IsActiveAsync(tenant, cancellationToken))
        {
            cached[key] = [];
            return [];
        }

        List<Guid> ids = await Shares(tenant, entityKey, mask)
            .OrderByDescending(s => s.CreatedAt)
            .Take(MaxSharedIds)
            .Select(s => s.RecordId)
            .ToListAsync(cancellationToken);

        IReadOnlyCollection<Guid> result = [.. ids.Distinct()];
        cached[key] = result;
        return result;
    }

    public async Task<bool> HasRightAsync(
        TenantContext tenant, string entityKey, Guid recordId, RecordShareRights right, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);

        if (!await IsActiveAsync(tenant, cancellationToken))
        {
            return false;
        }

        // Tek kayıt doğrudan sorulur; üst sınırdan etkilenmez.
        RecordShareRights mask = RecordShareRights.Read | right;
        return await Shares(tenant, entityKey, mask).AnyAsync(s => s.RecordId == recordId, cancellationToken);
    }

    public async Task<IReadOnlyList<RecordShareGrant>> GrantsAsync(
        TenantContext tenant, string entityKey, Guid recordId, RecordShareRights right, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);

        if (!await IsActiveAsync(tenant, cancellationToken))
        {
            return [];
        }

        RecordShareRights mask = RecordShareRights.Read | right;
        List<RecordShare> rows = await Shares(tenant, entityKey, mask)
            .Where(s => s.RecordId == recordId)
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(s => new RecordShareGrant(s.Id, s.TargetKind, s.TargetTeamId, s.Rights, s.GrantedByMembershipId, s.CreatedAt))];
    }

    private static RecordShareRights ToRight(RecordScopeOperation operation) => operation switch
    {
        RecordScopeOperation.Read => RecordShareRights.Read,
        RecordScopeOperation.Update => RecordShareRights.Update,
        RecordScopeOperation.Delete => RecordShareRights.Delete,
        RecordScopeOperation.Assign => RecordShareRights.Assign,
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Bilinmeyen işlem."),
    };

    /// <summary>Destek üyeliği ve etkin olmayan üyelik hak almaz (ADR-0028).</summary>
    private async Task<bool> IsActiveAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        if (activeMemberships.TryGetValue(tenant.MembershipId, out bool known))
        {
            return known;
        }

        bool active = await db.Memberships.AsNoTracking()
            .AnyAsync(m => m.Id == tenant.MembershipId && m.TenantId == tenant.TenantId && m.Status == MembershipStatus.Active, cancellationToken);
        activeMemberships[tenant.MembershipId] = active;
        return active;
    }

    /// <summary>Üyeye (doğrudan ve elle kurulan ekibi üzerinden) paylaşılan, maskedeki bütün hakları taşıyan satırlar.</summary>
    private IQueryable<RecordShare> Shares(TenantContext tenant, string entityKey, RecordShareRights mask)
    {
        // Departman ekibi kapsamı genişletmez (ADR-0068): yalnızca BusinessUnitId boş (elle kurulan) ekipler.
        IQueryable<Guid> teamIds =
            from tm in db.TeamMembers
            join team in db.Teams on tm.TeamId equals team.Id
            where tm.MembershipId == tenant.MembershipId && team.BusinessUnitId == null
            select tm.TeamId;

        return db.RecordShares.AsNoTracking()
            .Where(s => s.TenantId == tenant.TenantId
                && s.EntityKey == entityKey
                && (s.Rights & mask) == mask
                && ((s.TargetMembershipId == tenant.MembershipId)
                    || (s.TargetTeamId != null && teamIds.Contains(s.TargetTeamId.Value))));
    }
}

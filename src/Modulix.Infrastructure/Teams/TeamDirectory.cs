using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Teams;

/// <summary>
/// <see cref="ITeamDirectory"/> uygulaması: ekipleri ve kullanıcının birincil ekibini salt okunur verir. Sorgular tenant süzgeci ve Row-Level Security
/// altındadır; aktif tenant yoksa sonuç boştur. Birincil ekip, yönetimin işaretlediği ekiptir; işaret yoksa kullanıcının en önce katıldığı ekiptir (üyelik kimliği zaman sıralıdır, Guid v7).
/// </summary>
internal sealed class TeamDirectory(ModulixDbContext db, ITenantContextAccessor tenant) : ITeamDirectory
{
    public async Task<IReadOnlyList<TeamInfo>> ListAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is null)
        {
            return [];
        }

        var teams = await db.Teams.AsNoTracking().Where(t => t.BusinessUnitId == null).Select(t => new TeamInfo(t.Id, t.Name)).ToListAsync(cancellationToken);
        return [.. teams.OrderBy(t => t.Name, StringComparer.CurrentCulture)];
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> ActiveMemberUserIdsAsync(IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current || teamIds.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<Guid>>();
        }

        Guid[] wanted = [.. teamIds.Distinct()];
        var rows = await (
                from member in db.TeamMembers.AsNoTracking()
                join membership in db.Memberships.AsNoTracking() on member.MembershipId equals membership.Id
                join team in db.Teams.AsNoTracking() on member.TeamId equals team.Id
                where membership.TenantId == current.TenantId && membership.Status == MembershipStatus.Active
                    && team.BusinessUnitId == null && wanted.Contains(member.TeamId)
                select new { member.TeamId, membership.UserId })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.TeamId).ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)[.. g.Select(r => r.UserId).Distinct()]);
    }

    // Departmanın otomatik varsayılan ekibi (ADR-0068) rapor kırılımında birincil ekip sayılmaz.
    public async Task<IReadOnlyDictionary<Guid, Guid>> PrimaryTeamsOfUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current || userIds.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        Guid[] wanted = [.. userIds.Distinct()];
        var rows = await (
                from member in db.TeamMembers.AsNoTracking()
                join membership in db.Memberships.AsNoTracking() on member.MembershipId equals membership.Id
                join team in db.Teams.AsNoTracking() on member.TeamId equals team.Id
                where membership.TenantId == current.TenantId && team.BusinessUnitId == null && wanted.Contains(membership.UserId)
                select new { membership.UserId, member.TeamId, member.Id, member.IsPrimary })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.IsPrimary).ThenBy(r => r.Id).First().TeamId);
    }
}

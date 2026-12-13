using Microsoft.EntityFrameworkCore;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Teams;

/// <summary>
/// Departmanın varsayılan ekibini (ADR-0068) departman ve üyelik değişiklikleriyle eşler. <c>SaveChanges</c> çağırmaz; çağıranın
/// değişikliğine katılır. Henüz kaydedilmemiş (aynı işlemde eklenen) ekip ve üyelikleri de görür, bu yüzden aynı işlemde birden çok
/// çağrı güvenlidir. Tenant süzgeci DbContext sorgu süzgecindendir; çağıran aktif tenant bağlamında çalışır.
/// </summary>
internal sealed class DefaultTeamSync(ModulixDbContext db) : IDefaultTeamSync
{
    private const string Suffix = " (Departman)";

    public async Task<Team> EnsureTeamAsync(BusinessUnit unit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (await FindTeamAsync(unit.Id, cancellationToken) is { } existing)
        {
            return existing;
        }

        var team = Team.CreateDepartmentDefault(unit.Id, await UniqueNameAsync(unit.Name, exceptTeamId: null, cancellationToken));
        db.Teams.Add(team);
        return team;
    }

    public async Task SyncMemberAsync(Guid membershipId, Guid? oldUnitId, Guid newUnitId, CancellationToken cancellationToken)
    {
        if (oldUnitId == newUnitId)
        {
            return;
        }

        // Destek erişimi etkin üye değildir; varsayılan ekibe girmez (ADR-0028).
        if (await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == membershipId && m.Status == MembershipStatus.Support, cancellationToken))
        {
            return;
        }

        if (oldUnitId is { } oldId && await FindTeamAsync(oldId, cancellationToken) is { } oldTeam
            && await FindMemberAsync(oldTeam.Id, membershipId, cancellationToken) is { } oldRow)
        {
            db.TeamMembers.Remove(oldRow);
        }

        var unit = db.BusinessUnits.Local.FirstOrDefault(u => u.Id == newUnitId)
            ?? await db.BusinessUnits.AsNoTracking().SingleOrDefaultAsync(u => u.Id == newUnitId, cancellationToken)
            ?? throw new ArgumentException("Bu firmada bulunmayan departman seçildi.", nameof(newUnitId));
        var newTeam = await EnsureTeamAsync(unit, cancellationToken);
        if (await FindMemberAsync(newTeam.Id, membershipId, cancellationToken) is null)
        {
            db.TeamMembers.Add(new TeamMember(newTeam.Id, membershipId));
        }
    }

    public async Task RenameAsync(BusinessUnit unit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unit);
        var team = await EnsureTeamAsync(unit, cancellationToken);
        var name = await UniqueNameAsync(unit.Name, team.Id, cancellationToken);
        if (!string.Equals(team.Name, name, StringComparison.Ordinal))
        {
            team.Rename(name);
        }
    }

    public async Task RemoveTeamAsync(Guid businessUnitId, CancellationToken cancellationToken)
    {
        if (await FindTeamAsync(businessUnitId, cancellationToken) is not { } team)
        {
            return;
        }

        db.TeamRoles.RemoveRange(await db.TeamRoles.Where(tr => tr.TeamId == team.Id).ToListAsync(cancellationToken));
        db.TeamMembers.RemoveRange(await db.TeamMembers.Where(tm => tm.TeamId == team.Id).ToListAsync(cancellationToken));
        db.Teams.Remove(team);
    }

    public async Task<Guid?> FindTeamIdAsync(Guid businessUnitId, CancellationToken cancellationToken) =>
        (await FindTeamAsync(businessUnitId, cancellationToken))?.Id;

    public async Task<int> BackfillAsync(CancellationToken cancellationToken)
    {
        var changes = 0;
        var units = await db.BusinessUnits.AsNoTracking().OrderBy(u => u.Depth).ThenBy(u => u.Name).ToListAsync(cancellationToken);
        var teamByUnit = new Dictionary<Guid, Team>();
        foreach (var unit in units)
        {
            var before = await FindTeamAsync(unit.Id, cancellationToken);
            teamByUnit[unit.Id] = before ?? await EnsureTeamAsync(unit, cancellationToken);
            if (before is null)
            {
                changes++;
            }
        }

        // Departman üyelikleri (destek hariç) ve mevcut varsayılan ekip üyelikleri.
        var wanted = (await (
            from member in db.BusinessUnitMembers.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on member.MembershipId equals membership.Id
            where membership.TenantId == member.TenantId && membership.Status != MembershipStatus.Support
            select new { member.BusinessUnitId, member.MembershipId })
            .ToListAsync(cancellationToken))
            .Where(w => teamByUnit.ContainsKey(w.BusinessUnitId))
            .Select(w => (TeamId: teamByUnit[w.BusinessUnitId].Id, w.MembershipId))
            .ToHashSet();
        var defaultTeamIds = teamByUnit.Values.Select(t => t.Id).ToHashSet();
        var existing = await db.TeamMembers.Where(tm => defaultTeamIds.Contains(tm.TeamId)).ToListAsync(cancellationToken);

        // Eski sürüm kodunun bıraktığı tutarsızlık: departmanı artık olmayan ya da destek üyeliği olan satırlar çıkarılır.
        foreach (var stale in existing.Where(tm => !wanted.Contains((tm.TeamId, tm.MembershipId))))
        {
            db.TeamMembers.Remove(stale);
            changes++;
        }

        var present = existing.Select(tm => (tm.TeamId, tm.MembershipId)).ToHashSet();
        foreach (var (teamId, membershipId) in wanted.Where(w => !present.Contains(w)))
        {
            db.TeamMembers.Add(new TeamMember(teamId, membershipId));
            changes++;
        }

        return changes;
    }

    private async Task<Team?> FindTeamAsync(Guid businessUnitId, CancellationToken cancellationToken)
    {
        var local = db.Teams.Local.FirstOrDefault(t => t.BusinessUnitId == businessUnitId && db.Entry(t).State != EntityState.Deleted);
        if (local is not null)
        {
            return local;
        }

        var stored = await db.Teams.FirstOrDefaultAsync(t => t.BusinessUnitId == businessUnitId, cancellationToken);
        return stored is not null && db.Entry(stored).State != EntityState.Deleted ? stored : null;
    }

    private async Task<TeamMember?> FindMemberAsync(Guid teamId, Guid membershipId, CancellationToken cancellationToken)
    {
        var local = db.TeamMembers.Local.FirstOrDefault(m => m.TeamId == teamId && m.MembershipId == membershipId && db.Entry(m).State != EntityState.Deleted);
        if (local is not null)
        {
            return local;
        }

        var stored = await db.TeamMembers.FirstOrDefaultAsync(m => m.TeamId == teamId && m.MembershipId == membershipId, cancellationToken);
        return stored is not null && db.Entry(stored).State != EntityState.Deleted ? stored : null;
    }

    /// <summary>Departman adı; ekip adı tekilliğiyle çakışırsa "(Departman)" soneki, o da doluysa sayaç.</summary>
    private async Task<string> UniqueNameAsync(string unitName, Guid? exceptTeamId, CancellationToken cancellationToken)
    {
        var candidate = Fit(unitName, string.Empty);
        if (!await NameTakenAsync(candidate, exceptTeamId, cancellationToken))
        {
            return candidate;
        }

        candidate = Fit(unitName, Suffix);
        for (var counter = 2; await NameTakenAsync(candidate, exceptTeamId, cancellationToken); counter++)
        {
            candidate = Fit(unitName, $" (Departman {counter})");
        }

        return candidate;
    }

    private static string Fit(string name, string suffix)
    {
        var trimmed = name.Trim();
        var room = Team.NameMaxLength - suffix.Length;
        return (trimmed.Length > room ? trimmed[..room].TrimEnd() : trimmed) + suffix;
    }

    private async Task<bool> NameTakenAsync(string name, Guid? exceptTeamId, CancellationToken cancellationToken) =>
        db.Teams.Local.Any(t => t.Id != exceptTeamId && db.Entry(t).State != EntityState.Deleted && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
        || await db.Teams.AnyAsync(t => t.Id != exceptTeamId && t.Name == name, cancellationToken);
}

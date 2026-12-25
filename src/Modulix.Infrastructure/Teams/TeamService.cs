using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Teams;

/// <summary>
/// Ekipler (Y8). Ekip üyeliği değişikliği ekibin kaydı olarak denetime yazılır (<c>members</c>: üye adları), böylece
/// "kim, ne zaman, hangi ekibe eklendi" ekibin geçmişinde görünür.
/// Departmanla kısıtlı işlemi yapan (ADR-0026) yalnızca yönetebildiği ekipleri görür ve değiştirir: departman ekibinde departman,
/// elle kurulan ekipte bütün üyelerin departmanı görünür kümede olmalıdır. Kendini hiçbir ekibe ekleyemez.
/// </summary>
internal sealed class TeamService(
    ModulixDbContext db, ITenantContextAccessor tenantAccessor, IAuditWriter audit, IRoleService roleService,
    MembershipPermissions permissions) : ITeamService
{
    public async Task<IReadOnlyList<TeamSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var unmanageable = await UnmanageableTeamIdsAsync(cancellationToken);
        return (await ListAllAsync(cancellationToken)).Where(t => !unmanageable.Contains(t.Id)).ToList();
    }

    // Süzgeçsiz liste: kullanıcı kartındaki ekipler, hedef üyenin bütün ekiplerini gösterir.
    private async Task<IReadOnlyList<TeamSummary>> ListAllAsync(CancellationToken cancellationToken)
    {
        var teams = await db.Teams.AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var counts = await db.TeamMembers.AsNoTracking()
            .GroupBy(tm => tm.TeamId)
            .Select(g => new { TeamId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.TeamId, g => g.Count, cancellationToken);
        var roles = await (
            from assignment in db.TeamRoles.AsNoTracking()
            join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            orderby role.Name
            select new { assignment.TeamId, Role = new TeamRoleRef(role.Id, role.Name) })
            .ToListAsync(cancellationToken);
        var rolesByTeam = roles.GroupBy(r => r.TeamId).ToDictionary(g => g.Key, g => (IReadOnlyList<TeamRoleRef>)[.. g.Select(r => r.Role)]);
        return teams
            .Select(t => new TeamSummary(t.Id, t.Name, t.Description, counts.GetValueOrDefault(t.Id), Roles: rolesByTeam.GetValueOrDefault(t.Id) ?? [], BusinessUnitId: t.BusinessUnitId))
            .ToList();
    }

    public async Task<TeamDetail?> GetAsync(Guid teamId, CancellationToken cancellationToken)
    {
        var team = await db.Teams.AsNoTracking().SingleOrDefaultAsync(t => t.Id == teamId, cancellationToken);
        return team is null || (await UnmanageableTeamIdsAsync(cancellationToken)).Contains(team.Id) ? null : new TeamDetail(team.Id, team.Name, team.Description, await MembersAsync(team.Id, cancellationToken), await RolesAsync(team.Id, cancellationToken), team.BusinessUnitId);
    }

    public async Task<TeamDetail> CreateAsync(string name, string? description, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var team = new Team(name, description);
        await EnsureUniqueNameAsync(team.Name, exceptTeamId: null, cancellationToken);
        db.Teams.Add(team);
        Audit(tenant, team.Id, AuditAction.Created, before: null, after: Snapshot(team, []));
        await db.SaveChangesAsync(cancellationToken);
        return new TeamDetail(team.Id, team.Name, team.Description, [], []);
    }

    public async Task<TeamDetail?> UpdateAsync(Guid teamId, string? name, string? description, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var team = await db.Teams.SingleOrDefaultAsync(t => t.Id == teamId, cancellationToken);
        if (team is null || (await UnmanageableTeamIdsAsync(cancellationToken)).Contains(team.Id))
        {
            return null;
        }

        // Varsayılan ekibin adı departmandan gelir (ADR-0068); açıklaması değiştirilebilir.
        // Ad hiç gönderilmediyse Rename "Ekip adı zorunludur" doğrulama hatasını verir.
        if (team.IsDepartmentDefault && name is not null && !string.Equals(name.Trim(), team.Name, StringComparison.Ordinal))
        {
            throw DefaultTeamConflict("Departmanın varsayılan ekibi yeniden adlandırılamaz; ad departman adından gelir.");
        }

        var members = await MembersAsync(team.Id, cancellationToken);
        var before = Snapshot(team, members);
        team.Rename(name ?? string.Empty);
        team.Describe(description);
        await EnsureUniqueNameAsync(team.Name, team.Id, cancellationToken);
        var after = Snapshot(team, members);
        if (!JsonNode.DeepEquals(before, after))
        {
            Audit(tenant, team.Id, AuditAction.Updated, before, after);
        }

        await db.SaveChangesAsync(cancellationToken);
        return new TeamDetail(team.Id, team.Name, team.Description, members, await RolesAsync(team.Id, cancellationToken), team.BusinessUnitId);
    }

    public async Task<bool> DeleteAsync(Guid teamId, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var team = await db.Teams.SingleOrDefaultAsync(t => t.Id == teamId, cancellationToken);
        if (team is null || (await UnmanageableTeamIdsAsync(cancellationToken)).Contains(team.Id))
        {
            return false;
        }

        if (team.IsDepartmentDefault)
        {
            throw DefaultTeamConflict("Departmanın varsayılan ekibi silinemez; ekip departmanla birlikte silinir.");
        }

        var members = await MembersAsync(team.Id, cancellationToken);

        // Ekip silinince rolleri de kalkar: üyelerden rol izni almak, rolü kaldırmakla aynı yükseltme korumasına tabidir.
        await EnsureActorMayAssignTeamRolesAsync(tenant, [team.Id], cancellationToken);
        db.TeamRoles.RemoveRange(await db.TeamRoles.Where(tr => tr.TeamId == team.Id).ToListAsync(cancellationToken));
        db.TeamMembers.RemoveRange(await db.TeamMembers.Where(tm => tm.TeamId == team.Id).ToListAsync(cancellationToken));
        db.Teams.Remove(team);
        Audit(tenant, team.Id, AuditAction.Deleted, Snapshot(team, members), after: null);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<TeamDetail?> SetMembersAsync(Guid teamId, IReadOnlyCollection<Guid> membershipIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(membershipIds);
        var tenant = RequireTenant();
        var team = await db.Teams.AsNoTracking().SingleOrDefaultAsync(t => t.Id == teamId, cancellationToken);
        if (team is null || (await UnmanageableTeamIdsAsync(cancellationToken)).Contains(team.Id))
        {
            return null;
        }

        if (team.IsDepartmentDefault)
        {
            throw DefaultTeamConflict("Departmanın varsayılan ekibinin üyeleri elle değiştirilemez; üyelik kullanıcının departmanından gelir.");
        }

        var wanted = membershipIds.ToHashSet();
        await EnsureMembershipsAsync(tenant, wanted, cancellationToken);

        var before = await MembersAsync(team.Id, cancellationToken);
        var current = await db.TeamMembers.Where(tm => tm.TeamId == team.Id).ToListAsync(cancellationToken);

        if (wanted.Contains(tenant.MembershipId) && current.All(tm => tm.MembershipId != tenant.MembershipId))
        {
            await EnsureActorMayAddSelfAsync(tenant, cancellationToken);
        }

        // Rollü ekibe üye eklemek ya da çıkarmak rol vermek/almaktır; yükseltme korumasına tabidir.
        if (!current.Select(tm => tm.MembershipId).ToHashSet().SetEquals(wanted))
        {
            await EnsureActorMayAssignTeamRolesAsync(tenant, [team.Id], cancellationToken);
        }

        db.TeamMembers.RemoveRange(current.Where(tm => !wanted.Contains(tm.MembershipId)));
        foreach (var membershipId in wanted.Except(current.Select(tm => tm.MembershipId)))
        {
            db.TeamMembers.Add(new TeamMember(team.Id, membershipId));
        }

        var after = await MembersOfAsync(wanted, cancellationToken);
        if (!before.Select(m => m.MembershipId).ToHashSet().SetEquals(wanted))
        {
            Audit(tenant, team.Id, AuditAction.Updated, Snapshot(team, before), Snapshot(team, after));
        }

        await db.SaveChangesAsync(cancellationToken);
        return new TeamDetail(team.Id, team.Name, team.Description, after, await RolesAsync(team.Id, cancellationToken), team.BusinessUnitId);
    }

    public async Task<IReadOnlyList<TeamSummary>?> GetMembershipTeamsAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        if (!await db.Memberships.AnyAsync(m => m.Id == membershipId && m.TenantId == tenant.TenantId, cancellationToken))
        {
            return null;
        }

        var rows = await db.TeamMembers.AsNoTracking()
            .Where(tm => tm.MembershipId == membershipId)
            .Select(tm => new { tm.Id, tm.TeamId, tm.IsPrimary })
            .ToListAsync(cancellationToken);
        var defaultIds = await DefaultTeamIdsAsync(cancellationToken);

        // Seçilmiş birincil ekip yoksa en önce katıldığı ekip birincildir (TeamDirectory ile aynı kural); varsayılan ekip birincil olmaz.
        var manual = rows.Where(r => !defaultIds.Contains(r.TeamId)).ToList();
        var primaryId = (manual.FirstOrDefault(r => r.IsPrimary) ?? manual.OrderBy(r => r.Id).FirstOrDefault())?.TeamId;
        return (await ListAllAsync(cancellationToken)).Where(t => rows.Any(r => r.TeamId == t.Id)).Select(t => t with { IsPrimary = t.Id == primaryId }).ToList();
    }

    public async Task<bool> SetMembershipTeamsAsync(Guid membershipId, IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(teamIds);
        var tenant = RequireTenant();
        if (!await db.Memberships.AnyAsync(m => m.Id == membershipId && m.TenantId == tenant.TenantId, cancellationToken))
        {
            return false;
        }

        var wanted = teamIds.ToHashSet();
        var teams = await db.Teams.AsNoTracking().Where(t => wanted.Contains(t.Id)).ToListAsync(cancellationToken);
        var missing = wanted.Except(teams.Select(t => t.Id)).ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException("Bu firmada bulunmayan ekip seçildi.", nameof(teamIds));
        }

        // Yönetilemeyen ekibe yeni üye eklenemez; ekibin varlığı belli edilmesin diye olmayan ekiple aynı hata verilir.
        // Zaten üye olunan ekip istekte kalabilir.
        var memberOf = await db.TeamMembers.AsNoTracking().Where(tm => tm.MembershipId == membershipId).Select(tm => tm.TeamId).ToListAsync(cancellationToken);
        var unmanageable = await UnmanageableTeamIdsAsync(cancellationToken);
        if (wanted.Except(memberOf).Any(unmanageable.Contains))
        {
            throw new ArgumentException("Bu firmada bulunmayan ekip seçildi.", nameof(teamIds));
        }

        // Departman varsayılan ekipleri kullanıcının departmanından gelir (ADR-0068): istekte olsalar da eklenmez, olmasalar da silinmez.
        wanted.ExceptWith(teams.Where(t => t.IsDepartmentDefault).Select(t => t.Id));
        var defaultIds = await DefaultTeamIdsAsync(cancellationToken);
        var current = await db.TeamMembers.Where(tm => tm.MembershipId == membershipId && !defaultIds.Contains(tm.TeamId)).ToListAsync(cancellationToken);
        var changedTeams = current.Select(tm => tm.TeamId).Where(id => !wanted.Contains(id))
            .Concat(wanted.Except(current.Select(tm => tm.TeamId)))
            .ToHashSet();
        if (changedTeams.Count == 0)
        {
            return true;
        }

        if (membershipId == tenant.MembershipId && wanted.Except(current.Select(tm => tm.TeamId)).Any())
        {
            await EnsureActorMayAddSelfAsync(tenant, cancellationToken);
        }

        await EnsureActorMayAssignTeamRolesAsync(tenant, changedTeams, cancellationToken);

        // Her ekibin üye listesi değişti; denetim kaydı ekip başına yazılır.
        var allTeams = await db.Teams.AsNoTracking().Where(t => changedTeams.Contains(t.Id)).ToListAsync(cancellationToken);
        var befores = new Dictionary<Guid, IReadOnlyList<TeamMemberSummary>>();
        foreach (var team in allTeams)
        {
            befores[team.Id] = await MembersAsync(team.Id, cancellationToken);
        }

        db.TeamMembers.RemoveRange(current.Where(tm => !wanted.Contains(tm.TeamId)));
        foreach (var teamId in wanted.Except(current.Select(tm => tm.TeamId)))
        {
            db.TeamMembers.Add(new TeamMember(teamId, membershipId));
        }

        foreach (var team in allTeams)
        {
            var ids = befores[team.Id].Select(m => m.MembershipId).ToHashSet();
            if (wanted.Contains(team.Id))
            {
                ids.Add(membershipId);
            }
            else
            {
                ids.Remove(membershipId);
            }

            Audit(tenant, team.Id, AuditAction.Updated, Snapshot(team, befores[team.Id]), Snapshot(team, await MembersOfAsync(ids, cancellationToken)));
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> SetPrimaryTeamAsync(Guid membershipId, Guid? teamId, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        if (!await db.Memberships.AnyAsync(m => m.Id == membershipId && m.TenantId == tenant.TenantId, cancellationToken))
        {
            return false;
        }

        var defaultIds = await DefaultTeamIdsAsync(cancellationToken);
        if (teamId is { } defaultChoice && defaultIds.Contains(defaultChoice))
        {
            throw new ArgumentException("Departmanın varsayılan ekibi birincil ekip olarak seçilemez.", nameof(teamId));
        }

        var rows = await db.TeamMembers.Where(tm => tm.MembershipId == membershipId && !defaultIds.Contains(tm.TeamId)).ToListAsync(cancellationToken);
        if (teamId is { } wanted && rows.All(r => r.TeamId != wanted))
        {
            throw new ArgumentException("Birincil ekip, kişinin üyesi olduğu ekiplerden biri olmalı.", nameof(teamId));
        }

        var previous = rows.FirstOrDefault(r => r.IsPrimary)?.TeamId;
        if (previous == teamId)
        {
            return true;
        }

        // Tekil dizin üyelik başına tek işaretli satıra izin verir: önce eski işaret kaldırılıp kaydedilir.
        foreach (var row in rows.Where(r => r.IsPrimary))
        {
            row.SetPrimary(false);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (teamId is { } chosen)
        {
            rows.Single(r => r.TeamId == chosen).SetPrimary(true);
        }

        var name = await (from membership in db.Memberships.AsNoTracking()
                          join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                          where membership.Id == membershipId
                          select user.DisplayName).SingleAsync(cancellationToken);
        foreach (var (id, before, after) in new[] { (previous, name, (string?)null), (teamId, (string?)null, name) })
        {
            if (id is { } changedTeam)
            {
                Audit(tenant, changedTeam, AuditAction.Updated, new JsonObject { ["primaryFor"] = before }, new JsonObject { ["primaryFor"] = after });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<IReadOnlySet<Guid>> DefaultTeamIdsAsync(CancellationToken cancellationToken) =>
        (await db.Teams.AsNoTracking().Where(t => t.BusinessUnitId != null).Select(t => t.Id).ToListAsync(cancellationToken)).ToHashSet();

    /// <summary>
    /// İşlemi yapanın yönetemediği ekipler; departmanla kısıtlı değilse boştur. Departman ekibinde departman görünür değilse,
    /// elle kurulan ekipte en az bir üyenin departmanı görünür değilse (departmansız üye dahil) ekip yönetilemez.
    /// Üyesiz elle ekip yönetilebilir.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> UnmanageableTeamIdsAsync(CancellationToken cancellationToken)
    {
        if (await permissions.GetVisibleUnitIdsAsync(RequireTenant().MembershipId, cancellationToken) is not { } visible)
        {
            return new HashSet<Guid>();
        }

        var departmentTeams = await db.Teams.AsNoTracking()
            .Where(t => t.BusinessUnitId != null)
            .Select(t => new { t.Id, t.BusinessUnitId })
            .ToListAsync(cancellationToken);
        var members = await (
            from member in db.TeamMembers.AsNoTracking()
            join team in db.Teams.AsNoTracking() on member.TeamId equals team.Id
            join unitMember in db.BusinessUnitMembers.AsNoTracking() on member.MembershipId equals unitMember.MembershipId into units
            from unit in units.DefaultIfEmpty()
            where team.BusinessUnitId == null
            select new { member.TeamId, UnitId = (Guid?)unit.BusinessUnitId })
            .ToListAsync(cancellationToken);

        return departmentTeams.Where(t => !visible.Contains(t.BusinessUnitId!.Value)).Select(t => t.Id)
            .Concat(members.Where(m => m.UnitId is not { } unitId || !visible.Contains(unitId)).Select(m => m.TeamId))
            .ToHashSet();
    }

    // Departmanla kısıtlı işlemi yapan kendini ekibe ekleyerek "ekibinin kayıtları" görünürlüğünü genişletemez; çıkmak serbesttir.
    private async Task EnsureActorMayAddSelfAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        if (await permissions.GetVisibleUnitIdsAsync(tenant.MembershipId, cancellationToken) is not null)
        {
            throw new Core.Platform.UserAdministrationException(
                Core.Platform.UserAdministrationError.PermissionDenied, "Kendinizi ekibe ekleyemezsiniz; bu işlemi bir yöneticiden isteyin.");
        }
    }

    // Varsayılan ekip kuralı çatışması: API 409 döner.
    private static Core.Platform.UserAdministrationException DefaultTeamConflict(string message) =>
        new(Core.Platform.UserAdministrationError.Conflict, message);

    private async Task<IReadOnlyList<TeamRoleRef>> RolesAsync(Guid teamId, CancellationToken cancellationToken) =>
        await (
            from assignment in db.TeamRoles.AsNoTracking()
            join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            where assignment.TeamId == teamId
            orderby role.Name
            select new TeamRoleRef(role.Id, role.Name))
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Yetki yükseltmeye karşı: ekiplerin rolleri üyelerine izin verir; yönetici olmayan işlemi yapan, ekibin rollerinden birinin
    /// izin, kapsam ya da istisnasını taşımıyorsa o ekibin üyeliğini değiştiremez (<see cref="Core.Platform.UserAdministrationException"/>).
    /// </summary>
    private async Task EnsureActorMayAssignTeamRolesAsync(TenantContext tenant, IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken)
    {
        var roleIds = await db.TeamRoles.AsNoTracking()
            .Where(tr => teamIds.Contains(tr.TeamId))
            .Select(tr => tr.RoleId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (roleIds.Count > 0)
        {
            await roleService.EnsureActorMayAssignRolesAsync(tenant.MembershipId, roleIds, cancellationToken);
        }
    }

    private async Task<IReadOnlyList<TeamMemberSummary>> MembersAsync(Guid teamId, CancellationToken cancellationToken) =>
        await MembersOfAsync(
            (await db.TeamMembers.AsNoTracking().Where(tm => tm.TeamId == teamId).Select(tm => tm.MembershipId).ToListAsync(cancellationToken)).ToHashSet(),
            cancellationToken);

    private async Task<IReadOnlyList<TeamMemberSummary>> MembersOfAsync(IReadOnlySet<Guid> membershipIds, CancellationToken cancellationToken)
    {
        var tenantId = RequireTenant().TenantId;
        return await (
            from membership in db.Memberships.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.TenantId == tenantId && membershipIds.Contains(membership.Id)
            orderby user.DisplayName
            select new TeamMemberSummary(membership.Id, user.Id, user.DisplayName, user.Email!))
            .ToListAsync(cancellationToken);
    }

    // Üyelikler platform tablosundadır (RLS dışı); tenant'a ait oldukları burada açıkça denetlenir.
    private async Task EnsureMembershipsAsync(TenantContext tenant, IReadOnlySet<Guid> membershipIds, CancellationToken cancellationToken)
    {
        var found = await db.Memberships
            .Where(m => m.TenantId == tenant.TenantId && membershipIds.Contains(m.Id))
            .CountAsync(cancellationToken);
        if (found != membershipIds.Count)
        {
            throw new ArgumentException("Bu firmada bulunmayan kullanıcı seçildi.", "membershipIds");
        }
    }

    private async Task EnsureUniqueNameAsync(string name, Guid? exceptTeamId, CancellationToken cancellationToken)
    {
        if (await db.Teams.AnyAsync(t => t.Name == name && t.Id != exceptTeamId, cancellationToken))
        {
            throw new ArgumentException($"Bu adda bir ekip zaten var: '{name}'.", nameof(name));
        }
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan ekipler yönetilemez.");

    private void Audit(TenantContext tenant, Guid teamId, AuditAction action, JsonObject? before, JsonObject? after) =>
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            CoreModule.AuditedEntityKeys.Team,
            teamId,
            action,
            RecordDiff.Compute(before, after),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString()));

    private static JsonObject Snapshot(Team team, IEnumerable<TeamMemberSummary> members) => new()
    {
        ["name"] = team.Name,
        ["description"] = team.Description,
        ["members"] = new JsonArray([.. members.Select(m => m.DisplayName).Order(StringComparer.Ordinal).Select(n => JsonValue.Create(n))]),
    };
}

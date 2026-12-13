using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Organization;

/// <summary>
/// Departman ağacı (ADR-0026). Üyelikler platform tablosundadır (RLS dışı); tenant'a ait oldukları burada açıkça denetlenir.
/// Departman değişiklikleri <c>core.business-unit</c>, kullanıcının departmanı <c>core.membership</c> kaydı olarak denetime yazılır.
/// </summary>
internal sealed class BusinessUnitService(
    ModulixDbContext db, ITenantContextAccessor tenantAccessor, MembershipPermissions permissions, IAuditWriter audit,
    IEnumerable<IBusinessUnitUsage> usages, IDefaultTeamSync defaultTeams, IRoleService roleService) : IBusinessUnitService
{
    private const string PathSeparator = " › ";
    private const int ReasonMaxLength = 500;

    /// <summary>
    /// Yönetici olmayan işlemi yapan yalnızca kendi kapsamındaki departmanları görür ve yönetir (ADR-0026): başka bayilerin
    /// departmanı "bulunamadı" sayılır, adı ve üyeleri belli edilmez. Tüm kayıtlar kapsamında kısıt yoktur.
    /// </summary>
    private async Task<IReadOnlySet<Guid>?> VisibleAsync(CancellationToken cancellationToken) =>
        await permissions.GetVisibleUnitIdsAsync(RequireTenant().MembershipId, cancellationToken);

    public async Task<IReadOnlyList<BusinessUnitSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var visible = await VisibleAsync(cancellationToken);
        var units = await db.BusinessUnits.AsNoTracking().ToListAsync(cancellationToken);
        var counts = await MemberCountsAsync(cancellationToken);
        var names = units.ToDictionary(u => u.Id, u => u.Name);
        var managers = await ManagerNamesAsync(units, cancellationToken);
        return units
            .Where(u => visible is null || visible.Contains(u.Id))
            .OrderBy(u => u.Depth)
            .ThenBy(u => u.Name, StringComparer.CurrentCulture)
            .Select(u => ToSummary(u, names, counts, managers))
            .ToList();
    }

    public async Task<BusinessUnitDetail?> GetAsync(Guid businessUnitId, CancellationToken cancellationToken)
    {
        var unit = await db.BusinessUnits.AsNoTracking().SingleOrDefaultAsync(u => u.Id == businessUnitId, cancellationToken);
        return unit is null || !await IsVisibleAsync(unit.Id, cancellationToken) ? null : await DetailAsync(unit, cancellationToken);
    }

    private async Task<bool> IsVisibleAsync(Guid businessUnitId, CancellationToken cancellationToken) =>
        await VisibleAsync(cancellationToken) is not { } visible || visible.Contains(businessUnitId);

    public async Task<BusinessUnitDetail?> CreateAsync(
        Guid parentId, string name, string? code, string kind, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var parent = await db.BusinessUnits.AsNoTracking().SingleOrDefaultAsync(u => u.Id == parentId, cancellationToken);
        if (parent is null || !await IsVisibleAsync(parent.Id, cancellationToken))
        {
            return null;
        }

        BusinessUnit unit;
        try
        {
            unit = BusinessUnit.CreateChild(parent, name, code, kind);
        }
        catch (ArgumentException ex) when (ex.ParamName == "parent")
        {
            throw new BusinessUnitConflictException(ex.Message.Replace($" (Parameter '{ex.ParamName}')", string.Empty));
        }

        await EnsureUniqueNameAsync(unit.ParentId, unit.Name, exceptId: null, cancellationToken);
        db.BusinessUnits.Add(unit);
        await defaultTeams.EnsureTeamAsync(unit, cancellationToken);
        Audit(tenant, unit.Id, AuditAction.Created, before: null, after: Snapshot(unit, parent.Name));
        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(unit, cancellationToken);
    }

    public async Task<BusinessUnitDetail?> UpdateAsync(
        Guid businessUnitId, string name, string? code, string kind, CancellationToken cancellationToken, BusinessUnitContact? contact = null)
    {
        var tenant = RequireTenant();
        var unit = await db.BusinessUnits.SingleOrDefaultAsync(u => u.Id == businessUnitId, cancellationToken);
        if (unit is null || !await IsVisibleAsync(unit.Id, cancellationToken))
        {
            return null;
        }

        var parentName = await ParentNameAsync(unit, cancellationToken);
        var before = Snapshot(unit, parentName);
        unit.Rename(name);
        unit.SetCode(code);
        unit.SetKind(kind);
        if (contact is not null)
        {
            unit.SetContact(contact.Division, contact.Phone, contact.Email, contact.Website, contact.Address);
            if (contact.ManagerMembershipId != unit.ManagerMembershipId)
            {
                // Yönetici değişmediyse yeniden doğrulanmaz: sonradan devre dışı kalan yönetici alanda kalır.
                if (contact.ManagerMembershipId is { } managerId)
                {
                    await EnsureManagerAsync(tenant, managerId, cancellationToken);
                }

                unit.SetManager(contact.ManagerMembershipId);
            }
        }

        await EnsureUniqueNameAsync(unit.ParentId, unit.Name, unit.Id, cancellationToken);
        await defaultTeams.RenameAsync(unit, cancellationToken);
        var after = Snapshot(unit, parentName);
        if (!JsonNode.DeepEquals(before, after))
        {
            Audit(tenant, unit.Id, AuditAction.Updated, before, after);
        }

        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(unit, cancellationToken);
    }

    public async Task<BusinessUnitParentChangePreview?> PreviewParentChangeAsync(
        Guid businessUnitId, Guid newParentId, CancellationToken cancellationToken)
    {
        RequireTenant();
        var units = await db.BusinessUnits.AsNoTracking().ToListAsync(cancellationToken);
        if (await PlanMoveAsync(units, businessUnitId, newParentId, cancellationToken) is not { } plan)
        {
            return null;
        }

        var names = units.ToDictionary(u => u.Id, u => u.Name);
        var currentPath = PathNames(plan.Unit, names);
        var newPath = $"{PathNames(plan.Target, names)}{PathSeparator}{plan.Unit.Name}";
        if (!plan.IsChange)
        {
            return new BusinessUnitParentChangePreview(
                plan.Unit.Id, plan.Unit.Name, plan.Unit.ParentId, currentPath, plan.Target.Id, currentPath,
                IsChange: false, MovedUnitCount: 0, AffectedUserCount: 0, [], [], []);
        }

        var subtreeIds = plan.Subtree.Select(u => u.Id).ToList();
        var affectedUsers = await db.BusinessUnitMembers.AsNoTracking()
            .Where(m => subtreeIds.Contains(m.BusinessUnitId))
            .Select(m => m.MembershipId)
            .Distinct()
            .CountAsync(cancellationToken);

        // Devralınan roller: üst zincirdeki "alt departmanlara da uygula" rolleri; taşınan departmanın kendi rolleri değişmez.
        var oldRoles = await InheritedRolesAsync(PathIds(plan.Unit.Path).Where(id => id != plan.Unit.Id).ToList(), cancellationToken);
        var newRoles = await InheritedRolesAsync(PathIds(plan.Target.Path), cancellationToken);
        var gained = newRoles.Where(r => !oldRoles.ContainsKey(r.Key)).Select(r => r.Value).OrderBy(n => n, StringComparer.CurrentCulture).ToList();
        var lost = oldRoles.Where(r => !newRoles.ContainsKey(r.Key)).Select(r => r.Value).OrderBy(n => n, StringComparer.CurrentCulture).ToList();

        var warnings = new List<string>();
        if (affectedUsers > 0)
        {
            warnings.Add($"{affectedUsers} kullanıcının \"departman ve altı\" kapsamındaki kayıt görünürlüğü yeni konuma göre değişir.");
        }

        if (affectedUsers > 0 && lost.Count > 0)
        {
            warnings.Add("Üst departmandan devralınan bazı roller bu kullanıcılar için kalkar.");
        }

        if (affectedUsers > 0 && gained.Count > 0)
        {
            warnings.Add("Yeni üst departmandan devralınan roller bu kullanıcılara eklenir.");
        }

        return new BusinessUnitParentChangePreview(
            plan.Unit.Id, plan.Unit.Name, plan.Unit.ParentId, currentPath, plan.Target.Id, newPath,
            IsChange: true, plan.Subtree.Count, affectedUsers, gained, lost, warnings);
    }

    public async Task<BusinessUnitDetail?> ChangeParentAsync(
        Guid businessUnitId, Guid newParentId, string? reason, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var units = await db.BusinessUnits.ToListAsync(cancellationToken);
        var visible = await VisibleAsync(cancellationToken);
        if (!IsMoveVisible(units, businessUnitId, newParentId, visible))
        {
            return null;
        }

        var trimmedReason = reason?.Trim();
        if (string.IsNullOrEmpty(trimmedReason))
        {
            throw new ArgumentException("Üst departmanı değiştirmek için gerekçe yazın.", "reason");
        }

        if (trimmedReason.Length > ReasonMaxLength)
        {
            throw new ArgumentException($"Gerekçe en fazla {ReasonMaxLength} karakter olabilir.", "reason");
        }

        var plan = (await PlanMoveAsync(units, businessUnitId, newParentId, cancellationToken))!;
        if (!plan.IsChange)
        {
            return await DetailAsync(plan.Unit, cancellationToken);
        }

        // Taşıma, üst departmanlardan devralınan rolleri değiştirir: taşınan dalın üyeleri yeni üstlerin rollerini alır,
        // eskilerininkini kaybeder. Değişen roller için rol atamadaki yükseltme koruması geçerlidir (ADR-0026).
        var rolesBefore = await InheritedRolesAsync(PathIds(plan.Unit.Path).Where(id => id != plan.Unit.Id).ToList(), cancellationToken);
        var rolesAfter = await InheritedRolesAsync(PathIds(plan.Target.Path), cancellationToken);
        HashSet<Guid> changedRoles = [.. rolesBefore.Keys];
        changedRoles.SymmetricExceptWith(rolesAfter.Keys);
        if (changedRoles.Count > 0)
        {
            await roleService.EnsureActorMayAssignRolesAsync(tenant.MembershipId, [.. changedRoles], cancellationToken);
        }

        var names = units.ToDictionary(u => u.Id, u => u.Name);
        var oldParentName = plan.Unit.ParentId is { } oldParentId ? names.GetValueOrDefault(oldParentId) : null;
        var before = new JsonObject { ["parent"] = oldParentName, ["path"] = PathNames(plan.Unit, names) };

        var oldPrefix = plan.Unit.Path;
        var oldDepth = plan.Unit.Depth;
        try
        {
            plan.Unit.MoveTo(plan.Target, plan.Height);
        }
        catch (ArgumentException ex) when (ex.ParamName == "newParent")
        {
            throw new BusinessUnitConflictException(ex.Message.Replace($" (Parameter '{ex.ParamName}')", string.Empty));
        }

        var depthDelta = plan.Unit.Depth - oldDepth;
        foreach (BusinessUnit descendant in plan.Subtree.Where(u => u.Id != plan.Unit.Id))
        {
            descendant.Rebase(oldPrefix, plan.Unit.Path, depthDelta);
        }

        // Yol ve gerekçe yalnızca sonraki hâlde yazılır; değişiklik farkında görünürler (SetMembershipBusinessUnit örüntüsü).
        var after = new JsonObject
        {
            ["parent"] = plan.Target.Name,
            ["path"] = PathNames(plan.Unit, names),
            ["parentChangeReason"] = trimmedReason,
            ["movedUnitCount"] = plan.Subtree.Count,
        };
        Audit(tenant, plan.Unit.Id, AuditAction.Updated, before, after);

        // Taşınan departman ve altındaki bütün departmanlar tek kaydetmede güncellenir (yetki önbelleği bu kayıttan geçersiz olur).
        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(plan.Unit, cancellationToken);
    }

    /// <summary>İşlemcinin kapsamı: kaynak ve hedef departman görünür olmalı; yoksa ya da görünmüyorsa "bulunamadı".</summary>
    private static bool IsMoveVisible(IReadOnlyList<BusinessUnit> units, Guid unitId, Guid targetId, IReadOnlySet<Guid>? visible) =>
        units.Any(u => u.Id == unitId)
        && units.Any(u => u.Id == targetId)
        && (visible is null || (visible.Contains(unitId) && visible.Contains(targetId)));

    /// <summary>
    /// Taşıma kurallarını sırayla uygular (ihlalde <see cref="BusinessUnitConflictException"/>) ve etkilenen düğümleri döner.
    /// Kapsam dışı ya da bulunamayan departman için null. Hedef mevcut üst departmansa <c>IsChange</c> false'tur.
    /// </summary>
    private async Task<MovePlan?> PlanMoveAsync(
        IReadOnlyList<BusinessUnit> units, Guid unitId, Guid targetId, CancellationToken cancellationToken)
    {
        var visible = await VisibleAsync(cancellationToken);
        if (!IsMoveVisible(units, unitId, targetId, visible))
        {
            return null;
        }

        var unit = units.Single(u => u.Id == unitId);
        var target = units.Single(u => u.Id == targetId);
        if (unit.IsRoot)
        {
            throw new BusinessUnitConflictException("Kök departman taşınamaz.");
        }

        if (target.Id == unit.Id || target.Path.StartsWith(unit.Path, StringComparison.Ordinal))
        {
            throw new BusinessUnitConflictException("Departman kendisinin ya da alt departmanının altına taşınamaz.");
        }

        if (!target.IsActive)
        {
            throw new BusinessUnitConflictException("Kapalı bir departmanın altına departman taşınamaz.");
        }

        var subtree = units.Where(u => u.Path.StartsWith(unit.Path, StringComparison.Ordinal)).ToList();
        if (target.Id == unit.ParentId)
        {
            return new MovePlan(unit, target, subtree, 0, IsChange: false);
        }

        var height = subtree.Max(u => u.Depth) - unit.Depth;
        if (target.Depth + 1 + height > BusinessUnit.MaxDepth)
        {
            throw new BusinessUnitConflictException($"Departman ağacı en fazla {BusinessUnit.MaxDepth + 1} seviye olabilir.");
        }

        await EnsureUniqueNameAsync(target.Id, unit.Name, unit.Id, cancellationToken);
        return new MovePlan(unit, target, subtree, height, IsChange: true);
    }

    private sealed record MovePlan(BusinessUnit Unit, BusinessUnit Target, List<BusinessUnit> Subtree, int Height, bool IsChange);

    private static List<Guid> PathIds(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => Guid.TryParseExact(segment, "N", out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToList();

    /// <summary>Verilen departmanlardan alt departmanlara aktarılan (sistem dışı) roller: rol kimliği → ad.</summary>
    private async Task<Dictionary<Guid, string>> InheritedRolesAsync(List<Guid> unitIds, CancellationToken cancellationToken) =>
        await (
            from assignment in db.BusinessUnitRoles.AsNoTracking()
            join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            where assignment.InheritToChildren && unitIds.Contains(assignment.BusinessUnitId) && !role.IsSystem
            select new { role.Id, role.Name })
            .Distinct()
            .ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);

    // Yönetici aynı tenant'ın etkin üyeliği olmalı; destek erişimi, devre dışı ve davet bekleyen üyelik yönetici olamaz.
    // Üyelikler platform tablosundadır (RLS dışı); TenantId bu yüzden açıkça denetlenir.
    private async Task EnsureManagerAsync(TenantContext tenant, Guid membershipId, CancellationToken cancellationToken)
    {
        if (!await db.Memberships.AnyAsync(
                m => m.Id == membershipId && m.TenantId == tenant.TenantId && m.Status == MembershipStatus.Active, cancellationToken))
        {
            throw new ArgumentException("Yönetici bu firmanın etkin bir kullanıcısı olmalıdır.", "managerMembershipId");
        }
    }

    private async Task<Dictionary<Guid, string>> ManagerNamesAsync(IEnumerable<BusinessUnit> units, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var ids = units.Where(u => u.ManagerMembershipId is not null).Select(u => u.ManagerMembershipId!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return await (
            from membership in db.Memberships.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where ids.Contains(membership.Id) && membership.TenantId == tenant.TenantId
            select new { membership.Id, user.DisplayName })
            .ToDictionaryAsync(r => r.Id, r => r.DisplayName, cancellationToken);
    }

    public async Task<BusinessUnitDetail?> SetActiveAsync(Guid businessUnitId, bool isActive, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var unit = await db.BusinessUnits.SingleOrDefaultAsync(u => u.Id == businessUnitId, cancellationToken);
        if (unit is null || !await IsVisibleAsync(unit.Id, cancellationToken))
        {
            return null;
        }

        if (unit.IsActive == isActive)
        {
            return await DetailAsync(unit, cancellationToken);
        }

        var parentName = await ParentNameAsync(unit, cancellationToken);
        var before = Snapshot(unit, parentName);
        if (isActive)
        {
            if (unit.ParentId is { } parentId
                && !await db.BusinessUnits.AnyAsync(u => u.Id == parentId && u.IsActive, cancellationToken))
            {
                throw new BusinessUnitConflictException("Üst departman kapalıyken departman yeniden açılamaz.");
            }

            unit.Reopen();
        }
        else
        {
            if (unit.IsRoot)
            {
                throw new BusinessUnitConflictException("Kök departman kapatılamaz.");
            }

            if (await db.BusinessUnits.AnyAsync(u => u.ParentId == unit.Id && u.IsActive, cancellationToken))
            {
                throw new BusinessUnitConflictException("Etkin alt departmanı olan departman kapatılamaz; önce alt departmanları kapatın.");
            }

            if (await db.BusinessUnitMembers.AnyAsync(m => m.BusinessUnitId == unit.Id, cancellationToken))
            {
                throw new BusinessUnitConflictException(
                    "Kullanıcısı olan departman kapatılamaz; önce kullanıcıları (devre dışı olanlar dahil) başka bir departmana taşıyın.");
            }

            unit.Close();
        }

        Audit(tenant, unit.Id, AuditAction.Updated, before, Snapshot(unit, parentName));
        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(unit, cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid businessUnitId, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var unit = await db.BusinessUnits.SingleOrDefaultAsync(u => u.Id == businessUnitId, cancellationToken);
        if (unit is null || !await IsVisibleAsync(unit.Id, cancellationToken))
        {
            return false;
        }

        if (unit.IsRoot)
        {
            throw new BusinessUnitConflictException("Kök departman silinemez.");
        }

        if (unit.IsActive)
        {
            throw new BusinessUnitConflictException("Açık departman silinemez; önce departmanı kapatın.");
        }

        if (await db.BusinessUnits.AnyAsync(u => u.ParentId == unit.Id, cancellationToken))
        {
            throw new BusinessUnitConflictException("Alt departmanı olan departman silinemez; önce alt departmanları (kapalı olanlar dahil) silin ya da taşıyın.");
        }

        if (await db.BusinessUnitMembers.AnyAsync(m => m.BusinessUnitId == unit.Id, cancellationToken))
        {
            throw new BusinessUnitConflictException(
                "Kullanıcısı olan departman silinemez; önce kullanıcıları (devre dışı olanlar dahil) başka bir departmana taşıyın.");
        }

        if (await db.BusinessUnitRoles.AnyAsync(r => r.BusinessUnitId == unit.Id, cancellationToken))
        {
            throw new BusinessUnitConflictException("Rol ataması olan departman silinemez; önce departmanın rollerini kaldırın.");
        }

        // Varsayılan ekibe rol atanmışsa departman silinemez (rol atamalı departman kuralının eşi).
        if (await defaultTeams.FindTeamIdAsync(unit.Id, cancellationToken) is { } defaultTeamId
            && await db.TeamRoles.AnyAsync(r => r.TeamId == defaultTeamId, cancellationToken))
        {
            throw new BusinessUnitConflictException("Varsayılan ekibine rol atanmış departman silinemez; önce ekibin rollerini kaldırın.");
        }

        foreach (var usage in usages)
        {
            if (await usage.IsInUseAsync(unit.Id, cancellationToken))
            {
                throw new BusinessUnitConflictException("Departman bir modülde kullanılıyor (ör. çalışan, duyuru ya da anket hedefi); önce bu kayıtlardaki departmanı değiştirin.");
            }
        }

        var before = Snapshot(unit, await ParentNameAsync(unit, cancellationToken));
        await defaultTeams.RemoveTeamAsync(unit.Id, cancellationToken);
        db.BusinessUnits.Remove(unit);
        Audit(tenant, unit.Id, AuditAction.Deleted, before, after: null);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<MembershipBusinessUnit?> GetMembershipBusinessUnitAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        if (!await MembershipExistsAsync(tenant, membershipId, cancellationToken))
        {
            return null;
        }

        var unitId = await db.BusinessUnitMembers.AsNoTracking()
            .Where(m => m.MembershipId == membershipId)
            .Select(m => (Guid?)m.BusinessUnitId)
            .SingleOrDefaultAsync(cancellationToken);
        if (unitId is null)
        {
            return null;
        }

        // Kullanıcı başka bir bayinin departmanındaysa adı belli edilmez (kullanıcı kartında departman boş görünür).
        if (!await IsVisibleAsync(unitId.Value, cancellationToken))
        {
            return null;
        }

        var units = await db.BusinessUnits.AsNoTracking().ToListAsync(cancellationToken);
        var names = units.ToDictionary(u => u.Id, u => u.Name);
        return units.Where(u => u.Id == unitId).Select(u => new MembershipBusinessUnit(u.Id, u.Name, PathNames(u, names), u.Kind, u.IsActive)).SingleOrDefault();
    }

    public async Task<BusinessUnitSummary?> FindAsync(Guid businessUnitId, CancellationToken cancellationToken)
    {
        var units = await db.BusinessUnits.AsNoTracking().ToListAsync(cancellationToken);
        var names = units.ToDictionary(u => u.Id, u => u.Name);
        var managers = await ManagerNamesAsync(units.Where(u => u.Id == businessUnitId), cancellationToken);
        return units.Where(u => u.Id == businessUnitId).Select(u => ToSummary(u, names, new Dictionary<Guid, int>(), managers)).SingleOrDefault();
    }

    public async Task<bool> SetMembershipBusinessUnitAsync(
        Guid membershipId, Guid businessUnitId, CancellationToken cancellationToken, string? reason = null, string? recordsNote = null)
    {
        var tenant = RequireTenant();
        if (!await MembershipExistsAsync(tenant, membershipId, cancellationToken))
        {
            return false;
        }

        var units = await db.BusinessUnits.AsNoTracking().ToListAsync(cancellationToken);
        var names = units.ToDictionary(u => u.Id, u => u.Name);
        var target = units.SingleOrDefault(u => u.Id == businessUnitId)
            ?? throw new ArgumentException("Bu firmada bulunmayan departman seçildi.", nameof(businessUnitId));
        if (!target.IsActive)
        {
            throw new ArgumentException("Kapalı bir departmana kullanıcı atanamaz.", nameof(businessUnitId));
        }

        var current = await db.BusinessUnitMembers.SingleOrDefaultAsync(m => m.MembershipId == membershipId, cancellationToken);
        if (current?.BusinessUnitId == target.Id)
        {
            return true;
        }

        var previous = current is null ? null : units.SingleOrDefault(u => u.Id == current.BusinessUnitId);
        if (current is null)
        {
            db.BusinessUnitMembers.Add(new BusinessUnitMember(target.Id, membershipId));
        }
        else
        {
            current.MoveTo(target.Id);
        }

        await defaultTeams.SyncMemberAsync(membershipId, previous?.Id, target.Id, cancellationToken);

        // Gerekçe ve kayıtların akıbeti yalnızca sonraki hâlde yazılır; değişiklik farkında görünürler.
        var after = new JsonObject { ["businessUnit"] = PathNames(target, names) };
        if (!string.IsNullOrWhiteSpace(reason))
        {
            after["businessUnitChangeReason"] = reason.Trim();
        }

        if (!string.IsNullOrWhiteSpace(recordsNote))
        {
            after["businessUnitRecords"] = recordsNote.Trim();
        }

        Audit(
            tenant,
            membershipId,
            AuditAction.Updated,
            new JsonObject { ["businessUnit"] = previous is null ? null : PathNames(previous, names) },
            after,
            CoreModule.AuditedEntityKeys.Membership);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<BusinessUnitDetail> DetailAsync(BusinessUnit unit, CancellationToken cancellationToken)
    {
        var units = await db.BusinessUnits.AsNoTracking().ToListAsync(cancellationToken);
        var names = units.ToDictionary(u => u.Id, u => u.Name);
        var counts = await MemberCountsAsync(cancellationToken);
        var members = await (
            from member in db.BusinessUnitMembers.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on member.MembershipId equals membership.Id
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where member.BusinessUnitId == unit.Id && membership.TenantId == member.TenantId
            orderby user.DisplayName
            select new BusinessUnitMemberSummary(membership.Id, user.Id, user.DisplayName, user.Email!))
            .ToListAsync(cancellationToken);
        var managers = await ManagerNamesAsync([unit], cancellationToken);
        return new BusinessUnitDetail(ToSummary(unit, names, counts, managers), members, await defaultTeams.FindTeamIdAsync(unit.Id, cancellationToken));
    }

    private async Task<Dictionary<Guid, int>> MemberCountsAsync(CancellationToken cancellationToken) =>
        await db.BusinessUnitMembers.AsNoTracking()
            .GroupBy(m => m.BusinessUnitId)
            .Select(g => new { UnitId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.UnitId, g => g.Count, cancellationToken);

    private async Task<string?> ParentNameAsync(BusinessUnit unit, CancellationToken cancellationToken) =>
        unit.ParentId is { } parentId
            ? await db.BusinessUnits.AsNoTracking().Where(u => u.Id == parentId).Select(u => u.Name).SingleOrDefaultAsync(cancellationToken)
            : null;

    private async Task EnsureUniqueNameAsync(Guid? parentId, string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        if (await db.BusinessUnits.AnyAsync(u => u.ParentId == parentId && u.Name == name && u.Id != exceptId, cancellationToken))
        {
            throw new BusinessUnitConflictException($"Bu üst departmanda aynı adda bir departman zaten var: '{name}'.");
        }
    }

    // Üyelikler platform tablosundadır (RLS dışı); tenant'a ait oldukları burada açıkça denetlenir.
    private async Task<bool> MembershipExistsAsync(TenantContext tenant, Guid membershipId, CancellationToken cancellationToken) =>
        await db.Memberships.AnyAsync(m => m.Id == membershipId && m.TenantId == tenant.TenantId, cancellationToken);

    private static BusinessUnitSummary ToSummary(
        BusinessUnit unit, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, int> counts, IReadOnlyDictionary<Guid, string> managers) =>
        new(
            unit.Id, unit.ParentId, unit.Name, unit.Code, unit.Kind, unit.Depth, unit.IsActive, counts.GetValueOrDefault(unit.Id), PathNames(unit, names),
            new BusinessUnitProfile(
                unit.Division, unit.Phone, unit.Email, unit.Website, unit.Address, unit.ManagerMembershipId,
                unit.ManagerMembershipId is { } managerId ? managers.GetValueOrDefault(managerId) : null));

    /// <summary>Kimlik yolundaki her kimliğin adı: "Merkez › Marmara Bayi".</summary>
    private static string PathNames(BusinessUnit unit, IReadOnlyDictionary<Guid, string> names) =>
        string.Join(
            PathSeparator,
            unit.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(segment => Guid.TryParseExact(segment, "N", out var id) && names.TryGetValue(id, out var name) ? name : unit.Name));

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan departmanlar yönetilemez.");

    private void Audit(TenantContext tenant, Guid entityId, AuditAction action, JsonObject? before, JsonObject? after, string? entityKey = null) =>
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            entityKey ?? CoreModule.AuditedEntityKeys.BusinessUnit,
            entityId,
            action,
            RecordDiff.Compute(before, after),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString()));

    private static JsonObject Snapshot(BusinessUnit unit, string? parentName) => new()
    {
        ["name"] = unit.Name,
        ["code"] = unit.Code,
        ["kind"] = unit.Kind,
        ["parent"] = parentName,
        ["isActive"] = unit.IsActive,
        ["division"] = unit.Division,
        ["phone"] = unit.Phone,
        ["email"] = unit.Email,
        ["website"] = unit.Website,
        ["address"] = unit.Address,
        ["managerMembershipId"] = unit.ManagerMembershipId?.ToString(),
    };
}

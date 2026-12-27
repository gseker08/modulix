using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

internal sealed class RoleService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    ModuleCatalog catalog,
    IModuleEntitlements entitlements,
    MembershipPermissions membershipPermissions,
    AdministratorGuard administrators,
    ScopeLimits scopeLimits,
    ScopedRecordTypes scopeTypes,
    IAuditWriter audit) : IRoleService
{
    /// <summary>Denetim kaydındaki kayıt türleri.</summary>
    public const string RoleEntityKey = "core.role";

    public const string MembershipEntityKey = "core.membership";

    private const string UnitEntityKey = CoreModule.AuditedEntityKeys.BusinessUnit;

    public async Task<IReadOnlyList<RoleSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(cancellationToken);
        var counts = await db.MembershipRoles.AsNoTracking()
            .GroupBy(mr => mr.RoleId)
            .Select(g => new { RoleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.RoleId, g => g.Count, cancellationToken);
        var unitCounts = await db.BusinessUnitRoles.AsNoTracking()
            .GroupBy(ur => ur.RoleId)
            .Select(g => new { RoleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.RoleId, g => g.Count, cancellationToken);
        var teamCounts = await db.TeamRoles.AsNoTracking()
            .GroupBy(tr => tr.RoleId)
            .Select(g => new { RoleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.RoleId, g => g.Count, cancellationToken);
        var overrides = await OverridesByRoleAsync(roles.Select(r => r.Id).ToList(), cancellationToken);
        var cellsByRole = await CellsByRoleAsync(roles.Select(r => r.Id).ToList(), cancellationToken);
        return roles
            .Select(r => ToSummary(r, overrides.GetValueOrDefault(r.Id), cellsByRole.GetValueOrDefault(r.Id)) with
            {
                MemberCount = counts.GetValueOrDefault(r.Id),
                UnitCount = unitCounts.GetValueOrDefault(r.Id),
                TeamCount = teamCounts.GetValueOrDefault(r.Id),
            })
            .ToList();
    }

    public async Task<IReadOnlyList<RoleScopeType>> GetScopeTypesAsync(CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var enabled = (await entitlements.GetEnabledAsync(tenant.TenantId, cancellationToken)).ToHashSet();
        var limits = await scopeLimits.GetAsync(tenant.TenantId, cancellationToken);
        return [.. scopeTypes.ForModules(enabled)
            .Select(t => new RoleScopeType(t.EntityKey, t.ModuleKey, t.Label, limits.TryGetValue(t.EntityKey, out var limit) ? limit.MaxScope : null))];
    }

    public async Task<RoleSummary> CreateAsync(
        string name,
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null,
        RecordScope scope = RecordScope.All,
        RoleAssignLevel? assignLevel = null,
        bool? hideOutOfScopeShared = null,
        IReadOnlyDictionary<string, RecordScope>? scopeOverrides = null,
        IReadOnlyList<RoleOperationScope>? operationScopes = null)
    {
        var tenant = RequireTenant();
        var role = new Role(name, permissions, scope);
        if (assignLevel is { } level)
        {
            role.SetAssignLevel(level);
        }

        if (hideOutOfScopeShared is { } hide)
        {
            role.SetHideOutOfScopeShared(hide);
        }

        var overrides = NormalizeOverrides(role, scopeOverrides);
        var cells = NormalizeCells(role, operationScopes);
        EnsureCellsWithinRead(role, overrides, cells);
        EnsureKnownPermissions(role);
        await EnsureUniqueNameAsync(role.Name, exceptRoleId: null, cancellationToken);
        await EnsureActorMayChangeAsync(actingMembershipId, role.Permissions, cancellationToken);
        await EnsureActorMayGrantScopeAsync(actingMembershipId, role.Scope, cancellationToken);
        await EnsureActorMayGrantOverridesAsync(actingMembershipId, overrides, previous: null, cancellationToken);
        await EnsureWithinLimitsAsync(tenant, role, overrides, previousScope: null, previousOverrides: null, cancellationToken);
        await EnsureActorMayGrantCellsAsync(actingMembershipId, cells, previous: null, role, overrides, cancellationToken);
        await EnsureCellsWithinLimitsAsync(tenant, role, cells, previous: null, cancellationToken);

        db.Roles.Add(role);
        foreach (var (entityKey, overrideScope) in overrides)
        {
            db.RoleScopeOverrides.Add(new RoleScopeOverride(role.Id, entityKey, overrideScope));
        }

        foreach (var ((entityKey, operation), cellScope) in cells)
        {
            db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(role.Id, entityKey, operation, cellScope));
        }

        AuditRole(tenant, role.Id, AuditAction.Created, before: null, after: Snapshot(role, overrides, cells));
        await db.SaveChangesAsync(cancellationToken);
        return ToSummary(role, overrides, ToCellList(cells));
    }

    public async Task<RoleSummary?> UpdateAsync(
        Guid roleId,
        string name,
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null,
        RecordScope? scope = null,
        RoleAssignLevel? assignLevel = null,
        bool? hideOutOfScopeShared = null,
        IReadOnlyDictionary<string, RecordScope>? scopeOverrides = null,
        IReadOnlyList<RoleOperationScope>? operationScopes = null)
    {
        var tenant = RequireTenant();
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken);
        if (role is null)
        {
            return null;
        }

        var existingOverrides = await db.RoleScopeOverrides.Where(o => o.RoleId == role.Id).ToListAsync(cancellationToken);
        var previousOverrides = existingOverrides.ToDictionary(o => o.EntityKey, o => o.Scope, StringComparer.Ordinal);
        var existingCells = await db.RoleScopeOperationOverrides.Where(o => o.RoleId == role.Id).ToListAsync(cancellationToken);
        var previousCells = existingCells.ToDictionary(o => (o.EntityKey, o.Operation), o => o.Scope);
        var before = Snapshot(role, previousOverrides, previousCells);
        var previous = role.Permissions;
        var previousScope = role.Scope;
        role.Rename(name);
        role.SetPermissions(permissions);
        if (scope is { } wanted)
        {
            role.SetScope(wanted);
        }

        if (hideOutOfScopeShared is { } hide)
        {
            role.SetHideOutOfScopeShared(hide);
        }

        if (assignLevel is { } level)
        {
            role.SetAssignLevel(level);
            if (!role.AssignableToUnit && await db.BusinessUnitRoles.AnyAsync(ur => ur.RoleId == role.Id, cancellationToken))
            {
                throw new RoleConflictException(
                    $"'{role.Name}' rolü departmanlara atanmış; atanabilir düzeyi yalnızca kullanıcıya yapmadan önce departman atamalarını kaldırın.");
            }

            if (!role.AssignableToTeam && await db.TeamRoles.AnyAsync(tr => tr.RoleId == role.Id, cancellationToken))
            {
                throw new RoleConflictException(
                    $"'{role.Name}' rolü ekiplere atanmış; atanabilir düzeyi ekibi içermeyecek şekilde değiştirmeden önce ekip atamalarını kaldırın.");
            }
        }

        var overrides = scopeOverrides is null ? previousOverrides : NormalizeOverrides(role, scopeOverrides);
        var cells = operationScopes is null ? previousCells : NormalizeCells(role, operationScopes);

        // Tür istisnası ya da rol kapsamı daraltılıp mevcut hücre okuma düzeyini aşar hale gelirse kayıt reddedilir (hücre de düzeltilmeli).
        EnsureCellsWithinRead(role, overrides, cells);
        EnsureKnownPermissions(role);
        await EnsureUniqueNameAsync(role.Name, role.Id, cancellationToken);

        // Eklenen ve çıkarılan izinler; değişmeyenler (ör. kapalı modülün izni) denetlenmez.
        var changed = previous.Except(role.Permissions).Concat(role.Permissions.Except(previous)).ToList();
        await EnsureActorMayChangeAsync(actingMembershipId, changed, cancellationToken);
        if (role.Scope != previousScope)
        {
            // Daraltmak da genişletmek de rolün üyelerini etkiler; ikisi de işlemi yapanın kapsamıyla sınırlıdır.
            await EnsureActorMayGrantScopeAsync(actingMembershipId, role.Scope, cancellationToken);
            await EnsureActorMayGrantScopeAsync(actingMembershipId, previousScope, cancellationToken);
        }

        await EnsureActorMayGrantOverridesAsync(actingMembershipId, overrides, previousOverrides, cancellationToken, role.Scope);
        await EnsureWithinLimitsAsync(tenant, role, overrides, previousScope, previousOverrides, cancellationToken);
        await EnsureActorMayGrantCellsAsync(actingMembershipId, cells, previousCells, role, overrides, cancellationToken);
        await EnsureCellsWithinLimitsAsync(tenant, role, cells, previousCells, cancellationToken);

        foreach (var row in existingOverrides.Where(o => !overrides.ContainsKey(o.EntityKey)))
        {
            db.RoleScopeOverrides.Remove(row);
        }

        foreach (var (entityKey, overrideScope) in overrides)
        {
            if (existingOverrides.SingleOrDefault(o => o.EntityKey == entityKey) is { } row)
            {
                row.SetScope(overrideScope);
            }
            else
            {
                db.RoleScopeOverrides.Add(new RoleScopeOverride(role.Id, entityKey, overrideScope));
            }
        }

        foreach (var row in existingCells.Where(o => !cells.ContainsKey((o.EntityKey, o.Operation))))
        {
            db.RoleScopeOperationOverrides.Remove(row);
        }

        foreach (var ((entityKey, operation), cellScope) in cells)
        {
            if (existingCells.SingleOrDefault(o => o.EntityKey == entityKey && o.Operation == operation) is { } cellRow)
            {
                cellRow.SetScope(cellScope);
            }
            else
            {
                db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(role.Id, entityKey, operation, cellScope));
            }
        }

        var after = Snapshot(role, overrides, cells);
        if (!JsonNode.DeepEquals(before, after))
        {
            AuditRole(tenant, role.Id, AuditAction.Updated, before, after);
        }

        await db.SaveChangesAsync(cancellationToken);
        return ToSummary(role, overrides, ToCellList(cells));
    }

    public async Task<bool> DeleteAsync(
        Guid roleId, Guid? moveToRoleId, CancellationToken cancellationToken, Guid? actingMembershipId = null)
    {
        var tenant = RequireTenant();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await administrators.LockAsync(cancellationToken);

        var role = await db.Roles.SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken);
        if (role is null)
        {
            return false;
        }

        if (role.IsSystem)
        {
            throw new RoleConflictException($"'{role.Name}' sistem rolüdür; silinemez.");
        }

        // Rolü silmek, izinlerini üyelerinden kaldırmaktır.
        await EnsureActorMayChangeAsync(actingMembershipId, role.Permissions, cancellationToken);

        var assignments = await db.MembershipRoles.Where(mr => mr.RoleId == roleId).ToListAsync(cancellationToken);
        var unitAssignments = await db.BusinessUnitRoles.Where(ur => ur.RoleId == roleId).ToListAsync(cancellationToken);
        var teamAssignments = await db.TeamRoles.Where(tr => tr.RoleId == roleId).ToListAsync(cancellationToken);
        if (assignments.Count > 0 || unitAssignments.Count > 0 || teamAssignments.Count > 0)
        {
            // Departmana atanmış rol de silinince departmanın kullanıcılarından kalkar; üyeler gibi hedef role taşınır.
            var target = await LoadMoveTargetAsync(role, moveToRoleId, assignments.Count + unitAssignments.Count + teamAssignments.Count, actingMembershipId, cancellationToken);
            if (unitAssignments.Count > 0 && !target.AssignableToUnit)
            {
                throw new RoleConflictException(
                    $"'{role.Name}' rolü departmanlara atanmış; taşınacağı '{target.Name}' rolünün atanabilir düzeyi departmanı içermiyor.");
            }

            if (teamAssignments.Count > 0 && !target.AssignableToTeam)
            {
                throw new RoleConflictException(
                    $"'{role.Name}' rolü ekiplere atanmış; taşınacağı '{target.Name}' rolünün atanabilir düzeyi ekibi içermiyor.");
            }

            await MoveMembersAsync(tenant, role, target, assignments, cancellationToken);
            await MoveUnitAssignmentsAsync(tenant, role, target, unitAssignments, cancellationToken);
            await MoveTeamAssignmentsAsync(tenant, role, target, teamAssignments, cancellationToken);
        }

        // Rolün kapsam istisnaları rolle birlikte silinir (yabancı anahtar zinciri); denetim kaydında son hâli görünür.
        var removedOverrides = (await OverridesByRoleAsync([role.Id], cancellationToken)).GetValueOrDefault(role.Id);
        db.Roles.Remove(role);
        var removedCells = (await CellsByRoleAsync([role.Id], cancellationToken)).GetValueOrDefault(role.Id) ?? [];
        AuditRole(
            tenant,
            role.Id,
            AuditAction.Deleted,
            Snapshot(role, removedOverrides, removedCells.ToDictionary(c => (c.EntityKey, c.Operation), c => c.Scope)),
            after: null);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<RoleSummary> EnsureSystemRoleAsync(CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var existing = await db.Roles.SingleOrDefaultAsync(r => r.IsSystem, cancellationToken);
        if (existing is not null)
        {
            return ToSummary(existing);
        }

        var sameName = await db.Roles.SingleOrDefaultAsync(r => r.Name == Role.SystemRoleName, cancellationToken);
        if (sameName is not null)
        {
            var before = Snapshot(sameName);
            sameName.MarkAsSystem();
            AuditRole(tenant, sameName.Id, AuditAction.Updated, before, Snapshot(sameName));
            await db.SaveChangesAsync(cancellationToken);
            return ToSummary(sameName);
        }

        var role = Role.CreateSystem();
        db.Roles.Add(role);
        AuditRole(tenant, role.Id, AuditAction.Created, before: null, after: Snapshot(role));
        await db.SaveChangesAsync(cancellationToken);
        return ToSummary(role);
    }

    public async Task<bool> SetMembershipRolesAsync(
        Guid membershipId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken, Guid? actingMembershipId = null)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        return await ApplyMembershipRolesAsync(membershipId, roleIds.ToHashSet(), adminGrantReason: null, actingMembershipId, cancellationToken)
            != MembershipRolesResult.NotFound;
    }

    public const int AdminGrantReasonMaxLength = 500;

    public async Task<bool> GrantAdministratorAsync(
        Guid membershipId, Guid actingMembershipId, string? reason, CancellationToken cancellationToken)
    {
        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is { Length: > AdminGrantReasonMaxLength })
        {
            throw new ArgumentException($"Gerekçe en fazla {AdminGrantReasonMaxLength} karakter olabilir.", "reason");
        }

        var result = await ApplyMembershipRolesAsync(membershipId, wanted: null, trimmed, actingMembershipId, cancellationToken);
        return result switch
        {
            MembershipRolesResult.NotFound => throw new UserAdministrationException(UserAdministrationError.NotFound, "Kullanıcı bulunamadı."),
            _ => result == MembershipRolesResult.Changed,
        };
    }

    private enum MembershipRolesResult
    {
        NotFound,
        Unchanged,
        Changed,
    }

    /// <summary>
    /// Üyelik rol değişikliğinin ortak yolu (kilit, yönetici kuralları, yetki yükseltme denetimi, denetim kaydı).
    /// <paramref name="wanted"/> <c>null</c> ise "Yönetici yap": sistem rolü mevcut rollere eklenir ve üyelik etkin olmalıdır.
    /// </summary>
    private async Task<MembershipRolesResult> ApplyMembershipRolesAsync(
        Guid membershipId, HashSet<Guid>? wanted, string? adminGrantReason, Guid? actingMembershipId, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        if (!await MembershipBelongsToTenantAsync(membershipId, tenant.TenantId, cancellationToken))
        {
            return MembershipRolesResult.NotFound;
        }

        var grantAdministrator = wanted is null;
        if (grantAdministrator)
        {
            var status = await db.Memberships.AsNoTracking()
                .Where(m => m.Id == membershipId)
                .Select(m => m.Status)
                .SingleAsync(cancellationToken);
            if (status != MembershipStatus.Active)
            {
                throw new UserAdministrationException(
                    UserAdministrationError.Conflict, "Yönetici yapılabilmesi için kullanıcının üyeliği etkin olmalıdır.");
            }

            // Sistem rolü yoksa oluşturulur (kilit yalnızca var olan satırı tutabilir).
            await EnsureSystemRoleAsync(cancellationToken);
        }
        else
        {
            var found = await db.Roles.Where(r => wanted!.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken);
            var missing = wanted!.Except(found).ToList();
            if (missing.Count > 0)
            {
                throw new ArgumentException($"Bu tenant'ta bulunmayan rol: {string.Join(", ", missing)}.", "roleIds");
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var systemRoleId = await administrators.LockAsync(cancellationToken);
        var current = await db.MembershipRoles.Where(mr => mr.MembershipId == membershipId).ToListAsync(cancellationToken);
        var currentIds = current.Select(mr => mr.RoleId).ToHashSet();
        HashSet<Guid> target = wanted ?? [.. currentIds, systemRoleId!.Value];

        if (actingMembershipId is { } actor
            && systemRoleId is { } system
            && (currentIds.Contains(system) || target.Contains(system)))
        {
            await administrators.EnsureIsAdministratorAsync(system, actor, cancellationToken);
        }

        if (systemRoleId is { } systemId && currentIds.Contains(systemId) && !target.Contains(systemId))
        {
            await administrators.EnsureAnotherActiveAdministratorAsync(systemId, membershipId, cancellationToken);
        }

        if (currentIds.SetEquals(target))
        {
            return MembershipRolesResult.Unchanged;
        }

        // Yetki yükseltmeye karşı: verilen ya da alınan her rol, işlemi yapanın elindeki izin ve kapsamla sınırlıdır
        // (departman rolü atamasıyla aynı kural; yönetici hariç).
        if (actingMembershipId is { } acting)
        {
            await EnsureActorMayAssignRolesAsync(acting, [.. target.Except(currentIds), .. currentIds.Except(target)], cancellationToken);
        }

        db.MembershipRoles.RemoveRange(current.Where(mr => !target.Contains(mr.RoleId)));
        foreach (var roleId in target.Except(currentIds))
        {
            db.MembershipRoles.Add(new MembershipRole(membershipId, roleId));
        }

        var names = await db.Roles.AsNoTracking()
            .Where(r => currentIds.Contains(r.Id) || target.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
        var after = new JsonObject { ["roles"] = RoleNames(target, names) };
        if (adminGrantReason is not null)
        {
            after["adminGrantReason"] = adminGrantReason;
        }

        Audit(
            tenant,
            MembershipEntityKey,
            membershipId,
            AuditAction.Updated,
            new JsonObject { ["roles"] = RoleNames(currentIds, names) },
            after);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return MembershipRolesResult.Changed;
    }

    public async Task EnsureActorMayAssignRolesAsync(Guid actingMembershipId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        if (roleIds.Count == 0)
        {
            return;
        }

        var ids = roleIds.Distinct().ToList();
        var changedRoles = await db.Roles.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken);
        var changedOverrides = await OverridesByRoleAsync(changedRoles.Select(r => r.Id).ToList(), cancellationToken);
        foreach (var role in changedRoles)
        {
            await EnsureActorMayChangeAsync(actingMembershipId, role.Permissions, cancellationToken);
            await EnsureActorMayGrantScopeAsync(actingMembershipId, role.Scope, cancellationToken);
            await EnsureActorMayGrantOverridesAsync(
                actingMembershipId, changedOverrides.GetValueOrDefault(role.Id) ?? new Dictionary<string, RecordScope>(), previous: null, cancellationToken);
        }
    }

    public Task<IReadOnlyList<Guid>> GetEffectiveRoleIdsAsync(Guid membershipId, CancellationToken cancellationToken) =>
        membershipPermissions.GetEffectiveRoleIdsAsync(membershipId, cancellationToken);

    public async Task<IReadOnlyList<RoleSummary>?> GetMembershipRolesAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        if (!await MembershipBelongsToTenantAsync(membershipId, tenant.TenantId, cancellationToken))
        {
            return null;
        }

        var roles = await (
            from assignment in db.MembershipRoles.AsNoTracking()
            join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            where assignment.MembershipId == membershipId
            orderby role.Name
            select role)
            .ToListAsync(cancellationToken);

        var overrides = await OverridesByRoleAsync(roles.Select(r => r.Id).ToList(), cancellationToken);
        return roles.Select(r => ToSummary(r, overrides.GetValueOrDefault(r.Id))).ToList();
    }

    public async Task<IReadOnlyList<BusinessUnitRoleAssignment>?> GetBusinessUnitRolesAsync(Guid businessUnitId, CancellationToken cancellationToken)
    {
        if (!await db.BusinessUnits.AnyAsync(u => u.Id == businessUnitId, cancellationToken)
            || !await UnitVisibleAsync(businessUnitId, cancellationToken))
        {
            return null;
        }

        return await UnitAssignmentsAsync(businessUnitId, cancellationToken);
    }

    /// <summary>Yönetici olmayan işlemi yapan başka bayinin departmanının rollerini göremez ve değiştiremez ("bulunamadı").</summary>
    private async Task<bool> UnitVisibleAsync(Guid businessUnitId, CancellationToken cancellationToken) =>
        await membershipPermissions.GetVisibleUnitIdsAsync(RequireTenant().MembershipId, cancellationToken) is not { } visible
        || visible.Contains(businessUnitId);

    public async Task<IReadOnlyList<BusinessUnitRoleAssignment>?> SetBusinessUnitRolesAsync(
        Guid businessUnitId,
        IReadOnlyCollection<BusinessUnitRoleRequest> roles,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var tenant = RequireTenant();
        var unit = await db.BusinessUnits.AsNoTracking().SingleOrDefaultAsync(u => u.Id == businessUnitId, cancellationToken);
        if (unit is null || !await UnitVisibleAsync(unit.Id, cancellationToken))
        {
            return null;
        }

        var wanted = roles.GroupBy(r => r.RoleId).ToDictionary(g => g.Key, g => g.Last().InheritToChildren);
        var wantedIds = wanted.Keys.ToList();
        var found = await db.Roles.AsNoTracking().Where(r => wantedIds.Contains(r.Id)).ToListAsync(cancellationToken);
        var missing = wantedIds.Except(found.Select(r => r.Id)).ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException($"Bu tenant'ta bulunmayan rol: {string.Join(", ", missing)}.", "roles");
        }

        // Sistem rolü ("Yönetici") departmana atanamaz: son yönetici koruması yalnızca doğrudan atamaya bakar ve
        // yöneticilik departman üyeliğinden kendiliğinden doğmamalıdır.
        if (found.FirstOrDefault(r => r.IsSystem) is { } system)
        {
            throw new RoleConflictException($"'{system.Name}' sistem rolüdür; departmana atanamaz.");
        }

        if (found.FirstOrDefault(r => !r.AssignableToUnit) is { } notAssignable)
        {
            throw new RoleConflictException(
                $"'{notAssignable.Name}' rolü departmana atanamaz; rolün atanabilir düzeyi yalnızca kullanıcıya. Önce rolün düzeyini değiştirin.");
        }

        var current = await db.BusinessUnitRoles.Where(ur => ur.BusinessUnitId == unit.Id).ToListAsync(cancellationToken);
        var currentByRole = current.ToDictionary(ur => ur.RoleId);
        var added = wanted.Keys.Except(currentByRole.Keys).ToList();
        var removed = currentByRole.Keys.Except(wanted.Keys).ToList();
        var toggled = wanted.Where(w => currentByRole.TryGetValue(w.Key, out var c) && c.InheritToChildren != w.Value).Select(w => w.Key).ToList();
        var changedIds = added.Concat(removed).Concat(toggled).ToHashSet();
        if (changedIds.Count == 0)
        {
            return await UnitAssignmentsAsync(unit.Id, cancellationToken);
        }

        if (added.Count > 0 && !unit.IsActive)
        {
            throw new RoleConflictException("Kapalı departmana rol eklenemez.");
        }

        // Yetki yükseltmeye karşı: departman rolü verilen ya da kaldırılan her rolün izinleri ve kapsamı, işlemi yapanın
        // elinde olmalıdır (yönetici hariç).
        var changedRoles = await db.Roles.AsNoTracking().Where(r => changedIds.Contains(r.Id)).ToListAsync(cancellationToken);
        var changedOverrides = await OverridesByRoleAsync(changedRoles.Select(r => r.Id).ToList(), cancellationToken);
        foreach (var role in changedRoles)
        {
            await EnsureActorMayChangeAsync(actingMembershipId, role.Permissions, cancellationToken);
            await EnsureActorMayGrantScopeAsync(actingMembershipId, role.Scope, cancellationToken);
            await EnsureActorMayGrantOverridesAsync(
                actingMembershipId, changedOverrides.GetValueOrDefault(role.Id) ?? new Dictionary<string, RecordScope>(), previous: null, cancellationToken);
        }

        var nameIds = wantedIds.Concat(currentByRole.Keys).Distinct().ToList();
        var names = await db.Roles.AsNoTracking()
            .Where(r => nameIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
        var before = UnitRolesSnapshot(currentByRole.ToDictionary(c => c.Key, c => c.Value.InheritToChildren), names);

        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        db.BusinessUnitRoles.RemoveRange(current.Where(ur => removed.Contains(ur.RoleId)));
        foreach (var roleId in added)
        {
            db.BusinessUnitRoles.Add(new BusinessUnitRole(unit.Id, roleId, wanted[roleId]));
        }

        foreach (var ur in current.Where(ur => toggled.Contains(ur.RoleId)))
        {
            ur.SetInheritToChildren(wanted[ur.RoleId]);
        }

        // Etkilenen kullanıcılar: departmandakiler; alt departmanlara inen bir rol varsa onlar da.
        var reachesChildren = wanted.Any(w => changedIds.Contains(w.Key) && w.Value) || current.Any(ur => changedIds.Contains(ur.RoleId) && ur.InheritToChildren);
        var affected = await CountUsersAsync(unit, reachesChildren, cancellationToken);
        var after = UnitRolesSnapshot(wanted, names);
        after["affectedUsers"] = affected;
        Audit(tenant, UnitEntityKey, unit.Id, AuditAction.Updated, before, after);

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return await UnitAssignmentsAsync(unit.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<TeamRoleAssignment>?> GetTeamRolesAsync(Guid teamId, CancellationToken cancellationToken)
    {
        if (!await db.Teams.AnyAsync(t => t.Id == teamId, cancellationToken))
        {
            return null;
        }

        return await TeamAssignmentsAsync(teamId, cancellationToken);
    }

    public async Task<IReadOnlyList<TeamRoleAssignment>?> SetTeamRolesAsync(
        Guid teamId,
        IReadOnlyCollection<Guid> roleIds,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null)
    {
        ArgumentNullException.ThrowIfNull(roleIds);
        var tenant = RequireTenant();
        var team = await db.Teams.AsNoTracking().SingleOrDefaultAsync(t => t.Id == teamId, cancellationToken);
        if (team is null)
        {
            return null;
        }

        var wantedIds = roleIds.Distinct().ToList();
        var found = await db.Roles.AsNoTracking().Where(r => wantedIds.Contains(r.Id)).ToListAsync(cancellationToken);
        var missing = wantedIds.Except(found.Select(r => r.Id)).ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException($"Bu tenant'ta bulunmayan rol: {string.Join(", ", missing)}.", "roleIds");
        }

        // Sistem rolü ("Yönetici") ekibe atanamaz: yöneticilik ekip üyeliğinden kendiliğinden doğmamalıdır (departman kuralıyla aynı).
        if (found.FirstOrDefault(r => r.IsSystem) is { } system)
        {
            throw new RoleConflictException($"'{system.Name}' sistem rolüdür; ekibe atanamaz.");
        }

        var current = await db.TeamRoles.Where(tr => tr.TeamId == team.Id).ToListAsync(cancellationToken);
        var currentIds = current.Select(tr => tr.RoleId).ToHashSet();
        var added = wantedIds.Except(currentIds).ToList();
        var removed = currentIds.Except(wantedIds).ToList();

        // Düzeyi ekibi içermeyen rol yeni eklenemez; zaten atanmış olan (düzeyi sonradan değişmiş) yalnızca kaldırılabilir.
        if (found.FirstOrDefault(r => added.Contains(r.Id) && !r.AssignableToTeam) is { } notAssignable)
        {
            throw new RoleConflictException(
                $"'{notAssignable.Name}' rolü ekibe atanamaz; rolün atanabilir düzeyi ekibi içermiyor. Önce rolün düzeyini değiştirin.");
        }

        // Kapalı departmanın varsayılan ekibine yeni rol eklenemez (ADR-0068); mevcut roller kaldırılabilir.
        if (added.Count > 0 && team.BusinessUnitId is { } unitId
            && !await db.BusinessUnits.AnyAsync(u => u.Id == unitId && u.IsActive, cancellationToken))
        {
            throw new RoleConflictException("Kapalı departmanın varsayılan ekibine rol eklenemez; önce departmanı yeniden açın.");
        }

        if (added.Count == 0 && removed.Count == 0)
        {
            return await TeamAssignmentsAsync(team.Id, cancellationToken);
        }

        // Yetki yükseltmeye karşı: eklenen ve çıkarılan her rolün izin, kapsam ve istisnaları işlemi yapanda da olmalıdır (yönetici hariç).
        if (actingMembershipId is { } acting)
        {
            await EnsureActorMayAssignRolesAsync(acting, [.. added, .. removed], cancellationToken);
        }

        var nameIds = wantedIds.Concat(currentIds).Distinct().ToList();
        var names = await db.Roles.AsNoTracking()
            .Where(r => nameIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);

        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        db.TeamRoles.RemoveRange(current.Where(tr => removed.Contains(tr.RoleId)));
        foreach (var roleId in added)
        {
            db.TeamRoles.Add(new TeamRole(team.Id, roleId));
        }

        Audit(
            tenant,
            CoreModule.AuditedEntityKeys.Team,
            team.Id,
            AuditAction.Updated,
            new JsonObject { ["roles"] = RoleNames(currentIds, names) },
            new JsonObject { ["roles"] = RoleNames(wantedIds, names) });

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return await TeamAssignmentsAsync(team.Id, cancellationToken);
    }

    private async Task<IReadOnlyList<TeamRoleAssignment>> TeamAssignmentsAsync(Guid teamId, CancellationToken cancellationToken) =>
        await (
            from assignment in db.TeamRoles.AsNoTracking()
            join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            where assignment.TeamId == teamId
            orderby role.Name
            select new TeamRoleAssignment(role.Id, role.Name, role.Scope))
            .ToListAsync(cancellationToken);

    /// <summary>Silinen rolün ekip atamalarını hedef role taşır; ekipte hedef rol zaten varsa yalnızca eskisi kalkar.</summary>
    private async Task MoveTeamAssignmentsAsync(
        TenantContext tenant, Role role, Role target, IReadOnlyList<TeamRole> assignments, CancellationToken cancellationToken)
    {
        if (assignments.Count == 0)
        {
            return;
        }

        var teamIds = assignments.Select(a => a.TeamId).ToHashSet();
        var existing = await db.TeamRoles.AsNoTracking().Where(tr => teamIds.Contains(tr.TeamId)).ToListAsync(cancellationToken);
        db.TeamRoles.RemoveRange(assignments);
        foreach (var assignment in assignments)
        {
            var before = existing.Where(e => e.TeamId == assignment.TeamId).Select(e => e.RoleId).ToList();
            var after = before.Where(id => id != role.Id).ToList();
            if (!after.Contains(target.Id))
            {
                db.TeamRoles.Add(new TeamRole(assignment.TeamId, target.Id));
                after.Add(target.Id);
            }

            var names = new Dictionary<Guid, string> { [role.Id] = role.Name, [target.Id] = target.Name };
            foreach (var id in before.Where(id => !names.ContainsKey(id)))
            {
                names[id] = (await db.Roles.AsNoTracking().SingleAsync(r => r.Id == id, cancellationToken)).Name;
            }

            Audit(
                tenant,
                CoreModule.AuditedEntityKeys.Team,
                assignment.TeamId,
                AuditAction.Updated,
                new JsonObject { ["roles"] = RoleNames(before, names) },
                new JsonObject { ["roles"] = RoleNames(after, names) });
        }
    }

    private async Task<IReadOnlyList<BusinessUnitRoleAssignment>> UnitAssignmentsAsync(Guid businessUnitId, CancellationToken cancellationToken) =>
        await (
            from assignment in db.BusinessUnitRoles.AsNoTracking()
            join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            where assignment.BusinessUnitId == businessUnitId
            orderby role.Name
            select new BusinessUnitRoleAssignment(role.Id, role.Name, role.Scope, assignment.InheritToChildren))
            .ToListAsync(cancellationToken);

    private async Task<int> CountUsersAsync(BusinessUnit unit, bool includeBelow, CancellationToken cancellationToken)
    {
        var unitIds = includeBelow
            ? (await db.BusinessUnits.AsNoTracking().Select(u => new { u.Id, u.Path }).ToListAsync(cancellationToken))
                .Where(u => u.Path.StartsWith(unit.Path, StringComparison.Ordinal)).Select(u => u.Id).ToList()
            : [unit.Id];
        return await db.BusinessUnitMembers.AsNoTracking().CountAsync(m => unitIds.Contains(m.BusinessUnitId), cancellationToken);
    }

    /// <summary>Silinen rolün departman atamalarını hedef role taşır; departmanda hedef rol zaten varsa yalnızca eskisi kalkar.</summary>
    private async Task MoveUnitAssignmentsAsync(
        TenantContext tenant, Role role, Role target, IReadOnlyList<BusinessUnitRole> assignments, CancellationToken cancellationToken)
    {
        if (assignments.Count == 0)
        {
            return;
        }

        var unitIds = assignments.Select(a => a.BusinessUnitId).ToHashSet();
        var existing = await db.BusinessUnitRoles.AsNoTracking()
            .Where(ur => unitIds.Contains(ur.BusinessUnitId))
            .ToListAsync(cancellationToken);
        var roleIds = existing.Select(e => e.RoleId).Append(role.Id).Append(target.Id).Distinct().ToList();
        var names = await db.Roles.AsNoTracking()
            .Where(r => roleIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);

        db.BusinessUnitRoles.RemoveRange(assignments);
        foreach (var assignment in assignments)
        {
            var before = existing.Where(e => e.BusinessUnitId == assignment.BusinessUnitId).ToDictionary(e => e.RoleId, e => e.InheritToChildren);
            var after = before.Where(b => b.Key != role.Id).ToDictionary(b => b.Key, b => b.Value);
            if (!after.TryGetValue(target.Id, out var inherit))
            {
                db.BusinessUnitRoles.Add(new BusinessUnitRole(assignment.BusinessUnitId, target.Id, assignment.InheritToChildren));
                after[target.Id] = assignment.InheritToChildren;
            }
            else if (assignment.InheritToChildren && !inherit)
            {
                // Hedef rol zaten atanmış ama alt departmanlara inmiyordu; silinen rol iniyordu, en geniş hâli korunur.
                var kept = await db.BusinessUnitRoles.SingleAsync(
                    ur => ur.BusinessUnitId == assignment.BusinessUnitId && ur.RoleId == target.Id, cancellationToken);
                kept.SetInheritToChildren(true);
                after[target.Id] = true;
            }

            Audit(tenant, UnitEntityKey, assignment.BusinessUnitId, AuditAction.Updated, UnitRolesSnapshot(before, names), UnitRolesSnapshot(after, names));
        }
    }

    private static JsonObject UnitRolesSnapshot(IReadOnlyDictionary<Guid, bool> roles, IReadOnlyDictionary<Guid, string> names) => new()
    {
        ["roles"] = new JsonArray([.. roles
            .Select(r => (names.GetValueOrDefault(r.Key, r.Key.ToString()) + (r.Value ? " (alt departmanlara da)" : string.Empty)))
            .Order(StringComparer.Ordinal)
            .Select(n => JsonValue.Create(n))]),
    };

    private async Task<Role> LoadMoveTargetAsync(
        Role role, Guid? moveToRoleId, int memberCount, Guid? actingMembershipId, CancellationToken cancellationToken)
    {
        if (moveToRoleId is not { } targetId)
        {
            throw new RoleConflictException(
                $"'{role.Name}' rolünde {memberCount} kişi var. Silmeden önce üyelerin taşınacağı rolü seçin.");
        }

        if (targetId == role.Id)
        {
            throw new ArgumentException("Üyeler silinen rolün kendisine taşınamaz.", "moveTo");
        }

        var target = await db.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == targetId, cancellationToken)
            ?? throw new ArgumentException("Üyelerin taşınacağı rol bulunamadı.", "moveTo");

        if (actingMembershipId is { } actor)
        {
            var access = await GetActorAccessAsync(actor, cancellationToken);
            if (!access.Permissions.Contains(CoreModule.Permissions.ManageUsers))
            {
                throw new UserAdministrationException(
                    UserAdministrationError.PermissionDenied,
                    "Üyesi olan rolü silmek kullanıcıların rolünü değiştirir; bunun için kullanıcı yönetme izni de gerekir.");
            }

            if (target.IsSystem)
            {
                await administrators.EnsureIsAdministratorAsync(target.Id, actor, cancellationToken);
            }

            // Üyelere verilen hedef rol de işlemi yapanın izin ve kapsamıyla sınırlıdır (yetki yükseltmeye karşı).
            await EnsureActorMayAssignRolesAsync(actor, [target.Id], cancellationToken);
        }

        return target;
    }

    /// <summary>Silinen rolün üyelerine hedef rolü verir; her üyeliğin rol değişikliği denetim kaydına yazılır.</summary>
    private async Task MoveMembersAsync(
        TenantContext tenant, Role role, Role target, IReadOnlyList<MembershipRole> assignments, CancellationToken cancellationToken)
    {
        var membershipIds = assignments.Select(a => a.MembershipId).ToHashSet();
        var current = await db.MembershipRoles.AsNoTracking()
            .Where(mr => membershipIds.Contains(mr.MembershipId))
            .ToListAsync(cancellationToken);
        var roleIds = current.Select(mr => mr.RoleId).Append(target.Id).Distinct().ToList();
        var names = await db.Roles.AsNoTracking()
            .Where(r => roleIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);

        db.MembershipRoles.RemoveRange(assignments);
        foreach (var membershipId in membershipIds)
        {
            var before = current.Where(mr => mr.MembershipId == membershipId).Select(mr => mr.RoleId).ToHashSet();
            var after = before.Where(id => id != role.Id).Append(target.Id).ToHashSet();
            if (!before.Contains(target.Id))
            {
                db.MembershipRoles.Add(new MembershipRole(membershipId, target.Id));
            }

            Audit(
                tenant,
                MembershipEntityKey,
                membershipId,
                AuditAction.Updated,
                new JsonObject { ["roles"] = RoleNames(before, names) },
                new JsonObject { ["roles"] = RoleNames(after, names) });
        }
    }

    /// <summary>
    /// Yetki yükseltmeye karşı: yönetici olmayan kişi yalnızca kendisinde olan izni verebilir veya kaldırabilir.
    /// İşlemi yapan verilmemişse (sistem işlemi) denetim yapılmaz.
    /// </summary>
    private async Task EnsureActorMayChangeAsync(
        Guid? actingMembershipId, IReadOnlyCollection<string> changedPermissions, CancellationToken cancellationToken)
    {
        if (actingMembershipId is not { } actor || changedPermissions.Count == 0)
        {
            return;
        }

        var access = await GetActorAccessAsync(actor, cancellationToken);
        if (access.IsAdministrator)
        {
            return;
        }

        var denied = changedPermissions.Where(p => !access.Permissions.Contains(p)).Order(StringComparer.Ordinal).ToList();
        if (denied.Count > 0)
        {
            var names = denied.Select(p => catalog.FindPermission(p)?.DisplayName ?? p);
            throw new UserAdministrationException(
                UserAdministrationError.PermissionDenied,
                $"Kendinizde olmayan izinleri veremez veya kaldıramazsınız: {string.Join(", ", names)}.");
        }
    }

    /// <summary>Yönetici olmayan kişi kendi kapsamından geniş bir kapsamla (ör. kendisi "yalnızca benim"ken "tüm kayıtlar") rol düzenleyemez.</summary>
    private async Task EnsureActorMayGrantScopeAsync(Guid? actingMembershipId, RecordScope scope, CancellationToken cancellationToken)
    {
        if (actingMembershipId is not { } actor || scope == RecordScope.Own)
        {
            return;
        }

        // Ekip ile departman birbirini kapsamaz; karar sayısal sıraya değil kapsama kuralına göre verilir (ADR-0026 K5).
        var access = await GetActorAccessAsync(actor, cancellationToken);
        if (!access.IsAdministrator && !RecordScopeRules.CoversAny(access.Scopes, scope))
        {
            throw new UserAdministrationException(
                UserAdministrationError.PermissionDenied,
                "Kendi kayıt kapsamınızdan geniş bir kapsamla rol düzenleyemezsiniz.");
        }
    }

    /// <summary>
    /// Kayıt türüne göre istisnalar için de aynı kural (ADR-0030 K8): yeni ya da kaldırılan her istisna, işlemi yapanın
    /// kapsamıyla sınırlıdır (yönetici hariç).
    /// </summary>
    private async Task EnsureActorMayGrantOverridesAsync(
        Guid? actingMembershipId,
        IReadOnlyDictionary<string, RecordScope> overrides,
        IReadOnlyDictionary<string, RecordScope>? previous,
        CancellationToken cancellationToken,
        RecordScope? fallbackScope = null)
    {
        foreach (var entityKey in overrides.Keys.Concat(previous?.Keys ?? []).Distinct(StringComparer.Ordinal))
        {
            var hasNew = overrides.TryGetValue(entityKey, out var wanted);
            var hasOld = previous is not null && previous.TryGetValue(entityKey, out var old);
            if (hasNew && hasOld && wanted == previous![entityKey])
            {
                continue;
            }

            if (hasNew)
            {
                await EnsureActorMayGrantScopeAsync(actingMembershipId, wanted, cancellationToken);
            }

            if (hasOld)
            {
                await EnsureActorMayGrantScopeAsync(actingMembershipId, previous![entityKey], cancellationToken);
            }

            if (!hasNew && fallbackScope is { } fallback)
            {
                // İstisna kaldırılınca tür rolün genel kapsamına döner; dar istisnayı silmek kapsamı genişletebilir.
                await EnsureActorMayGrantScopeAsync(actingMembershipId, fallback, cancellationToken);
            }
        }
    }

    /// <summary>
    /// İstisnaları doğrular: bilinen, kapsamı ayarlanabilen kayıt türleri ve tanımlı kapsamlar; sistem rolünde istisna tutulmaz
    /// (yönetici zaten tüm kayıtları görür). Modülü sonradan kapanan türün istisnası da geçerli sayılır.
    /// </summary>
    private Dictionary<string, RecordScope> NormalizeOverrides(Role role, IReadOnlyDictionary<string, RecordScope>? requested)
    {
        var result = new Dictionary<string, RecordScope>(StringComparer.Ordinal);
        if (requested is null || requested.Count == 0)
        {
            return result;
        }

        if (role.IsSystem)
        {
            throw new RoleConflictException($"'{role.Name}' sistem rolüdür; kayıt türüne göre kapsam istisnası verilemez.");
        }

        var known = scopeTypes.All().Select(t => t.EntityKey).ToHashSet(StringComparer.Ordinal);
        foreach (var (entityKey, scope) in requested)
        {
            if (!known.Contains(entityKey))
            {
                throw new ArgumentException($"Kapsamı ayarlanamayan ya da bilinmeyen kayıt türü: '{entityKey}'.", "scopeOverrides");
            }

            if (!Enum.IsDefined(scope))
            {
                throw new ArgumentException("Geçersiz kayıt kapsamı.", "scopeOverrides");
            }

            result[entityKey] = scope;
        }

        return result;
    }

    /// <summary>
    /// Platform tavanı (ADR-0030 K5): rolün tavanı olan türdeki etkin kapsamı (istisna ya da varsayılan) tavandan geniş
    /// olamaz. Güncellemede yalnızca bu istekte değişen etkin kapsamlar denetlenir; sonradan daralan tavan ilgisiz
    /// düzenlemeleri kilitlemez (o rol okuma tarafında zaten tavana indirilir). Sistem rolü tavana tabi değildir (K6).
    /// </summary>
    private async Task EnsureWithinLimitsAsync(
        TenantContext tenant,
        Role role,
        IReadOnlyDictionary<string, RecordScope> overrides,
        RecordScope? previousScope,
        IReadOnlyDictionary<string, RecordScope>? previousOverrides,
        CancellationToken cancellationToken)
    {
        if (role.IsSystem)
        {
            return;
        }

        var limits = await scopeLimits.GetAsync(tenant.TenantId, cancellationToken);
        if (limits.Count == 0)
        {
            return;
        }

        var labels = scopeTypes.All().ToDictionary(t => t.EntityKey, t => t.Label, StringComparer.Ordinal);
        var exceeded = new List<string>();
        foreach (var (entityKey, limit) in limits.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            var effective = overrides.TryGetValue(entityKey, out var wanted) ? wanted : role.Scope;
            if (previousScope is { } scopeBefore && previousOverrides is not null
                && (previousOverrides.TryGetValue(entityKey, out var old) ? old : scopeBefore) == effective)
            {
                continue;
            }

            if (!RecordScopeRules.Covers(limit.MaxScope, effective))
            {
                exceeded.Add($"{labels.GetValueOrDefault(entityKey, entityKey)} (en fazla: {ScopeName(limit.MaxScope)})");
            }
        }

        if (exceeded.Count > 0)
        {
            throw new RoleConflictException(
                $"Platform bu firma için kayıt görünürlüğünü sınırlamış; '{role.Name}' rolünün kapsamı şu türlerde sınırı aşıyor: "
                + $"{string.Join(", ", exceeded)}. Kapsamı daraltın ya da türe özel bir kapsam seçin.");
        }
    }

    /// <summary>
    /// İşlem başına düzey hücrelerini doğrular: bilinen, kapsamı ayarlanabilen kayıt türü (alt kayıt türleri ve kapsam kullanmayanlar
    /// listede yoktur), güncelleme/silme/atama işlemi, tanımlı kapsam, (tür, işlem) başına tek hücre. Sistem rolünde hücre tutulmaz.
    /// </summary>
    private Dictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope> NormalizeCells(
        Role role, IReadOnlyList<RoleOperationScope>? requested)
    {
        var result = new Dictionary<(string, RecordScopeOperation), RecordScope>();
        if (requested is null || requested.Count == 0)
        {
            return result;
        }

        if (role.IsSystem)
        {
            throw new RoleConflictException($"'{role.Name}' sistem rolüdür; işlem başına erişim düzeyi verilemez.");
        }

        var known = scopeTypes.All().Select(t => t.EntityKey).ToHashSet(StringComparer.Ordinal);
        foreach (RoleOperationScope cell in requested)
        {
            if (cell is null || !known.Contains(cell.EntityKey ?? string.Empty))
            {
                throw new ArgumentException($"Kapsamı ayarlanamayan ya da bilinmeyen kayıt türü: '{cell?.EntityKey}'.", "operationScopes");
            }

            if (cell.Operation is not (RecordScopeOperation.Update or RecordScopeOperation.Delete or RecordScopeOperation.Assign))
            {
                throw new ArgumentException("Erişim düzeyi yalnızca güncelleme, silme ve atama için tanımlanır.", "operationScopes");
            }

            if (!Enum.IsDefined(cell.Scope))
            {
                throw new ArgumentException("Geçersiz kayıt kapsamı.", "operationScopes");
            }

            if (!result.TryAdd((cell.EntityKey!, cell.Operation), cell.Scope))
            {
                throw new ArgumentException($"'{cell.EntityKey}' türünde aynı işlem için birden çok düzey verildi.", "operationScopes");
            }
        }

        return result;
    }

    /// <summary>Hücrenin düzeyi rolün o türdeki okuma düzeyini (tür istisnası, yoksa rol kapsamı) aşamaz; karşılaştırılamayan da reddedilir.</summary>
    private static void EnsureCellsWithinRead(
        Role role,
        IReadOnlyDictionary<string, RecordScope> overrides,
        IReadOnlyDictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope> cells)
    {
        foreach (var ((entityKey, _), cellScope) in cells.OrderBy(c => c.Key.EntityKey, StringComparer.Ordinal))
        {
            RecordScope read = overrides.TryGetValue(entityKey, out var overridden) ? overridden : role.Scope;
            if (!RecordScopeRules.Covers(read, cellScope))
            {
                throw new ArgumentException(
                    $"'{entityKey}' türündeki işlem düzeyi ({ScopeName(cellScope)}) okuma düzeyinden ({ScopeName(read)}) geniş ya da onunla "
                    + "karşılaştırılamaz olamaz; önce okuma düzeyini genişletin ya da işlem düzeyini daraltın.",
                    "operationScopes");
            }
        }
    }

    /// <summary>Yeni, değişen ya da kaldırılan her hücre, işlemi yapanın kapsamıyla sınırlıdır (yönetici hariç).</summary>
    private async Task EnsureActorMayGrantCellsAsync(
        Guid? actingMembershipId,
        IReadOnlyDictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope> cells,
        IReadOnlyDictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope>? previous,
        Role role,
        IReadOnlyDictionary<string, RecordScope> overrides,
        CancellationToken cancellationToken)
    {
        foreach (var key in cells.Keys.Concat(previous?.Keys ?? []).Distinct())
        {
            var hasNew = cells.TryGetValue(key, out var wanted);
            var hasOld = previous is not null && previous.TryGetValue(key, out var old);
            if (hasNew && hasOld && wanted == previous![key])
            {
                continue;
            }

            if (hasNew)
            {
                await EnsureActorMayGrantScopeAsync(actingMembershipId, wanted, cancellationToken);
            }

            if (hasOld)
            {
                await EnsureActorMayGrantScopeAsync(actingMembershipId, previous![key], cancellationToken);
            }

            if (!hasNew)
            {
                // Hücre kaldırılınca işlem bir üst düzeye düşer (atamada güncelleme hücresi, yoksa okuma düzeyi). Dar bir hücreyi
                // silmek yetkiyi genişletir; işlemi yapan o düzeyi de verebilmelidir.
                RecordScope fallback = key.Operation == RecordScopeOperation.Assign
                    && cells.TryGetValue((key.EntityKey, RecordScopeOperation.Update), out var updateCell)
                        ? updateCell
                        : overrides.TryGetValue(key.EntityKey, out var overridden) ? overridden : role.Scope;
                await EnsureActorMayGrantScopeAsync(actingMembershipId, fallback, cancellationToken);
            }
        }
    }

    /// <summary>Platform tavanı hücreye de uygulanır (tür başına tek tavan, bütün işlemler); yalnızca bu istekte değişen hücreler denetlenir.</summary>
    private async Task EnsureCellsWithinLimitsAsync(
        TenantContext tenant,
        Role role,
        IReadOnlyDictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope> cells,
        IReadOnlyDictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope>? previous,
        CancellationToken cancellationToken)
    {
        if (role.IsSystem || cells.Count == 0)
        {
            return;
        }

        var limits = await scopeLimits.GetAsync(tenant.TenantId, cancellationToken);
        if (limits.Count == 0)
        {
            return;
        }

        var labels = scopeTypes.All().ToDictionary(t => t.EntityKey, t => t.Label, StringComparer.Ordinal);
        var exceeded = new List<string>();
        foreach (var (key, cellScope) in cells.OrderBy(c => c.Key.EntityKey, StringComparer.Ordinal).ThenBy(c => c.Key.Operation))
        {
            if (!limits.TryGetValue(key.EntityKey, out var limit)
                || (previous is not null && previous.TryGetValue(key, out var old) && old == cellScope))
            {
                continue;
            }

            if (!RecordScopeRules.Covers(limit.MaxScope, cellScope))
            {
                exceeded.Add($"{labels.GetValueOrDefault(key.EntityKey, key.EntityKey)} (en fazla: {ScopeName(limit.MaxScope)})");
            }
        }

        if (exceeded.Count > 0)
        {
            throw new RoleConflictException(
                $"Platform bu firma için kayıt görünürlüğünü sınırlamış; '{role.Name}' rolünün işlem düzeyi şu türlerde sınırı aşıyor: "
                + $"{string.Join(", ", exceeded.Distinct())}. Düzeyi daraltın.");
        }
    }

    private async Task<Dictionary<Guid, List<RoleOperationScope>>> CellsByRoleAsync(
        IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken)
    {
        if (roleIds.Count == 0)
        {
            return [];
        }

        var rows = await db.RoleScopeOperationOverrides.AsNoTracking()
            .Where(o => roleIds.Contains(o.RoleId))
            .Select(o => new { o.RoleId, o.EntityKey, o.Operation, o.Scope })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(o => o.RoleId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(o => o.EntityKey, StringComparer.Ordinal).ThenBy(o => o.Operation)
                    .Select(o => new RoleOperationScope(o.EntityKey, o.Operation, o.Scope)).ToList());
    }

    private static List<RoleOperationScope> ToCellList(IReadOnlyDictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope> cells) =>
        [.. cells.OrderBy(c => c.Key.EntityKey, StringComparer.Ordinal).ThenBy(c => c.Key.Operation)
            .Select(c => new RoleOperationScope(c.Key.EntityKey, c.Key.Operation, c.Value))];

    private static string ScopeName(RecordScope scope) => scope switch
    {
        RecordScope.All => "Tüm kayıtlar",
        RecordScope.UnitAndBelow => "Departmanın ve alt departmanların kayıtları",
        RecordScope.Unit => "Departmanın kayıtları",
        RecordScope.Team => "Ekibinin kayıtları",
        RecordScope.Own => "Yalnızca kendi kayıtları",
        _ => scope.ToString(),
    };

    private async Task<Dictionary<Guid, Dictionary<string, RecordScope>>> OverridesByRoleAsync(
        IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken)
    {
        if (roleIds.Count == 0)
        {
            return new Dictionary<Guid, Dictionary<string, RecordScope>>();
        }

        var rows = await db.RoleScopeOverrides.AsNoTracking()
            .Where(o => roleIds.Contains(o.RoleId))
            .Select(o => new { o.RoleId, o.EntityKey, o.Scope })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(o => o.RoleId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(o => o.EntityKey, StringComparer.Ordinal).ToDictionary(o => o.EntityKey, o => o.Scope, StringComparer.Ordinal));
    }

    private async Task<MembershipAccess> GetActorAccessAsync(Guid actingMembershipId, CancellationToken cancellationToken) =>
        await membershipPermissions.GetAsync(
            actingMembershipId, await entitlements.GetEnabledAsync(RequireTenant().TenantId, cancellationToken), cancellationToken);

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan roller yönetilemez.");

    // Üyelikler platform tablolarındadır (ADR-0020); atamadan önce üyeliğin bu tenant'a ait olduğu açıkça denetlenir.
    private Task<bool> MembershipBelongsToTenantAsync(Guid membershipId, Guid tenantId, CancellationToken cancellationToken) =>
        db.Memberships.AnyAsync(m => m.Id == membershipId && m.TenantId == tenantId, cancellationToken);

    private void EnsureKnownPermissions(Role role)
    {
        var unknown = role.Permissions.Where(p => !catalog.ContainsPermission(p)).ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException($"Bilinmeyen izin: {string.Join(", ", unknown)}.", "permissions");
        }
    }

    private async Task EnsureUniqueNameAsync(string name, Guid? exceptRoleId, CancellationToken cancellationToken)
    {
        if (await db.Roles.AnyAsync(r => r.Name == name && r.Id != exceptRoleId, cancellationToken))
        {
            throw new ArgumentException($"Bu adda bir rol zaten var: '{name}'.", nameof(name));
        }
    }

    private void AuditRole(TenantContext tenant, Guid roleId, AuditAction action, JsonObject? before, JsonObject? after) =>
        Audit(tenant, RoleEntityKey, roleId, action, before, after);

    private void Audit(TenantContext tenant, string entityKey, Guid recordId, AuditAction action, JsonObject? before, JsonObject? after) =>
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            entityKey,
            recordId,
            action,
            RecordDiff.Compute(before, after),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString()));

    private static JsonObject Snapshot(
        Role role,
        IReadOnlyDictionary<string, RecordScope>? overrides = null,
        IReadOnlyDictionary<(string EntityKey, RecordScopeOperation Operation), RecordScope>? cells = null)
    {
        var snapshot = SnapshotBase(role, overrides);
        if (cells is { Count: > 0 })
        {
            // Hücresiz rolde alan yazılmaz: eski denetim kayıtları ve hücresiz rollerin farkı değişmez.
            snapshot["operationScopes"] = new JsonArray([.. cells
                .OrderBy(c => c.Key.EntityKey, StringComparer.Ordinal).ThenBy(c => c.Key.Operation)
                .Select(c => JsonValue.Create($"{c.Key.EntityKey} / {c.Key.Operation}: {ScopeName(c.Value)}"))]);
        }

        return snapshot;
    }

    private static JsonObject SnapshotBase(Role role, IReadOnlyDictionary<string, RecordScope>? overrides) => new()
    {
        ["name"] = role.Name,
        ["isSystem"] = role.IsSystem,
        ["permissions"] = new JsonArray([.. role.Permissions.Select(p => JsonValue.Create(p))]),
        ["scope"] = role.Scope.ToString(),
        ["assignLevel"] = role.AssignLevel.ToString(),
        ["hideOutOfScopeShared"] = role.HideOutOfScopeShared,
        ["scopeOverrides"] = new JsonArray([.. (overrides ?? new Dictionary<string, RecordScope>())
            .OrderBy(o => o.Key, StringComparer.Ordinal)
            .Select(o => JsonValue.Create($"{o.Key}: {ScopeName(o.Value)}"))]),
    };

    private static JsonArray RoleNames(IEnumerable<Guid> roleIds, IReadOnlyDictionary<Guid, string> names) =>
        new([.. roleIds.Select(id => names.GetValueOrDefault(id, id.ToString())).Order(StringComparer.Ordinal).Select(n => JsonValue.Create(n))]);

    private static RoleSummary ToSummary(
        Role role, IReadOnlyDictionary<string, RecordScope>? overrides = null, IReadOnlyList<RoleOperationScope>? cells = null) =>
        new(role.Id, role.Name, role.Permissions, role.IsSystem)
        {
            Scope = role.Scope,
            AssignLevel = role.AssignLevel,
            HideOutOfScopeShared = role.HideOutOfScopeShared,
            ScopeOverrides = overrides ?? new Dictionary<string, RecordScope>(),
            OperationScopes = cells ?? [],
        };
}

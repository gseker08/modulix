using System.Data;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Users;

/// <summary>
/// Doğrudan yönetici ataması (ADR-0070). Üyelikler platform tablosundadır (RLS dışı): tenant'a aitlik burada açıkça denetlenir;
/// başka tenant'ın üyeliği "bulunamadı" sayılır. Döngü denetimi ve yazma serileştirilebilir işlemde yapılır (iki eşzamanlı
/// atama birlikte döngü oluşturamaz). Denetim kaydı <c>core.membership</c> üzerinde <c>manager</c> alanı olarak yazılır
/// (atama = set, kaldırma = clear).
/// </summary>
internal sealed class ManagerAssignmentService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IMembershipScope memberScope,
    IAuditWriter audit) : IManagerAssignmentService
{
    public async Task<ManagerAssignmentResult> SetAsync(Guid membershipId, Guid? managerMembershipId, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();

        Membership? membership = await FindAsync(tenant, membershipId, cancellationToken);
        if (membership is null)
        {
            return ManagerAssignmentResult.MembershipNotFound;
        }

        // Yöneticinin hesabını yalnızca yönetici değiştirebilir: aksi halde izin sahibi biri kendini yöneticinin yöneticisi yapıp
        // kayıtlarını okuyabilirdi.
        if (await IsAdministratorAsync(membershipId, cancellationToken) && !await IsAdministratorAsync(tenant.MembershipId, cancellationToken))
        {
            throw new UserAdministrationException(UserAdministrationError.AdministratorRequired, AdministratorGuard.AdministratorRequiredMessage);
        }

        if (managerMembershipId is null)
        {
            return await ClearAsync(tenant, membershipId, cancellationToken);
        }

        Guid managerId = managerMembershipId.Value;
        if (managerId == membershipId)
        {
            return ManagerAssignmentResult.Self;
        }

        Membership? manager = await FindAsync(tenant, managerId, cancellationToken);
        if (manager is null)
        {
            return ManagerAssignmentResult.ManagerNotFound;
        }

        if (manager.Status != MembershipStatus.Active)
        {
            return ManagerAssignmentResult.ManagerInactive;
        }

        if (membership.Status != MembershipStatus.Active)
        {
            return ManagerAssignmentResult.SubjectInactive;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        // Zincir yöneticiden yukarı tam yürünür: atanan üyeliğe ulaşılırsa döngüdür. Ziyaret kümesi bozuk veriye karşı sonsuz döngüyü keser.
        Dictionary<Guid, Guid> parents = await db.MembershipManagers.AsNoTracking()
            .Where(mm => mm.TenantId == tenant.TenantId)
            .ToDictionaryAsync(mm => mm.MembershipId, mm => mm.ManagerMembershipId, cancellationToken);
        var visited = new HashSet<Guid>();
        Guid? current = managerId;
        while (current is { } node && visited.Add(node))
        {
            if (node == membershipId)
            {
                return ManagerAssignmentResult.Cycle;
            }

            current = parents.TryGetValue(node, out Guid up) ? up : null;
        }

        MembershipManager? link = await db.MembershipManagers.SingleOrDefaultAsync(mm => mm.MembershipId == membershipId, cancellationToken);
        Guid? before = link?.ManagerMembershipId;
        if (before == managerId)
        {
            return ManagerAssignmentResult.Ok;
        }

        if (link is null)
        {
            db.MembershipManagers.Add(new MembershipManager(membershipId, managerId));
        }
        else
        {
            link.ChangeManager(managerId);
        }

        Audit(tenant, membershipId, before, managerId);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ManagerAssignmentResult.Ok;
    }

    public async Task<IReadOnlyList<ManagerReport>?> GetReportsAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindAsync(tenant, membershipId, cancellationToken) is null)
        {
            return null;
        }

        return await (
            from link in db.MembershipManagers.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on new { link.TenantId, Id = link.MembershipId } equals new { membership.TenantId, membership.Id }
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where link.ManagerMembershipId == membershipId && membership.Status != MembershipStatus.Support
            orderby user.DisplayName
            select new ManagerReport(membership.Id, user.DisplayName, user.Email ?? string.Empty, membership.Status))
            .ToListAsync(cancellationToken);
    }

    private async Task<ManagerAssignmentResult> ClearAsync(TenantContext tenant, Guid membershipId, CancellationToken cancellationToken)
    {
        MembershipManager? link = await db.MembershipManagers.SingleOrDefaultAsync(mm => mm.MembershipId == membershipId, cancellationToken);
        if (link is not null)
        {
            Audit(tenant, membershipId, link.ManagerMembershipId, null);
            db.MembershipManagers.Remove(link);
            await db.SaveChangesAsync(cancellationToken);
        }

        return ManagerAssignmentResult.Ok;
    }

    // Aynı tenant'ın, destek erişimi olmayan ve işlemi yapanın kapsamındaki üyeliği; değilse null.
    private async Task<Membership?> FindAsync(TenantContext tenant, Guid membershipId, CancellationToken cancellationToken)
    {
        Membership? membership = await db.Memberships.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Id == membershipId && m.TenantId == tenant.TenantId && m.Status != MembershipStatus.Support, cancellationToken);
        return membership is not null && await memberScope.CanManageAsync(membershipId, cancellationToken) ? membership : null;
    }

    private Task<bool> IsAdministratorAsync(Guid membershipId, CancellationToken cancellationToken) =>
        (from assignment in db.MembershipRoles
         join role in db.Roles on assignment.RoleId equals role.Id
         where assignment.MembershipId == membershipId && role.IsSystem
         select assignment.Id)
        .AnyAsync(cancellationToken);

    private void Audit(TenantContext tenant, Guid membershipId, Guid? before, Guid? after) =>
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            RoleService.MembershipEntityKey,
            membershipId,
            AuditAction.Updated,
            RecordDiff.Compute(
                new JsonObject { ["manager"] = before?.ToString() },
                new JsonObject { ["manager"] = after?.ToString() }),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString()));

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan yönetici atanamaz.");
}

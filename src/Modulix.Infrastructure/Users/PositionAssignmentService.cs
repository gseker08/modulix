using System.Data;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Users;

/// <summary>
/// Pozisyon ataması (ADR-0071). Üyelikler platform tablosundadır (RLS dışı): tenant'a aitlik açıkça denetlenir. Yazma
/// serileştirilebilir işlemde yapılır; 1205 bir kez yeniden denenir. Denetim kaydı <c>core.membership</c> üzerinde
/// <c>position</c> alanı olarak yazılır.
/// </summary>
internal sealed class PositionAssignmentService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IMembershipScope memberScope,
    IAuditWriter audit) : IPositionAssignmentService
{
    public async Task<PositionAssignmentResult> SetAsync(Guid membershipId, Guid? positionId, CancellationToken cancellationToken)
    {
        TenantContext tenant = tenantAccessor.Current
            ?? throw new InvalidOperationException("Aktif tenant olmadan pozisyon atanamaz.");

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await SetCoreAsync(tenant, membershipId, positionId, cancellationToken);
            }
            catch (Exception exception) when (IsDeadlockVictim(exception))
            {
                db.ChangeTracker.Clear();
                if (attempt >= 2)
                {
                    return PositionAssignmentResult.Conflict;
                }
            }
        }
    }

    private async Task<PositionAssignmentResult> SetCoreAsync(
        TenantContext tenant, Guid membershipId, Guid? positionId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        Membership? membership = await db.Memberships.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Id == membershipId && m.TenantId == tenant.TenantId, cancellationToken);
        if (membership is null || !await memberScope.CanManageAsync(membershipId, cancellationToken))
        {
            return PositionAssignmentResult.MembershipNotFound;
        }

        if (membership.Status == MembershipStatus.Support)
        {
            return PositionAssignmentResult.SupportMembership;
        }

        // Yönetici rollü üyenin pozisyonunu yalnızca yönetici değiştirebilir (yönetici atamasındaki kuralın aynısı).
        bool callerIsAdministrator = await PositionChain.IsAdministratorAsync(db, tenant.MembershipId, cancellationToken);
        if (!callerIsAdministrator && await PositionChain.IsAdministratorAsync(db, membershipId, cancellationToken))
        {
            throw new UserAdministrationException(UserAdministrationError.AdministratorRequired, AdministratorGuard.AdministratorRequiredMessage);
        }

        MembershipPosition? link = await db.MembershipPositions.SingleOrDefaultAsync(
            mp => mp.TenantId == tenant.TenantId && mp.MembershipId == membershipId, cancellationToken);
        Guid? before = link?.PositionId;

        if (positionId is null)
        {
            if (link is not null)
            {
                Audit(tenant, membershipId, before, null);
                db.MembershipPositions.Remove(link);
                await db.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return PositionAssignmentResult.Ok;
        }

        Guid targetId = positionId.Value;
        Position? target = await db.Positions.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == targetId && p.TenantId == tenant.TenantId, cancellationToken);
        if (target is null)
        {
            return PositionAssignmentResult.PositionNotFound;
        }

        if (before == targetId)
        {
            return PositionAssignmentResult.Ok;
        }

        if (membership.Status != MembershipStatus.Active)
        {
            return PositionAssignmentResult.SubjectInactive;
        }

        if (!target.IsActive)
        {
            return PositionAssignmentResult.PositionInactive;
        }

        // Yetki yükseltme koruması: yönetici olmayan, kendini ya da kendi pozisyonunu kapsayan bir pozisyon zincirinin altına
        // üye koyamaz; yoksa üyenin kayıtlarını okuyabilirdi. Kendi pozisyonunu değiştirmek de aynı nedenle yöneticiye aittir.
        if (!callerIsAdministrator)
        {
            if (membershipId == tenant.MembershipId)
            {
                return PositionAssignmentResult.ElevationDenied;
            }

            Guid? callerPosition = await db.MembershipPositions.AsNoTracking()
                .Where(mp => mp.TenantId == tenant.TenantId && mp.MembershipId == tenant.MembershipId)
                .Select(mp => (Guid?)mp.PositionId)
                .SingleOrDefaultAsync(cancellationToken);
            if (callerPosition is { } caller)
            {
                Dictionary<Guid, Guid?> parents = await db.Positions.AsNoTracking()
                    .Where(p => p.TenantId == tenant.TenantId)
                    .ToDictionaryAsync(p => p.Id, p => p.ParentPositionId, cancellationToken);
                if (PositionChain.Upwards(parents, targetId).Contains(caller))
                {
                    return PositionAssignmentResult.ElevationDenied;
                }
            }
        }

        if (link is null)
        {
            db.MembershipPositions.Add(new MembershipPosition(membershipId, targetId));
        }
        else
        {
            link.ChangePosition(targetId);
        }

        Audit(tenant, membershipId, before, targetId);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PositionAssignmentResult.Ok;
    }

    private static bool IsDeadlockVictim(Exception exception)
    {
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqlException { Number: 1205 })
            {
                return true;
            }
        }

        return false;
    }

    private void Audit(TenantContext tenant, Guid membershipId, Guid? before, Guid? after) =>
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            RoleService.MembershipEntityKey,
            membershipId,
            AuditAction.Updated,
            RecordDiff.Compute(
                new JsonObject { ["position"] = before?.ToString() },
                new JsonObject { ["position"] = after?.ToString() }),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString()));
}

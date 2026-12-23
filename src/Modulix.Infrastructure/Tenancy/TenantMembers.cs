using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;

namespace Modulix.Infrastructure.Tenancy;

internal sealed class TenantMembers(ModulixDbContext db, ITenantContextAccessor tenant, ITenantScopeFactory tenantScopes) : ITenantMembers
{
    public async Task<IReadOnlyList<TenantMember>> ListActiveAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return [];
        }

        return await (
            from membership in db.Memberships.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.TenantId == current.TenantId && membership.Status == MembershipStatus.Active
            orderby user.DisplayName
            select new TenantMember(user.Id, user.DisplayName))
            .ToListAsync(cancellationToken);
    }

    public Task<bool> IsActiveMemberAsync(Guid userId, CancellationToken cancellationToken) =>
        tenant.Current is { } current
            ? db.Memberships.AsNoTracking().AnyAsync(
                m => m.TenantId == current.TenantId && m.UserId == userId && m.Status == MembershipStatus.Active, cancellationToken)
            : Task.FromResult(false);

    public async Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permission);
        if (tenant.Current is not { } current)
        {
            return false;
        }

        Guid? membershipId = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == current.TenantId && m.UserId == userId && m.Status == MembershipStatus.Active)
            .Select(m => (Guid?)m.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (membershipId is not { } id)
        {
            return false;
        }

        // İzin, kişinin kendi kimliğiyle açılan ayrı kapsamda sorulur; çağıranın sistem kimliği (olay aboneliği) karışmaz.
        await using AsyncServiceScope scope = tenantScopes.Create(new TenantContext(current.TenantId, userId, id));
        return await scope.ServiceProvider.GetRequiredService<ICurrentAccess>().HasPermissionAsync(permission, cancellationToken);
    }
}

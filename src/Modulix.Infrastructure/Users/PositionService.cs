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
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Users;

/// <summary>
/// Pozisyon ağacı yönetimi (ADR-0071). Döngü, ad çakışması ve sınır denetimi serileştirilebilir işlemde yapılır (iki eşzamanlı
/// taşıma birlikte döngü oluşturamaz); 1205 bir kez yeniden denenir, sonra <see cref="PositionStatus.SerializationConflict"/>.
/// Pozisyonlar tenant tablosudur (RLS ve query filter); yine de TenantId açıkça süzülür.
/// </summary>
internal sealed class PositionService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IAuditWriter audit) : IPositionService
{
    /// <summary>Firma başına en çok pozisyon sayısı.</summary>
    public const int MaxPositions = 2000;

    public const string EntityKey = "core.position";

    private const int MaxNameLength = 200;

    public async Task<IReadOnlyList<PositionDto>> ListAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Dictionary<Guid, int> counts = await MemberCountsAsync(tenant, cancellationToken);
        List<Position> positions = await db.Positions.AsNoTracking()
            .Where(p => p.TenantId == tenant.TenantId)
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);
        return positions.Select(p => ToDto(p, counts)).ToList();
    }

    public Task<PositionResult> CreateAsync(SavePositionRequest request, CancellationToken cancellationToken) =>
        RunAsync(tenant => CreateCoreAsync(tenant, request, cancellationToken));

    public Task<PositionResult> UpdateAsync(Guid id, SavePositionRequest request, CancellationToken cancellationToken) =>
        RunAsync(tenant => UpdateCoreAsync(tenant, id, request, cancellationToken));

    public Task<PositionResult> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        RunAsync(tenant => DeleteCoreAsync(tenant, id, cancellationToken));

    public async Task<IReadOnlyList<PositionMemberDto>?> GetMembersAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (!await db.Positions.AsNoTracking().AnyAsync(p => p.Id == id && p.TenantId == tenant.TenantId, cancellationToken))
        {
            return null;
        }

        return await (
            from link in db.MembershipPositions.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on new { link.TenantId, Id = link.MembershipId } equals new { membership.TenantId, membership.Id }
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where link.TenantId == tenant.TenantId && link.PositionId == id && membership.Status != MembershipStatus.Support
            orderby user.DisplayName
            select new PositionMemberDto(membership.Id, user.DisplayName, user.Email ?? string.Empty, membership.Status))
            .ToListAsync(cancellationToken);
    }

    // 1205 (kilit çakışması) bir kez yeniden denenir; geri alınan işlemin bekleyen kayıtları izleyiciden atılır.
    private async Task<PositionResult> RunAsync(Func<TenantContext, Task<PositionResult>> operation)
    {
        TenantContext tenant = RequireTenant();
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await operation(tenant);
            }
            catch (Exception exception) when (IsDeadlockVictim(exception))
            {
                db.ChangeTracker.Clear();
                if (attempt >= 2)
                {
                    return new PositionResult(PositionStatus.SerializationConflict);
                }
            }
            catch (DbUpdateException exception) when (IsDuplicateKey(exception))
            {
                db.ChangeTracker.Clear();
                return new PositionResult(PositionStatus.NameConflict);
            }
        }
    }

    private async Task<PositionResult> CreateCoreAsync(TenantContext tenant, SavePositionRequest request, CancellationToken cancellationToken)
    {
        string name = (request.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > MaxNameLength)
        {
            return new PositionResult(PositionStatus.InvalidName);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        Dictionary<Guid, Guid?> parents = await LoadParentsAsync(tenant, cancellationToken);
        if (parents.Count >= MaxPositions)
        {
            return new PositionResult(PositionStatus.Limit);
        }

        if (request.ParentPositionId is { } parentId && !parents.ContainsKey(parentId))
        {
            return new PositionResult(PositionStatus.ParentNotFound);
        }

        if (await NameTakenAsync(tenant, request.ParentPositionId, name, null, cancellationToken))
        {
            return new PositionResult(PositionStatus.NameConflict);
        }

        var position = new Position(name, request.ParentPositionId);
        db.Positions.Add(position);
        audit.Add(Audit(tenant, position.Id, AuditAction.Created, null, Snapshot(position)));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PositionResult(PositionStatus.Ok, ToDto(position, new Dictionary<Guid, int>()));
    }

    private async Task<PositionResult> UpdateCoreAsync(TenantContext tenant, Guid id, SavePositionRequest request, CancellationToken cancellationToken)
    {
        string name = (request.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > MaxNameLength)
        {
            return new PositionResult(PositionStatus.InvalidName);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        Position? position = await db.Positions.SingleOrDefaultAsync(p => p.Id == id && p.TenantId == tenant.TenantId, cancellationToken);
        if (position is null)
        {
            return new PositionResult(PositionStatus.NotFound);
        }

        if (position.Version != request.Version)
        {
            return new PositionResult(PositionStatus.VersionConflict);
        }

        JsonObject before = Snapshot(position);
        Guid? newParent = request.ParentPositionId;
        if (newParent != position.ParentPositionId)
        {
            PositionStatus? moveError = await ValidateMoveAsync(tenant, position, newParent, cancellationToken);
            if (moveError is { } error)
            {
                return new PositionResult(error);
            }
        }

        if ((name != position.Name || newParent != position.ParentPositionId)
            && await NameTakenAsync(tenant, newParent, name, id, cancellationToken))
        {
            return new PositionResult(PositionStatus.NameConflict);
        }

        bool changed = false;
        if (name != position.Name)
        {
            position.Rename(name);
            changed = true;
        }

        if (newParent != position.ParentPositionId)
        {
            position.MoveTo(newParent);
            changed = true;
        }

        if (request.IsActive != position.IsActive)
        {
            position.SetActive(request.IsActive);
            changed = true;
        }

        if (changed)
        {
            audit.Add(Audit(tenant, id, AuditAction.Updated, before, Snapshot(position)));
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        Dictionary<Guid, int> counts = await MemberCountsAsync(tenant, cancellationToken);
        return new PositionResult(PositionStatus.Ok, ToDto(position, counts));
    }

    // Taşıma: üst pozisyon var olmalı, kendisi ve döngü olmamalı, yönetici olmayan işlemci için yükseltme koruması (K7 eşdeğeri).
    private async Task<PositionStatus?> ValidateMoveAsync(TenantContext tenant, Position position, Guid? newParent, CancellationToken cancellationToken)
    {
        if (newParent is null)
        {
            return await CallerIsInSubtreeAsync(tenant, position.Id, null, cancellationToken) ? PositionStatus.ElevationDenied : null;
        }

        Guid parentId = newParent.Value;
        if (parentId == position.Id)
        {
            return PositionStatus.SelfParent;
        }

        Dictionary<Guid, Guid?> parents = await LoadParentsAsync(tenant, cancellationToken);
        if (!parents.ContainsKey(parentId))
        {
            return PositionStatus.ParentNotFound;
        }

        // Yeni üstten yukarı tam yürünür: taşınan pozisyona ulaşılırsa döngüdür.
        foreach (Guid node in PositionChain.Upwards(parents, parentId))
        {
            if (node == position.Id)
            {
                return PositionStatus.Cycle;
            }
        }

        return await CallerIsInSubtreeAsync(tenant, position.Id, parentId, cancellationToken) ? PositionStatus.ElevationDenied : null;
    }

    // Yönetici olmayan işlemcinin pozisyonu taşınan alt ağaçta ya da yeni üstün atası/kendisi ise taşıma reddedilir.
    private async Task<bool> CallerIsInSubtreeAsync(TenantContext tenant, Guid movedId, Guid? newParent, CancellationToken cancellationToken)
    {
        if (await PositionChain.IsAdministratorAsync(db, tenant.MembershipId, cancellationToken))
        {
            return false;
        }

        Guid? callerPosition = await db.MembershipPositions.AsNoTracking()
            .Where(mp => mp.TenantId == tenant.TenantId && mp.MembershipId == tenant.MembershipId)
            .Select(mp => (Guid?)mp.PositionId)
            .SingleOrDefaultAsync(cancellationToken);
        if (callerPosition is not { } caller)
        {
            return false;
        }

        Dictionary<Guid, Guid?> parents = await LoadParentsAsync(tenant, cancellationToken);
        if (PositionChain.Upwards(parents, caller).Contains(movedId))
        {
            return true;
        }

        return newParent is { } target && PositionChain.Upwards(parents, target).Contains(caller);
    }

    private async Task<PositionResult> DeleteCoreAsync(TenantContext tenant, Guid id, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        Position? position = await db.Positions.SingleOrDefaultAsync(p => p.Id == id && p.TenantId == tenant.TenantId, cancellationToken);
        if (position is null)
        {
            return new PositionResult(PositionStatus.NotFound);
        }

        bool hasChildren = await db.Positions.AnyAsync(p => p.TenantId == tenant.TenantId && p.ParentPositionId == id, cancellationToken);
        bool hasMembers = await db.MembershipPositions.AnyAsync(mp => mp.TenantId == tenant.TenantId && mp.PositionId == id, cancellationToken);
        if (hasChildren || hasMembers)
        {
            return new PositionResult(PositionStatus.NonEmpty);
        }

        audit.Add(Audit(tenant, id, AuditAction.Deleted, Snapshot(position), null));
        db.Positions.Remove(position);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PositionResult(PositionStatus.Ok);
    }

    private Task<Dictionary<Guid, Guid?>> LoadParentsAsync(TenantContext tenant, CancellationToken cancellationToken) =>
        db.Positions.AsNoTracking()
            .Where(p => p.TenantId == tenant.TenantId)
            .ToDictionaryAsync(p => p.Id, p => p.ParentPositionId, cancellationToken);

    private Task<bool> NameTakenAsync(TenantContext tenant, Guid? parentId, string name, Guid? exceptId, CancellationToken cancellationToken) =>
        db.Positions.AsNoTracking().AnyAsync(
            p => p.TenantId == tenant.TenantId && p.ParentPositionId == parentId && p.Name == name && p.Id != exceptId,
            cancellationToken);

    // Destek erişimi üyelikleri sayıma girmez (ADR-0028).
    private async Task<Dictionary<Guid, int>> MemberCountsAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        var rows = await (
            from link in db.MembershipPositions.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on new { link.TenantId, Id = link.MembershipId } equals new { membership.TenantId, membership.Id }
            where link.TenantId == tenant.TenantId && membership.Status != MembershipStatus.Support
            group link by link.PositionId into g
            select new { PositionId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.PositionId, r => r.Count);
    }

    private static PositionDto ToDto(Position p, IReadOnlyDictionary<Guid, int> counts) =>
        new(p.Id, p.ParentPositionId, p.Name, p.IsActive, counts.TryGetValue(p.Id, out int count) ? count : 0, p.Version);

    private static JsonObject Snapshot(Position p) => new()
    {
        ["name"] = p.Name,
        ["parentPositionId"] = p.ParentPositionId?.ToString(),
        ["isActive"] = p.IsActive,
    };

    private static AuditEntry Audit(TenantContext tenant, Guid id, AuditAction action, JsonObject? before, JsonObject? after) =>
        new(
            tenant.TenantId,
            tenant.UserId,
            EntityKey,
            id,
            action,
            RecordDiff.Compute(before, after),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString());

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

    private static bool IsDuplicateKey(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan pozisyon yönetilemez.");
}

/// <summary>Pozisyon ağacı yardımcıları (zincir yürüyüşü, yönetici tespiti); iki pozisyon servisi paylaşır.</summary>
internal static class PositionChain
{
    /// <summary>Pozisyondan köke kadar (kendisi dahil) zincir; ziyaret kümesi bozuk veriye karşı sonsuz döngüyü keser.</summary>
    public static List<Guid> Upwards(IReadOnlyDictionary<Guid, Guid?> parents, Guid start)
    {
        var chain = new List<Guid>();
        var visited = new HashSet<Guid>();
        Guid? current = start;
        while (current is { } node && visited.Add(node))
        {
            chain.Add(node);
            current = parents.TryGetValue(node, out Guid? up) ? up : null;
        }

        return chain;
    }

    // Sistem Yönetici rolü (ManagerAssignmentService ile aynı tespit).
    public static Task<bool> IsAdministratorAsync(ModulixDbContext db, Guid membershipId, CancellationToken cancellationToken) =>
        (from assignment in db.MembershipRoles
         join role in db.Roles on assignment.RoleId equals role.Id
         where assignment.MembershipId == membershipId && role.IsSystem
         select assignment.Id)
        .AnyAsync(cancellationToken);
}

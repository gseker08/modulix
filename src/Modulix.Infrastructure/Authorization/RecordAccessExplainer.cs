using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

/// <summary>
/// Erişimi denetle (ADR-0069 PR-4a). Hedef kullanıcı için kendi üyeliğinden bir <see cref="TenantContext"/> kurar ve boru hattının
/// kullandığı karar kaynaklarını ona sorar: tür izni (üyeliğin rolleri), şirket kapsamı, sahip kümesi (<see cref="IDataScopeService"/>),
/// paylaşım (<see cref="IRecordShareResolver"/>) ve modül lisansı. Kural kopyası yoktur; yalnızca sorgular ve yazmaz. Kayıt çağırana
/// boru hattından okunur (okunamıyorsa 404); başkasını sorgulamak <c>core.access.check</c> ister.
/// </summary>
internal sealed class RecordAccessExplainer(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IRecordPipeline pipeline,
    IRecordStoreRegistry stores,
    IDataScopeService dataScope,
    ManagerHierarchyScope hierarchy,
    IRecordShareResolver resolver,
    ICurrentAccess currentAccess,
    MembershipPermissions membershipPermissions,
    IModuleEntitlements moduleEntitlements,
    IEntitlementService entitlements,
    IFeatureAccess features,
    IModuleLicense license,
    IMembershipDirectory directory) : IRecordAccessExplainer
{
    private static readonly RecordShareRights[] Order =
    [
        RecordShareRights.Read, RecordShareRights.Update, RecordShareRights.Delete, RecordShareRights.Assign, RecordShareRights.Share,
    ];

    public async Task<RecordResult<RecordAccessReport>> ExplainAsync(
        string entityKey, Guid recordId, Guid? targetUserId, CancellationToken cancellationToken)
    {
        if (tenantAccessor.Current is not { } caller)
        {
            return RecordResult<RecordAccessReport>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        IRecordStore? store = stores.Find(entityKey);
        if (store is null)
        {
            return RecordResult<RecordAccessReport>.Fail(RecordErrorCode.UnknownEntity, ServerMessages.Record.UnknownEntity(entityKey));
        }

        // Paylaşılabilir tür: ana kayıt ve sahip kapsamlı (paylaşım yönetimiyle aynı kural).
        if (store.ScopeEntityKey != store.EntityKey || !store.UsesOwnerScope || !store.SupportsSharing)
        {
            return RecordResult<RecordAccessReport>.Fail(
                RecordErrorCode.ValidationFailed, ServerMessages.RecordShare.NotShareable,
                [new RecordFieldError("entityKey", ServerMessages.RecordShare.NotShareable)]);
        }

        // Kayıt çağırana okunamıyorsa 404 (varlığı sızmaz); okuma boru hattındandır.
        var read = await pipeline.GetAsync(new RecordRef(entityKey, recordId), cancellationToken);
        if (!read.IsSuccess)
        {
            return RecordResult<RecordAccessReport>.Fail(read.Error!);
        }

        RecordData record = read.Value!;
        Guid userId = targetUserId ?? caller.UserId;
        if (userId != caller.UserId && !await currentAccess.HasPermissionAsync(CoreModule.Permissions.CheckAccess, cancellationToken))
        {
            return RecordResult<RecordAccessReport>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.AccessCheck.Denied);
        }

        // Hedef bu tenant'ın etkin üyesi olmalı (destek üyeliği ve başka tenant'ın kullanıcısı hedef olamaz).
        var member = await (from m in db.Memberships.AsNoTracking()
                            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                            where m.TenantId == caller.TenantId && m.UserId == userId && m.Status == MembershipStatus.Active
                            select new { m.Id, u.DisplayName })
            .FirstOrDefaultAsync(cancellationToken);
        if (member is null)
        {
            return RecordResult<RecordAccessReport>.Fail(
                RecordErrorCode.ValidationFailed, ServerMessages.AccessCheck.TargetNotFound,
                [new RecordFieldError("userId", ServerMessages.AccessCheck.TargetNotFound)]);
        }

        var target = new TenantContext(caller.TenantId, userId, member.Id);
        // Karar için ham kayıt: çağıranın gizli alan süzgeci sahip/şirket alanını silmiş olabilir (yanlış "kapsam dışı" çıkmasın).
        // Okunabilirlik kapısı yukarıda boru hattından geçti; sahip adı yalnız çağıranın gördüğü değerden gelir.
        RecordData decisionRecord = await store.FindAsync(record.Id, cancellationToken) ?? record;
        var decisions = await DecideAsync(target, store, decisionRecord, cancellationToken);
        var shares = await SharesAsync(target, store, record.Id, cancellationToken);
        var (ownerId, ownerName) = await OwnerAsync(store, record, cancellationToken);
        return RecordResult<RecordAccessReport>.Ok(new RecordAccessReport(record.Id, userId, member.DisplayName, ownerId, ownerName, decisions, shares));
    }

    private async Task<IReadOnlyList<RecordRightDecision>> DecideAsync(
        TenantContext target, IRecordStore store, RecordData record, CancellationToken cancellationToken)
    {
        IReadOnlySet<string> granted = await GrantedPermissionsAsync(target, cancellationToken);
        bool licensed = await entitlements.CanUseAsync(target.TenantId, store.FeatureKey, cancellationToken);
        bool writable = await license.IsWritableAsync(target.TenantId, AccessKeys.ModuleOf(store.FeatureKey), cancellationToken);

        // Şirket kapsamı (ADR-0008): yalnızca şirket kapsamlı depoda; paylaşım bunu aşmaz.
        bool companyOk = true;
        if (store.CompanyField is { } field)
        {
            var access = await directory.GetAccessibleCompaniesAsync(target.MembershipId, cancellationToken);
            companyOk = access.IsAllCompanies
                || (record.Values.TryGetPropertyValue(field, out JsonNode? node)
                    && node is JsonValue value && value.TryGetValue<string>(out string? text) && Guid.TryParse(text, out Guid companyId)
                    && access.Companies.Any(c => c.Id == companyId));
        }

        // Okuma kararı yazma haklarının ön koşuludur (boru hattı: önce okuma kapsamı, sonra işlem kapsamı).
        RecordRightDecision readDecision = await DecideOneAsync(
            target, store, record, RecordShareRights.Read, RecordOperation.Read, RecordScopeOperation.Read, RecordShareRights.None,
            granted, licensed, companyOk, writable, null, cancellationToken);
        var result = new List<RecordRightDecision> { readDecision };
        foreach (RecordShareRights right in Order.Skip(1))
        {
            // Atama ve Paylaş, boru hattında Güncelleme iznine dayanır; Paylaş kapsamda Güncelleme (sahip) ya da paylaşımda Güncelleme + Paylaş ister.
            (RecordOperation operation, RecordScopeOperation scope, RecordShareRights shareMask) = right switch
            {
                RecordShareRights.Update => (RecordOperation.Update, RecordScopeOperation.Update, RecordShareRights.Update),
                RecordShareRights.Delete => (RecordOperation.Delete, RecordScopeOperation.Delete, RecordShareRights.Delete),
                RecordShareRights.Assign => (RecordOperation.Update, RecordScopeOperation.Assign, RecordShareRights.Assign),
                _ => (RecordOperation.Update, RecordScopeOperation.Update, RecordShareRights.Update | RecordShareRights.Share),
            };

            result.Add(await DecideOneAsync(
                target, store, record, right, operation, scope, shareMask, granted, licensed, companyOk, writable, readDecision, cancellationToken));
        }

        return result;
    }

    private async Task<RecordRightDecision> DecideOneAsync(
        TenantContext target,
        IRecordStore store,
        RecordData record,
        RecordShareRights right,
        RecordOperation operation,
        RecordScopeOperation scope,
        RecordShareRights shareMask,
        IReadOnlySet<string> granted,
        bool licensed,
        bool companyOk,
        bool writable,
        RecordRightDecision? read,
        CancellationToken cancellationToken)
    {
        if (!licensed || !HasPermission(store, operation, granted))
        {
            return new RecordRightDecision(right, false, RecordAccessReason.PermissionMissing, null);
        }

        if (!companyOk)
        {
            return new RecordRightDecision(right, false, RecordAccessReason.CompanyScope, null);
        }

        // Okunamayan kayıtta yazma hakkı yoktur; neden okumanın nedenidir.
        if (read is { Allowed: false })
        {
            return new RecordRightDecision(right, false, read.Reason, null);
        }

        RecordRightDecision decision = await ScopeDecisionAsync(target, store, record, right, scope, shareMask, cancellationToken);
        return decision.Allowed && right != RecordShareRights.Read && !writable
            ? new RecordRightDecision(right, false, RecordAccessReason.LicenseReadOnly, null)
            : decision;
    }

    // Sahip kapsamı, yoksa paylaşım; ikisi de yoksa kapsam dışı. Sahip kümesi boru hattıyla aynı IDataScopeService'ten gelir.
    private async Task<RecordRightDecision> ScopeDecisionAsync(
        TenantContext target, IRecordStore store, RecordData record, RecordShareRights right, RecordScopeOperation scope,
        RecordShareRights shareMask, CancellationToken cancellationToken)
    {
        if (await dataScope.GetOwnersAsync(target, store.ScopeEntityKey, scope, cancellationToken) is not { } owners)
        {
            return new RecordRightDecision(right, true, RecordAccessReason.OwnerScope, null);
        }

        if (await store.IsInOwnerScopeAsync(record, owners, cancellationToken))
        {
            // Yalnızca okumada: sahip temel kümede değil de hiyerarşi (astlar) kümesindeyse neden "hiyerarşiden" (ADR-0070).
            HierarchyReach reach = right == RecordShareRights.Read ? await hierarchy.ReachAsync(target, cancellationToken) : default!;
            bool viaHierarchy = right == RecordShareRights.Read
                && dataScope is MembershipDataScope concrete
                && reach.Users.Count > 0
                && await concrete.GetBaseReadOwnersAsync(target, store.ScopeEntityKey, cancellationToken) is { } baseOwners
                && !await store.IsInOwnerScopeAsync(record, baseOwners, cancellationToken);
            return new RecordRightDecision(right, true, viaHierarchy
                ? (reach.Mode == CoreModule.HierarchyModes.Position ? RecordAccessReason.PositionHierarchy : RecordAccessReason.Hierarchy)
                : RecordAccessReason.OwnerScope, null);
        }

        RecordShareRights required = right == RecordShareRights.Read ? RecordShareRights.Read : shareMask;
        IReadOnlyList<RecordShareGrant> grants = await resolver.GrantsAsync(target, store.ScopeEntityKey, record.Id, required, cancellationToken);
        if (grants.Count == 0)
        {
            return new RecordRightDecision(right, false, RecordAccessReason.OutOfScope, null);
        }

        // Doğrudan paylaşım ekip paylaşımından önce anılır.
        RecordShareGrant? direct = grants.FirstOrDefault(g => g.TeamId is null);
        if (direct is not null)
        {
            return new RecordRightDecision(right, true, RecordAccessReason.ShareDirect, null);
        }

        Guid teamId = grants[0].TeamId!.Value;
        string? teamName = await db.Teams.AsNoTracking().Where(t => t.Id == teamId).Select(t => t.Name).FirstOrDefaultAsync(cancellationToken);
        return new RecordRightDecision(right, true, RecordAccessReason.ShareTeam, teamName);
    }

    // Hedef üyeliğin izinleri: rollerden, tenant'ın açık modülleriyle süzülmüş; kapalı bölümün izinleri düşer (CurrentAccess ile aynı kural).
    private async Task<IReadOnlySet<string>> GrantedPermissionsAsync(TenantContext target, CancellationToken cancellationToken)
    {
        IReadOnlySet<string> enabled = await moduleEntitlements.GetEnabledAsync(target.TenantId, cancellationToken);
        IReadOnlySet<string> permissions = (await membershipPermissions.GetAsync(target.MembershipId, enabled, cancellationToken)).Permissions;
        IReadOnlySet<string> closed = await features.ClosedPermissionsAsync(cancellationToken);
        return closed.Count == 0 ? permissions : permissions.Where(p => !closed.Contains(p)).ToHashSet(StringComparer.Ordinal);
    }

    private static bool HasPermission(IRecordStore store, RecordOperation operation, IReadOnlySet<string> granted) =>
        store.AnyPermissionFor(operation) is { } any
            ? any.Any(granted.Contains)
            : store.PermissionFor(operation) is not { } permission || granted.Contains(permission);

    private async Task<IReadOnlyList<RecordAccessShareEntry>> SharesAsync(
        TenantContext target, IRecordStore store, Guid recordId, CancellationToken cancellationToken)
    {
        IReadOnlyList<RecordShareGrant> grants = await resolver.GrantsAsync(target, store.ScopeEntityKey, recordId, RecordShareRights.None, cancellationToken);
        if (grants.Count == 0)
        {
            return [];
        }

        List<Guid> teamIds = [.. grants.Where(g => g.TeamId is not null).Select(g => g.TeamId!.Value).Distinct()];
        List<Guid> granterIds = [.. grants.Where(g => g.GrantedByMembershipId is not null).Select(g => g.GrantedByMembershipId!.Value).Distinct()];
        Dictionary<Guid, string> teams = await db.Teams.AsNoTracking()
            .Where(t => teamIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, cancellationToken);
        Dictionary<Guid, string> granters = await (from m in db.Memberships.AsNoTracking()
                                                   join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                                                   where m.TenantId == target.TenantId && granterIds.Contains(m.Id)
                                                   select new { m.Id, u.DisplayName })
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);

        return [.. grants.Select(g => new RecordAccessShareEntry(
            g.ShareId,
            g.Kind,
            g.TeamId is { } t ? teams.GetValueOrDefault(t) : null,
            g.Rights,
            g.GrantedByMembershipId is { } by ? granters.GetValueOrDefault(by) : null,
            g.CreatedAt))];
    }

    private async Task<(Guid? OwnerId, string? OwnerName)> OwnerAsync(IRecordStore store, RecordData record, CancellationToken cancellationToken)
    {
        string field = store.OwnerField ?? OwnedRecordType.OwnerField;
        if (!record.Values.TryGetPropertyValue(field, out JsonNode? node)
            || node is not JsonValue value || !value.TryGetValue<string>(out string? text) || !Guid.TryParse(text, out Guid ownerId))
        {
            return (null, null);
        }

        string? name = await db.Users.AsNoTracking().Where(u => u.Id == ownerId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);
        return (ownerId, name);
    }
}

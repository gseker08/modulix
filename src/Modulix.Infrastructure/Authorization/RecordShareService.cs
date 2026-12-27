using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

/// <summary>
/// Kayıt paylaşımı yönetimi (ADR-0069). Yalnızca <c>core.RecordShares</c>'e yazar; kayıt verisine dokunmaz. Kayıt okuma kapısı kayıt
/// boru hattından geçer (kapsam dışı kayıt 404). Çağıranın etkin hakları boru hattının kapsam kuralıyla aynı kaynaktan hesaplanır:
/// sahip kapsamı ya da paylaşım (kapsam) + tür izni (izin). Paylaşım izin anahtarını vermez; <c>crm.&lt;tür&gt;.share</c> uç noktada denetlenir.
/// </summary>
internal sealed class RecordShareService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IRecordPipeline pipeline,
    IRecordStoreRegistry stores,
    IPermissionService permissions,
    IDataScopeService dataScope,
    IRecordShareResolver resolver,
    IAuditWriter audit) : IRecordShareService
{
    private const RecordShareRights AllRights =
        RecordShareRights.Read | RecordShareRights.Update | RecordShareRights.Delete | RecordShareRights.Assign | RecordShareRights.Share;

    public async Task<RecordResult<IReadOnlyList<RecordShareEntryDto>>> ListAsync(
        string entityKey, Guid recordId, CancellationToken cancellationToken)
    {
        var gate = await GateAsync(entityKey, recordId, cancellationToken);
        if (gate.Error is not null)
        {
            return RecordResult<IReadOnlyList<RecordShareEntryDto>>.Fail(gate.Error);
        }

        List<RecordShare> rows = await db.RecordShares.AsNoTracking()
            .Where(s => s.TenantId == gate.Tenant!.TenantId && s.EntityKey == gate.Store!.EntityKey && s.RecordId == recordId)
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);

        Names names = await NamesAsync(gate.Tenant!, rows, cancellationToken);
        return RecordResult<IReadOnlyList<RecordShareEntryDto>>.Ok([.. rows.Select(r => ToDto(r, names))]);
    }

    public async Task<RecordResult<RecordShareEntryDto>> SetAsync(
        string entityKey, Guid recordId, RecordShareTargetKind targetKind, Guid targetId, RecordShareRights rights, CancellationToken cancellationToken)
    {
        var gate = await GateAsync(entityKey, recordId, cancellationToken);
        if (gate.Error is not null)
        {
            return RecordResult<RecordShareEntryDto>.Fail(gate.Error);
        }

        TenantContext tenant = gate.Tenant!;
        string key = gate.Store!.EntityKey;

        // Hak doğrulaması: boş küme ve bilinmeyen bit geçersiz; Okuma örtük eklenir.
        if (rights == RecordShareRights.None || (rights & ~AllRights) != 0)
        {
            return Invalid<RecordShareEntryDto>("rights", ServerMessages.RecordShare.RightsInvalid);
        }

        rights |= RecordShareRights.Read;

        // Yükseltme koruması: kendinde olmayan hakkı veremez (yönetici de kendi etkin haklarıyla sınırlıdır; hepsine sahiptir).
        if ((rights & ~gate.Held) != 0)
        {
            return RecordResult<RecordShareEntryDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.RecordShare.RightsExceeded);
        }

        // Hedef doğrulaması: etkin üye ya da elle kurulan ekip; departman ekibi, destek üyeliği, başka tenant ve bulunamayan hedef 422.
        Guid? membershipId = null;
        Guid? teamId = null;
        if (targetKind == RecordShareTargetKind.User)
        {
            membershipId = await db.Memberships.AsNoTracking()
                .Where(m => m.TenantId == tenant.TenantId && m.UserId == targetId && m.Status == MembershipStatus.Active)
                .Select(m => (Guid?)m.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (membershipId is null)
            {
                return Invalid<RecordShareEntryDto>("targetId", ServerMessages.RecordShare.TargetNotFound);
            }

            if (membershipId == tenant.MembershipId)
            {
                return Invalid<RecordShareEntryDto>("targetId", ServerMessages.RecordShare.TargetSelf);
            }
        }
        else if (targetKind == RecordShareTargetKind.Team)
        {
            bool manual = await db.Teams.AsNoTracking()
                .AnyAsync(t => t.TenantId == tenant.TenantId && t.Id == targetId && t.BusinessUnitId == null, cancellationToken);
            if (!manual)
            {
                return Invalid<RecordShareEntryDto>("targetId", ServerMessages.RecordShare.TargetNotFound);
            }

            teamId = targetId;
        }
        else
        {
            return Invalid<RecordShareEntryDto>("targetKind", ServerMessages.RecordShare.TargetNotFound);
        }

        RecordShare? existing = await db.RecordShares
            .Where(s => s.TenantId == tenant.TenantId && s.EntityKey == key && s.RecordId == recordId
                && (membershipId != null ? s.TargetMembershipId == membershipId : s.TargetTeamId == teamId))
            .FirstOrDefaultAsync(cancellationToken);

        // Hak düşürme/ezme koruması: çağıranın etkin hakkını aşan mevcut paylaşım (ör. sahibin verdiği geniş hak) başkası tarafından değiştirilemez.
        if (existing is not null && (existing.Rights & ~gate.Held) != 0)
        {
            return RecordResult<RecordShareEntryDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.RecordShare.RightsExceeded);
        }

        RecordShareRights? before = existing?.Rights;
        string targetName = await TargetNameAsync(targetKind, membershipId, teamId, cancellationToken);
        RecordShare row;
        if (existing is null)
        {
            row = membershipId is { } m
                ? RecordShare.ForMembership(key, recordId, m, rights, tenant.MembershipId)
                : RecordShare.ForTeam(key, recordId, teamId!.Value, rights, tenant.MembershipId);
            db.RecordShares.Add(row);
        }
        else
        {
            row = existing;
            row.ChangeRights(rights, tenant.MembershipId);
        }

        AuditShare(tenant, key, recordId, targetKind, targetName, before, row.Rights);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (existing is null && ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Aynı hedef için eşzamanlı ekleme: benzersiz indeks yarışı.
            return RecordResult<RecordShareEntryDto>.Fail(RecordErrorCode.Conflict, ServerMessages.RecordShare.Concurrent);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Güncellenirken satır eşzamanlı silindi.
            return RecordResult<RecordShareEntryDto>.Fail(RecordErrorCode.Conflict, ServerMessages.RecordShare.Concurrent);
        }

        Names names = await NamesAsync(tenant, [row], cancellationToken);
        return RecordResult<RecordShareEntryDto>.Ok(ToDto(row, names));
    }

    public async Task<RecordResult<bool>> RemoveAsync(string entityKey, Guid recordId, Guid shareId, CancellationToken cancellationToken)
    {
        var gate = await GateAsync(entityKey, recordId, cancellationToken);
        if (gate.Error is not null)
        {
            return RecordResult<bool>.Fail(gate.Error);
        }

        TenantContext tenant = gate.Tenant!;
        string key = gate.Store!.EntityKey;
        RecordShare? row = await db.RecordShares
            .Where(s => s.TenantId == tenant.TenantId && s.EntityKey == key && s.RecordId == recordId && s.Id == shareId)
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        if ((row.Rights & ~gate.Held) != 0)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.RecordShare.RightsExceeded);
        }

        Names names = await NamesAsync(tenant, [row], cancellationToken);
        AuditShare(tenant, key, recordId, row.TargetKind, ToDto(row, names).TargetName, row.Rights, after: null);
        db.RecordShares.Remove(row);
        await db.SaveChangesAsync(cancellationToken);
        return RecordResult<bool>.Ok(true);
    }

    /// <summary>Ortak kapı: tenant, paylaşılabilir tür, kayıt okunabilirliği (404) ve paylaşma yetkisi (403); çağıranın etkin haklarını verir.</summary>
    private async Task<Gate> GateAsync(string entityKey, Guid recordId, CancellationToken cancellationToken)
    {
        if (tenantAccessor.Current is not { } tenant)
        {
            return Gate.Fail(new RecordError(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant));
        }

        IRecordStore? store = stores.Find(entityKey);
        if (store is null)
        {
            return Gate.Fail(new RecordError(RecordErrorCode.UnknownEntity, ServerMessages.Record.UnknownEntity(entityKey)));
        }

        // Alt kayıt türü ana kaydın paylaşımını izler; ayrıca paylaşılamaz. Sahip kapsamı olmayan tür de paylaşılamaz (kapsamı genişletecek bir şey yok).
        if (store.ScopeEntityKey != store.EntityKey || !store.UsesOwnerScope || !store.SupportsSharing)
        {
            return Gate.Fail(new RecordError(
                RecordErrorCode.ValidationFailed, ServerMessages.RecordShare.NotShareable,
                [new RecordFieldError("entityKey", ServerMessages.RecordShare.NotShareable)]));
        }

        // Okuma kapısı boru hattındandır: kapsam dışı ya da olmayan kayıt 404 (izin, lisans ve şirket kapsamı da burada uygulanır).
        var read = await pipeline.GetAsync(new RecordRef(entityKey, recordId), cancellationToken);
        if (!read.IsSuccess)
        {
            return Gate.Fail(read.Error!);
        }

        RecordData record = read.Value!;
        // Paylaşma yetkisi: tür Güncelleme izni ve sahip kapsamında Güncelleme (yönetici "tümü" kapsamıyla buradadır) ya da paylaşımla Güncelleme + Paylaş.
        bool canUpdate = await permissions.HasPermissionAsync(tenant, store.EntityKey, RecordOperation.Update, cancellationToken);
        if (!canUpdate
            || (!await InOwnerScopeAsync(tenant, store, record, RecordScopeOperation.Update, cancellationToken)
            && !await resolver.HasRightAsync(tenant, store.EntityKey, record.Id, RecordShareRights.Update | RecordShareRights.Share, cancellationToken)))
        {
            return Gate.Fail(new RecordError(RecordErrorCode.PermissionDenied, ServerMessages.RecordShare.ShareDenied));
        }

        // Etkin haklar: kapsam (sahip ya da paylaşım) ve tür izni birlikte.
        RecordShareRights held = RecordShareRights.Read | RecordShareRights.Share;
        bool canDelete = await permissions.HasPermissionAsync(tenant, store.EntityKey, RecordOperation.Delete, cancellationToken);
        if (canUpdate && await InScopeAsync(tenant, store, record, RecordScopeOperation.Update, RecordShareRights.Update, cancellationToken))
        {
            held |= RecordShareRights.Update;
        }

        if (canDelete && await InScopeAsync(tenant, store, record, RecordScopeOperation.Delete, RecordShareRights.Delete, cancellationToken))
        {
            held |= RecordShareRights.Delete;
        }

        // Atama, boru hattında Güncelleme iznine ve Atama kapsamına dayanır.
        if (canUpdate && await InScopeAsync(tenant, store, record, RecordScopeOperation.Assign, RecordShareRights.Assign, cancellationToken))
        {
            held |= RecordShareRights.Assign;
        }

        return new Gate(null, tenant, store, held);
    }

    private async Task<bool> InScopeAsync(
        TenantContext tenant, IRecordStore store, RecordData record, RecordScopeOperation operation, RecordShareRights right, CancellationToken cancellationToken) =>
        await InOwnerScopeAsync(tenant, store, record, operation, cancellationToken)
        || await resolver.HasRightAsync(tenant, store.EntityKey, record.Id, right, cancellationToken);

    private async Task<bool> InOwnerScopeAsync(
        TenantContext tenant, IRecordStore store, RecordData record, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        await dataScope.GetOwnersAsync(tenant, store.ScopeEntityKey, operation, cancellationToken) is not { } owners
        || await store.IsInOwnerScopeAsync(record, owners, cancellationToken);

    private async Task<string> TargetNameAsync(RecordShareTargetKind kind, Guid? membershipId, Guid? teamId, CancellationToken cancellationToken)
    {
        if (kind == RecordShareTargetKind.Team)
        {
            return await db.Teams.AsNoTracking().Where(t => t.Id == teamId).Select(t => t.Name).FirstAsync(cancellationToken);
        }

        return await (from m in db.Memberships.AsNoTracking()
                      join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                      where m.Id == membershipId
                      select u.DisplayName).FirstAsync(cancellationToken);
    }

    private sealed record Names(
        IReadOnlyDictionary<Guid, (Guid UserId, string Name)> Members, IReadOnlyDictionary<Guid, string> Teams);

    private async Task<Names> NamesAsync(TenantContext tenant, IReadOnlyCollection<RecordShare> rows, CancellationToken cancellationToken)
    {
        List<Guid> membershipIds = [.. rows.Select(r => r.TargetMembershipId).Concat(rows.Select(r => r.GrantedByMembershipId))
            .Where(id => id is not null).Select(id => id!.Value).Distinct()];
        List<Guid> teamIds = [.. rows.Where(r => r.TargetTeamId is not null).Select(r => r.TargetTeamId!.Value).Distinct()];

        var members = await (from m in db.Memberships.AsNoTracking()
                             join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                             where m.TenantId == tenant.TenantId && membershipIds.Contains(m.Id)
                             select new { m.Id, m.UserId, u.DisplayName })
            .ToDictionaryAsync(x => x.Id, x => (x.UserId, x.DisplayName), cancellationToken);
        var teams = await db.Teams.AsNoTracking()
            .Where(t => t.TenantId == tenant.TenantId && teamIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Name, cancellationToken);
        return new Names(members, teams);
    }

    private static RecordShareEntryDto ToDto(RecordShare row, Names names)
    {
        bool team = row.TargetKind == RecordShareTargetKind.Team;
        Guid targetId = team ? row.TargetTeamId ?? Guid.Empty : names.Members.GetValueOrDefault(row.TargetMembershipId ?? Guid.Empty).UserId;
        string targetName = team
            ? names.Teams.GetValueOrDefault(row.TargetTeamId ?? Guid.Empty) ?? string.Empty
            : names.Members.GetValueOrDefault(row.TargetMembershipId ?? Guid.Empty).Name ?? string.Empty;
        string? grantedBy = row.GrantedByMembershipId is { } g && names.Members.TryGetValue(g, out var granter) ? granter.Name : null;
        return new RecordShareEntryDto(row.Id, row.TargetKind, targetId, targetName, row.Rights, grantedBy, row.CreatedAt);
    }

    // Denetim: kayıt türü ve kimliği paylaşılan kaydın kendisidir (kaydın geçmişinde görünür); alan "shares", değer hedef ve haklardır.
    private void AuditShare(
        TenantContext tenant, string entityKey, Guid recordId, RecordShareTargetKind kind, string targetName, RecordShareRights? before, RecordShareRights? after)
    {
        string Describe(RecordShareRights rights) => $"{kind}: {targetName} [{rights}]";
        JsonObject? Snapshot(RecordShareRights? rights) => rights is { } r ? new JsonObject { ["shares"] = Describe(r) } : new JsonObject();
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            entityKey,
            recordId,
            AuditAction.Updated,
            RecordDiff.Compute(Snapshot(before), Snapshot(after)),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString()));
    }

    private static RecordResult<T> Invalid<T>(string field, ServerMessage message) =>
        RecordResult<T>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);

    private sealed record Gate(RecordError? Error, TenantContext? Tenant, IRecordStore? Store, RecordShareRights Held)
    {
        public static Gate Fail(RecordError error) => new(error, null, null, RecordShareRights.None);
    }
}

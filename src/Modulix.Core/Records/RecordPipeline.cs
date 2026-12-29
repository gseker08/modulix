using System.Diagnostics;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Events;
using Modulix.Core.Modules;

namespace Modulix.Core.Records;

/// <summary>
/// Kayıt boru hattı v0. Her işlem aynı sırayla ilerler:
/// tenant → lisans → yetki → veri kapsamı → doğrulama → kayıt → audit → olay.
/// Kayıt, audit ve olay tek seferde yazılır; biri başarısız olursa hiçbiri yazılmaz.
/// Hassas alanlar (Y8b) yetki adımında belirlenir: okumada çıkarılır, yazmada reddedilir, süzmede kullanılamaz.
/// Özel alanlar (Y9a) doğrulama adımında tanımlarına göre denetlenir ve kaydın mevcut özel alanlarıyla birleştirilir.
/// Olay zarfı (ADR-0007) burada dolar: sıra numarası kaydın yeni sürümü, kişi ve kaynak denetim kaydıyla aynı; abonenin
/// yaptığı değişiklik tetikleyen olaya bağlanır (<see cref="EventHandlingScope"/>).
/// </summary>
public sealed class RecordPipeline(
    ITenantContextAccessor tenantAccessor,
    ICompanyContextAccessor companyAccessor,
    IRecordStoreRegistry stores,
    IEntitlementService entitlements,
    IPermissionService permissions,
    IDataScopeService dataScope,
    IFieldAccessService fieldAccess,
    ICustomFieldProvider customFields,
    IAuditWriter audit,
    IDomainEventOutbox outbox,
    IUnitOfWork unitOfWork,
    EventHandlingScope? handling = null,
    ISharedReferenceMerger? references = null,
    RecordCommandContext? commandContext = null,
    IFormLayoutProvider? formLayouts = null,
    FieldRules.IFieldRuleGate? fieldRules = null,
    ClosedFeatureFields? closedFields = null,
    IRecordShareResolver? shares = null,
    IRecordShareCleanup? shareCleanup = null,
    IRecordAttachmentMover? attachments = null,
    IModuleLicense? license = null) : IRecordPipeline
{
    public Task<RecordResult<RecordData>> GetAsync(RecordRef record, CancellationToken cancellationToken) =>
        ReadOneAsync(record, ignoreOwnerScope: false, cancellationToken);

    public Task<RecordResult<RecordData>> GetIgnoringOwnerScopeAsync(RecordRef record, CancellationToken cancellationToken) =>
        ReadOneAsync(record, ignoreOwnerScope: true, cancellationToken);

    private async Task<RecordResult<RecordData>> ReadOneAsync(RecordRef record, bool ignoreOwnerScope, CancellationToken cancellationToken)
    {
        var (gate, tenant, store) = await AuthorizeAsync<RecordData>(record.EntityKey, RecordOperation.Read, cancellationToken);
        if (gate is not null)
        {
            return gate;
        }

        var hidden = await fieldAccess.GetHiddenFieldsAsync(tenant!, store!.EntityKey, cancellationToken);
        var custom = await CustomFieldsAsync(tenant!, store, cancellationToken);
        var data = await store.FindAsync(record.Id, cancellationToken);
        if (data is null || !(ignoreOwnerScope
                ? InCompanyScope(store, data)
                : await InScopeAsync(tenant!, store, data, RecordScopeOperation.Read, cancellationToken)))
        {
            // Kapsam dışı kayıt, var olmayan kayıtla aynı cevabı alır; varlığı belli edilmez.
            return NotFound<RecordData>();
        }

        return RecordResult<RecordData>.Ok(Present(data, hidden, custom));
    }

    public async Task<RecordResult<IReadOnlyList<RecordAllowedActions>>> GetAllowedAsync(
        string entityKey, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var (gate, tenant, store) = await AuthorizeAsync<IReadOnlyList<RecordAllowedActions>>(entityKey, RecordOperation.Read, cancellationToken);
        if (gate is not null)
        {
            return gate;
        }

        if (ids.Count > RecordAllowedActions.MaxIds)
        {
            return Invalid<IReadOnlyList<RecordAllowedActions>>([new RecordFieldError("ids", ServerMessages.Record.TooManyIds(RecordAllowedActions.MaxIds))]);
        }

        // Yazma işlemlerinin geçtiği kapıların aynısı: tür izni (ve salt okunur oturum), lisans evresi, kayıt başına kapsam ve satır kuralı.
        bool writable = license is null || !await IsModuleReadOnlyAsync(license, tenant!.TenantId, store!, cancellationToken);
        bool mayUpdate = writable && (await AuthorizeAsync<bool>(entityKey, RecordOperation.Update, cancellationToken)).Gate is null;
        bool mayDelete = writable && (await AuthorizeAsync<bool>(entityKey, RecordOperation.Delete, cancellationToken)).Gate is null;

        var allowed = new List<RecordAllowedActions>(ids.Count);
        foreach (Guid id in ids.Distinct())
        {
            var data = await store!.FindAsync(id, cancellationToken);
            if (data is null || !await InScopeAsync(tenant!, store, data, RecordScopeOperation.Read, cancellationToken))
            {
                continue;
            }

            bool canUpdate = mayUpdate
                && await InScopeAsync(tenant!, store, data, RecordScopeOperation.Update, cancellationToken)
                && await store.AllowsRowWriteAsync(id, RecordOperation.Update, cancellationToken);
            bool canDelete = mayDelete
                && await InScopeAsync(tenant!, store, data, RecordScopeOperation.Delete, cancellationToken)
                && await store.AllowsRowWriteAsync(id, RecordOperation.Delete, cancellationToken);
            allowed.Add(new RecordAllowedActions(id, canUpdate, canDelete));
        }

        return RecordResult<IReadOnlyList<RecordAllowedActions>>.Ok(allowed);
    }

    /// <summary>Kayıt türünün modülü lisans süresi bittiği için salt okunur mu (ADR-0028)? Yazma uçları ve izin sorgusu bunu kullanır.</summary>
    public static async Task<bool> IsModuleReadOnlyAsync(
        IModuleLicense license, Guid tenantId, IRecordStore store, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, ModuleLicenseInfo> licenses = await license.GetAsync(tenantId, cancellationToken);
        return licenses.TryGetValue(AccessKeys.ModuleOf(store.FeatureKey), out ModuleLicenseInfo? info) && info.Phase == EntitlementPhase.ReadOnly;
    }

    public async Task<RecordResult<RecordPage>> QueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        var (gate, tenant, store) = await AuthorizeAsync<RecordPage>(query.EntityKey, RecordOperation.Read, cancellationToken);
        if (gate is not null)
        {
            return gate;
        }

        var search = query.Search?.Trim();
        var normalized = query with
        {
            // Kapsam sorguda uygulanır; sayfalama ve toplam sayı doğru kalır.
            Owners = !store!.UsesOwnerScope || query.IgnoreOwnerScope ? null : await dataScope.GetOwnersAsync(tenant!, store.ScopeEntityKey, RecordScopeOperation.Read, cancellationToken),
            // Şirket kapsamı (ADR-0008): şirket kapsamlı depoda yalnızca erişilebilir şirketlerin kayıtları.
            Companies = store.CompanyField is null ? null : CompanyScope(),
            // Çağıranın verdiği paylaşım kimlikleri yok sayılır; yalnızca aşağıda çözücüden doldurulur.
            SharedIds = null,
            Page = Math.Clamp(query.Page, 1, 100_000),
            PageSize = Math.Clamp(query.PageSize, 1, query.Bulk ? RecordQuery.MaxBulkPageSize : RecordQuery.MaxPageSize),
            Search = string.IsNullOrEmpty(search) ? null : search[..Math.Min(search.Length, RecordQuery.MaxSearchLength)],
        };

        // Kayıt paylaşımı (ADR-0069): sahip kapsamı varsa paylaşılan ana kayıtlar da görünür (süzgeç: Owner in Owners OR Id in SharedIds).
        if (normalized.Owners is not null && shares is not null && SharesApply(store)
            && await shares.SharedRecordIdsAsync(tenant!, store.ScopeEntityKey, RecordScopeOperation.Read, cancellationToken) is { Count: > 0 } sharedIds)
        {
            normalized = normalized with { SharedIds = sharedIds };
        }

        if (normalized.Filters is { Count: > RecordQuery.MaxFilters })
        {
            return Invalid<RecordPage>([new RecordFieldError("filters", ServerMessages.Record.TooManyFilters(RecordQuery.MaxFilters))]);
        }

        // Hassas alana göre süzmek değerini sezdirir (ör. "tutar > 1 milyon"); göremeyen için bilinmeyen filtre gibidir.
        var hidden = await fieldAccess.GetHiddenFieldsAsync(tenant!, store.EntityKey, cancellationToken);
        if (normalized.Filters?.Keys.FirstOrDefault(hidden.Contains) is { } hiddenFilter)
        {
            return Invalid<RecordPage>([new RecordFieldError(hiddenFilter, ServerMessages.Record.FilterDenied)]);
        }

        // Sıralama da değeri sezdirir (sıra, tutarı ele verir); sıralama anahtarı ("-alan" ya da "alan") gizli alansa reddedilir.
        if (normalized.Filters is not null && normalized.Filters.TryGetValue("sort", out var sortKey) && hidden.Contains(sortKey.TrimStart('-')))
        {
            return Invalid<RecordPage>([new RecordFieldError("sort", ServerMessages.Record.SortDenied)]);
        }

        var custom = await CustomFieldsAsync(tenant!, store, cancellationToken);
        if (store.SupportsCustomFields)
        {
            var (filters, customFilters, filterErrors) = RecordCustomFields.SplitFilters(custom, normalized.Filters);
            if (filterErrors.Count > 0)
            {
                return Invalid<RecordPage>(filterErrors);
            }

            normalized = normalized with { Filters = filters, CustomFilters = customFilters };
        }

        RecordPage page;
        try
        {
            page = await store.QueryAsync(normalized, cancellationToken);
        }
        catch (RecordValidationException invalid)
        {
            return Invalid<RecordPage>(invalid.Errors);
        }

        return RecordResult<RecordPage>.Ok(page with { Items = [.. page.Items.Select(i => Present(i, hidden, custom))] });
    }

    public async Task<RecordResult<RecordData>> CreateAsync(RecordCommand command, CancellationToken cancellationToken)
    {
        var (gate, tenant, store) = await AuthorizeAsync<RecordData>(command.EntityKey, RecordOperation.Create, cancellationToken);
        if (gate is not null)
        {
            return gate;
        }

        var hidden = await fieldAccess.GetHiddenFieldsAsync(tenant!, store!.EntityKey, cancellationToken);
        if (WithoutHidden(command.Values, hidden) is not { } values)
        {
            return HiddenFieldDenied<RecordData>();
        }

        // Kapalı bölüme referans veren alanlar yok sayılır (ADR-0062); güncellemede kayıttaki değer korunur.
        if (closedFields is not null)
        {
            values = await closedFields.StripAsync(store.EntityKey, command.Source, values, cancellationToken);
        }

        var custom = await CustomFieldsAsync(tenant!, store, cancellationToken);
        var errors = new List<RecordFieldError>();
        if (store.SupportsCustomFields)
        {
            (values, errors) = RecordCustomFields.Prepare(custom, RecordOperation.Create, values, before: null);
        }

        // Firmanın form düzeniyle zorunlu kıldığı alanlar (ADR-0021); kodun zorunluları depoda doğrulanır.
        errors.AddRange(RecordRequiredFields.Check(await ExtraRequiredAsync(tenant!, store, cancellationToken), RecordOperation.Create, values));

        // Şirket kapsamı (ADR-0008): şirket kapsamlı kayıt oluşturulurken CompanyId verilmemişse aktif şirkete düşer; verilen
        // veya düşen değer erişilebilir olmalıdır. Değeri store doğrulamadan önce yerine koyarız.
        if (store.CompanyField is { } companyField && EnsureWritableCompany(values, companyField) is { } companyError)
        {
            errors.Add(companyError);
        }

        errors.AddRange(store.Validate(RecordOperation.Create, values));

        // Alan kuralları (ADR-0029 K7): yazılacak son hale karşı; geçersiz veride değerlendirilmez.
        if (errors.Count == 0 && fieldRules is not null)
        {
            errors.AddRange(await fieldRules.CheckAsync(store.EntityKey, null, null, values, cancellationToken));
        }

        if (errors.Count > 0)
        {
            return Invalid<RecordData>(errors);
        }

        if (command.Anonymous && !store.AllowsAnonymousWrites)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.AnonymousNotAllowed);
        }

        using var reason = commandContext?.Enter(command.Reason);

        // Depo oluştururken belge numarası alabilir (ADR-0049); sayaç yalnızca açık işlemin içinde kayıtla birlikte kesinleşir. Kayıt sonradan
        // reddedilirse (kapsam dışı sorumlu, mükerrer anahtar) işlem commit edilmeden atılır ve numara boşa harcanmaz. Dış işlem varsa (RunAtomicAsync)
        // yenisi açılmaz, sonucu o belirler.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Reddedilen oluşturmanın hazırladığı satırlar (kayıt, denetim, olay) bekleyenlerde kalmamalı: aynı kapsamdaki sonraki bir kaydetme
        // (içe aktarmanın sıradaki satırı, toplu işlem) onları da yazardı.
        using IPendingChanges changes = unitOfWork.TrackChanges();
        bool saved = false;
        try
        {
            var created = await store.CreateAsync(values, cancellationToken);
            if (!await InScopeAsync(tenant!, store, created, RecordScopeOperation.Assign, cancellationToken))
            {
                return OwnerOutOfScope<RecordData>(store);
            }

            if (command.Anonymous)
            {
                // Anonim yazma (ADR-0042 bölüm 24): yazmanın olduğu denetlenir; kim, hangi kayıt ve ne yazıldığı hiçbir yere düşmez, olay yok.
                audit.Add(new AuditEntry(tenant!.TenantId, Guid.Empty, created.EntityKey, Guid.Empty, AuditAction.Created, [], command.Source, CorrelationId: null)
                {
                    Anonymous = true,
                });
            }
            else
            {
                Record(tenant!, command.Source, created.EntityKey, created.Id, AuditAction.Created, DomainEventTypes.RecordCreated, before: null, after: created.Values, created.Version, command.Reason, CompanyIdOf(store, created.Values));
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            saved = true;
            return RecordResult<RecordData>.Ok(Present(created, hidden, custom));
        }
        catch (RecordValidationException invalid)
        {
            return Invalid<RecordData>(invalid.Errors);
        }
        catch (RecordAccessDeniedException denied)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, denied.ServerMessage);
        }

        catch (RecordConflictException conflict)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, conflict.ServerMessage);
        }
        finally
        {
            if (!saved)
            {
                changes.Discard();
            }
        }
    }

    public async Task<RecordResult<RecordData>> UpdateAsync(RecordCommand command, CancellationToken cancellationToken)
    {
        if (command.Id is not { } id)
        {
            return Invalid<RecordData>([new RecordFieldError("id", ServerMessages.Record.IdRequired)]);
        }

        var (gate, tenant, store) = await AuthorizeAsync<RecordData>(command.EntityKey, RecordOperation.Update, cancellationToken);
        if (gate is not null)
        {
            return gate;
        }

        var found = await store!.FindAsync(id, cancellationToken);
        if (await WriteScopeGateAsync<RecordData>(tenant!, store, found, RecordScopeOperation.Update, cancellationToken) is { } scopeGate)
        {
            return scopeGate;
        }

        RecordData before = found!;

        // Gizli alan güncellemeye girmez: kayıttaki değeri korunur (ekran onu boş göndermiş olabilir).
        var hidden = await fieldAccess.GetHiddenFieldsAsync(tenant!, store.EntityKey, cancellationToken);
        if (WithoutHidden(command.Values, hidden) is not { } values)
        {
            return HiddenFieldDenied<RecordData>();
        }

        // Kapalı bölüme referans veren alanlar yok sayılır (ADR-0062); güncellemede kayıttaki değer korunur.
        if (closedFields is not null)
        {
            values = await closedFields.StripAsync(store.EntityKey, command.Source, values, cancellationToken);
        }

        var custom = await CustomFieldsAsync(tenant!, store, cancellationToken);
        var errors = new List<RecordFieldError>();
        if (store.SupportsCustomFields)
        {
            (values, errors) = RecordCustomFields.Prepare(custom, RecordOperation.Update, values, before.Values);
        }

        errors.AddRange(RecordRequiredFields.Check(await ExtraRequiredAsync(tenant!, store, cancellationToken), RecordOperation.Update, values));

        // Şirket kapsamlı kaydın şirketi güncellemeyle değiştirilemez (ADR-0008): taşıma ayrı bir komuttur.
        if (store.CompanyField is { } companyField && ChangesCompany(before.Values, values, companyField))
        {
            errors.Add(new RecordFieldError(companyField, ServerMessages.Record.CompanyImmutable));
        }

        errors.AddRange(store.Validate(RecordOperation.Update, values));

        // Alan kuralları (ADR-0029 K7): kaydın mevcut değerleriyle birleşmiş son hale karşı.
        if (errors.Count == 0 && fieldRules is not null)
        {
            var after = before.Values.DeepClone().AsObject();
            foreach (var (name, node) in values)
            {
                after[name] = node?.DeepClone();
            }

            errors.AddRange(await fieldRules.CheckAsync(store.EntityKey, id, before.Values, after, cancellationToken));
        }

        if (errors.Count > 0)
        {
            return Invalid<RecordData>(errors);
        }

        using var reason = commandContext?.Enter(command.Reason);

        // Güncelleme de belge numarası alabilir (ör. fişi kesinleştirme, ADR-0049): sayaç kayıtla aynı işlemde kesinleşir. Kaydetme çakışırsa
        // (aynı kayıt aynı anda iki kez güncellenirse) işlem commit edilmeden atılır ve numara boşa harcanmaz. Dış işlem varsa yenisi açılmaz.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Reddedilen güncellemenin değiştirdiği satırlar da bekleyenlerde kalmamalı; depo kaydı bu çağrıdan sonra yükleyip değiştirir.
        using IPendingChanges changes = unitOfWork.TrackChanges();
        bool saved = false;
        try
        {
            var updated = await store.UpdateAsync(id, values, command.ExpectedVersion, cancellationToken);
            if (updated is null)
            {
                return NotFound<RecordData>();
            }

            if (OwnerChanged(store, before, updated))
            {
                // Yeni sorumlu her zaman kişinin kendi atama kapsamında olmalıdır; paylaşım bunu genişletmez (ADR-0069).
                // Kayda yalnızca paylaşımla erişen kişi sorumluyu değiştirmek için ayrıca Atama hakkını taşımalıdır.
                if (!await InScopeAsync(tenant!, store, updated, RecordScopeOperation.Assign, cancellationToken, allowShare: false)
                    || !(await InScopeAsync(tenant!, store, before, RecordScopeOperation.Update, cancellationToken, allowShare: false)
                        || await InScopeAsync(tenant!, store, before, RecordScopeOperation.Assign, cancellationToken)))
                {
                    return OwnerOutOfScope<RecordData>(store);
                }
            }
            else if (!await InScopeAsync(tenant!, store, updated, RecordScopeOperation.Update, cancellationToken))
            {
                return OwnerOutOfScope<RecordData>(store);
            }

            Record(tenant!, command.Source, updated.EntityKey, updated.Id, AuditAction.Updated, DomainEventTypes.RecordUpdated, before.Values, updated.Values, updated.Version, command.Reason, CompanyIdOf(store, updated.Values));
            await unitOfWork.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            saved = true;
            return RecordResult<RecordData>.Ok(Present(updated, hidden, custom));
        }
        catch (RecordValidationException invalid)
        {
            return Invalid<RecordData>(invalid.Errors);
        }
        catch (RecordAccessDeniedException denied)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, denied.ServerMessage);
        }

        catch (RecordConflictException conflict)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, conflict.ServerMessage);
        }
        finally
        {
            if (!saved)
            {
                changes.Discard();
            }
        }
    }

    public async Task<RecordResult<bool>> DeleteAsync(
        RecordRef record, long? expectedVersion, CancellationToken cancellationToken, ExecutionSource source = ExecutionSource.Api)
    {
        var (gate, tenant, store) = await AuthorizeAsync<bool>(record.EntityKey, RecordOperation.Delete, cancellationToken);
        if (gate is not null)
        {
            return gate;
        }

        var found = await store!.FindAsync(record.Id, cancellationToken);
        if (await WriteScopeGateAsync<bool>(tenant!, store, found, RecordScopeOperation.Delete, cancellationToken) is { } scopeGate)
        {
            return scopeGate;
        }

        RecordData before = found!;

        // Silme de bağlı kayıt yazabilir (ör. muhasebe ters fişi ve belge numarası): hepsi silmeyle aynı işlemde kesinleşir. Dış işlem varsa yenisi açılmaz.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        using IPendingChanges changes = unitOfWork.TrackChanges();
        bool saved = false;
        try
        {
            if (!await store.DeleteAsync(record.Id, expectedVersion, cancellationToken))
            {
                return NotFound<bool>();
            }

            await RemoveSharesAsync(tenant!, store, record.Id, cancellationToken);
            Record(tenant!, source, before.EntityKey, before.Id, AuditAction.Deleted, DomainEventTypes.RecordDeleted, before.Values, after: null, before.Version + 1, reason: null, CompanyIdOf(store, before.Values));
            await unitOfWork.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            saved = true;
            return RecordResult<bool>.Ok(true);
        }
        catch (RecordValidationException invalid)
        {
            return Invalid<bool>(invalid.Errors);
        }
        catch (RecordAccessDeniedException denied)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.PermissionDenied, denied.ServerMessage);
        }

        catch (RecordConflictException conflict)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.Conflict, conflict.ServerMessage);
        }
        finally
        {
            if (!saved)
            {
                changes.Discard();
            }
        }
    }

    public async Task<RecordResult<MergePreview>> PreviewMergeAsync(string entityKey, MergeRequest request, CancellationToken cancellationToken)
    {
        var prepared = await PrepareMergeAsync<MergePreview>(entityKey, request, cancellationToken);
        if (prepared.Gate is not null)
        {
            return prepared.Gate;
        }

        try
        {
            var (tenant, store, mergeable) = (prepared.Tenant!, prepared.Store!, prepared.Mergeable!);
            var preview = await mergeable.PreviewMergeAsync(request, cancellationToken);
            if (preview is null)
            {
                return NotFound<MergePreview>();
            }

            var plan = await PlanReferencesAsync(store, mergeable, request, cancellationToken);
            var moves = await AttachmentMovesAsync(store, mergeable, request, cancellationToken);
            IReadOnlyList<MergeImpact> attached = attachments is null ? [] : await attachments.PlanAsync(moves, cancellationToken);
            return RecordResult<MergePreview>.Ok(preview with
            {
                Impacts = [.. preview.Impacts, .. plan.Impacts, .. attached],
                Blockers = [.. preview.Blockers, .. plan.Blockers],
            });
        }
        catch (RecordConflictException conflict)
        {
            return RecordResult<MergePreview>.Fail(RecordErrorCode.Conflict, conflict.ServerMessage);
        }
    }

    public async Task<RecordResult<MergeResult>> MergeAsync(
        string entityKey, MergeRequest request, CancellationToken cancellationToken, ExecutionSource source = ExecutionSource.Api)
    {
        var prepared = await PrepareMergeAsync<MergeResult>(entityKey, request, cancellationToken);
        if (prepared.Gate is not null)
        {
            return prepared.Gate;
        }

        var (tenant, store, mergeable) = (prepared.Tenant!, prepared.Store!, prepared.Mergeable!);
        using IPendingChanges changes = unitOfWork.TrackChanges();
        bool saved = false;
        try
        {
            // Çözülemeyen bağlılık varsa hiçbir şey hazırlanmaz (kısmi birleştirme olmaz).
            var plan = await PlanReferencesAsync(store, mergeable, request, cancellationToken);
            if (plan.Blockers.Count > 0)
            {
                return Invalid<MergeResult>([.. plan.Blockers.Select(b => new RecordFieldError("merge", b))]);
            }

            // Kimlikler depo kaynağı kaldırmadan önce çözülür.
            var moves = await AttachmentMovesAsync(store, mergeable, request, cancellationToken);

            // Depo kendi engellerini RecordValidationException ile bildirir (önizleme ve birleştirme aynı yoldan geçer).
            var outcome = await mergeable.MergeAsync(request, cancellationToken);
            if (outcome is null)
            {
                return NotFound<MergeResult>();
            }

            if (references is not null && mergeable.SharedEntityKey is { } sharedKey
                && await mergeable.SharedIdOfAsync(request.SourceId, cancellationToken) is { } sourceShared
                && await mergeable.SharedIdOfAsync(request.TargetId, cancellationToken) is { } targetShared)
            {
                await references.ApplyAsync(sharedKey, OwnerPrefix(store), sourceShared, targetShared, cancellationToken);
            }

            var before = outcome.TargetBefore.Values;
            var after = outcome.TargetAfter.Values.DeepClone().AsObject();
            after["mergedFrom"] = request.SourceId.ToString();
            var gone = new JsonObject { ["mergedInto"] = request.TargetId.ToString() };
            Record(tenant, source, entityKey, request.TargetId, AuditAction.Merged, DomainEventTypes.RecordUpdated,
                before, after, outcome.TargetAfter.Version, reason: null, CompanyIdOf(store, outcome.TargetAfter.Values));
            Record(tenant, source, entityKey, request.SourceId, AuditAction.Merged, DomainEventTypes.RecordMerged,
                outcome.SourceBefore.Values, gone, outcome.SourceBefore.Version + 1, reason: null, CompanyIdOf(store, outcome.SourceBefore.Values));
            IReadOnlyList<MergeImpact> attached = [];
            if (attachments is not null)
            {
                attached = await attachments.PlanAsync(moves, cancellationToken);
                await attachments.MoveAsync(moves, cancellationToken);
            }

            await RemoveSharesAsync(tenant, store, request.SourceId, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            saved = true;
            return RecordResult<MergeResult>.Ok(
                new MergeResult(outcome.TargetAfter, request.SourceId, [.. outcome.Impacts, .. plan.Impacts, .. attached]));
        }
        catch (RecordValidationException invalid)
        {
            return Invalid<MergeResult>(invalid.Errors);
        }
        catch (RecordConflictException conflict)
        {
            return RecordResult<MergeResult>.Fail(RecordErrorCode.Conflict, conflict.ServerMessage);
        }
        finally
        {
            if (!saved)
            {
                changes.Discard();
            }
        }
    }

    public async Task<RecordResult<MergeLink>> ResolveMergedAsync(RecordRef record, CancellationToken cancellationToken)
    {
        var (gate, tenant, store) = await AuthorizeAsync<MergeLink>(record.EntityKey, RecordOperation.Read, cancellationToken);
        if (gate is not null)
        {
            return gate;
        }

        if (store is not IMergeableRecordStore mergeable || await mergeable.FindMergeLinkAsync(record.Id, cancellationToken) is not { } link)
        {
            return NotFound<MergeLink>();
        }

        // Hedefi göremeyen, eski kimliğin nereye gittiğini de öğrenmez.
        var target = await store.FindAsync(link.TargetId, cancellationToken);
        return target is not null && await InScopeAsync(tenant!, store, target, RecordScopeOperation.Read, cancellationToken)
            ? RecordResult<MergeLink>.Ok(link)
            : NotFound<MergeLink>();
    }

    public async Task<RecordResult<T>> RunAtomicAsync<T>(Func<CancellationToken, Task<RecordResult<T>>> work, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Dış işlem varsa (null) geri alma onu açanındır: izleyiciye burada dokunulmaz.
        using IPendingChanges? changes = transaction is null ? null : unitOfWork.TrackChanges();
        bool committed = false;
        try
        {
            var result = await work(cancellationToken);
            if (transaction is not null && result.IsSuccess)
            {
                await transaction.CommitAsync(cancellationToken);
                committed = true;
            }

            // Başarısız sonuçta (ya da istisnada) işlem commit edilmeden atılır: tüm yazımlar geri alınır.
            return result;
        }
        finally
        {
            // Geri alınan işlemde kaydedilmiş satırlar izleyicide yazılmış görünmeye devam etmemeli.
            if (!committed)
            {
                changes?.Discard();
            }
        }
    }

    private sealed record PreparedMerge<T>(RecordResult<T>? Gate, TenantContext? Tenant, IRecordStore? Store, IMergeableRecordStore? Mergeable);

    /// <summary>
    /// Önizleme ve birleştirme ortak adımları: tenant, lisans, birleştirme izni, kaynak ve hedefin okunabilir ve kapsamda
    /// olması, gizli alan yokluğu. Kaynak daha önce birleştirilmişse (tekrarlanan istek) çakışma olarak hedefi bildirir.
    /// </summary>
    private async Task<PreparedMerge<T>> PrepareMergeAsync<T>(string entityKey, MergeRequest request, CancellationToken cancellationToken)
    {
        var (gate, tenant, store) = await AuthorizeAsync<T>(entityKey, RecordOperation.Merge, cancellationToken);
        if (gate is not null)
        {
            return new(gate, null, null, null);
        }

        if (store is not IMergeableRecordStore mergeable)
        {
            return new(Invalid<T>([new RecordFieldError("entityKey", ServerMessages.Record.NotMergeable)]), null, null, null);
        }

        if (request.SourceId == request.TargetId || request.SourceId == Guid.Empty || request.TargetId == Guid.Empty)
        {
            return new(Invalid<T>([new RecordFieldError("targetId", ServerMessages.Record.MergeSelf)]), null, null, null);
        }

        var target = await store.FindAsync(request.TargetId, cancellationToken);
        var source = await store.FindAsync(request.SourceId, cancellationToken);
        var targetVisible = target is not null && await InScopeAsync(tenant!, store, target, RecordScopeOperation.Read, cancellationToken);
        if (source is null && targetVisible && await mergeable.FindMergeLinkAsync(request.SourceId, cancellationToken) is { } link)
        {
            // Tekrarlanan istek: kaynak zaten kaldırıldı. Sessizce başarı dönmeyiz; hedefin güncel sürümüyle yeniden denenmeli.
            return new(RecordResult<T>.Fail(RecordErrorCode.Conflict,
                $"Bu kayıt zaten birleştirilmiş (hedef: {link.TargetId}, {link.MergedAt:O})."), null, null, null);
        }

        if (source is null || !targetVisible || !await InScopeAsync(tenant!, store, source, RecordScopeOperation.Read, cancellationToken))
        {
            return new(NotFound<T>(), null, null, null);
        }

        // Okunabilir ama işlem kapsamı dışında: hedef güncellenir (Update), kaynak kaldırılır (Delete); aksi halde 403.
        if (!await InScopeAsync(tenant!, store, target!, RecordScopeOperation.Update, cancellationToken)
            || !await InScopeAsync(tenant!, store, source, RecordScopeOperation.Delete, cancellationToken))
        {
            return new(RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied), null, null, null);
        }

        if ((await fieldAccess.GetHiddenFieldsAsync(tenant!, store.EntityKey, cancellationToken)).Count > 0)
        {
            return new(RecordResult<T>.Fail(RecordErrorCode.PermissionDenied,
                ServerMessages.Record.HiddenFieldMergeDenied), null, null, null);
        }

        return new(null, tenant, store, mergeable);
    }

    // Modülün kendi başvuruları deposunca taşınır; ortak kayda başka modüllerden gelenler burada planlanır.
    private async Task<SharedReferencePlan> PlanReferencesAsync(
        IRecordStore store, IMergeableRecordStore mergeable, MergeRequest request, CancellationToken cancellationToken)
    {
        if (references is null || mergeable.SharedEntityKey is not { } sharedKey
            || await mergeable.SharedIdOfAsync(request.SourceId, cancellationToken) is not { } sourceShared
            || await mergeable.SharedIdOfAsync(request.TargetId, cancellationToken) is not { } targetShared)
        {
            return SharedReferencePlan.None;
        }

        return await references.PlanAsync(sharedKey, OwnerPrefix(store), sourceShared, targetShared, cancellationToken);
    }

    // Not ve dosyalar hem uzantı kimliğine hem (varsa) ortak kayda bağlanmış olabilir.
    private static async Task<IReadOnlyList<RecordRebind>> AttachmentMovesAsync(
        IRecordStore store, IMergeableRecordStore mergeable, MergeRequest request, CancellationToken cancellationToken)
    {
        List<RecordRebind> moves = [new(store.EntityKey, request.SourceId, request.TargetId)];
        if (mergeable.SharedEntityKey is { } sharedKey
            && await mergeable.SharedIdOfAsync(request.SourceId, cancellationToken) is { } sourceShared
            && await mergeable.SharedIdOfAsync(request.TargetId, cancellationToken) is { } targetShared)
        {
            moves.Add(new(sharedKey, sourceShared, targetShared));
        }

        return moves;
    }

    // Silinen (ya da birleştirmede kaynak) ana kaydın paylaşım satırları aynı SaveChanges içinde silinir (ADR-0069).
    private async Task RemoveSharesAsync(TenantContext tenant, IRecordStore store, Guid recordId, CancellationToken cancellationToken)
    {
        if (shareCleanup is not null && store.ScopeEntityKey == store.EntityKey)
        {
            await shareCleanup.RemoveForRecordAsync(tenant, store.EntityKey, recordId, cancellationToken);
        }
    }

    private static string OwnerPrefix(IRecordStore store) => store.EntityKey[..(store.EntityKey.IndexOf('.') + 1)];

    // Güncelleme sonrası sahip alanı değiştiyse yeni sahibin denetimi atama sayılır.
    private static bool OwnerChanged(IRecordStore store, RecordData before, RecordData after)
    {
        string field = store.OwnerField ?? OwnedRecordType.OwnerField;
        return !JsonNode.DeepEquals(before.Values[field], after.Values[field]);
    }

    /// <summary>
    /// Adım 4, veri kapsamı: kayıt türünün sorumlu alanı varsa sorumlu kişinin kapsamında olmalıdır. Sorumlusu boş kayıt
    /// yalnızca "tüm kayıtlar" kapsamında görünür. Kapsam istek başına bir kez hesaplanır (servis saklar).
    /// </summary>
    private async Task<bool> InScopeAsync(
        TenantContext tenant, IRecordStore store, RecordData record, RecordScopeOperation operation, CancellationToken cancellationToken, bool allowShare = true)
    {
        // Şirket kapsamı (ADR-0008): şirket kapsamlı kayıt yalnızca erişilebilir şirketlerde görünür.
        if (!InCompanyScope(store, record))
        {
            return false;
        }

        // Kapsamı üst kayıttan türeyen alt kayıt: ekleme, silme ve atama ana kaydın güncellemesidir (ana kaydın Update düzeyi).
        if (store.ScopeEntityKey != store.EntityKey && operation is (RecordScopeOperation.Delete or RecordScopeOperation.Assign))
        {
            operation = RecordScopeOperation.Update;
        }

        if (!store.UsesOwnerScope || await dataScope.GetOwnersAsync(tenant, store.ScopeEntityKey, operation, cancellationToken) is not { } owners)
        {
            return true;
        }

        if (await store.IsInOwnerScopeAsync(record, owners, operation, cancellationToken))
        {
            return true;
        }

        // Kayıt paylaşımı (ADR-0069): sahip kapsamının alternatifi; şirket kapsamı yukarıda zaten geçti. Ana kayıtta kendi kimliği,
        // alt kayıtta (IParentScopedRecordStore) ana kaydın kimliği sorulur; ana kayda verilen hak alt kayda aynen iner.
        if (!allowShare || shares is null || !SharesApply(store))
        {
            return false;
        }

        // Birden çok ana kayda bağlı alt kayıtta (ör. firma ilişkisi) her ucu depo değerlendirir: sahip kapsamı ya da paylaşım.
        if (store is IMultiParentScopedRecordStore multi)
        {
            RecordShareRights right = ToShareRight(operation);
            return await multi.IsInSharedScopeAsync(
                record, owners, (parentId, token) => shares.HasRightAsync(tenant, store.ScopeEntityKey, parentId, right, token), cancellationToken);
        }

        Guid? sharedId = store.ScopeEntityKey == store.EntityKey ? record.Id : ((IParentScopedRecordStore)store).ParentIdOf(record);
        return sharedId is { } id
            && await shares.HasRightAsync(tenant, store.ScopeEntityKey, id, ToShareRight(operation), cancellationToken);
    }

    // Paylaşım ana kayıtta ya da ana kaydın kimliğini bildiren alt kayıt deposunda uygulanır.
    private static bool SharesApply(IRecordStore store) =>
        store.SupportsSharing && (store.ScopeEntityKey == store.EntityKey || store is IParentScopedRecordStore);

    private static RecordShareRights ToShareRight(RecordScopeOperation operation) => operation switch
    {
        RecordScopeOperation.Update => RecordShareRights.Update,
        RecordScopeOperation.Delete => RecordShareRights.Delete,
        RecordScopeOperation.Assign => RecordShareRights.Assign,
        _ => RecordShareRights.Read,
    };

    /// <summary>
    /// Güncelleme/silme için iki aşamalı kapsam kapısı: önce okuma kapsamı (kayıt yok ya da okunamıyorsa 404, varlığı sızmaz),
    /// sonra işlem kapsamı (okunabilir ama işlem kapsamı dışındaysa 403). Geçerse <c>null</c>.
    /// </summary>
    private async Task<RecordResult<T>?> WriteScopeGateAsync<T>(
        TenantContext tenant, IRecordStore store, RecordData? record, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        if (record is null || !await InScopeAsync(tenant, store, record, RecordScopeOperation.Read, cancellationToken))
        {
            return NotFound<T>();
        }

        return await InScopeAsync(tenant, store, record, operation, cancellationToken)
            ? null
            : RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
    }

    // Özel alanı olan türde etkin alan tanımları; diğerlerinde boş (veritabanına gidilmez).
    private static readonly IReadOnlySet<string> NoRequired = new HashSet<string>();

    // Sistemin yönettiği alan, düzen zorunlu kılsa da istenmez (IRecordStore.SystemManagedFieldsAsync).
    private async Task<IReadOnlySet<string>> ExtraRequiredAsync(TenantContext tenant, IRecordStore store, CancellationToken cancellationToken)
    {
        var required = formLayouts is null ? NoRequired : await formLayouts.GetRequiredFieldsAsync(tenant, store.EntityKey, cancellationToken);
        if (required.Count == 0)
        {
            return required;
        }

        var managed = await store.SystemManagedFieldsAsync(cancellationToken);
        return managed.Count == 0 ? required : required.Where(k => !managed.Contains(k)).ToHashSet(StringComparer.Ordinal);
    }

    private async Task<IReadOnlyList<Customization.CustomFieldInfo>> CustomFieldsAsync(
        TenantContext tenant, IRecordStore store, CancellationToken cancellationToken) =>
        store.SupportsCustomFields ? await customFields.GetFieldsAsync(tenant, store.EntityKey, cancellationToken) : [];

    private static RecordData Present(RecordData data, IReadOnlySet<string> hidden, IReadOnlyList<Customization.CustomFieldInfo> custom) =>
        Strip(data.Values.ContainsKey(RecordFields.Custom) ? RecordCustomFields.Present(data, custom) : data, hidden);

    // Kayıt, gizli alanları çıkarılmış haliyle verilir (kopya; depo verisi değişmez).
    private static RecordData Strip(RecordData data, IReadOnlySet<string> hidden)
    {
        if (hidden.Count == 0)
        {
            return data;
        }

        var values = data.Values.DeepClone().AsObject();
        foreach (var field in hidden)
        {
            values.Remove(field);
        }

        return data with { Values = values };
    }

    // Gizli alanlar çıkarılmış değerler; gizli alana boş olmayan değer verilmişse null (yazma reddedilir).
    private static JsonObject? WithoutHidden(JsonObject values, IReadOnlySet<string> hidden)
    {
        if (hidden.Count == 0 || !values.Any(p => hidden.Contains(p.Key)))
        {
            return values;
        }

        var kept = new JsonObject();
        foreach (var (name, node) in values)
        {
            if (!hidden.Contains(name))
            {
                kept[name] = node?.DeepClone();
            }
            else if (node is not null)
            {
                return null;
            }
        }

        return kept;
    }

    private static RecordResult<T> HiddenFieldDenied<T>() =>
        RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.HiddenFieldDenied);

    // Oluşturulan ya da güncellenen kaydın sorumlusu kapsam dışında: kayıt yazılmaz.
    // Kapsamı üst kayıttan türeyen alt kayıt türlerinde (sorumlu alanı yok) hata genel sorumlu alan adıyla verilir.
    private static RecordResult<T> OwnerOutOfScope<T>(IRecordStore store) =>
        Invalid<T>([new RecordFieldError(store.OwnerField ?? OwnedRecordType.OwnerField, ServerMessages.Record.OwnerOutOfScope)]);

    /// <summary>Adım 1-3: tenant, lisans, yetki. Geçemezse hazır hata sonucu döner.</summary>
    private async Task<(RecordResult<T>? Gate, TenantContext? Tenant, IRecordStore? Store)> AuthorizeAsync<T>(
        string entityKey, RecordOperation operation, CancellationToken cancellationToken)
    {
        if (tenantAccessor.Current is not { } tenant)
        {
            return (RecordResult<T>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant), null, null);
        }

        // Kişisel erişim anahtarı yalnızca okur: yazma işlemi depoya bakmadan reddedilir.
        if (tenant.ReadOnly && operation != RecordOperation.Read)
        {
            return (RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied), null, null);
        }

        if (stores.Find(entityKey) is not { } store)
        {
            return (RecordResult<T>.Fail(RecordErrorCode.UnknownEntity, ServerMessages.Record.UnknownEntity(entityKey)), null, null);
        }

        if (!await entitlements.CanUseAsync(tenant.TenantId, store.FeatureKey, cancellationToken))
        {
            return (RecordResult<T>.Fail(RecordErrorCode.FeatureNotLicensed, ServerMessages.Record.FeatureNotLicensed), null, null);
        }

        if (!await permissions.HasPermissionAsync(tenant, store.EntityKey, operation, cancellationToken))
        {
            return (RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied), null, null);
        }

        return (null, tenant, store);
    }

    /// <summary>
    /// Adım 7-8: audit ve olay; kayıtla birlikte yazılmak üzere hazırlanır. Abonenin değişikliğinde kaynak arka plan
    /// işidir, correlation tetikleyen olaydan gelir.
    /// </summary>
    private void Record(
        TenantContext tenant,
        ExecutionSource source,
        string entityKey,
        Guid recordId,
        AuditAction action,
        string eventType,
        JsonObject? before,
        JsonObject? after,
        long sequence,
        string? reason,
        Guid? companyId)
    {
        var cause = handling?.Event;
        if (cause is not null)
        {
            source = ExecutionSource.BackgroundJob;
        }

        var correlation = cause?.CorrelationId ?? Activity.Current?.TraceId.ToString();
        var changes = RecordDiff.Compute(RecordCustomFields.Flatten(before), RecordCustomFields.Flatten(after));
        audit.Add(new AuditEntry(tenant.TenantId, tenant.UserId, entityKey, recordId, action, changes, source, correlation)
        {
            Subscription = handling?.Subscription,
        });
        outbox.Add(new DomainEvent(tenant.TenantId, eventType, entityKey, recordId, changes.DeepClone().AsObject())
        {
            Sequence = sequence,
            // Yalnızca şirket kapsamlı kaydın işletici şirketi; ortak kayıtta boş. Abonenin ürettiği olayda tetikleyen
            // olayın şirketine düşer (neden zinciri). CRM "companyId" (müşteri firma) gibi alanlar buraya sızmaz.
            CompanyId = companyId ?? cause?.CompanyId,
            UserId = tenant.UserId,
            Source = source,
            CorrelationId = correlation,
            CausationId = cause?.Id,
            Depth = cause is null ? 0 : cause.Depth + 1,
            Reason = reason,
        });
    }

    /// <summary>
    /// Kaydın işletici şirketi bu oturumda erişilebilir mi (ADR-0008). Ortak depoda (CompanyField null) ya da süzgeç
    /// yokken (yönetici/arka plan) her zaman doğru. Değeri olmayan şirket kapsamlı kayıt kapsam dışı sayılır.
    /// </summary>
    private bool InCompanyScope(IRecordStore store, RecordData record) =>
        store.CompanyField is not { } field
        || CompanyScope() is not { } companies
        || (TryCompanyId(record.Values, field, out var id) && companies.Contains(id));

    /// <summary>
    /// Şirket okuma kapsamı (ADR-0008): erişilebilir şirketler. Null = süzgeç yok — bütün şirketlere erişen yönetici ya da
    /// şirket bağlamı olmayan arka plan/sistem (tenant geneli). Boş küme = hiçbir şirkete erişim yok.
    /// </summary>
    private IReadOnlySet<Guid>? CompanyScope()
    {
        var company = companyAccessor.Current;
        return company is null || company.IsAllCompanies ? null : company.AccessibleCompanyIds;
    }

    /// <summary>
    /// Şirket kapsamlı kayıt oluşturulurken şirketini belirler ve denetler (ADR-0008): değer verilmemişse aktif şirkete
    /// düşer; verilen veya düşen değer erişilebilir olmalıdır. Şirket bağlamı yoksa (arka plan/sistem) kapsam uygulanmaz.
    /// Hata varsa alan hatası, yoksa <c>null</c>.
    /// </summary>
    private RecordFieldError? EnsureWritableCompany(JsonObject values, string field)
    {
        if (companyAccessor.Current is not { } company)
        {
            return null;
        }

        if (!TryCompanyId(values, field, out var requested))
        {
            if (company.ActiveCompanyId is not { } active)
            {
                return new RecordFieldError(field, ServerMessages.Record.CompanyRequired);
            }

            values[field] = active.ToString();
            return null;
        }

        return company.CanAccess(requested) ? null : new RecordFieldError(field, ServerMessages.Record.CompanyDenied);
    }

    private static bool ChangesCompany(JsonObject before, JsonObject values, string field)
    {
        // Alan güncellemede yoksa mevcut değer korunur; değişiklik sayılmaz.
        if (!values.TryGetPropertyValue(field, out var node))
        {
            return false;
        }

        return !JsonNode.DeepEquals(node, before.TryGetPropertyValue(field, out var current) ? current : null);
    }

    private static bool TryCompanyId(JsonObject values, string field, out Guid id)
    {
        id = Guid.Empty;
        return values.TryGetPropertyValue(field, out var node)
            && node is JsonValue value
            && value.TryGetValue<string>(out var text)
            && Guid.TryParse(text, out id);
    }

    // Olay zarfının işletici şirketi: yalnızca şirket kapsamlı depoda, CompanyField değerinden (ADR-0008). Ortak depoda null.
    private static Guid? CompanyIdOf(IRecordStore store, JsonObject values) =>
        store.CompanyField is { } field && TryCompanyId(values, field, out var id) ? id : null;

    private static RecordResult<T> NotFound<T>() => RecordResult<T>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);

    private static RecordResult<T> Invalid<T>(IReadOnlyList<RecordFieldError> errors) =>
        RecordResult<T>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);
}

/// <summary>İki kayıt hali arasındaki fark: { "alan": { "old": ..., "new": ... } }. Yalnızca değişen alanlar.</summary>
public static class RecordDiff
{
    public static JsonObject Compute(JsonObject? before, JsonObject? after)
    {
        var changes = new JsonObject();
        var fields = (before?.Select(p => p.Key) ?? Enumerable.Empty<string>())
            .Union(after?.Select(p => p.Key) ?? Enumerable.Empty<string>(), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        foreach (var field in fields)
        {
            var oldValue = before is not null && before.TryGetPropertyValue(field, out var o) ? o : null;
            var newValue = after is not null && after.TryGetPropertyValue(field, out var n) ? n : null;
            if (JsonNode.DeepEquals(oldValue, newValue))
            {
                continue;
            }

            var change = new JsonObject();
            if (before is not null)
            {
                change["old"] = oldValue?.DeepClone();
            }

            if (after is not null)
            {
                change["new"] = newValue?.DeepClone();
            }

            changes[field] = change;
        }

        return changes;
    }
}

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Sequences;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Satış sırası iş akışı kapısı (istek ömürlü). Bağlantının durum ve ilerleme alanları genel kayıt uçlarından yazılamaz; yalnızca
/// sunucu kodu (çıkar, ileride tamamla/atla/ertele) bu kapıyı açarak boru hattı üzerinden yazar.
/// </summary>
internal sealed class SequenceWorkflowGate
{
    public bool IsOpen { get; private set; }

    public IDisposable Open()
    {
        IsOpen = true;
        return new Closer(this);
    }

    private sealed class Closer(SequenceWorkflowGate gate) : IDisposable
    {
        public void Dispose() => gate.IsOpen = false;
    }
}

/// <summary>
/// Satış sırası tanımı: "crm.sales-sequence". Rakip kalıbıyla sahipsizdir; okuma <c>crm.sequences.read</c>, yazma ve silme
/// <c>crm.sequences.manage</c>. Ad tenant içinde benzersizdir; adımsız sıra etkinleştirilemez; kayda bağlanmış sıra silinemez
/// ve hedef türü değişmez.
/// </summary>
internal sealed class SalesSequenceRecordStore(CrmStoreContext context) : CrmRecordStore<SalesSequence>(context)
{
    public override string EntityKey => CrmModule.Entities.SalesSequence;

    protected override string ReadPermission => CrmModule.Permissions.SequencesRead;

    protected override string WritePermission => CrmModule.Permissions.SequencesManage;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<SalesSequence>> Fields { get; } =
    [
        Field.Text<SalesSequence>("name", SalesSequence.NameMaxLength, s => s.Name, (s, v) => s.Name = v!, required: true),
        Field.Choice<SalesSequence>("targetType", SalesSequenceTarget.All, s => s.TargetType, (s, v) => s.TargetType = v),
        Field.Choice<SalesSequence>("status", SalesSequenceStatus.All, s => s.Status, (s, v) => s.Status = v),
        Field.Choice<SalesSequence>("dayMode", SalesSequenceDayMode.All, s => s.DayMode, (s, v) => s.DayMode = v),
        Field.Text<SalesSequence>("description", SalesSequence.DescriptionMaxLength, s => s.Description, (s, v) => s.Description = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<SalesSequence>> Filters { get; } =
        new Dictionary<string, RecordFilter<SalesSequence>>
        {
            ["status"] = (q, v, _) => v is { Length: > 0 } ? q.Where(s => s.Status == v) : null,
            ["targetType"] = (q, v, _) => v is { Length: > 0 } ? q.Where(s => s.TargetType == v) : null,
        };

    protected override IOrderedQueryable<SalesSequence> Order(IQueryable<SalesSequence> source) => source.OrderBy(s => s.Name);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = ["name", "-name", "status", "-status", "createdAt", "-createdAt"];

    protected override IOrderedQueryable<SalesSequence> Order(IQueryable<SalesSequence> source, string? sort) => sort switch
    {
        "-name" => source.OrderByDescending(s => s.Name),
        "status" => source.OrderBy(s => s.Status).ThenBy(s => s.Name),
        "-status" => source.OrderByDescending(s => s.Status).ThenBy(s => s.Name),
        "createdAt" => source.OrderBy(s => s.CreatedAt).ThenBy(s => s.Name),
        "-createdAt" => source.OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Name),
        _ => Order(source),
    };

    protected override IQueryable<SalesSequence> Search(IQueryable<SalesSequence> source, string term) =>
        source.Where(s => s.Name.Contains(term) || (s.Description != null && s.Description.Contains(term)));

    protected override async Task AppliedAsync(SalesSequence entity, JsonObject values, CancellationToken cancellationToken)
    {
        entity.Name = entity.Name.Trim();
        if (entity.Name.Length == 0)
        {
            throw new RecordValidationException([new RecordFieldError("name", ServerMessages.Validation.Required)]);
        }

        if (await Context.Data.Set<SalesSequence>().AnyAsync(s => s.Id != entity.Id && s.Name == entity.Name, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("name", CrmMessages.Sequence.NameTaken)]);
        }

        if (entity.Status == SalesSequenceStatus.Active
            && !await Context.Data.Set<SalesSequenceStep>().AnyAsync(s => s.SequenceId == entity.Id, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("status", CrmMessages.Sequence.NeedsSteps)]);
        }

        // Bağlantı varken hedef tür değişirse bağlı kayıtların türü sıradan ayrışır.
        string? stored = await Context.Data.Set<SalesSequence>().AsNoTracking()
            .Where(s => s.Id == entity.Id).Select(s => s.TargetType).SingleOrDefaultAsync(cancellationToken);
        if (stored is not null && stored != entity.TargetType
            && await Context.Data.Set<SalesSequenceEnrollment>().AnyAsync(e => e.SequenceId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Sequence.TargetTypeLocked);
        }
    }

    protected override async Task BeforeDeleteAsync(SalesSequence entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<SalesSequenceEnrollment>().AnyAsync(e => e.SequenceId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Sequence.InUse);
        }

        // Adımlar sıranın parçasıdır: bağlantı yoksa sırayla birlikte kalkar.
        Context.Data.Set<SalesSequenceStep>().RemoveRange(await Context.Data.Set<SalesSequenceStep>().Where(s => s.SequenceId == entity.Id).ToListAsync(cancellationToken));
    }
}

/// <summary>
/// Satış sırası adımı: "crm.sales-sequence-step". İzinler tanım ile aynıdır. En çok 20 adım; sırada etkin bağlantı varken adım
/// yazımı ve silme 409 döner (anlık görüntü tablosu yoktur, bağlantılar adımları sıradan okur); sonuç zorunluluğu yalnızca arama adımındadır.
/// </summary>
internal sealed class SalesSequenceStepRecordStore(CrmStoreContext context) : CrmRecordStore<SalesSequenceStep>(context)
{
    private bool creating;

    public override string EntityKey => CrmModule.Entities.SalesSequenceStep;

    protected override string ReadPermission => CrmModule.Permissions.SequencesRead;

    protected override string WritePermission => CrmModule.Permissions.SequencesManage;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<SalesSequenceStep>> Fields { get; } =
    [
        Field.SharedId<SalesSequenceStep>("sequenceId", s => s.SequenceId),
        Field.Count<SalesSequenceStep>("position", s => s.Position, (s, v) => s.Position = v),
        Field.Choice<SalesSequenceStep>("kind", SalesSequenceStepKind.All, s => s.Kind, (s, v) => s.Kind = v),
        Field.Text<SalesSequenceStep>("title", SalesSequenceStep.TitleMaxLength, s => s.Title, (s, v) => s.Title = v!, required: true),
        Field.Text<SalesSequenceStep>("instructions", SalesSequenceStep.InstructionsMaxLength, s => s.Instructions, (s, v) => s.Instructions = v),
        Field.Integer<SalesSequenceStep>("waitDays", 0, SalesSequenceStep.MaxWaitDays, s => s.WaitDays, (s, v) => s.WaitDays = v),
        Field.Flag<SalesSequenceStep>("requireOutcome", s => s.RequireOutcome, (s, v) => s.RequireOutcome = v),
        Field.Id<SalesSequenceStep>("emailTemplateId", s => s.EmailTemplateId, (s, v) => s.EmailTemplateId = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<SalesSequenceStep>> Filters { get; } =
        new Dictionary<string, RecordFilter<SalesSequenceStep>>
        {
            ["sequenceId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(s => s.SequenceId == id) : null,
        };

    protected override IOrderedQueryable<SalesSequenceStep> Order(IQueryable<SalesSequenceStep> source) =>
        source.OrderBy(s => s.SequenceId).ThenBy(s => s.Position);

    protected override IQueryable<SalesSequenceStep> Search(IQueryable<SalesSequenceStep> source, string term) =>
        source.Where(s => s.Title.Contains(term));

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        SalesSequenceStep entity, JsonObject values, CancellationToken cancellationToken)
    {
        var sequenceId = FieldNamed("sequenceId").Parse(values["sequenceId"]).Value as Guid?;
        if (sequenceId is null)
        {
            throw new RecordValidationException([new RecordFieldError("sequenceId", ServerMessages.Validation.Required)]);
        }

        if (!await Context.Data.Set<SalesSequence>().AnyAsync(s => s.Id == sequenceId.Value, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("sequenceId", CrmMessages.Sequence.SequenceNotFound)]);
        }

        creating = true;
        entity.SequenceId = sequenceId.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(SalesSequenceStep entity, JsonObject values, CancellationToken cancellationToken)
    {
        bool isNew = creating;
        creating = false;

        await EnsureUnlockedAsync(entity.SequenceId, cancellationToken);

        entity.Title = entity.Title.Trim();
        if (entity.Title.Length == 0)
        {
            throw new RecordValidationException([new RecordFieldError("title", ServerMessages.Validation.Required)]);
        }

        var errors = SequenceRules.ValidateStep(entity.Kind, entity.WaitDays, entity.RequireOutcome)
            .Select(e => new RecordFieldError(e.Field, e.Message)).ToList();
        if (entity.EmailTemplateId is not null && entity.Kind != SalesSequenceStepKind.Email)
        {
            errors.Add(new RecordFieldError("emailTemplateId", CrmMessages.Sequence.TemplateOnlyEmail));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        var siblings = Context.Data.Set<SalesSequenceStep>().Where(s => s.SequenceId == entity.SequenceId && s.Id != entity.Id);
        if (isNew && await siblings.CountAsync(cancellationToken) >= SalesSequenceStep.MaxStepsPerSequence)
        {
            throw new RecordValidationException([new RecordFieldError("sequenceId", CrmMessages.Sequence.StepLimit(SalesSequenceStep.MaxStepsPerSequence))]);
        }

        if (isNew && entity.Position == 0)
        {
            int? last = await siblings.Select(s => (int?)s.Position).MaxAsync(cancellationToken);
            entity.Position = (last ?? 0) + 1;
        }
        else if (entity.Position < 1 || await siblings.AnyAsync(s => s.Position == entity.Position, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("position", CrmMessages.Sequence.PositionTaken)]);
        }
    }

    protected override Task BeforeDeleteAsync(SalesSequenceStep entity, CancellationToken cancellationToken) =>
        EnsureUnlockedAsync(entity.SequenceId, cancellationToken);

    // Sırada etkin bağlantı varken adım değişmez (Active sıra için kural; devre dışı sıranın sürmekte olan bağlantıları da korunur).
    private async Task EnsureUnlockedAsync(Guid sequenceId, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<SalesSequenceEnrollment>().AnyAsync(
                e => e.SequenceId == sequenceId && e.Status == SequenceEnrollmentStatus.Active, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Sequence.StepsLocked);
        }
    }
}

/// <summary>
/// Satış sırasının bir kayda bağlantısı: "crm.sales-sequence-enrollment". Oluşturma = bağlama (yalnız etkin sıra, tür uyuşmalı,
/// kaydın sahibi olmalı, kayıt kapalı olmamalı, kayıt başına tek etkin bağlantı → 409; ilk vade <see cref="SequenceSchedule"/> ile).
/// Okuma ve yazma izni hedef türe göredir (müşteri adayı: leads.read/update; fırsat: opportunities.read/write) ve veri kapsamı hedef kaydın
/// sahibindendir. Genel uç salt okunurdur: değişiklik yalnızca sunucu kapısıyla olur ("çıkar" durumu Removed yapar); silme yoktur.
/// </summary>
internal sealed class SalesSequenceEnrollmentRecordStore(CrmStoreContext context, SequenceWorkflowGate gate)
    : CrmRecordStore<SalesSequenceEnrollment>(context), IRecordStore
{
    private bool creating;

    public override string EntityKey => CrmModule.Entities.SalesSequenceEnrollment;

    protected override string ReadPermission => CrmModule.Permissions.LeadsRead;

    protected override string WritePermission => CrmModule.Permissions.LeadsUpdate;

    // Hedef türe göre izin: ya müşteri adayı ya fırsat iznine sahip olan kapıdan geçer, ayrım serviste yapılır. Silme hiçbir izinle açık değildir.
    IReadOnlyList<string>? IRecordStore.AnyPermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => [CrmModule.Permissions.LeadsRead, CrmModule.Permissions.OpportunitiesRead],
        RecordOperation.Delete => [],
        _ => [CrmModule.Permissions.LeadsUpdate, CrmModule.Permissions.OpportunitiesWrite],
    };

    protected override bool GateOpen => gate.IsOpen;

    protected override bool DefaultsOwnerToCurrentUser => false;

    // Veri kapsamı boru hattında değil RestrictAsync'te, hedef türün kendi okuma kapsamıyla uygulanır (aday ve fırsat kapsamı farklı olabilir).
    protected override bool UsesScope => false;

    protected override IReadOnlyList<RecordField<SalesSequenceEnrollment>> Fields { get; } =
    [
        Field.SharedId<SalesSequenceEnrollment>("sequenceId", e => e.SequenceId),
        Field.CreateOnlyId<SalesSequenceEnrollment>("leadId", e => e.LeadId),
        Field.CreateOnlyId<SalesSequenceEnrollment>("opportunityId", e => e.OpportunityId),
        Field.Choice<SalesSequenceEnrollment>("status", SequenceEnrollmentStatus.All, e => e.Status, (e, v) => e.Status = v).AsSystem(),
        Field.Text<SalesSequenceEnrollment>("endReason", SalesSequenceEnrollment.EndReasonMaxLength, e => e.EndReason, (e, v) => e.EndReason = v).AsSystem(),
        Field.Count<SalesSequenceEnrollment>("currentPosition", e => e.CurrentPosition, (e, v) => e.CurrentPosition = v).AsSystem(),
        Field.Date<SalesSequenceEnrollment>("currentDueAt", e => e.CurrentDueAt, (e, v) => e.CurrentDueAt = v).AsSystem(),
        Field.Time<SalesSequenceEnrollment>("startedAt", e => e.StartedAt, (e, v) => e.StartedAt = v ?? e.StartedAt).AsSystem(),
        Field.Time<SalesSequenceEnrollment>("endedAt", e => e.EndedAt, (e, v) => e.EndedAt = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<SalesSequenceEnrollment>> Filters { get; } =
        new Dictionary<string, RecordFilter<SalesSequenceEnrollment>>
        {
            ["sequenceId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(e => e.SequenceId == id) : null,
            ["leadId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(e => e.LeadId == id) : null,
            ["opportunityId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(e => e.OpportunityId == id) : null,
            ["status"] = (q, v, _) => v is { Length: > 0 } ? q.Where(e => e.Status == v) : null,
            // Hedef kaydın sorumlusu ("me" = oturum kullanıcısı): "İş listem" yalnızca kendi kayıtlarının adımlarını okur.
            ["ownerId"] = (q, v, ctx) => FilterValue.User(v, ctx) is { } user
                ? q.Where(e => (e.LeadId != null && ctx.Data.Set<Lead>().Any(l => l.Id == e.LeadId && l.OwnerId == user))
                    || (e.OpportunityId != null && ctx.Data.Set<Opportunity>().Any(o => o.Id == e.OpportunityId && o.OwnerId == user)))
                : null,
        };

    protected override IOrderedQueryable<SalesSequenceEnrollment> Order(IQueryable<SalesSequenceEnrollment> source) =>
        source.OrderBy(e => e.Status != SequenceEnrollmentStatus.Active).ThenBy(e => e.CurrentDueAt).ThenBy(e => e.CreatedAt);

    protected override IQueryable<SalesSequenceEnrollment> Search(IQueryable<SalesSequenceEnrollment> source, string term) =>
        source.Where(e => e.EndReason != null && e.EndReason.Contains(term));

    // Okuma izni ve veri kapsamı hedef türe göre: müşteri adayı bağlantısı aday okuma kapsamıyla, fırsat bağlantısı fırsat okuma kapsamıyla süzülür.
    // Hem liste hem tekil okuma (FindAsync) buradan geçer; kapsam dışı kayıt "bulunamadı" olur.
    protected override async Task<IQueryable<SalesSequenceEnrollment>> RestrictAsync(
        IQueryable<SalesSequenceEnrollment> source, CancellationToken cancellationToken)
    {
        bool leads = await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.LeadsRead, cancellationToken);
        bool opportunities = await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.OpportunitiesRead, cancellationToken);
        var leadOwners = leads ? await Context.Access.GetOwnersAsync(CrmModule.Entities.Lead, RecordScopeOperation.Read, cancellationToken) : null;
        var opportunityOwners = opportunities ? await Context.Access.GetOwnersAsync(CrmModule.Entities.Opportunity, RecordScopeOperation.Read, cancellationToken) : null;
        var leadSet = Context.Data.Set<Lead>();
        var opportunitySet = Context.Data.Set<Opportunity>();
        var leadIds = leadOwners?.Select(id => (Guid?)id).ToList() ?? [];
        var opportunityIds = opportunityOwners?.Select(id => (Guid?)id).ToList() ?? [];
        bool leadsAll = leads && leadOwners is null;
        bool opportunitiesAll = opportunities && opportunityOwners is null;
        bool leadsScoped = leads && leadOwners is not null;
        bool opportunitiesScoped = opportunities && opportunityOwners is not null;

        // Kayıt paylaşımı (ADR-0069): kapsamlı okumada Read hakkıyla paylaşılan aday/fırsatın adımları da görünür.
        List<Guid?> sharedLeads = leadsScoped
            ? [.. (await Context.Access.GetSharedIdsAsync(CrmModule.Entities.Lead, RecordScopeOperation.Read, cancellationToken)).Select(id => (Guid?)id)] : [];
        List<Guid?> sharedOpportunities = opportunitiesScoped
            ? [.. (await Context.Access.GetSharedIdsAsync(CrmModule.Entities.Opportunity, RecordScopeOperation.Read, cancellationToken)).Select(id => (Guid?)id)] : [];
        return source.Where(e =>
            (e.LeadId != null && (leadsAll || (leadsScoped && (leadSet.Any(l => l.Id == e.LeadId && leadIds.Contains(l.OwnerId)) || sharedLeads.Contains(e.LeadId)))))
            || (e.OpportunityId != null && (opportunitiesAll || (opportunitiesScoped
                && (opportunitySet.Any(o => o.Id == e.OpportunityId && opportunityIds.Contains(o.OwnerId)) || sharedOpportunities.Contains(e.OpportunityId))))));
    }

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        SalesSequenceEnrollment entity, JsonObject values, CancellationToken cancellationToken)
    {
        Guid? sequenceId = FieldNamed("sequenceId").Parse(values["sequenceId"]).Value as Guid?;
        Guid? leadId = FieldNamed("leadId").Parse(values["leadId"]).Value as Guid?;
        Guid? opportunityId = FieldNamed("opportunityId").Parse(values["opportunityId"]).Value as Guid?;
        if (sequenceId is null)
        {
            throw new RecordValidationException([new RecordFieldError("sequenceId", ServerMessages.Validation.Required)]);
        }

        if ((leadId is null) == (opportunityId is null))
        {
            throw new RecordValidationException([new RecordFieldError(leadId is null ? "leadId" : "opportunityId", CrmMessages.Sequence.TargetRequired)]);
        }

        var sequence = await Context.Data.Set<SalesSequence>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == sequenceId.Value, cancellationToken)
            ?? throw new RecordValidationException([new RecordFieldError("sequenceId", CrmMessages.Sequence.SequenceNotFound)]);
        if (sequence.Status != SalesSequenceStatus.Active)
        {
            throw new RecordValidationException([new RecordFieldError("sequenceId", CrmMessages.Sequence.SequenceNotActive)]);
        }

        string targetType = leadId is not null ? SalesSequenceTarget.Lead : SalesSequenceTarget.Opportunity;
        if (sequence.TargetType != targetType)
        {
            throw new RecordValidationException([new RecordFieldError("sequenceId", CrmMessages.Sequence.TargetMismatch)]);
        }

        string field = leadId is not null ? "leadId" : "opportunityId";
        await RequireWriteAsync(targetType, cancellationToken);
        var (ownerId, closed) = await LoadTargetAsync(targetType, leadId ?? opportunityId!.Value, field, cancellationToken);
        if (ownerId is null)
        {
            throw new RecordValidationException([new RecordFieldError(field, CrmMessages.Sequence.TargetHasNoOwner)]);
        }

        if (closed)
        {
            throw new RecordValidationException([new RecordFieldError(field, CrmMessages.Sequence.TargetClosed)]);
        }

        if (await Context.Data.Set<SalesSequenceEnrollment>().AnyAsync(
                e => e.Status == SequenceEnrollmentStatus.Active && e.LeadId == leadId && e.OpportunityId == opportunityId, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Sequence.AlreadyEnrolled);
        }

        var first = await Context.Data.Set<SalesSequenceStep>().AsNoTracking()
            .Where(s => s.SequenceId == sequence.Id).OrderBy(s => s.Position).FirstOrDefaultAsync(cancellationToken)
            ?? throw new RecordValidationException([new RecordFieldError("sequenceId", CrmMessages.Sequence.NeedsSteps)]);

        // Vade günü UTC takvim gününe göre hesaplanır (tenant saat dilimi yoktur).
        DateOnly today = DateOnly.FromDateTime(Context.Now.UtcDateTime);
        creating = true;
        entity.SequenceId = sequence.Id;
        entity.LeadId = leadId;
        entity.OpportunityId = opportunityId;
        entity.Status = SequenceEnrollmentStatus.Active;
        entity.StartedAt = Context.Now;
        entity.CurrentPosition = first.Position;
        entity.CurrentDueAt = SequenceSchedule.Due(today, first.WaitDays, sequence.DayMode);
        return (values, false);
    }

    protected override async Task AppliedAsync(SalesSequenceEnrollment entity, JsonObject values, CancellationToken cancellationToken)
    {
        bool isNew = creating;
        creating = false;
        if (isNew)
        {
            return;
        }

        // Genel uç salt okunurdur: yalnızca sunucu kapısı açıkken durum değişir.
        if (!gate.IsOpen)
        {
            throw new RecordConflictException(CrmMessages.Sequence.EnrollmentLocked);
        }

        string? stored = await Context.Data.Set<SalesSequenceEnrollment>().AsNoTracking()
            .Where(e => e.Id == entity.Id).Select(e => e.Status).SingleOrDefaultAsync(cancellationToken);
        if (stored != SequenceEnrollmentStatus.Active)
        {
            throw new RecordConflictException(CrmMessages.Sequence.NotActive);
        }

        string targetType = entity.LeadId is not null ? SalesSequenceTarget.Lead : SalesSequenceTarget.Opportunity;
        await RequireWriteAsync(targetType, cancellationToken);

        // Hedef kaydın okuma ve güncelleme kapsamı her ilerletmede yeniden doğrulanır (görülemeyen kayıt "bulunamadı", kapsam dışı 403).
        await LoadTargetAsync(targetType, entity.LeadId ?? entity.OpportunityId!.Value, entity.LeadId is not null ? "leadId" : "opportunityId", cancellationToken);
        if (entity.Status is SequenceEnrollmentStatus.Removed or SequenceEnrollmentStatus.Completed)
        {
            entity.EndedAt = Context.Now;
            entity.EndReason = entity.Status;
            entity.CurrentDueAt = null;
        }
    }

    private async Task RequireWriteAsync(string targetType, CancellationToken cancellationToken)
    {
        string permission = targetType == SalesSequenceTarget.Lead ? CrmModule.Permissions.LeadsUpdate : CrmModule.Permissions.OpportunitiesWrite;
        if (!await Context.Permissions.HasPermissionAsync(permission, cancellationToken))
        {
            throw new RecordAccessDeniedException(ServerMessages.Record.PermissionDenied);
        }
    }

    // Hedef kaydın sahibi ve kapalılığı. Görülemeyen kayıt "bulunamadı", görülen ama güncelleme kapsamı dışındaki 403 (alt kayıt kalıbı).
    private async Task<(Guid? OwnerId, bool Closed)> LoadTargetAsync(string targetType, Guid id, string field, CancellationToken cancellationToken)
    {
        string entityKey = targetType == SalesSequenceTarget.Lead ? CrmModule.Entities.Lead : CrmModule.Entities.Opportunity;
        Guid? ownerId = null;
        string status = string.Empty;
        bool found;
        if (targetType == SalesSequenceTarget.Lead)
        {
            var lead = await Context.Data.Set<Lead>().AsNoTracking().Where(l => l.Id == id).Select(l => new { l.OwnerId, l.Status }).SingleOrDefaultAsync(cancellationToken);
            found = lead is not null;
            ownerId = lead?.OwnerId;
            status = lead?.Status ?? string.Empty;
        }
        else
        {
            var opportunity = await Context.Data.Set<Opportunity>().AsNoTracking().Where(o => o.Id == id).Select(o => new { o.OwnerId, o.Status }).SingleOrDefaultAsync(cancellationToken);
            found = opportunity is not null;
            ownerId = opportunity?.OwnerId;
            status = opportunity?.Status ?? string.Empty;
        }

        var readScope = await Context.Access.GetOwnersAsync(entityKey, RecordScopeOperation.Read, cancellationToken);
        if (!found || !await Context.Access.CanAsync(entityKey, RecordOperation.Read, cancellationToken)
            || (readScope is not null && !(ownerId is { } viewer && readScope.Contains(viewer))
                && !(await Context.Access.GetSharedIdsAsync(entityKey, RecordScopeOperation.Read, cancellationToken)).Contains(id)))
        {
            throw new RecordValidationException([new RecordFieldError(field, CrmMessages.Sequence.TargetNotFound)]);
        }

        if (await Context.Access.GetOwnersAsync(entityKey, RecordScopeOperation.Update, cancellationToken) is { } updateScope
            && !(ownerId is { } editor && updateScope.Contains(editor))
            && !(await Context.Access.GetSharedIdsAsync(entityKey, RecordScopeOperation.Update, cancellationToken)).Contains(id))
        {
            throw new RecordAccessDeniedException(ServerMessages.Record.PermissionDenied);
        }

        return (ownerId, SequenceRules.ClosesEnrollment(targetType, status));
    }
}

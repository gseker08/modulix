using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Records;

/// <summary>
/// Planlama kayıtlarının (görev, etkinlik) kampanyadan türeyen ortak kuralları: kapsam kampanyanın sorumlusuna göredir ve arşivli kampanyada
/// ekleme, düzenleme ve silme yapılmaz (hedef kitle girdisi deseni).
/// </summary>
internal static class CampaignChildRules
{
    public static async Task<bool> IsInScopeAsync(MarketingStoreContext context, RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        if (!record.Values.TryGetPropertyValue("campaignId", out var node) || node is not JsonValue value
            || !value.TryGetValue<string>(out var text) || !Guid.TryParse(text, out var campaignId))
        {
            return false;
        }

        var ids = owners.Select(o => (Guid?)o).ToList();
        return await context.Data.Set<Campaign>().AsNoTracking().AnyAsync(c => c.Id == campaignId && ids.Contains(c.OwnerId), cancellationToken);
    }

    /// <summary>Kampanya arşivliyse çakışma fırlatır; kampanya yoksa (ya da başka tenant'ınsa) bulunamadı sayılır.</summary>
    public static async Task EnsureCampaignOpenAsync(MarketingStoreContext context, Guid campaignId, CancellationToken cancellationToken)
    {
        var archived = await context.Data.Set<Campaign>().AsNoTracking()
            .Where(c => c.Id == campaignId).Select(c => c.Status == CampaignStatuses.Archived).SingleAsync(cancellationToken);
        if (archived)
        {
            throw new RecordConflictException(MarketingMessages.Planning.ArchivedLocked);
        }
    }
}

/// <summary>Kampanya planlama görevi. Tamamlanma zamanı sunucuda yazılır; kapsam kampanyanın sorumlusundandır.</summary>
internal sealed class CampaignTaskRecordStore(MarketingStoreContext context) : MarketingRecordStore<CampaignTask>(context)
{
    public override string EntityKey => MarketingModule.Entities.CampaignTask;

    protected override string ReadPermission => MarketingModule.Permissions.CampaignTasksRead;

    protected override string WritePermission => MarketingModule.Permissions.CampaignTasksWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override bool UsesScope => true;

    protected override string ScopeEntityKey => MarketingModule.Entities.Campaign;

    protected override IReadOnlyList<RecordField<CampaignTask>> Fields { get; } =
    [
        Field.Reference<CampaignTask, Campaign>("campaignId", MarketingMessages.NotFound.Campaign, t => t.CampaignId, (t, v) => t.CampaignId = v ?? Guid.Empty, required: true, createOnly: true),
        Field.Text<CampaignTask>("subject", CampaignTask.SubjectMaxLength, t => t.Subject, (t, v) => t.Subject = v!, required: true),
        Field.Text<CampaignTask>("description", CampaignTask.DescriptionMaxLength, t => t.Description, (t, v) => t.Description = v),
        Field.Owner<CampaignTask>("assigneeId", t => t.AssigneeId, (t, v) => t.AssigneeId = v),
        Field.Date<CampaignTask>("dueOn", t => t.DueOn, (t, v) => t.DueOn = v),
        Field.Choice<CampaignTask>("status", CampaignTaskStatuses.All, t => t.Status, (t, v) => t.Status = v),
        Field.Time<CampaignTask>("completedAt", t => t.CompletedAt, (t, v) => t.CompletedAt = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<CampaignTask>> Filters { get; } = new Dictionary<string, RecordFilter<CampaignTask>>
    {
        ["campaignId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.CampaignId == id) : null,
        ["status"] = (q, v, _) => CampaignTaskStatuses.All.Contains(v) ? q.Where(x => x.Status == v) : null,
    };

    protected override IOrderedQueryable<CampaignTask> Order(IQueryable<CampaignTask> source) =>
        source.OrderBy(t => t.DueOn == null).ThenBy(t => t.DueOn).ThenBy(t => t.CreatedAt);

    // Liste başlıklarına göre sıralama; boş son tarih her iki yönde de sonda.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
    [
        "dueOn", "-dueOn", "subject", "-subject", "status", "-status", "createdAt", "-createdAt",
    ];

    protected override IOrderedQueryable<CampaignTask> Order(IQueryable<CampaignTask> source, string? sort) => sort switch
    {
        "dueOn" => source.OrderBy(t => t.DueOn == null).ThenBy(t => t.DueOn).ThenBy(t => t.CreatedAt),
        "-dueOn" => source.OrderBy(t => t.DueOn == null).ThenByDescending(t => t.DueOn).ThenBy(t => t.CreatedAt),
        "subject" => source.OrderBy(t => t.Subject),
        "-subject" => source.OrderByDescending(t => t.Subject),
        "status" => source.OrderBy(t => t.Status).ThenBy(t => t.CreatedAt),
        "-status" => source.OrderByDescending(t => t.Status).ThenBy(t => t.CreatedAt),
        "createdAt" => source.OrderBy(t => t.CreatedAt),
        "-createdAt" => source.OrderByDescending(t => t.CreatedAt),
        _ => Order(source),
    };

    protected override IQueryable<CampaignTask> Search(IQueryable<CampaignTask> source, string term) =>
        source.Where(t => t.Subject.Contains(term));

    protected override IQueryable<CampaignTask> ScopeToOwners(IQueryable<CampaignTask> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(o => (Guid?)o).ToList();
        var campaigns = Context.Data.Set<Campaign>().AsNoTracking();
        return source.Where(t => campaigns.Any(c => c.Id == t.CampaignId && ids.Contains(c.OwnerId)));
    }

    protected override Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        CampaignChildRules.IsInScopeAsync(Context, record, owners, cancellationToken);

    protected override async Task AppliedAsync(CampaignTask entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        await CampaignChildRules.EnsureCampaignOpenAsync(Context, entity.CampaignId, cancellationToken);

        // Tamamlanma zamanı yalnızca durumdan türer: Done'a geçince şimdi, Done'dan çıkınca boş; zaten Done ise ilk zaman korunur.
        if (entity.Status == CampaignTaskStatuses.Done)
        {
            entity.CompletedAt ??= Context.Time.GetUtcNow();
        }
        else
        {
            entity.CompletedAt = null;
        }
    }

    protected override async Task BeforeDeleteAsync(CampaignTask entity, CancellationToken cancellationToken) =>
        await CampaignChildRules.EnsureCampaignOpenAsync(Context, entity.CampaignId, cancellationToken);
}

/// <summary>Kampanya etkinliği. Bütçe ve gerçekleşen maliyet hassas alandır (financials.read); kapsam kampanyanın sorumlusundandır.</summary>
internal sealed class CampaignActivityRecordStore(MarketingStoreContext context) : MarketingRecordStore<CampaignActivity>(context)
{
    public override string EntityKey => MarketingModule.Entities.CampaignActivity;

    protected override string ReadPermission => MarketingModule.Permissions.CampaignActivitiesRead;

    protected override string WritePermission => MarketingModule.Permissions.CampaignActivitiesWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override bool UsesScope => true;

    protected override string ScopeEntityKey => MarketingModule.Entities.Campaign;

    protected override IReadOnlyList<RecordField<CampaignActivity>> Fields { get; } =
    [
        Field.Reference<CampaignActivity, Campaign>("campaignId", MarketingMessages.NotFound.Campaign, a => a.CampaignId, (a, v) => a.CampaignId = v ?? Guid.Empty, required: true, createOnly: true),
        Field.Text<CampaignActivity>("subject", CampaignActivity.SubjectMaxLength, a => a.Subject, (a, v) => a.Subject = v!, required: true),
        Field.Choice<CampaignActivity>("type", CampaignActivityTypes.All, a => a.Type, (a, v) => a.Type = v),
        Field.Choice<CampaignActivity>("channel", CampaignActivityChannels.All, a => CampaignActivityChannelRules.Effective(a.Channel, a.Type), (a, v) => a.Channel = v),
        Field.OptionalChoice<CampaignActivity>("activityType", CampaignActivityKinds.All, a => a.ActivityType, (a, v) => a.ActivityType = v),
        Field.Choice<CampaignActivity>("priority", CampaignActivityPriorities.All, a => a.Priority, (a, v) => a.Priority = v),
        Field.Time<CampaignActivity>("actualStart", a => a.ActualStart, (a, v) => a.ActualStart = v),
        Field.Time<CampaignActivity>("actualEnd", a => a.ActualEnd, (a, v) => a.ActualEnd = v),
        Field.Integer<CampaignActivity>("excludeContactedWithinDays", a => a.ExcludeContactedWithinDays, (a, v) => a.ExcludeContactedWithinDays = v,
            CampaignActivity.ExcludeContactedMaxDays),
        Field.Time<CampaignActivity>("plannedStart", a => a.PlannedStart, (a, v) => a.PlannedStart = v),
        Field.Time<CampaignActivity>("plannedEnd", a => a.PlannedEnd, (a, v) => a.PlannedEnd = v),
        Field.Money<CampaignActivity>("budget", a => a.Budget, (a, v) => a.Budget = v),
        Field.Money<CampaignActivity>("actualCost", a => a.ActualCost, (a, v) => a.ActualCost = v),
        Field.Owner<CampaignActivity>("ownerId", a => a.OwnerId, (a, v) => a.OwnerId = v),
        Field.Choice<CampaignActivity>("status", CampaignActivityStatuses.All, a => a.Status, (a, v) => a.Status = v),
        Field.Text<CampaignActivity>("notes", CampaignActivity.NotesMaxLength, a => a.Notes, (a, v) => a.Notes = v),
        Field.Time<CampaignActivity>("distributedAt", a => a.DistributedAt, (a, v) => a.DistributedAt = v).AsSystem(),
        Field.Integer<CampaignActivity>("distributedCount", a => a.DistributedCount, (a, v) => a.DistributedCount = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<CampaignActivity>> Filters { get; } = new Dictionary<string, RecordFilter<CampaignActivity>>
    {
        ["campaignId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.CampaignId == id) : null,
        ["status"] = (q, v, _) => CampaignActivityStatuses.All.Contains(v) ? q.Where(x => x.Status == v) : null,
        ["type"] = (q, v, _) => CampaignActivityTypes.All.Contains(v) ? q.Where(x => x.Type == v) : null,
        ["channel"] = (q, v, _) => CampaignActivityChannels.All.Contains(v) ? ByChannel(q, v) : null,
        ["ownerId"] = (q, v, c) => FilterValue.User(v, c) is { } id ? q.Where(x => x.OwnerId == id) : null,
    };

    // Okumadaki türetmeyle aynı: kanalı "Diğer" kalmış eski satır türünün kanalında sayılır.
    private static IQueryable<CampaignActivity> ByChannel(IQueryable<CampaignActivity> source, string channel)
    {
        var legacy = CampaignActivityChannelRules.ToType(channel);
        if (channel == CampaignActivityChannels.Other)
        {
            return source.Where(a => a.Channel == channel && a.Type == legacy);
        }

        return channel == CampaignActivityChannels.Email
            ? source.Where(a => a.Channel == channel)
            : source.Where(a => a.Channel == channel || (a.Channel == CampaignActivityChannels.Other && a.Type == legacy));
    }

    // Kampanya süzgeci olmayan liste ve raporlar şablonların etkinliklerini saymaz.
    protected override IQueryable<CampaignActivity> DefaultList(IQueryable<CampaignActivity> source, IReadOnlyDictionary<string, string>? filters)
    {
        if (filters?.ContainsKey("campaignId") == true)
        {
            return source;
        }

        var campaigns = Context.Data.Set<Campaign>().AsNoTracking();
        return source.Where(a => !campaigns.Any(c => c.Id == a.CampaignId && c.IsTemplate));
    }

    protected override IOrderedQueryable<CampaignActivity> Order(IQueryable<CampaignActivity> source) =>
        source.OrderBy(a => a.PlannedStart == null).ThenBy(a => a.PlannedStart).ThenBy(a => a.CreatedAt);

    // Liste başlıklarına göre sıralama; boş başlangıç her iki yönde de sonda. Bütçe ve maliyet hassas olduğu için sıralanamaz.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
    [
        "plannedStart", "-plannedStart", "subject", "-subject", "status", "-status", "channel", "-channel", "createdAt", "-createdAt",
    ];

    protected override IOrderedQueryable<CampaignActivity> Order(IQueryable<CampaignActivity> source, string? sort) => sort switch
    {
        "plannedStart" => source.OrderBy(a => a.PlannedStart == null).ThenBy(a => a.PlannedStart).ThenBy(a => a.CreatedAt),
        "-plannedStart" => source.OrderBy(a => a.PlannedStart == null).ThenByDescending(a => a.PlannedStart).ThenBy(a => a.CreatedAt),
        "subject" => source.OrderBy(a => a.Subject),
        "-subject" => source.OrderByDescending(a => a.Subject),
        "status" => source.OrderBy(a => a.Status).ThenBy(a => a.CreatedAt),
        "-status" => source.OrderByDescending(a => a.Status).ThenBy(a => a.CreatedAt),
        "channel" => source.OrderBy(a => a.Channel).ThenBy(a => a.CreatedAt),
        "-channel" => source.OrderByDescending(a => a.Channel).ThenBy(a => a.CreatedAt),
        "createdAt" => source.OrderBy(a => a.CreatedAt),
        "-createdAt" => source.OrderByDescending(a => a.CreatedAt),
        _ => Order(source),
    };

    protected override IQueryable<CampaignActivity> Search(IQueryable<CampaignActivity> source, string term) =>
        source.Where(a => a.Subject.Contains(term));

    protected override IQueryable<CampaignActivity> ScopeToOwners(IQueryable<CampaignActivity> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(o => (Guid?)o).ToList();
        var campaigns = Context.Data.Set<Campaign>().AsNoTracking();
        return source.Where(a => campaigns.Any(c => c.Id == a.CampaignId && ids.Contains(c.OwnerId)));
    }

    protected override Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        CampaignChildRules.IsInScopeAsync(Context, record, owners, cancellationToken);

    protected override async Task AppliedAsync(CampaignActivity entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        await CampaignChildRules.EnsureCampaignOpenAsync(Context, entity.CampaignId, cancellationToken);

        (entity.Channel, entity.Type) = CampaignActivityChannelRules.Resolve(entity.Channel, entity.Type, Given(values, "channel"), Given(values, "type"));

        if (entity.ActualStart is { } actualStart && entity.ActualEnd is { } actualEnd && actualEnd < actualStart)
        {
            throw new RecordValidationException([new RecordFieldError("actualEnd", MarketingMessages.Planning.ActualEndBeforeStart)]);
        }

        // Tutarların negatif olmamasını alan biçimi (Money) zaten denetler; burada başlangıç/bitiş ilişkisi doğrulanır.
        if (entity.PlannedStart is { } start && entity.PlannedEnd is { } end && end < start)
        {
            throw new RecordValidationException([new RecordFieldError("plannedEnd", MarketingMessages.Planning.EndBeforeStart)]);
        }
    }

    private static bool Given(JsonObject values, string name) =>
        values[name] is JsonValue node && node.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text);

    protected override async Task BeforeDeleteAsync(CampaignActivity entity, CancellationToken cancellationToken) =>
        await CampaignChildRules.EnsureCampaignOpenAsync(Context, entity.CampaignId, cancellationToken);
}

/// <summary>
/// Dağıtım servisinin okuma yardımcısı: kampanyanın en yeni dondurulmuş hedef kitlesi (en yeni <c>TakenAt</c>) ve alıcı yükü. Çağıran kampanya kapsamını
/// kayıt boru hattıyla zaten doğrulamış olmalıdır; alıcı görüntüleme izni servisin işidir.
/// </summary>
internal sealed class DistributionSnapshots(MarketingStoreContext context, SnapshotRecipients recipients)
{
    public async Task<LatestSnapshot?> LatestAsync(Guid campaignId, CancellationToken cancellationToken)
    {
        var latest = await context.Data.Set<AudienceSnapshot>().AsNoTracking()
            .Where(s => s.CampaignId == campaignId)
            .OrderByDescending(s => s.TakenAt).ThenByDescending(s => s.Id)
            .Select(s => new { s.Id, s.Target, s.TakenAt })
            .FirstOrDefaultAsync(cancellationToken);
        return latest is null ? null : new LatestSnapshot(latest.Id, latest.Target, latest.TakenAt, await recipients.ReadAsync(latest.Id, cancellationToken));
    }
}

internal sealed record LatestSnapshot(Guid Id, string Target, DateTimeOffset TakenAt, string? RecipientsJson);

using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Hızlı kampanya: "crm.quick-campaign". Okuma <c>crm.quick-campaigns.read</c>; oluşturma ve güncelleme yalnızca <see cref="QuickCampaignGate"/>
/// açıkken (çalıştırma servisi) <c>crm.quick-campaigns.run</c> iziyle yapılır, genel uçtan yazılamaz. Silme yoktur. Rakip kalıbıyla sahipsizdir.
/// </summary>
internal sealed class QuickCampaignRecordStore(CrmStoreContext context, QuickCampaignGate gate)
    : CrmRecordStore<QuickCampaign>(context), IRecordStore
{
    public override string EntityKey => CrmModule.Entities.QuickCampaign;

    protected override string ReadPermission => CrmModule.Permissions.QuickCampaignsRead;

    protected override string WritePermission => CrmModule.Permissions.QuickCampaignsRun;

    protected override bool GateOpen => gate.IsOpen;

    protected override bool DefaultsOwnerToCurrentUser => false;

    // Kapı kapalıyken yazma ve silme kimseye açık değildir; kapı açıkken yalnızca kapının izni aranır.
    IReadOnlyList<string>? IRecordStore.AnyPermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => null,
        RecordOperation.Delete => [],
        _ => gate.Permission is { } permission ? [permission] : [],
    };

    // Aktivite okuma kapsamı sınırlı olan kullanıcı (kendi / takım / birim) yalnızca kendi çalıştırdığı kampanyaları görür.
    protected override async Task<IQueryable<QuickCampaign>> RestrictAsync(IQueryable<QuickCampaign> source, CancellationToken cancellationToken)
    {
        if (gate.IsOpen || await Context.Access.GetOwnersAsync(CrmModule.Entities.Activity, RecordScopeOperation.Read, cancellationToken) is null)
        {
            return source;
        }

        Guid? me = Context.CurrentUserId;
        return source.Where(c => c.RunBy == me);
    }

    protected override IReadOnlyList<RecordField<QuickCampaign>> Fields { get; } =
    [
        Field.Text<QuickCampaign>("name", QuickCampaign.NameMaxLength, c => c.Name, (c, v) => c.Name = v!, required: true).AsSystem(),
        Field.Choice<QuickCampaign>("activityType", QuickCampaignActivityType.All, c => c.ActivityType, (c, v) => c.ActivityType = v).AsSystem(),
        Field.Choice<QuickCampaign>("ownerMode", QuickCampaignOwnerMode.All, c => c.OwnerMode, (c, v) => c.OwnerMode = v).AsSystem(),
        Field.Id<QuickCampaign>("ownerUserId", c => c.OwnerUserId, (c, v) => c.OwnerUserId = v).AsSystem(),
        Field.Text<QuickCampaign>("subject", QuickCampaign.SubjectMaxLength, c => c.Subject, (c, v) => c.Subject = v!, required: true).AsSystem(),
        Field.Text<QuickCampaign>("body", QuickCampaign.BodyMaxLength, c => c.Body, (c, v) => c.Body = v).AsSystem(),
        Field.Time<QuickCampaign>("dueAt", c => c.DueAt, (c, v) => c.DueAt = v).AsSystem(),
        Field.Choice<QuickCampaign>("targetType", QuickCampaignTargetType.All, c => c.TargetType, (c, v) => c.TargetType = v).AsSystem(),
        Field.Choice<QuickCampaign>("status", QuickCampaignStatus.All, c => c.Status, (c, v) => c.Status = v).AsSystem(),
        Field.Count<QuickCampaign>("totalCount", c => c.TotalCount, (c, v) => c.TotalCount = v).AsSystem(),
        Field.Count<QuickCampaign>("createdCount", c => c.CreatedCount, (c, v) => c.CreatedCount = v).AsSystem(),
        Field.Count<QuickCampaign>("skippedCount", c => c.SkippedCount, (c, v) => c.SkippedCount = v).AsSystem(),
        Field.Count<QuickCampaign>("failedCount", c => c.FailedCount, (c, v) => c.FailedCount = v).AsSystem(),
        Field.Id<QuickCampaign>("runBy", c => c.RunBy, (c, v) => c.RunBy = v).AsSystem(),
        Field.Time<QuickCampaign>("createdAt", c => c.CreatedAt, (_, _) => { }).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<QuickCampaign>> Filters { get; } =
        new Dictionary<string, RecordFilter<QuickCampaign>>
        {
            ["status"] = (q, v, _) => QuickCampaignStatus.All.Contains(v) ? q.Where(c => c.Status == v) : null,
            ["targetType"] = (q, v, _) => QuickCampaignTargetType.All.Contains(v) ? q.Where(c => c.TargetType == v) : null,
        };

    protected override IOrderedQueryable<QuickCampaign> Order(IQueryable<QuickCampaign> source) =>
        source.OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Name);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = ["name", "-name", "created", "-created"];

    protected override IOrderedQueryable<QuickCampaign> Order(IQueryable<QuickCampaign> source, string? sort) => sort switch
    {
        "name" => source.OrderBy(c => c.Name),
        "-name" => source.OrderByDescending(c => c.Name),
        "created" => source.OrderBy(c => c.CreatedAt),
        _ => Order(source),
    };

    protected override IQueryable<QuickCampaign> Search(IQueryable<QuickCampaign> source, string term) =>
        source.Where(c => c.Name.Contains(term) || c.Subject.Contains(term));
}

/// <summary>
/// Hızlı kampanya hedefi: "crm.quick-campaign-target". İzinler ve kapı kampanyayla aynıdır; hedef satırları sonuç kaydıdır, silinmez.
/// </summary>
internal sealed class QuickCampaignTargetRecordStore(CrmStoreContext context, QuickCampaignGate gate)
    : CrmRecordStore<QuickCampaignTarget>(context), IRecordStore
{
    public override string EntityKey => CrmModule.Entities.QuickCampaignTarget;

    protected override string ReadPermission => CrmModule.Permissions.QuickCampaignsRead;

    protected override string WritePermission => CrmModule.Permissions.QuickCampaignsRun;

    protected override bool GateOpen => gate.IsOpen;

    protected override bool DefaultsOwnerToCurrentUser => false;

    IReadOnlyList<string>? IRecordStore.AnyPermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => null,
        RecordOperation.Delete => [],
        _ => gate.Permission is { } permission ? [permission] : [],
    };

    // Hedef satırı kayıt adını taşır: okuyan, hedef türünün okuma iznine sahip olmalıdır; aktivite okuma kapsamı sınırlıysa
    // yalnızca kendi çalıştırdığı kampanyaların hedeflerini görür.
    protected override async Task<IQueryable<QuickCampaignTarget>> RestrictAsync(
        IQueryable<QuickCampaignTarget> source, CancellationToken cancellationToken)
    {
        if (gate.IsOpen)
        {
            return source;
        }

        bool companies = await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.CompaniesRead, cancellationToken);
        bool contacts = await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.ContactsRead, cancellationToken);
        bool leads = await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.LeadsRead, cancellationToken);
        source = source.Where(t => (companies && t.TargetType == QuickCampaignTargetType.Company)
            || (contacts && t.TargetType == QuickCampaignTargetType.Contact)
            || (leads && t.TargetType == QuickCampaignTargetType.Lead));
        if (await Context.Access.GetOwnersAsync(CrmModule.Entities.Activity, RecordScopeOperation.Read, cancellationToken) is null)
        {
            return source;
        }

        Guid? me = Context.CurrentUserId;
        IQueryable<QuickCampaign> mine = Context.Data.Set<QuickCampaign>().Where(c => c.RunBy == me);
        return source.Where(t => mine.Any(c => c.Id == t.QuickCampaignId));
    }

    protected override IReadOnlyList<RecordField<QuickCampaignTarget>> Fields { get; } =
    [
        Field.Id<QuickCampaignTarget>("quickCampaignId", t => t.QuickCampaignId == Guid.Empty ? null : t.QuickCampaignId,
            (t, v) => t.QuickCampaignId = v ?? Guid.Empty).AsSystem(),
        Field.Choice<QuickCampaignTarget>("targetType", QuickCampaignTargetType.All, t => t.TargetType, (t, v) => t.TargetType = v).AsSystem(),
        Field.Id<QuickCampaignTarget>("targetId", t => t.TargetId == Guid.Empty ? null : t.TargetId, (t, v) => t.TargetId = v ?? Guid.Empty).AsSystem(),
        Field.Text<QuickCampaignTarget>("targetName", QuickCampaignTarget.TargetNameMaxLength, t => t.TargetName, (t, v) => t.TargetName = v!).AsSystem(),
        Field.Choice<QuickCampaignTarget>("status", QuickCampaignTargetStatus.All, t => t.Status, (t, v) => t.Status = v).AsSystem(),
        Field.Text<QuickCampaignTarget>("reason", QuickCampaignTarget.ReasonMaxLength, t => t.Reason, (t, v) => t.Reason = v).AsSystem(),
        Field.Id<QuickCampaignTarget>("activityId", t => t.ActivityId, (t, v) => t.ActivityId = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<QuickCampaignTarget>> Filters { get; } =
        new Dictionary<string, RecordFilter<QuickCampaignTarget>>
        {
            ["quickCampaignId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(t => t.QuickCampaignId == id) : null,
            ["status"] = (q, v, _) => QuickCampaignTargetStatus.All.Contains(v) ? q.Where(t => t.Status == v) : null,
        };

    protected override IOrderedQueryable<QuickCampaignTarget> Order(IQueryable<QuickCampaignTarget> source) =>
        source.OrderBy(t => t.QuickCampaignId).ThenBy(t => t.TargetName).ThenBy(t => t.CreatedAt);

    protected override IQueryable<QuickCampaignTarget> Search(IQueryable<QuickCampaignTarget> source, string term) =>
        source.Where(t => t.TargetName.Contains(term));
}

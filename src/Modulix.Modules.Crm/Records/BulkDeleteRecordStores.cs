using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Toplu silme işi kapısı (istek ömürlü), <see cref="QuickCampaignGate"/> ile aynı kalıp: iş kayıtları genel kayıt uçlarından yazılamaz; yalnızca
/// <see cref="BulkDeleteService"/> kapıyı <c>crm.bulk-deletes.run</c> iziyle açarak boru hattı üzerinden yazar. İstemci bu kapıyı açamaz.
/// </summary>
internal sealed class BulkDeleteGate
{
    /// <summary>Kapı açıksa yazmanın gerektirdiği izin; kapalıysa null.</summary>
    public string? Permission { get; private set; }

    public bool IsOpen => Permission is not null;

    public IDisposable Open(string permission)
    {
        Permission = permission;
        return new Closer(this);
    }

    private sealed class Closer(BulkDeleteGate gate) : IDisposable
    {
        public void Dispose() => gate.Permission = null;
    }
}

/// <summary>
/// Toplu silme işi: "crm.bulk-delete". Okuma <c>crm.bulk-deletes.run</c> ya da <c>.read</c> ister; yalnızca çalıştırma izni olan kullanıcı kendi
/// işlerini görür (sorguda uygulanır), okuma izni olan hepsini görür. Yazma ve silme yalnızca <see cref="BulkDeleteGate"/> açıkken (toplu silme servisi)
/// yapılır; böylece oluşturma, başlatma, bitirme ve silme denetim kaydına yazılır. Kayıt yalnızca ölçüt ve sayıları taşır, silinen kayıtların verisini taşımaz.
/// </summary>
internal sealed class BulkDeleteJobRecordStore(CrmStoreContext context, BulkDeleteGate gate)
    : CrmRecordStore<BulkDeleteJob>(context), IRecordStore
{
    /// <summary>İş listesi sekmeleri.</summary>
    public static class Tabs
    {
        public const string All = "all";
        public const string Recurring = "recurring";
        public const string Completed = "completed";

        public static IReadOnlyList<string> Every { get; } = [All, Recurring, Completed];
    }

    private static readonly string[] FinishedStatuses =
    [
        BulkDeleteJobStatus.Completed, BulkDeleteJobStatus.Stopped, BulkDeleteJobStatus.Cancelled, BulkDeleteJobStatus.Failed,
    ];

    public override string EntityKey => CrmModule.Entities.BulkDelete;

    protected override string ReadPermission => CrmModule.Permissions.BulkDeletesRead;

    protected override string WritePermission => CrmModule.Permissions.BulkDeletesRun;

    protected override bool GateOpen => gate.IsOpen;

    protected override bool DefaultsOwnerToCurrentUser => false;

    IReadOnlyList<string>? IRecordStore.AnyPermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => [CrmModule.Permissions.BulkDeletesRun, CrmModule.Permissions.BulkDeletesRead],
        _ => gate.Permission is { } permission ? [permission] : [],
    };

    // Okuma izni olmayan (yalnızca çalıştırma izni olan) kullanıcı kendi işlerini görür; kapı açıkken (servis yazması) kısıt yoktur.
    protected override async Task<IQueryable<BulkDeleteJob>> RestrictAsync(IQueryable<BulkDeleteJob> source, CancellationToken cancellationToken)
    {
        if (gate.IsOpen || await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.BulkDeletesRead, cancellationToken))
        {
            return source;
        }

        Guid mine = Context.CurrentMembershipId ?? Guid.Empty;
        return source.Where(j => j.OwnerMembershipId == mine);
    }

    protected override IReadOnlyList<RecordField<BulkDeleteJob>> Fields { get; } =
    [
        Field.Text<BulkDeleteJob>("name", BulkDeleteJob.NameMaxLength, j => j.Name, (j, v) => j.Name = v!, required: true).AsSystem(),
        Field.Choice<BulkDeleteJob>("entityType", BulkDeleteEntityTypes.All, j => j.EntityType, (j, v) => j.EntityType = v).AsSystem(),
        Field.Text<BulkDeleteJob>("criteria", BulkDeleteJob.CriteriaMaxLength, j => j.Criteria, (j, v) => j.Criteria = v ?? string.Empty).AsSystem(),
        Field.Minutes<BulkDeleteJob>("ageMonths", BulkDeleteRules.MaxAgeMonths, j => j.AgeMonths, (j, v) => j.AgeMonths = v).AsSystem(),
        Field.Choice<BulkDeleteJob>("mode", BulkDeleteMode.All, j => j.Mode, (j, v) => j.Mode = v).AsSystem(),
        Field.Choice<BulkDeleteJob>("recurrence", BulkDeleteRecurrence.All, j => j.Recurrence, (j, v) => j.Recurrence = v).AsSystem(),
        Field.Time<BulkDeleteJob>("nextRunAt", j => j.NextRunAt, (j, v) => j.NextRunAt = v).AsSystem(),
        Field.Choice<BulkDeleteJob>("status", BulkDeleteJobStatus.All, j => j.Status, (j, v) => j.Status = v).AsSystem(),
        Field.Text<BulkDeleteJob>("stopReason", BulkDeleteJob.StopReasonMaxLength, j => j.StopReason, (j, v) => j.StopReason = v).AsSystem(),
        Field.Id<BulkDeleteJob>("ownerUserId", j => j.OwnerUserId == Guid.Empty ? null : j.OwnerUserId, (j, v) => j.OwnerUserId = v ?? Guid.Empty).AsSystem(),
        Field.Id<BulkDeleteJob>("ownerMembershipId", j => j.OwnerMembershipId == Guid.Empty ? null : j.OwnerMembershipId,
            (j, v) => j.OwnerMembershipId = v ?? Guid.Empty).AsSystem(),
        Field.Count<BulkDeleteJob>("maxPerRun", j => j.MaxPerRun, (j, v) => j.MaxPerRun = v).AsSystem(),
        Field.Count<BulkDeleteJob>("confirmedCount", j => j.ConfirmedCount, (j, v) => j.ConfirmedCount = v).AsSystem(),
        Field.Text<BulkDeleteJob>("criteriaHash", BulkDeleteJob.CriteriaHashLength, j => j.CriteriaHash, (j, v) => j.CriteriaHash = v ?? string.Empty).AsSystem(),
        Field.Flag<BulkDeleteJob>("notifyOwner", j => j.NotifyOwner, (j, v) => j.NotifyOwner = v).AsSystem(),
        Field.Count<BulkDeleteJob>("totalDeleted", j => j.TotalDeleted, (j, v) => j.TotalDeleted = v).AsSystem(),
        Field.Count<BulkDeleteJob>("totalSkipped", j => j.TotalSkipped, (j, v) => j.TotalSkipped = v).AsSystem(),
        Field.Count<BulkDeleteJob>("totalFailed", j => j.TotalFailed, (j, v) => j.TotalFailed = v).AsSystem(),
        Field.Time<BulkDeleteJob>("lastRunAt", j => j.LastRunAt, (j, v) => j.LastRunAt = v).AsSystem(),
        Field.Time<BulkDeleteJob>("createdAt", j => j.CreatedAt, (_, _) => { }).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<BulkDeleteJob>> Filters { get; } =
        new Dictionary<string, RecordFilter<BulkDeleteJob>>
        {
            ["status"] = (q, v, _) => BulkDeleteJobStatus.All.Contains(v) ? q.Where(j => j.Status == v) : null,
            ["entityType"] = (q, v, _) => BulkDeleteEntityTypes.All.Contains(v) ? q.Where(j => j.EntityType == v) : null,
            ["tab"] = (q, v, _) => v switch
            {
                Tabs.All => q,
                Tabs.Recurring => q.Where(j => j.Recurrence != BulkDeleteRecurrence.None),
                Tabs.Completed => q.Where(j => FinishedStatuses.Contains(j.Status)),
                _ => null,
            },
        };

    protected override IOrderedQueryable<BulkDeleteJob> Order(IQueryable<BulkDeleteJob> source) =>
        source.OrderByDescending(j => j.CreatedAt).ThenBy(j => j.Id);

    protected override IQueryable<BulkDeleteJob> Search(IQueryable<BulkDeleteJob> source, string term) =>
        source.Where(j => j.Name.Contains(term));
}

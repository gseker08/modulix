using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Toplu mükerrer taraması kapısı (istek ömürlü), <see cref="QuickCampaignGate"/> ile aynı kalıp: tarama ve "mükerrer değil" kayıtları genel uçtan
/// yazılamaz; yalnızca <see cref="DuplicateScanService"/> kapıyı <c>crm.duplicate-scans.run</c> iziyle açarak boru hattı üzerinden yazar.
/// İstemci bu kapıyı açamaz: servis kodu dışında hiçbir yerden erişilmez.
/// </summary>
internal sealed class DuplicateScanGate
{
    /// <summary>Kapı açıksa yazmanın gerektirdiği izin; kapalıysa null.</summary>
    public string? Permission { get; private set; }

    public bool IsOpen => Permission is not null;

    public IDisposable Open(string permission)
    {
        Permission = permission;
        return new Closer(this);
    }

    private sealed class Closer(DuplicateScanGate gate) : IDisposable
    {
        public void Dispose() => gate.Permission = null;
    }
}

/// <summary>
/// Toplu mükerrer taraması: "crm.duplicate-scan". Okuma <c>crm.duplicate-scans.run</c> ya da <c>.read</c> ister; çalıştırma izni olan ve okuma izni olmayan
/// kullanıcı yalnızca kendi başlattığı taramaları görür (sorguda uygulanır), okuma izni olan hepsini görür. Yazma ve silme yalnızca
/// <see cref="DuplicateScanGate"/> açıkken (tarama servisi) yapılır. Kayıt boru hattından geçtiği için başlat/tamamla/sil denetim kaydına yazılır;
/// kayıt yalnızca tür ve sayıları taşır (üye kimlikleri grup günlüğündedir).
/// </summary>
internal sealed class DuplicateScanRecordStore(CrmStoreContext context, DuplicateScanGate gate)
    : CrmRecordStore<DuplicateScan>(context), IRecordStore
{
    public override string EntityKey => CrmModule.Entities.DuplicateScan;

    protected override string ReadPermission => CrmModule.Permissions.DuplicateScansRead;

    protected override string WritePermission => CrmModule.Permissions.DuplicateScansRun;

    protected override bool GateOpen => gate.IsOpen;

    protected override bool DefaultsOwnerToCurrentUser => false;

    IReadOnlyList<string>? IRecordStore.AnyPermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => [CrmModule.Permissions.DuplicateScansRun, CrmModule.Permissions.DuplicateScansRead],
        _ => gate.Permission is { } permission ? [permission] : [],
    };

    // Okuma iznu olmayan (yalnızca çalıştırma izni olan) kullanıcı kendi taramalarını görür; kapı açıkken (servis yazması) kısıt yoktur.
    protected override async Task<IQueryable<DuplicateScan>> RestrictAsync(IQueryable<DuplicateScan> source, CancellationToken cancellationToken)
    {
        if (gate.IsOpen || await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.DuplicateScansRead, cancellationToken))
        {
            return source;
        }

        Guid mine = Context.CurrentMembershipId ?? Guid.Empty;
        return source.Where(s => s.StartedByMembershipId == mine);
    }

    protected override IReadOnlyList<RecordField<DuplicateScan>> Fields { get; } =
    [
        Field.Choice<DuplicateScan>("entityType", DuplicateRuleTypes.All, s => s.EntityType, (s, v) => s.EntityType = v).AsSystem(),
        Field.Choice<DuplicateScan>("status", DuplicateScanStatus.All, s => s.Status, (s, v) => s.Status = v).AsSystem(),
        Field.Id<DuplicateScan>("startedBy", s => s.StartedByMembershipId == Guid.Empty ? null : s.StartedByMembershipId,
            (s, v) => s.StartedByMembershipId = v ?? Guid.Empty).AsSystem(),
        Field.Time<DuplicateScan>("startedAt", s => s.StartedAt == default ? null : s.StartedAt, (s, v) => s.StartedAt = v ?? default).AsSystem(),
        Field.Time<DuplicateScan>("finishedAt", s => s.FinishedAt, (s, v) => s.FinishedAt = v).AsSystem(),
        Field.Count<DuplicateScan>("readCount", s => s.ReadCount, (s, v) => s.ReadCount = v).AsSystem(),
        Field.Count<DuplicateScan>("groupCount", s => s.GroupCount, (s, v) => s.GroupCount = v).AsSystem(),
        Field.Text<DuplicateScan>("ruleSnapshot", DuplicateScan.RuleSnapshotMaxLength, s => s.RuleSnapshot, (s, v) => s.RuleSnapshot = v).AsSystem(),
        Field.Flag<DuplicateScan>("isPartial", s => s.IsPartial, (s, v) => s.IsPartial = v).AsSystem(),
        Field.Text<DuplicateScan>("partialReason", DuplicateScan.PartialReasonMaxLength, s => s.PartialReason, (s, v) => s.PartialReason = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DuplicateScan>> Filters { get; } =
        new Dictionary<string, RecordFilter<DuplicateScan>>
        {
            ["entityType"] = (q, v, _) => DuplicateRuleTypes.All.Contains(v) ? q.Where(s => s.EntityType == v) : null,
            ["status"] = (q, v, _) => DuplicateScanStatus.All.Contains(v) ? q.Where(s => s.Status == v) : null,
        };

    protected override IOrderedQueryable<DuplicateScan> Order(IQueryable<DuplicateScan> source) =>
        source.OrderByDescending(s => s.StartedAt).ThenBy(s => s.Id);

    protected override IQueryable<DuplicateScan> Search(IQueryable<DuplicateScan> source, string term) =>
        source.Where(s => s.EntityType.Contains(term));
}

/// <summary>
/// "Mükerrer değil" işareti: "crm.duplicate-dismissal". Okuma ve yazma kuralları tarama deposuyla aynıdır (okuma: çalıştırma ya da okuma izni; yazma ve silme
/// yalnızca <see cref="DuplicateScanGate"/> açıkken). Çifti iki kimlikten kuran taraf <see cref="DuplicateDismissal.Order"/>'dır.
/// </summary>
internal sealed class DuplicateDismissalRecordStore(CrmStoreContext context, DuplicateScanGate gate)
    : CrmRecordStore<DuplicateDismissal>(context), IRecordStore
{
    public override string EntityKey => CrmModule.Entities.DuplicateDismissal;

    protected override string ReadPermission => CrmModule.Permissions.DuplicateScansRead;

    protected override string WritePermission => CrmModule.Permissions.DuplicateScansRun;

    protected override bool GateOpen => gate.IsOpen;

    protected override bool DefaultsOwnerToCurrentUser => false;

    IReadOnlyList<string>? IRecordStore.AnyPermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => [CrmModule.Permissions.DuplicateScansRun, CrmModule.Permissions.DuplicateScansRead],
        _ => gate.Permission is { } permission ? [permission] : [],
    };

    protected override IReadOnlyList<RecordField<DuplicateDismissal>> Fields { get; } =
    [
        Field.Choice<DuplicateDismissal>("entityType", DuplicateRuleTypes.All, d => d.EntityType, (d, v) => d.EntityType = v).AsSystem(),
        Field.Id<DuplicateDismissal>("lowId", d => d.LowId == Guid.Empty ? null : d.LowId, (d, v) => d.LowId = v ?? Guid.Empty).AsSystem(),
        Field.Id<DuplicateDismissal>("highId", d => d.HighId == Guid.Empty ? null : d.HighId, (d, v) => d.HighId = v ?? Guid.Empty).AsSystem(),
        Field.Id<DuplicateDismissal>("dismissedBy", d => d.DismissedByMembershipId == Guid.Empty ? null : d.DismissedByMembershipId,
            (d, v) => d.DismissedByMembershipId = v ?? Guid.Empty).AsSystem(),
        Field.Time<DuplicateDismissal>("createdAt", d => d.CreatedAt, (_, _) => { }).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DuplicateDismissal>> Filters { get; } =
        new Dictionary<string, RecordFilter<DuplicateDismissal>>
        {
            ["entityType"] = (q, v, _) => DuplicateRuleTypes.All.Contains(v) ? q.Where(d => d.EntityType == v) : null,
        };

    protected override IOrderedQueryable<DuplicateDismissal> Order(IQueryable<DuplicateDismissal> source) =>
        source.OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id);

    protected override IQueryable<DuplicateDismissal> Search(IQueryable<DuplicateDismissal> source, string term) =>
        source.Where(d => d.EntityType.Contains(term));
}

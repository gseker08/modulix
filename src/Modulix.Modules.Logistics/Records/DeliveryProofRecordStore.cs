using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Teslim kanıtı deposu (ADR-0038 K8, dilim 6). Kayıt <b>değişmez</b>: güncellenmez ve silinmez, genel uçtan oluşturulamaz; yalnızca teslim komutu
/// (<see cref="Lifecycle.IShipmentDelivery"/>) iş akışı kapısını açıp yazar. Zaman sunucuda verilir. Kuralları depo da uygular, komut atlanamaz:
/// yalnızca yoldaki sevkiyata kanıt yazılır; teslim ve kısmi teslimde teslim alan, kısmi teslimde açıklama, başarısız teslimde neden zorunludur.
/// Fotoğraf ve imza dosyaları kayda Core dosya deposuyla eklenir (okuma = sevkiyat okuma izni, ekleme ve silme = sevkiyat yazma izni ve kaydın kuralı,
/// ADR-0038 bölüm 24: dosyalar teslimden sonra eklenir, sevkiyatın seferi kapanınca kanıtla birlikte donar).
/// </summary>
internal sealed class DeliveryProofRecordStore(LogisticsStoreContext context) : LogisticsRecordStore<DeliveryProof>(context)
{
    public override string EntityKey => LogisticsModule.Entities.DeliveryProof;

    protected override string ReadPermission => LogisticsModule.Permissions.ShipmentsRead;

    protected override string WritePermission => LogisticsModule.Permissions.ShipmentsWrite;

    protected override ServerMessage? ImmutableMessage => LogisticsMessages.Proof.Immutable;

    protected override ServerMessage? CreateBlockedMessage => Context.Gate.IsOpen ? null : LogisticsMessages.Proof.ViaDelivery;

    protected override string? OwnerScopeKey => LogisticsModule.Entities.Shipment;

    protected override bool ChecksScopeOnCreate => true;

    /// <summary>Kanıt ve dosyaları sevkiyatın güncelleme kapsamıyla yazılır; sürücü de yazar (teslim komutu).</summary>
    protected override Task<bool> CanWriteAsync(DeliveryProof entity, CancellationToken cancellationToken) =>
        LogisticsOwnerScope.CanUpdateShipmentAsync(Context, entity.ShipmentId, cancellationToken);

    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        record.Values["shipmentId"] is { } shipment
        && await LogisticsOwnerScope.Restrict(Context, Context.ScopedSet<Shipment>().Where(s => s.Id == Guid.Parse(shipment.GetValue<string>())), owners)
            .AnyAsync(cancellationToken);

    protected override IQueryable<DeliveryProof> ScopeToOwners(IQueryable<DeliveryProof> source, IReadOnlySet<Guid> owners)
    {
        var shipments = LogisticsOwnerScope.Restrict(Context, Context.ScopedSet<Shipment>(), owners).Select(s => s.Id);
        return source.Where(p => shipments.Contains(p.ShipmentId));
    }

    protected override IReadOnlyList<RecordField<DeliveryProof>> Fields { get; } =
    [
        Field.Company<DeliveryProof>(p => p.CompanyId, (p, v) => p.CompanyId = v),
        Field.Reference<DeliveryProof, Shipment>("shipmentId", LogisticsMessages.NotFound.Shipment, p => p.ShipmentId, (p, v) => p.ShipmentId = v!.Value, required: true, createOnly: true),
        Field.Choice<DeliveryProof>("outcome", DeliveryProof.Outcomes.All, p => p.Outcome, (p, v) => p.Outcome = v, createOnly: true),
        Field.Text<DeliveryProof>("receivedBy", DeliveryProof.ReceivedByMaxLength, p => p.ReceivedBy, (p, v) => p.ReceivedBy = v),
        Field.Computed<DeliveryProof>("receivedAt", p => JsonValue.Create(p.ReceivedAt.ToString("O", CultureInfo.InvariantCulture))),
        Field.Flag<DeliveryProof>("damaged", p => p.Damaged, (p, v) => p.Damaged = v),
        Field.Flag<DeliveryProof>("shortage", p => p.Shortage, (p, v) => p.Shortage = v),
        Field.Text<DeliveryProof>("failureReason", DeliveryProof.TextMaxLength, p => p.FailureReason, (p, v) => p.FailureReason = v),
        Field.Text<DeliveryProof>("notes", DeliveryProof.TextMaxLength, p => p.Notes, (p, v) => p.Notes = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DeliveryProof>> Filters { get; } = new Dictionary<string, RecordFilter<DeliveryProof>>
    {
        ["shipmentId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(p => p.ShipmentId == id) : null,
        ["outcome"] = (q, v) => DeliveryProof.Outcomes.All.Contains(v) ? q.Where(p => p.Outcome == v) : null,
    };

    // Yeni kanıt önce: bir sevkiyatın son kanıtı geçerlidir.
    protected override IOrderedQueryable<DeliveryProof> Order(IQueryable<DeliveryProof> source) =>
        source.OrderByDescending(p => p.ReceivedAt);

    protected override IQueryable<DeliveryProof> Search(IQueryable<DeliveryProof> source, string term) =>
        source.Where(p => (p.ReceivedBy != null && p.ReceivedBy.Contains(term)) || (p.Notes != null && p.Notes.Contains(term)));

    /// <summary>Kanıt sevkiyatın şirketindedir (istemciden alınmaz).</summary>
    protected override async Task InheritCompanyAsync(DeliveryProof entity, CancellationToken cancellationToken)
    {
        var company = await Context.Data.Set<Shipment>().AsNoTracking().Where(s => s.Id == entity.ShipmentId).Select(s => (Guid?)s.CompanyId).SingleOrDefaultAsync(cancellationToken);

        // Üst kayıt bulunamazsa istemcinin gönderdiği değer kalmaz; boş şirket oluşturmayı durdurur (CompanyRequired).
        entity.CompanyId = company ?? Guid.Empty;
    }

    protected override async Task AppliedAsync(DeliveryProof entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var status = await Context.Data.Set<Shipment>().AsNoTracking().Where(s => s.Id == entity.ShipmentId)
            .Select(s => s.Status).SingleAsync(cancellationToken);
        if (status != Shipment.Statuses.InTransit)
        {
            throw new RecordConflictException(LogisticsMessages.Proof.OnlyRunning);
        }

        entity.ReceivedAt = DateTimeOffset.UtcNow;
        entity.ReceivedBy = Trim(entity.ReceivedBy);
        entity.FailureReason = Trim(entity.FailureReason);
        entity.Notes = Trim(entity.Notes);

        var errors = new List<RecordFieldError>();
        if (entity.Outcome != DeliveryProof.Outcomes.Failed && entity.ReceivedBy is null)
        {
            errors.Add(new RecordFieldError("receivedBy", LogisticsMessages.Proof.ReceivedByRequired));
        }

        if (entity.Outcome == DeliveryProof.Outcomes.Partial && entity.Notes is null)
        {
            errors.Add(new RecordFieldError("notes", LogisticsMessages.Proof.NotesRequired));
        }

        if (entity.Outcome == DeliveryProof.Outcomes.Failed)
        {
            if (entity.FailureReason is null)
            {
                errors.Add(new RecordFieldError("failureReason", LogisticsMessages.Proof.FailureReasonRequired));
            }

            if (entity.ReceivedBy is not null || entity.Damaged || entity.Shortage)
            {
                errors.Add(new RecordFieldError("outcome", LogisticsMessages.Proof.OutcomeMismatch));
            }
        }
        else if (entity.FailureReason is not null)
        {
            errors.Add(new RecordFieldError("failureReason", LogisticsMessages.Proof.FailureReasonOnly));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    /// <summary>
    /// Kanıt kaydı değişmez ama fotoğraf ve imza teslimden sonra eklenir (kayıt dosyadan önce doğar). Bu yüzden dosya kuralı kaydınkinden bir adım
    /// geniştir (ADR-0038 bölüm 24): sevkiyatın seferi açıkken (tamamlanmamış, iptal edilmemiş) dosya eklenir ve silinir; sefer kapanınca kanıt dosyalarıyla
    /// birlikte donar. Seferi olmayan sevkiyatın kanıtı da donmuş sayılır (yoldaki sevkiyat seferden ayrılamaz; bu durum beklenmez).
    /// </summary>
    protected override async Task<ServerMessage?> FileWriteDeniedAsync(DeliveryProof entity, CancellationToken cancellationToken)
    {
        var tripId = await Context.Data.Set<Shipment>().AsNoTracking().Where(s => s.Id == entity.ShipmentId).Select(s => s.TripId).SingleOrDefaultAsync(cancellationToken);
        var tripStatus = tripId is { } id
            ? await Context.Data.Set<Trip>().AsNoTracking().Where(t => t.Id == id).Select(t => t.Status).SingleOrDefaultAsync(cancellationToken)
            : null;
        return tripStatus is null or Trip.Statuses.Completed or Trip.Statuses.Cancelled
            ? LogisticsMessages.Proof.FilesFrozen
            : null;
    }

    private static string? Trim(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

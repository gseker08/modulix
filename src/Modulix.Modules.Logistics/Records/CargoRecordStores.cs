using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Taşıma talebi ve sevkiyatın ortak deposu (ADR-0038 K5–K7): müşteri, gönderen, alıcı, taşıma türü, güzergâh, tarih penceresi ve yük. Durum ve
/// gerekçe yalnızca iş akışı kapısı açıkken yazılır (<see cref="LogisticsWorkflowGate"/>); genel uçtan gelen değer yok sayılır. Kayıtlar silinmez
/// (K12). Ortak kurallar: yükleme ve boşaltma şehri, yük tanımı zorunlu; teslim günü yükleme gününden önce olamaz; düzenleme yalnızca
/// <see cref="EditableStatuses"/> durumlarında.
/// </summary>
internal abstract class CargoRecordStore<TEntity>(LogisticsStoreContext context) : LogisticsRecordStore<TEntity>(context)
    where TEntity : CargoEntity, new()
{
    /// <summary>Genel uçtan düzenlenebilen durumlar; diğerlerinde kayıt yalnızca iş akışıyla değişir.</summary>
    protected abstract IReadOnlyCollection<string> EditableStatuses { get; }

    protected abstract ServerMessage LockedMessage { get; }

    protected abstract ServerMessage DeleteMessage { get; }

    protected override string? OwnerScopeKey => EntityKey;

    protected override Task<bool> CanWriteAsync(TEntity entity, CancellationToken cancellationToken) =>
        Context.Gate.DriverAllowed
            ? Task.FromResult(true)
            : LogisticsOwnerScope.OwnsAsync(Context.Access, EntityKey, entity.OwnerId, RecordScopeOperation.Update, cancellationToken);

    protected override Task<bool> CanDeleteAsync(TEntity entity, CancellationToken cancellationToken) =>
        LogisticsOwnerScope.OwnsAsync(Context.Access, EntityKey, entity.OwnerId, RecordScopeOperation.Delete, cancellationToken);

    protected override IQueryable<TEntity>? FilterByOwner(IQueryable<TEntity> source, Guid ownerId) => source.Where(e => e.OwnerId == ownerId);

    protected static IEnumerable<RecordField<TEntity>> CargoFields() =>
    [
        Field.Company<TEntity>(e => e.CompanyId, (e, v) => e.CompanyId = v),
        Field.Owner<TEntity>(e => e.OwnerId, (e, v) => e.OwnerId = v),
        Field.PartyRef<TEntity>("customerPartyId", LogisticsMessages.NotFound.Customer, e => e.CustomerPartyId, (e, v) => e.CustomerPartyId = v!.Value, required: true),
        Field.PartyRef<TEntity>("senderPartyId", LogisticsMessages.NotFound.Sender, e => e.SenderPartyId, (e, v) => e.SenderPartyId = v),
        Field.PartyRef<TEntity>("receiverPartyId", LogisticsMessages.NotFound.Receiver, e => e.ReceiverPartyId, (e, v) => e.ReceiverPartyId = v),
        Field.ListChoice<TEntity>("transportModeKey", LogisticsModule.Lists.TransportMode, e => e.TransportModeKey, (e, v) => e.TransportModeKey = v!),
        Field.Text<TEntity>("pickupCity", CargoEntity.CityMaxLength, e => e.PickupCity, (e, v) => e.PickupCity = v!, required: true),
        Field.Text<TEntity>("pickupCountry", CargoEntity.CountryLength, e => e.PickupCountry, (e, v) => e.PickupCountry = v ?? string.Empty, upperCase: true),
        Field.Text<TEntity>("pickupAddress", CargoEntity.AddressMaxLength, e => e.PickupAddress, (e, v) => e.PickupAddress = v),
        Field.Text<TEntity>("deliveryCity", CargoEntity.CityMaxLength, e => e.DeliveryCity, (e, v) => e.DeliveryCity = v!, required: true),
        Field.Text<TEntity>("deliveryCountry", CargoEntity.CountryLength, e => e.DeliveryCountry, (e, v) => e.DeliveryCountry = v ?? string.Empty, upperCase: true),
        Field.Text<TEntity>("deliveryAddress", CargoEntity.AddressMaxLength, e => e.DeliveryAddress, (e, v) => e.DeliveryAddress = v),
        Field.Date<TEntity>("pickupDate", e => e.PickupDate, (e, v) => e.PickupDate = v!.Value, required: true),
        Field.Date<TEntity>("deliveryBy", e => e.DeliveryBy, (e, v) => e.DeliveryBy = v),
        Field.Text<TEntity>("cargoDescription", CargoEntity.TextMaxLength, e => e.CargoDescription, (e, v) => e.CargoDescription = v!, required: true),
        Field.Decimal<TEntity>("weightKg", e => e.WeightKg, (e, v) => e.WeightKg = v, 2, 0, 1_000_000),
        Field.Decimal<TEntity>("volumeM3", e => e.VolumeM3, (e, v) => e.VolumeM3 = v, 2, 0, 10_000),
        Field.Integer<TEntity>("palletCount", e => e.PalletCount, (e, v) => e.PalletCount = v, 0, 10_000),
        Field.Decimal<TEntity>("loadingMeters", e => e.LoadingMeters, (e, v) => e.LoadingMeters = v, 2, 0, 100),
        Field.Flag<TEntity>("hazardous", e => e.Hazardous, (e, v) => e.Hazardous = v),
        Field.Text<TEntity>("notes", CargoEntity.TextMaxLength, e => e.Notes, (e, v) => e.Notes = v),
        Field.Computed<TEntity>("international", e => JsonValue.Create(e.PickupCountry != e.DeliveryCountry)),
        Field.Computed<TEntity>("status", e => e.Status),
        Field.Computed<TEntity>("statusReason", e => e.StatusReason),
    ];

    protected static Dictionary<string, RecordFilter<TEntity>> CargoFilters(IReadOnlyCollection<string> statuses) => new()
    {
        ["status"] = (q, v) => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } keys && keys.All(statuses.Contains)
            ? q.Where(e => keys.Contains(e.Status))
            : null,
        ["customerPartyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.CustomerPartyId == id) : null,
        ["senderPartyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.SenderPartyId == id) : null,
        ["receiverPartyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.ReceiverPartyId == id) : null,
        ["transportModeKey"] = (q, v) => q.Where(e => e.TransportModeKey == v),
        ["pickupCountry"] = (q, v) => IsoCountryCodes.IsValid(v) ? q.Where(e => e.PickupCountry == v) : null,
        ["deliveryCountry"] = (q, v) => IsoCountryCodes.IsValid(v) ? q.Where(e => e.DeliveryCountry == v) : null,
        ["international"] = (q, v) => v switch
        {
            "true" => q.Where(e => e.PickupCountry != e.DeliveryCountry),
            "false" => q.Where(e => e.PickupCountry == e.DeliveryCountry),
            _ => null,
        },
        ["pickupFrom"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(e => e.PickupDate >= day) : null,
        ["pickupTo"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(e => e.PickupDate <= day) : null,
        ["createdBefore"] = (q, v) => FilterValue.Time(v) is { } time ? q.Where(e => e.CreatedAt < time) : null,
    };

    private IQueryable<Party> Parties => Context.Data.Set<Party>().AsNoTracking();

    // Varsayılan: yükleme günü en yakın olan önce, sonra en yeni kayıt.
    protected override IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source) =>
        source.OrderBy(e => e.PickupDate).ThenByDescending(e => e.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        WithDescending("pickupDate", "deliveryBy", "customer", "pickupCity", "deliveryCity", "status", "createdAt");

    protected override IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "pickupDate" => By(source, e => e.PickupDate, desc).ThenByDescending(e => e.CreatedAt),
            "deliveryBy" => ByNullsLast(source, e => e.DeliveryBy, desc).ThenBy(e => e.PickupDate),
            "customer" => By(source, e => Parties.Where(p => p.Id == e.CustomerPartyId).Select(p => p.Name).FirstOrDefault(), desc).ThenBy(e => e.PickupDate),
            "pickupCity" => By(source, e => e.PickupCity, desc).ThenBy(e => e.PickupDate),
            "deliveryCity" => By(source, e => e.DeliveryCity, desc).ThenBy(e => e.PickupDate),
            "status" => By(source, e => e.Status, desc).ThenBy(e => e.PickupDate),
            "createdAt" => By(source, e => e.CreatedAt, desc),
            _ => Order(source),
        };
    }

    protected override IQueryable<TEntity> Search(IQueryable<TEntity> source, string term)
    {
        var customers = Parties.Where(p => p.Name.Contains(term)).Select(p => p.Id);
        return source.Where(e => customers.Contains(e.CustomerPartyId) || e.PickupCity.Contains(term) || e.DeliveryCity.Contains(term)
            || e.CargoDescription.Contains(term));
    }

    protected override async Task AppliedAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (Context.Gate.IsOpen)
        {
            if (Context.Gate.Status is { } status)
            {
                entity.Status = status;
                entity.StatusReason = Context.Gate.Reason;
            }
        }
        else if (!isNew && !OwnerOnlyChange && !EditableStatuses.Contains(entity.Status))
        {
            throw new RecordConflictException(LockedMessage);
        }

        await NormalizeCountriesAsync(entity, values, isNew, cancellationToken);

        if (entity.DeliveryBy is { } by && by < entity.PickupDate)
        {
            throw new RecordValidationException([new RecordFieldError("deliveryBy", LogisticsMessages.Cargo.DeliveryBeforePickup)]);
        }

        if (entity.CustomerPartyId == Guid.Empty)
        {
            throw new RecordValidationException([new RecordFieldError("customerPartyId", ServerMessages.Validation.Required)]);
        }

        await CargoAppliedAsync(entity, values, isNew, cancellationToken);
    }

    /// <summary>
    /// Ülke (ADR-0043 K2): gönderilmeyen (boş) ülke firmanın varsayılan ülkesi olur; ISO 3166-1 alfa-2 dışındaki kod 422 verir. Ülke hassas alan değildir.
    /// </summary>
    private async Task NormalizeCountriesAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        // Yeni kayıtta gönderilmeyen ya da null gelen ülke firmanın varsayılanıdır (alan varsayılanı "TR" yalnızca son çaredir).
        if (isNew)
        {
            entity.PickupCountry = values["pickupCountry"] is null ? string.Empty : entity.PickupCountry;
            entity.DeliveryCountry = values["deliveryCountry"] is null ? string.Empty : entity.DeliveryCountry;
        }

        if (string.IsNullOrEmpty(entity.PickupCountry) || string.IsNullOrEmpty(entity.DeliveryCountry))
        {
            var fallback = await Context.DefaultCountryAsync(cancellationToken);
            entity.PickupCountry = string.IsNullOrEmpty(entity.PickupCountry) ? fallback : entity.PickupCountry;
            entity.DeliveryCountry = string.IsNullOrEmpty(entity.DeliveryCountry) ? fallback : entity.DeliveryCountry;
        }

        List<RecordFieldError> errors = [];
        if (!IsoCountryCodes.IsValid(entity.PickupCountry))
        {
            errors.Add(new RecordFieldError("pickupCountry", CountryMessage));
        }

        if (!IsoCountryCodes.IsValid(entity.DeliveryCountry))
        {
            errors.Add(new RecordFieldError("deliveryCountry", CountryMessage));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    private static ServerMessage CountryMessage => LogisticsMessages.Cargo.CountryFormat;

    /// <summary>Türe özgü kurallar (ortak kurallardan sonra).</summary>
    protected virtual Task CargoAppliedAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken) => Task.CompletedTask;

    protected override Task BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(DeleteMessage);

    /// <summary>
    /// Belgeler süreç kapanana kadar eklenir ve silinir (ADR-0038 bölüm 27); kayıt daha erken düzenlenemez hale gelse de belge (sipariş, irsaliye, CMR)
    /// süreç boyunca gelir. Kapanınca dosyalar donar.
    /// </summary>
    protected override Task<ServerMessage?> FileWriteDeniedAsync(TEntity entity, CancellationToken cancellationToken) =>
        Task.FromResult(IsClosed(entity) ? ClosedFilesMessage : null);

    /// <summary>Kayıt kapandı mı (talep: karar verildi ya da iptal; sevkiyat: teslim sonucu girildi ya da iptal).</summary>
    protected abstract bool IsClosed(TEntity entity);

    protected abstract ServerMessage ClosedFilesMessage { get; }
}

/// <summary>
/// Taşıma talebi deposu (ADR-0038 K6, dilim 4). Elle (kaynak <c>manual</c>) ya da API'den (<c>api</c>) açılır; dış referans kaynak içinde tekildir.
/// Yalnızca "Yeni" talep düzenlenir; onay, ret ve iptal iş akışı komutudur (<see cref="Lifecycle.LogisticsWorkflow"/>).
/// </summary>
internal sealed partial class TransportRequestRecordStore(LogisticsStoreContext context) : CargoRecordStore<TransportRequest>(context)
{
    public override string EntityKey => LogisticsModule.Entities.TransportRequest;

    protected override string ReadPermission => LogisticsModule.Permissions.RequestsRead;

    protected override string WritePermission => LogisticsModule.Permissions.RequestsWrite;

    protected override IReadOnlyCollection<string> EditableStatuses { get; } = [TransportRequest.Statuses.New];

    protected override ServerMessage LockedMessage => LogisticsMessages.Cargo.RequestLocked;

    protected override ServerMessage DeleteMessage => LogisticsMessages.Cargo.RequestNoDelete;

    protected override bool IsClosed(TransportRequest entity) => entity.Status != TransportRequest.Statuses.New;

    protected override ServerMessage ClosedFilesMessage => LogisticsMessages.Cargo.RequestFilesClosed;

    protected override Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        Task.FromResult(record.Values[Field.OwnerName] is { } owner && owners.Contains(Guid.Parse(owner.GetValue<string>())));

    protected override IQueryable<TransportRequest> ScopeToOwners(IQueryable<TransportRequest> source, IReadOnlySet<Guid> owners) =>
        LogisticsOwnerScope.Restrict(source, owners);

    protected override IReadOnlyList<RecordField<TransportRequest>> Fields { get; } =
    [
        .. CargoFields(),
        Field.Choice<TransportRequest>("source", TransportRequest.Sources.All, r => r.Source, (r, v) => r.Source = v, createOnly: true),
        Field.Text<TransportRequest>("externalRef", TransportRequest.ExternalRefMaxLength, r => r.ExternalRef, (r, v) => r.ExternalRef = v, createOnly: true),
        Field.Computed<TransportRequest>("shipmentId", r => r.ShipmentId?.ToString()),
        // Yanıt süresi sütunu için: açılış ve yanıt anı; ikisini de sunucu yazar.
        Field.Computed<TransportRequest>("createdAt", r => r.CreatedAt.ToString("o")),
        Field.Computed<TransportRequest>("respondedAt", r => r.RespondedAt?.ToString("o")),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<TransportRequest>> Filters { get; } = new Dictionary<string, RecordFilter<TransportRequest>>(
        CargoFilters(TransportRequest.Statuses.All))
    {
        ["source"] = (q, v) => TransportRequest.Sources.All.Contains(v) ? q.Where(r => r.Source == v) : null,
        ["externalRef"] = (q, v) => q.Where(r => r.ExternalRef == v),
        // Tekliften açılan talepler (köprü ön eki: "{quoteId:N}/"); yalnızca geçerli Guid süzgeç olur.
        ["quoteId"] = (q, v) => FilterValue.Id(v) is { } id ? FromQuote(q, id.ToString("N") + "/") : null,
        // Siparişin teslimatlarından açılan talepler (köprü ön eki: "{orderId:N}/").
        ["orderId"] = (q, v) => FilterValue.Id(v) is { } id ? FromOrder(q, Lifecycle.TransportRequestFromOrderRules.OrderPrefix(id)) : null,
    };

    private static IQueryable<TransportRequest> FromQuote(IQueryable<TransportRequest> query, string prefix) =>
        query.Where(r => r.Source == TransportRequest.Sources.Quote && r.ExternalRef != null && r.ExternalRef.StartsWith(prefix));

    private static IQueryable<TransportRequest> FromOrder(IQueryable<TransportRequest> query, string prefix) =>
        query.Where(r => r.Source == TransportRequest.Sources.Order && r.ExternalRef != null && r.ExternalRef.StartsWith(prefix));

    protected override async Task CargoAppliedAsync(TransportRequest entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (Context.Gate.IsOpen && Context.Gate.LinkedId is { } shipment)
        {
            entity.ShipmentId = shipment;
        }

        // Yanıt anı: Yeni durumundan ilk çıkış (onay, ret, iptal); yeni kayıt damga almaz.
        if (!isNew && Context.Gate.IsOpen && Context.Gate.Status is { } gateStatus && gateStatus != TransportRequest.Statuses.New && entity.RespondedAt is null)
        {
            entity.RespondedAt = DateTimeOffset.UtcNow;
        }

        // Kaynağı teklif olan talep yalnızca köprü servisiyle (kapı açıkken) açılır; genel uçtan yazılamaz.
        if (isNew && entity.Source == TransportRequest.Sources.Quote && !Context.Gate.IsOpen)
        {
            throw new RecordValidationException([new RecordFieldError("source", LogisticsMessages.Cargo.SourceQuoteViaBridge)]);
        }

        // Sipariş kaynağı da yalnızca köprüden yazılır; teslimatta en çok bir etkin talep olur (tenant geneli, köprü kilit altında çağırır).
        if (isNew && entity.Source == TransportRequest.Sources.Order)
        {
            if (!Context.Gate.IsOpen || entity.ExternalRef is not { Length: > Lifecycle.TransportRequestFromOrderRules.DeliveryPrefixLength } orderRef)
            {
                throw new RecordValidationException([new RecordFieldError("source", LogisticsMessages.FromOrder.SourceViaBridge)]);
            }

            string prefix = orderRef[..Lifecycle.TransportRequestFromOrderRules.DeliveryPrefixLength];
            if ((await OrderTransportRequests.ActiveIdsAsync(Context, prefix, cancellationToken)).Count > 0)
            {
                throw new RecordConflictException(LogisticsMessages.FromOrder.ActiveExists);
            }
        }

        if (entity.ExternalRef is { } reference && await Context.Data.Set<TransportRequest>().AsNoTracking()
                .AnyAsync(r => r.Id != entity.Id && r.Source == entity.Source && r.ExternalRef == reference, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("externalRef", LogisticsMessages.Cargo.ExternalRefExists)]);
        }
    }
}

/// <summary>
/// Siparişten açılan taleplerin etkinliği: "Yeni" ya da onaylanmış ve sevkiyatı iptal edilmemiş. Denetim bilerek tenant genelidir (şirket ve veri
/// kapsamıyla süzülmez): aynı teslimat iki şirkette iki kez taşınmaya verilmez. Yalnızca kimlik döner.
/// </summary>
internal static class OrderTransportRequests
{
    public static async Task<HashSet<Guid>> ActiveIdsAsync(LogisticsStoreContext context, string prefix, CancellationToken cancellationToken)
    {
        var shipments = context.Data.Set<Shipment>().AsNoTracking();
        return [.. await context.Data.Set<TransportRequest>().AsNoTracking()
            .Where(r => r.Source == TransportRequest.Sources.Order && r.ExternalRef != null && r.ExternalRef.StartsWith(prefix)
                && (r.Status == TransportRequest.Statuses.New
                    || (r.Status == TransportRequest.Statuses.Approved
                        && !shipments.Any(s => s.Id == r.ShipmentId && s.Status == Shipment.Statuses.Cancelled))))
            .Select(r => r.Id)
            .ToListAsync(cancellationToken)];
    }
}

/// <summary>
/// Sevkiyat deposu (ADR-0038 K5, K7, dilim 4). Genel uçtan oluşturulamaz: sevkiyat yalnızca talep onayıyla, iş akışı kapısı açıkken doğar.
/// Yükleme başlayana kadar (Planlama bekliyor, Planlandı) yük ve tarih alanları düzeltilebilir; durum iş akışı komutudur. Planlama sefer atamasıdır
/// (dilim 5): atanan sevkiyat "Planlandı" olur ve sefere bağlanır, seferden çıkarılan "Planlama bekliyor"a döner.
/// </summary>
internal sealed partial class ShipmentRecordStore(LogisticsStoreContext context) : CargoRecordStore<Shipment>(context)
{
    public override string EntityKey => LogisticsModule.Entities.Shipment;

    protected override string ReadPermission => LogisticsModule.Permissions.ShipmentsRead;

    protected override string WritePermission => LogisticsModule.Permissions.ShipmentsWrite;

    protected override IReadOnlyCollection<string> EditableStatuses { get; } = [Shipment.Statuses.Pending, Shipment.Statuses.Planned];

    protected override ServerMessage LockedMessage => LogisticsMessages.Cargo.ShipmentLocked;

    protected override ServerMessage DeleteMessage => LogisticsMessages.Cargo.ShipmentNoDelete;

    protected override bool IsClosed(Shipment entity) => entity.Status is Shipment.Statuses.Delivered or Shipment.Statuses.Partial
        or Shipment.Statuses.Failed or Shipment.Statuses.Cancelled;

    protected override ServerMessage ClosedFilesMessage => LogisticsMessages.Cargo.ShipmentFilesClosed;

    protected override ServerMessage? CreateBlockedMessage => Context.Gate.IsOpen ? null : LogisticsMessages.Cargo.ShipmentViaRequest;

    protected override bool ChecksNewOwner => true;

    /// <summary>Sorumlusu kapsamda ya da kullanıcının sürdüğü seferde.</summary>
    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        if (record.Values[Field.OwnerName] is { } owner && owners.Contains(Guid.Parse(owner.GetValue<string>())))
        {
            return true;
        }

        return record.Values["tripId"] is { } trip
            && await LogisticsOwnerScope.Restrict(Context, Context.ScopedSet<Trip>().Where(t => t.Id == Guid.Parse(trip.GetValue<string>())), owners)
                .AnyAsync(cancellationToken);
    }

    protected override IQueryable<Shipment> ScopeToOwners(IQueryable<Shipment> source, IReadOnlySet<Guid> owners) =>
        LogisticsOwnerScope.Restrict(Context, source, owners);

    protected override IReadOnlyList<RecordField<Shipment>> Fields { get; } =
    [
        .. CargoFields(),
        Field.Reference<Shipment, TransportRequest>("requestId", LogisticsMessages.NotFound.Request, s => s.RequestId, (s, v) => s.RequestId = v!.Value, required: true, createOnly: true),
        Field.Computed<Shipment>("tripId", s => s.TripId?.ToString()),
        MoneyRules.Amount<Shipment>("freightAmount", s => s.FreightAmount, (s, v) => s.FreightAmount = v),
        MoneyRules.Currency<Shipment>("freightCurrency", s => s.FreightCurrency, (s, v) => s.FreightCurrency = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Shipment>> Filters { get; } = new Dictionary<string, RecordFilter<Shipment>>(
        CargoFilters(Shipment.Statuses.All))
    {
        ["requestId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(s => s.RequestId == id) : null,
        ["tripId"] = (q, v) => v == "none" ? q.Where(s => s.TripId == null) : FilterValue.Id(v) is { } id ? q.Where(s => s.TripId == id) : null,
    };

    /// <summary>Sevkiyat onaylanan talebin şirketinde doğar (onaylayanın aktif şirketinde değil); talep, onaylayanın erişimiyle okunmuştur.</summary>
    protected override async Task InheritCompanyAsync(Shipment entity, CancellationToken cancellationToken)
    {
        var company = await Context.Data.Set<TransportRequest>().AsNoTracking().Where(r => r.Id == entity.RequestId)
            .Select(r => (Guid?)r.CompanyId).SingleOrDefaultAsync(cancellationToken);
        if (company is { } id)
        {
            entity.CompanyId = id;
        }
    }

    protected override async Task CargoAppliedAsync(Shipment entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        // Sefer ataması (dilim 5): "Planlandı"ya geçiş sefere bağlar, "Planlama bekliyor"a dönüş bağı kaldırır.
        if (Context.Gate.IsOpen && Context.Gate.Status == Shipment.Statuses.Planned)
        {
            entity.TripId = Context.Gate.LinkedId;
        }
        else if (Context.Gate.IsOpen && Context.Gate.Status == Shipment.Statuses.Pending)
        {
            entity.TripId = null;
        }

        var errors = new List<RecordFieldError>();
        MoneyRules.Validate(entity.FreightAmount, entity.FreightCurrency, "freightAmount", "freightCurrency", errors);
        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        if (isNew && (entity.RequestId == Guid.Empty
            || await Context.Data.Set<Shipment>().AsNoTracking().AnyAsync(s => s.RequestId == entity.RequestId, cancellationToken)))
        {
            throw new RecordConflictException(LogisticsMessages.Cargo.ShipmentExists);
        }
    }
}

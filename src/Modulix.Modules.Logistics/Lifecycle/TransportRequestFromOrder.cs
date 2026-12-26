using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Records;
using Modulix.Modules.Orders.Contracts.Shipping;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Lifecycle;

/// <summary>
/// Sipariş teslimatından taşıma talebi açma (ADR-0038, köprü). Teslimat <see cref="IShippableDeliverySource"/> ile (Sipariş modülünün kendisine
/// bağlanmadan) okunur; kapsam dışı ya da başka tenant'ın teslimatı "bulunamadı"dır. Talep yalnızca sipariş onaylı ve teslimat planlıyken açılır,
/// teslimatta en çok bir etkin talep olur (tenant geneli; kilit altında denetlenir). Siparişten tutar hiçbir yanıta, nota ya da yük tanımına girmez.
/// Sipariş ve teslimat durumu değişmez.
/// </summary>
public interface ITransportRequestFromOrder
{
    Task<RecordResult<TransportRequestFromOrderPreviewDto>> PreviewAsync(Guid deliveryId, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CreateAsync(Guid deliveryId, CreateTransportRequestFromOrderRequest request, CancellationToken cancellationToken);

    /// <summary>Siparişin teslimatlarından açılmış talepler (yalnızca çağıranın görebildikleri). Sipariş modülü kapalıysa "bulunamadı".</summary>
    Task<RecordResult<IReadOnlyList<OrderTransportRequestDto>>> ListAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <summary>Köprünün saf kuralları (dış referans, kilit adı, ön doldurma); birim testle denetlenir.</summary>
internal static class TransportRequestFromOrderRules
{
    /// <summary>"{orderId:N}/{deliveryId:N}/" ön ekinin uzunluğu.</summary>
    public const int DeliveryPrefixLength = 66;

    public static string OrderPrefix(Guid orderId) => orderId.ToString("N") + "/";

    public static string DeliveryPrefix(Guid orderId, Guid deliveryId) => OrderPrefix(orderId) + deliveryId.ToString("N") + "/";

    /// <summary>
    /// Talebin dış referansı: <c>{orderId:N}/{deliveryId:N}/{ek:N}</c> (98 karakter; sütun sınırı 100). Benzersiz indeks durum süzmediği için
    /// her talebe sunucuda ayrı ek verilir; reddedilen ya da iptal edilen talepten sonra yenisi açılabilir.
    /// </summary>
    public static string ExternalRef(Guid orderId, Guid deliveryId, Guid suffix) => DeliveryPrefix(orderId, deliveryId) + suffix.ToString("N");

    /// <summary>Dış referanstaki teslimat kimliği; biçim uymuyorsa boş.</summary>
    public static Guid? DeliveryIdOf(string? externalRef) =>
        externalRef?.Split('/') is [_, var delivery, _] && Guid.TryParseExact(delivery, "N", out Guid id) ? id : null;

    /// <summary>Dış referanstaki sipariş ve teslimat kimliği; biçim uymuyorsa boş.</summary>
    public static (Guid OrderId, Guid DeliveryId)? SourceOf(string? externalRef) =>
        externalRef?.Split('/') is [var order, _, _] && Guid.TryParseExact(order, "N", out Guid orderId) && DeliveryIdOf(externalRef) is { } deliveryId
            ? (orderId, deliveryId)
            : null;

    public static string LockName(Guid tenantId, Guid deliveryId) =>
        string.Create(CultureInfo.InvariantCulture, $"logistics.order-delivery:{tenantId:N}:{deliveryId:N}");

    /// <summary>Yük tanımı ön dolumu: <c>SİPNO: kalem miktar birim, …</c>. Tutar yoktur; sınıra kırpılır.</summary>
    public static string CargoDescription(string orderNumber, IEnumerable<ShippableDeliveryLine> lines)
    {
        List<string> parts = [.. lines.Where(l => !string.IsNullOrWhiteSpace(l.Name)).Select(l =>
            string.Join(' ', new[] { l.Name.Trim(), l.Quantity.ToString("0.####", CultureInfo.InvariantCulture), l.UnitName?.Trim() }
                .Where(p => !string.IsNullOrEmpty(p))))];
        string text = parts.Count == 0 ? orderNumber.Trim() : $"{orderNumber.Trim()}: {string.Join(", ", parts)}";
        return Trim(text, CargoEntity.TextMaxLength) ?? string.Empty;
    }

    public static string Notes(string orderNumber, string deliveryNumber) => $"Sipariş {orderNumber}, teslimat {deliveryNumber}";

    public static string? Trim(string? text, int max) => text is { Length: > 0 } && text.Length > max ? text[..max] : text;
}

internal sealed class TransportRequestFromOrder(
    IRecordPipeline pipeline,
    LogisticsWorkflowGate gate,
    ICurrentAccess access,
    ITransactionLock transactionLock,
    ITenantContextAccessor tenants,
    LogisticsStoreContext store,
    IShippableDeliverySource? deliveries = null) : ITransportRequestFromOrder
{
    private const string OrdersModuleKey = "orders";

    public async Task<RecordResult<TransportRequestFromOrderPreviewDto>> PreviewAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        if (await PermissionBlockAsync<TransportRequestFromOrderPreviewDto>(cancellationToken) is { } blocked)
        {
            return blocked;
        }

        var (delivery, error) = await LoadAsync<TransportRequestFromOrderPreviewDto>(deliveryId, cancellationToken);
        if (delivery is null)
        {
            return error!;
        }

        bool active = (await OrderTransportRequests.ActiveIdsAsync(
            store, TransportRequestFromOrderRules.DeliveryPrefix(delivery.OrderId, delivery.DeliveryId), cancellationToken)).Count > 0;
        IReadOnlyList<OrderTransportRequestDto> existing = [.. (await RequestsOfOrderAsync(delivery.OrderId, cancellationToken))
            .Where(r => r.DeliveryId == delivery.DeliveryId)];
        return RecordResult<TransportRequestFromOrderPreviewDto>.Ok(new TransportRequestFromOrderPreviewDto(
            delivery.OrderId, delivery.OrderNumber, delivery.DeliveryId, delivery.DeliveryNumber, delivery.OrderApproved, delivery.DeliveryPlanned,
            delivery.PartyId, delivery.CustomerName, TransportRequestFromOrderRules.Trim(delivery.DeliveryAddress, CargoEntity.AddressMaxLength),
            delivery.PlannedDate, TransportRequestFromOrderRules.CargoDescription(delivery.OrderNumber, delivery.Lines),
            TransportRequestFromOrderRules.Notes(delivery.OrderNumber, delivery.DeliveryNumber), active, existing));
    }

    public async Task<RecordResult<RecordData>> CreateAsync(Guid deliveryId, CreateTransportRequestFromOrderRequest request, CancellationToken cancellationToken)
    {
        if (await PermissionBlockAsync<RecordData>(cancellationToken) is { } blocked)
        {
            return blocked;
        }

        if (tenants.Current is not { } tenant)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.NoActiveTenant, LogisticsMessages.FromOrder.SourceUnavailable);
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            // Kilit, izlenen kayıt yüklenmeden ve kapı açılmadan önce alınır (izleyiciyi temizler); iki eşzamanlı istek tek talep üretir.
            await transactionLock.AcquireAsync(TransportRequestFromOrderRules.LockName(tenant.TenantId, deliveryId), ct);
            return await CreateLockedAsync(deliveryId, request, ct);
        }, cancellationToken);
    }

    public async Task<RecordResult<IReadOnlyList<OrderTransportRequestDto>>> ListAsync(Guid orderId, CancellationToken cancellationToken) =>
        await access.IsModuleEnabledAsync(OrdersModuleKey, cancellationToken)
            ? RecordResult<IReadOnlyList<OrderTransportRequestDto>>.Ok(await RequestsOfOrderAsync(orderId, cancellationToken))
            : RecordResult<IReadOnlyList<OrderTransportRequestDto>>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);

    private async Task<RecordResult<RecordData>> CreateLockedAsync(Guid deliveryId, CreateTransportRequestFromOrderRequest request, CancellationToken cancellationToken)
    {
        var (delivery, error) = await LoadAsync<RecordData>(deliveryId, cancellationToken);
        if (delivery is null)
        {
            return error!;
        }

        if (!delivery.OrderApproved)
        {
            return Conflict(LogisticsMessages.FromOrder.OrderNotApproved);
        }

        if (!delivery.DeliveryPlanned)
        {
            return Conflict(LogisticsMessages.FromOrder.DeliveryNotPlanned);
        }

        if (delivery.PartyId is not { } partyId)
        {
            return Invalid("customerPartyId", LogisticsMessages.FromOrder.PartyMissing);
        }

        if (string.IsNullOrWhiteSpace(request.TransportModeKey))
        {
            return Invalid("transportModeKey", ServerMessages.Validation.Required);
        }

        var values = new JsonObject
        {
            ["customerPartyId"] = partyId.ToString(),
            ["source"] = TransportRequest.Sources.Order,
            ["externalRef"] = TransportRequestFromOrderRules.ExternalRef(delivery.OrderId, delivery.DeliveryId, Guid.NewGuid()),
            ["cargoDescription"] = string.IsNullOrWhiteSpace(request.CargoDescription)
                ? TransportRequestFromOrderRules.CargoDescription(delivery.OrderNumber, delivery.Lines)
                : TransportRequestFromOrderRules.Trim(request.CargoDescription.Trim(), CargoEntity.TextMaxLength),
            ["hazardous"] = request.Hazardous,
        };
        // Not ve teslimat adresi: istekte yoksa (null) siparişten dolar; açıkça boş gönderildiyse boş kalır.
        Set(values, "notes", TransportRequestFromOrderRules.Trim(
            request.Notes?.Trim() ?? TransportRequestFromOrderRules.Notes(delivery.OrderNumber, delivery.DeliveryNumber), CargoEntity.TextMaxLength));
        Set(values, "deliveryAddress", TransportRequestFromOrderRules.Trim(
            request.DeliveryAddress?.Trim() ?? delivery.DeliveryAddress, CargoEntity.AddressMaxLength));
        Set(values, "transportModeKey", request.TransportModeKey);
        Set(values, "pickupCity", request.PickupCity);
        Set(values, "pickupCountry", request.PickupCountry);
        Set(values, "pickupAddress", request.PickupAddress);
        Set(values, "deliveryCity", request.DeliveryCity);
        Set(values, "deliveryCountry", request.DeliveryCountry);
        Set(values, "pickupDate", request.PickupDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Set(values, "deliveryBy", request.DeliveryBy?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Set(values, "senderPartyId", request.SenderPartyId?.ToString());
        Set(values, "receiverPartyId", request.ReceiverPartyId?.ToString());
        values["weightKg"] = request.WeightKg;
        values["volumeM3"] = request.VolumeM3;
        values["palletCount"] = request.PalletCount;
        values["loadingMeters"] = request.LoadingMeters;

        // Kapı açıkken kaynağı sipariş olan talep yazılabilir (genel uçtan yazılamaz); talep "Yeni" durumunda doğar.
        using var _ = gate.Open(LogisticsModule.Permissions.RequestsWrite, status: null, reason: null);
        return await pipeline.CreateAsync(
            new RecordCommand(LogisticsModule.Entities.TransportRequest, null, values) { Reason = "transportRequest.CreatedFromOrder" }, cancellationToken);
    }

    /// <summary>Siparişin talepleri; kapsam kayıt boru hattında uygulanır (okuma izni yoksa boş).</summary>
    private async Task<IReadOnlyList<OrderTransportRequestDto>> RequestsOfOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var result = await pipeline.QueryAsync(
            new RecordQuery(LogisticsModule.Entities.TransportRequest, 1, 100, null, new Dictionary<string, string> { ["orderId"] = orderId.ToString() }), cancellationToken);
        if (!result.IsSuccess)
        {
            return [];
        }

        HashSet<Guid> active = await OrderTransportRequests.ActiveIdsAsync(store, TransportRequestFromOrderRules.OrderPrefix(orderId), cancellationToken);
        return [.. result.Value!.Items
            .Select(r => (Record: r, DeliveryId: TransportRequestFromOrderRules.DeliveryIdOf(r.Values["externalRef"]?.GetValue<string>())))
            .Where(x => x.DeliveryId is not null)
            .Select(x => new OrderTransportRequestDto(
                x.Record.Id, x.DeliveryId!.Value, x.Record.Values["status"]?.GetValue<string>() ?? string.Empty,
                x.Record.Values["pickupCity"]?.GetValue<string>(), x.Record.Values["deliveryCity"]?.GetValue<string>(),
                DateOnly.TryParse(x.Record.Values["pickupDate"]?.GetValue<string>(), CultureInfo.InvariantCulture, out DateOnly day) ? day : null,
                active.Contains(x.Record.Id)))];
    }

    private async Task<RecordResult<T>?> PermissionBlockAsync<T>(CancellationToken cancellationToken) =>
        (await access.GetPermissionsAsync(cancellationToken)).Contains(LogisticsModule.Permissions.RequestsWrite)
            ? null
            : RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, LogisticsMessages.FromOrder.PermissionNeeded(LogisticsModule.Permissions.RequestsWrite));

    private async Task<(ShippableDelivery? Delivery, RecordResult<T>? Error)> LoadAsync<T>(Guid deliveryId, CancellationToken cancellationToken)
    {
        if (deliveries is null)
        {
            return (null, RecordResult<T>.Fail(RecordErrorCode.NotFound, LogisticsMessages.FromOrder.SourceUnavailable));
        }

        RecordResult<ShippableDelivery> result = await deliveries.GetAsync(deliveryId, cancellationToken);
        return result.IsSuccess
            ? (result.Value, null)
            : (null, RecordResult<T>.Fail(result.Error!.Code, result.Error.Message, result.Error.FieldErrors));
    }

    private static void Set(JsonObject values, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values[field] = value.Trim();
        }
    }

    private static RecordResult<RecordData> Conflict(ServerMessage message) =>
        RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, message);

    private static RecordResult<RecordData> Invalid(string field, ServerMessage message) =>
        RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}

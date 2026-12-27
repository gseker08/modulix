using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Orders.Contracts.Shipping;
using Modulix.Modules.Warehouse.Domain;
using Modulix.Modules.Warehouse.Records;
using Modulix.Shared.Orders;
using Modulix.Shared.Warehouse;

namespace Modulix.Modules.Warehouse.Lifecycle;

/// <summary>
/// Sipariş teslimatından depodan çıkış (ADR-0032, köprü). Teslimat <see cref="IShippableDeliverySource"/> ile okunur; kapsam dışı ya da başka
/// tenant'ın teslimatı "bulunamadı"dır. Çıkış yalnızca onaylı siparişin planlanan ya da teslim edilen teslimatından yapılır ve teslim sayılmaz:
/// sipariş ve teslimat değişmez. Hareketler kayıt boru hattından, sipariş kilidi altında ve tek işlemde yazılır. Fiyat ve tutar yoktur.
/// </summary>
public interface IOrderStockIssue
{
    Task<RecordResult<OrderStockIssuePreviewDto>> PreviewAsync(Guid deliveryId, CancellationToken cancellationToken);

    Task<RecordResult<OrderStockIssueSourcesDto>> SourcesAsync(Guid stockItemId, CancellationToken cancellationToken);

    Task<RecordResult<OrderStockIssueResultDto>> CreateAsync(Guid deliveryId, CreateOrderStockIssueRequest request, CancellationToken cancellationToken);

    /// <summary>Siparişin net depo çıkışları. Sipariş görünmüyorsa ya da Sipariş modülü kapalıysa "bulunamadı".</summary>
    Task<RecordResult<IReadOnlyList<OrderStockIssueSummaryDto>>> ListAsync(Guid orderId, CancellationToken cancellationToken);
}

internal sealed class OrderStockIssue(
    IRecordPipeline pipeline,
    OrderIssueGate gate,
    OrderIssueQueries queries,
    ICurrentAccess access,
    ITransactionLock transactionLock,
    ITenantContextAccessor tenants,
    IChoiceLists choiceLists,
    IShippableDeliverySource? deliveries = null) : IOrderStockIssue
{
    private static readonly string[] RequiredPermissions =
    [
        WarehouseModule.Permissions.MovementsWrite, WarehouseModule.Permissions.MovementsRead, WarehouseModule.Permissions.LotsRead,
        WarehouseModule.Permissions.StockItemsRead, WarehouseModule.Permissions.LocationsRead,
    ];

    public async Task<RecordResult<OrderStockIssuePreviewDto>> PreviewAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        if (await PermissionBlockAsync<OrderStockIssuePreviewDto>(cancellationToken) is { } blocked)
        {
            return blocked;
        }

        var (delivery, error) = await LoadAsync<OrderStockIssuePreviewDto>(deliveryId, cancellationToken);
        if (delivery is null)
        {
            return error!;
        }

        ChoiceList units = await choiceLists.GetAsync(WarehouseModule.Lists.StockUnit, cancellationToken);
        List<ShippableDeliveryLine> lines = [.. delivery.Lines.Where(l => l.Deliverable)];
        List<IssueItem> items = await queries.ItemsOfProductsAsync([.. lines.Where(l => l.ProductId != null).Select(l => l.ProductId!.Value).Distinct()], cancellationToken);
        HashSet<Guid> chain = Chain(delivery);
        ILookup<Guid, LinkedMovement> linked = (await queries.LinkedAsync(delivery.OrderId, cancellationToken))
            .Where(m => chain.Contains(m.DeliveryId)).ToLookup(m => m.OrderLineId);

        List<OrderStockIssueLineDto> result = [];
        foreach (ShippableDeliveryLine line in lines)
        {
            List<OrderStockIssueItemDto> matched = [.. items.Where(i => line.ProductId != null && i.ProductId == line.ProductId)
                .Select(i => new OrderStockIssueItemDto(i.Id, i.Code, i.Name, i.UnitKey, UnitName(units, i.UnitKey), Matches(units, line.UnitName, i.UnitKey)))];
            List<OrderStockIssuedQuantityDto> issued = [.. linked[line.OrderLineId].GroupBy(m => m.UnitKey)
                .Select(g => new OrderStockIssuedQuantityDto(g.Key, UnitName(units, g.Key), OrderIssueRules.Net(g), Matches(units, line.UnitName, g.Key)))
                .Where(q => q.Quantity != 0m)];
            decimal issuedInOrderUnit = issued.Where(q => q.UnitMatches).Sum(q => q.Quantity);
            bool canPrefill = matched.Any(m => m.UnitMatches) || issued.Any(q => q.UnitMatches);
            result.Add(new OrderStockIssueLineDto(
                line.OrderLineId, line.Name, line.ProductId, line.Quantity, line.UnitName, issuedInOrderUnit,
                canPrefill ? Math.Max(0m, line.Quantity - issuedInOrderUnit) : null,
                matched.Count == 1 ? matched[0].StockItemId : null, matched, issued));
        }

        return RecordResult<OrderStockIssuePreviewDto>.Ok(new OrderStockIssuePreviewDto(
            delivery.OrderId, delivery.OrderNumber, delivery.DeliveryId, delivery.DeliveryNumber, delivery.OrderApproved, IsOpen(delivery),
            delivery.DeliveryDelivered, delivery.CustomerName, delivery.PlannedDate, result));
    }

    public async Task<RecordResult<OrderStockIssueSourcesDto>> SourcesAsync(Guid stockItemId, CancellationToken cancellationToken)
    {
        if (await PermissionBlockAsync<OrderStockIssueSourcesDto>(cancellationToken) is { } blocked)
        {
            return blocked;
        }

        if (!(await access.GetPermissionsAsync(cancellationToken)).Contains(OrdersAccess.OrdersRead))
        {
            return Denied<OrderStockIssueSourcesDto>(OrdersAccess.OrdersRead);
        }

        if (!await access.IsModuleEnabledAsync(OrdersAccess.ModuleKey, cancellationToken)
            || await queries.ItemAsync(stockItemId, cancellationToken) is not { IsActive: true } item)
        {
            return RecordResult<OrderStockIssueSourcesDto>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        ChoiceList units = await choiceLists.GetAsync(WarehouseModule.Lists.StockUnit, cancellationToken);
        List<IssueSource> sources = await queries.SourcesAsync(item.Id, cancellationToken);
        Dictionary<Guid, string?> owners = await OwnerNamesAsync([.. sources.Select(s => s.OwnerPartyId).Distinct()], cancellationToken);
        return RecordResult<OrderStockIssueSourcesDto>.Ok(new OrderStockIssueSourcesDto(
            item.Id, item.Code, item.Name, item.UnitKey, UnitName(units, item.UnitKey),
            [.. sources.Select(s => new OrderStockIssueSourceDto(s.LotId, s.LotNo, owners[s.OwnerPartyId], s.LocationId, s.LocationCode, s.Quantity))]));
    }

    public async Task<RecordResult<OrderStockIssueResultDto>> CreateAsync(
        Guid deliveryId, CreateOrderStockIssueRequest request, CancellationToken cancellationToken)
    {
        if (await PermissionBlockAsync<OrderStockIssueResultDto>(cancellationToken) is { } blocked)
        {
            return blocked;
        }

        if (tenants.Current is not { } tenant)
        {
            return RecordResult<OrderStockIssueResultDto>.Fail(RecordErrorCode.NoActiveTenant, WarehouseMessages.OrderIssue.SourceUnavailable);
        }

        if (request.IdempotencyKey == Guid.Empty)
        {
            return Invalid("idempotencyKey", WarehouseMessages.OrderIssue.KeyRequired);
        }

        if (request.Lines is not { Count: > 0 } lines || lines.Any(l => l is null))
        {
            return Invalid("lines", WarehouseMessages.OrderIssue.LinesRequired);
        }

        if (lines.Count > OrderIssueRules.MaxLines)
        {
            return Invalid("lines", WarehouseMessages.OrderIssue.TooManyLines(OrderIssueRules.MaxLines));
        }

        // Kilit sipariş bazındadır; sipariş kimliği için teslimat önce kilitsiz okunur, kilit altında yeniden okunur.
        var (seen, error) = await LoadAsync<OrderStockIssueResultDto>(deliveryId, cancellationToken);
        if (seen is null)
        {
            return error!;
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            // Kilit, izlenen kayıt yüklenmeden ve kapı açılmadan önce alınır (izleyiciyi temizler).
            await transactionLock.AcquireAsync(OrderIssueRules.LockName(tenant.TenantId, seen.OrderId), ct);
            return await CreateLockedAsync(deliveryId, request, lines, ct);
        }, cancellationToken);
    }

    public async Task<RecordResult<IReadOnlyList<OrderStockIssueSummaryDto>>> ListAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (deliveries is null || !await deliveries.CanSeeOrderAsync(orderId, cancellationToken))
        {
            return RecordResult<IReadOnlyList<OrderStockIssueSummaryDto>>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        ChoiceList units = await choiceLists.GetAsync(WarehouseModule.Lists.StockUnit, cancellationToken);
        return RecordResult<IReadOnlyList<OrderStockIssueSummaryDto>>.Ok(
        [
            .. (await queries.LinkedAsync(orderId, cancellationToken))
                .GroupBy(m => (m.DeliveryId, m.OrderLineId, m.StockItemId, m.StockItemCode, m.StockItemName, m.UnitKey))
                .Select(g => new OrderStockIssueSummaryDto(
                    g.Key.DeliveryId, g.Key.OrderLineId, g.Key.StockItemId, g.Key.StockItemCode, g.Key.StockItemName, g.Key.UnitKey,
                    UnitName(units, g.Key.UnitKey), OrderIssueRules.Net(g), g.Where(m => !m.IsReversal).Max(m => m.OccurredAt)))
                .Where(s => s.Quantity > 0m)
                .OrderBy(s => s.LastIssuedAt).ThenBy(s => s.StockItemCode),
        ]);
    }

    private async Task<RecordResult<OrderStockIssueResultDto>> CreateLockedAsync(
        Guid deliveryId, CreateOrderStockIssueRequest request, IReadOnlyList<OrderStockIssueLineRequest> lines, CancellationToken cancellationToken)
    {
        var (delivery, error) = await LoadAsync<OrderStockIssueResultDto>(deliveryId, cancellationToken);
        if (delivery is null)
        {
            return error!;
        }

        if (await queries.KeyUsedAsync(OrderIssueRules.KeyPrefix(request.IdempotencyKey), cancellationToken))
        {
            return Conflict(WarehouseMessages.OrderIssue.AlreadyProcessed);
        }

        if (!delivery.OrderApproved)
        {
            return Conflict(WarehouseMessages.OrderIssue.OrderNotApproved);
        }

        if (!IsOpen(delivery))
        {
            return Conflict(WarehouseMessages.OrderIssue.DeliveryClosed);
        }

        ChoiceList types = await choiceLists.GetAsync(WarehouseModule.Lists.MovementType, cancellationToken);
        if (types.Values.FirstOrDefault(v => v.Active && v.Category == MovementCategories.Outbound) is not { } type)
        {
            return Conflict(WarehouseMessages.OrderIssue.MovementTypeMissing);
        }

        ChoiceList units = await choiceLists.GetAsync(WarehouseModule.Lists.StockUnit, cancellationToken);
        Dictionary<Guid, ShippableDeliveryLine> deliveryLines = delivery.Lines.ToDictionary(l => l.OrderLineId);
        Dictionary<Guid, IssueLot> lots = await queries.LotsAsync([.. lines.Select(l => l.LotId).Distinct()], cancellationToken);
        List<IssueItem> productItems = await queries.ItemsOfProductsAsync(
            [.. deliveryLines.Values.Where(l => l.ProductId != null).Select(l => l.ProductId!.Value).Distinct()], cancellationToken);
        List<RecordFieldError> errors = [];
        List<RequestedIssue> requested = [];
        for (int i = 0; i < lines.Count; i++)
        {
            OrderStockIssueLineRequest line = lines[i];
            if (!deliveryLines.TryGetValue(line.OrderLineId, out ShippableDeliveryLine? orderLine))
            {
                errors.Add(new RecordFieldError(Path(i, "orderLineId"), WarehouseMessages.OrderIssue.LineNotInDelivery));
            }
            else if (!orderLine.Deliverable)
            {
                errors.Add(new RecordFieldError(Path(i, "orderLineId"), WarehouseMessages.OrderIssue.LineNotDeliverable));
            }

            if (line.Quantity <= 0m)
            {
                errors.Add(new RecordFieldError(Path(i, "quantity"), WarehouseMessages.Movement.QuantityPositive));
            }

            if (!lots.TryGetValue(line.LotId, out IssueLot? lot))
            {
                errors.Add(new RecordFieldError(Path(i, "lotId"), WarehouseMessages.NotFound.Lot));
            }
            else if (lot.Bonded)
            {
                errors.Add(new RecordFieldError(Path(i, "lotId"), WarehouseMessages.OrderIssue.LotBonded));
            }
            else if (!lot.ItemActive)
            {
                errors.Add(new RecordFieldError(Path(i, "lotId"), WarehouseMessages.OrderIssue.ItemInactive));
            }
            else if (orderLine is not null && !AllowsItem(productItems, orderLine.ProductId, lot.StockItemId))
            {
                errors.Add(new RecordFieldError(Path(i, "lotId"), WarehouseMessages.OrderIssue.ItemMismatch));
            }
            else if (orderLine is not null)
            {
                requested.Add(new RequestedIssue(i, line.OrderLineId, Matches(units, orderLine.UnitName, lot.UnitKey), line.Quantity));
            }
        }

        if (errors.Count > 0)
        {
            return Invalid(errors);
        }

        HashSet<Guid> chain = Chain(delivery);
        List<LinkedMovement> linked = [.. (await queries.LinkedAsync(delivery.OrderId, cancellationToken)).Where(m => chain.Contains(m.DeliveryId))];
        Dictionary<Guid, decimal> issued = deliveryLines.Values.ToDictionary(
            l => l.OrderLineId,
            l => OrderIssueRules.Net(linked.Where(m => m.OrderLineId == l.OrderLineId && Matches(units, l.UnitName, m.UnitKey))));
        IReadOnlyList<CapViolation> over = OrderIssueRules.CheckCaps(requested, deliveryLines.Values.ToDictionary(l => l.OrderLineId, l => l.Quantity), issued);
        if (over.Count > 0)
        {
            return Invalid([.. over.Select(v => new RecordFieldError(
                Path(v.Index, "quantity"), WarehouseMessages.OrderIssue.OverPlanned(OrderIssueRules.Format(v.Planned), OrderIssueRules.Format(v.Issued))))]);
        }

        string reference = string.IsNullOrWhiteSpace(request.DocumentReference)
            ? $"{delivery.OrderNumber} / {delivery.DeliveryNumber}"
            : request.DocumentReference.Trim();
        List<Guid> created = [];
        for (int i = 0; i < lines.Count; i++)
        {
            OrderStockIssueLineRequest line = lines[i];
            var values = new JsonObject
            {
                ["typeKey"] = type.Key,
                ["lotId"] = line.LotId.ToString(),
                ["fromLocationId"] = line.LocationId.ToString(),
                ["quantity"] = line.Quantity,
                ["documentReference"] = reference,
                ["idempotencyKey"] = OrderIssueRules.MovementKey(request.IdempotencyKey, i),
            };
            using var _ = gate.Open(new OrderIssueLink(delivery.OrderId, delivery.DeliveryId, line.OrderLineId));
            RecordResult<RecordData> movement = await pipeline.CreateAsync(
                new RecordCommand(WarehouseModule.Entities.StockMovement, null, values) { Reason = "stockMovement.IssuedForOrder" }, cancellationToken);
            if (!movement.IsSuccess)
            {
                // Başarısız sonuç işlemi geri alır: önceki satırlar da yazılmaz.
                return Fail(movement.Error!, i);
            }

            created.Add(movement.Value!.Id);
        }

        return RecordResult<OrderStockIssueResultDto>.Ok(new OrderStockIssueResultDto(created));
    }

    /// <summary>Kalemin ürününe bağlı etkin kart varsa yalnız o kartlardan çıkılır; yoksa her etkin kart serbesttir (K4).</summary>
    private static bool AllowsItem(IReadOnlyList<IssueItem> productItems, Guid? productId, Guid stockItemId)
    {
        List<IssueItem> matched = [.. productItems.Where(i => productId != null && i.ProductId == productId)];
        return matched.Count == 0 || matched.Any(i => i.Id == stockItemId);
    }

    /// <summary>
    /// Malik adı parti ekranlarıyla aynı yoldan okunur: ortak kayıt kayıt boru hattından (izin ve görünürlük); göremeyen çağırana ad dönmez.
    /// </summary>
    private async Task<Dictionary<Guid, string?>> OwnerNamesAsync(IReadOnlyList<Guid> partyIds, CancellationToken cancellationToken)
    {
        Dictionary<Guid, string?> names = [];
        foreach (Guid id in partyIds)
        {
            RecordResult<RecordData> party = await pipeline.GetAsync(new RecordRef(SharedEntities.Party, id), cancellationToken);
            names[id] = party.IsSuccess ? party.Value!.Values["name"]?.GetValue<string>() : null;
        }

        return names;
    }

    private static HashSet<Guid> Chain(ShippableDelivery delivery) => [delivery.DeliveryId, .. delivery.PreviousDeliveryIds];

    private static bool IsOpen(ShippableDelivery delivery) => delivery.DeliveryPlanned || delivery.DeliveryDelivered;

    private static string UnitName(ChoiceList units, string key) => units.Find(key)?.Label ?? key;

    private static bool Matches(ChoiceList units, string? orderUnit, string unitKey) =>
        OrderIssueRules.UnitMatches(orderUnit, unitKey, units.Find(unitKey)?.Label);

    private static string Path(int index, string field) => string.Create(CultureInfo.InvariantCulture, $"lines[{index}].{field}");

    private async Task<RecordResult<T>?> PermissionBlockAsync<T>(CancellationToken cancellationToken)
    {
        var granted = await access.GetPermissionsAsync(cancellationToken);
        return RequiredPermissions.FirstOrDefault(p => !granted.Contains(p)) is { } missing ? Denied<T>(missing) : null;
    }

    private static RecordResult<T> Denied<T>(string permission) =>
        RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, WarehouseMessages.OrderIssue.PermissionNeeded(permission));

    private async Task<(ShippableDelivery? Delivery, RecordResult<T>? Error)> LoadAsync<T>(Guid deliveryId, CancellationToken cancellationToken)
    {
        if (deliveries is null)
        {
            return (null, RecordResult<T>.Fail(RecordErrorCode.NotFound, WarehouseMessages.OrderIssue.SourceUnavailable));
        }

        RecordResult<ShippableDelivery> result = await deliveries.GetAsync(deliveryId, cancellationToken);
        return result.IsSuccess
            ? (result.Value, null)
            : (null, RecordResult<T>.Fail(result.Error!.Code, result.Error.Message, result.Error.FieldErrors));
    }

    /// <summary>Hareket kaydının hatası satırın alanına bağlanır.</summary>
    private static RecordResult<OrderStockIssueResultDto> Fail(RecordError error, int index) =>
        RecordResult<OrderStockIssueResultDto>.Fail(
            error.Code,
            error.Message,
            error.FieldErrors is null
                ? null
                : [.. error.FieldErrors.Select(f => f with { Field = Path(index, f.Field == "fromLocationId" ? "locationId" : f.Field) })]);

    private static RecordResult<OrderStockIssueResultDto> Conflict(ServerMessage message) =>
        RecordResult<OrderStockIssueResultDto>.Fail(RecordErrorCode.Conflict, message);

    private static RecordResult<OrderStockIssueResultDto> Invalid(string field, ServerMessage message) =>
        Invalid([new RecordFieldError(field, message)]);

    private static RecordResult<OrderStockIssueResultDto> Invalid(List<RecordFieldError> errors) =>
        RecordResult<OrderStockIssueResultDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);
}

using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Pricing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Orders.Domain;
using Modulix.Modules.Orders.Records;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Tekliften bağımsız (doğrudan) sipariş (ADR-0023). Sipariş belge bütünü olarak yazılır: başlık, kalem listesi ve toplamlar tek işlemdedir.
/// Kalemler yalnızca taslakta ve yalnızca doğrudan siparişte değişir; tutarlar sunucuda hesaplanır. İzin ve kapsam, iş akışı kapısı açılmadan
/// önce denetlenir. Teklif tüketim defterine yazılmaz.
/// </summary>
public interface IDirectOrders
{
    Task<RecordResult<RecordData>> CreateAsync(SaveDirectOrderRequest request, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> UpdateAsync(Guid id, SaveDirectOrderRequest request, CancellationToken cancellationToken);

    /// <summary>Yazmadan kalem tutarları ve toplamlar.</summary>
    Task<RecordResult<DirectOrderPreviewDto>> PreviewAsync(SaveDirectOrderRequest request, CancellationToken cancellationToken);

    Task<RecordResult<IReadOnlyList<DirectOrderCatalogItemDto>>> SearchCatalogAsync(string? term, int take, CancellationToken cancellationToken);

    Task<RecordResult<DirectOrderCatalogPriceDto>> PriceAsync(
        Guid productId, decimal quantity, string currency, Guid? partyId, bool priceIncludesTax, CancellationToken cancellationToken);
}

internal sealed class DirectOrders(
    IRecordPipeline pipeline,
    OrderWorkflowGate gate,
    ICurrentAccess access,
    OrdersStoreContext storeContext,
    ITransactionLock transactionLock,
    ISaleCatalog? catalog = null,
    IFeatureAccess? features = null) : IDirectOrders
{
    private const int MaxLines = RecordQuery.MaxPageSize;
    private const decimal MaxValue = 1_000_000_000m;
    private const decimal MaxLineAmount = 10_000_000_000_000m;

    /// <summary>Hesaplanmış kalem; <see cref="Id"/> boşsa yeni kalemdir.</summary>
    private sealed record Draft(Guid? Id, long Version, Guid? ProductId, string? ProductCode, string Kind, string? Name, string? Description, decimal Quantity,
        string? UnitName, decimal UnitPrice, decimal TaxRatePercent, decimal DiscountPercent, DateOnly? PlannedDate);

    private sealed record Priced(Draft Line, decimal ListAmount, decimal LineDiscount, decimal Net, decimal Tax, decimal Gross);

    public async Task<RecordResult<RecordData>> CreateAsync(SaveDirectOrderRequest request, CancellationToken cancellationToken)
    {
        if (await RequireAsync<RecordData>(OrdersModule.Permissions.OrdersCreate, cancellationToken) is { } denied)
        {
            return denied;
        }

        var (party, partyError) = await PartyAsync(request.PartyId, cancellationToken);
        if (party is null)
        {
            return partyError!;
        }

        if (CheckHeader(request) is { } headerError)
        {
            return RecordResult<RecordData>.Fail(headerError);
        }

        var (lines, lineError) = await BuildLinesAsync(request, new Dictionary<Guid, RecordData>(), requireName: true, cancellationToken);
        if (lines is null)
        {
            return RecordResult<RecordData>.Fail(lineError!);
        }

        var values = HeaderValues(request, lines);
        values["partyId"] = request.PartyId.ToString();
        SnapshotParty(values, request, party);
        values["conversionMode"] = ConversionMode.Full;
        values["acceptanceMethod"] = AcceptanceMethods.Direct;
        values["acceptedAt"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        if (request.OwnerId is { } owner)
        {
            values["ownerId"] = owner.ToString();
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            using var _ = gate.Open([OrdersModule.Permissions.OrdersCreate], OrderEventKinds.CreatedDirect);
            var created = await pipeline.CreateAsync(new RecordCommand(OrdersModule.Entities.Order, null, values) { Reason = $"order.{OrderEventKinds.CreatedDirect}" }, ct);
            if (!created.IsSuccess)
            {
                return created;
            }

            var position = 0;
            foreach (var line in lines)
            {
                if (await AddLineAsync(created.Value!.Id, ++position, line, ct) is { } failed)
                {
                    return failed;
                }
            }

            return await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Order, created.Value!.Id), ct);
        }, cancellationToken);
    }

    public async Task<RecordResult<RecordData>> UpdateAsync(Guid id, SaveDirectOrderRequest request, CancellationToken cancellationToken) =>
        await pipeline.RunAtomicAsync(async ct =>
        {
            // Kilit izleyiciyi temizler; bu yüzden hiçbir şey okunmadan önce alınır.
            await transactionLock.AcquireAsync($"orders.direct:{storeContext.TenantId}:{id}", ct);

            // Önce kapsam (görünmeyen sipariş 404), sonra izin, sonra durum; kapı ancak hepsi geçince açılır.
            var loaded = await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Order, id), ct);
            if (!loaded.IsSuccess)
            {
                return loaded;
            }

            if (await RequireAsync<RecordData>(OrdersModule.Permissions.OrdersWrite, ct) is { } denied)
            {
                return denied;
            }

            var order = loaded.Value!;
            if (Text(order, "sourceQuoteId") is not null)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, OrdersMessages.Direct.NotDirect);
            }

            if (OrderRules.CanEditContent(Text(order, "status") ?? OrderStatus.Draft) is { Allowed: false } rule)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, rule.Message!);
            }

            if (request.Version != order.Version)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(request.Version, order.Version));
            }

            var page = await pipeline.QueryAsync(
                new RecordQuery(OrdersModule.Entities.OrderLine, 1, MaxLines, null, new Dictionary<string, string> { ["orderId"] = id.ToString() }), ct);
            if (!page.IsSuccess)
            {
                return RecordResult<RecordData>.Fail(page.Error!);
            }

            var existing = page.Value!.Items.ToDictionary(l => l.Id);
            var partyChanged = Text(order, "partyId") != request.PartyId.ToString();
            var currencyChanged = !string.Equals(Text(order, "currency"), request.Currency?.Trim(), StringComparison.OrdinalIgnoreCase);
            var taxModeChanged = (order.Values["priceIncludesTax"]?.GetValue<bool>() ?? false) != request.PriceIncludesTax;
            if (existing.Count > 0 && (partyChanged || currencyChanged || taxModeChanged))
            {
                var field = partyChanged ? "partyId" : currencyChanged ? "currency" : "priceIncludesTax";
                return Invalid<RecordData>(field, OrdersMessages.Direct.HeaderLocked);
            }

            if (CheckHeader(request) is { } headerError)
            {
                return RecordResult<RecordData>.Fail(headerError);
            }

            RecordData? party = null;
            if (partyChanged)
            {
                (party, var partyError) = await PartyAsync(request.PartyId, ct);
                if (party is null)
                {
                    return partyError!;
                }
            }

            var (lines, lineError) = await BuildLinesAsync(request, existing, requireName: true, ct);
            if (lines is null)
            {
                return RecordResult<RecordData>.Fail(lineError!);
            }

            var values = HeaderValues(request, lines);
            if (party is not null)
            {
                values["partyId"] = request.PartyId.ToString();
                SnapshotParty(values, request, party);
            }

            if (request.OwnerId is { } owner)
            {
                values["ownerId"] = owner.ToString();
            }

            using var _ = gate.Open([OrdersModule.Permissions.OrdersWrite], OrderEventKinds.DirectUpdated);
            var updated = await pipeline.UpdateAsync(
                new RecordCommand(OrdersModule.Entities.Order, id, values, request.Version) { Reason = $"order.{OrderEventKinds.DirectUpdated}" }, ct);
            if (!updated.IsSuccess)
            {
                return updated;
            }

            var kept = lines.Where(l => l.Line.Id is not null).Select(l => l.Line.Id!.Value).ToHashSet();
            foreach (var removed in existing.Values.Where(l => !kept.Contains(l.Id)))
            {
                var deleted = await pipeline.DeleteAsync(new RecordRef(OrdersModule.Entities.OrderLine, removed.Id), removed.Version, ct);
                if (!deleted.IsSuccess)
                {
                    return RecordResult<RecordData>.Fail(deleted.Error!);
                }
            }

            var position = existing.Values.Select(l => l.Values["position"]?.GetValue<int>() ?? 0).DefaultIfEmpty(0).Max();
            foreach (var line in lines)
            {
                if (line.Line.Id is { } lineId)
                {
                    var saved = await pipeline.UpdateAsync(new RecordCommand(OrdersModule.Entities.OrderLine, lineId, LineValues(line), line.Line.Version), ct);
                    if (!saved.IsSuccess)
                    {
                        return RecordResult<RecordData>.Fail(saved.Error!);
                    }
                }
                else if (await AddLineAsync(id, ++position, line, ct) is { } failed)
                {
                    return failed;
                }
            }

            return await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Order, id), ct);
        }, cancellationToken);

    public async Task<RecordResult<DirectOrderPreviewDto>> PreviewAsync(SaveDirectOrderRequest request, CancellationToken cancellationToken)
    {
        if (await RequireAnyAsync<DirectOrderPreviewDto>(cancellationToken) is { } denied)
        {
            return denied;
        }

        if (CheckHeader(request) is { } headerError)
        {
            return RecordResult<DirectOrderPreviewDto>.Fail(headerError);
        }

        var (lines, error) = await BuildLinesAsync(request, new Dictionary<Guid, RecordData>(), requireName: false, cancellationToken);
        return lines is null
            ? RecordResult<DirectOrderPreviewDto>.Fail(error!)
            : RecordResult<DirectOrderPreviewDto>.Ok(new DirectOrderPreviewDto(
                [.. lines.Select(l => new DirectOrderLineAmountsDto(l.Line.UnitPrice, l.Line.TaxRatePercent, l.ListAmount, l.LineDiscount, l.Net, l.Tax, l.Gross))],
                lines.Sum(l => l.Net), lines.Sum(l => l.Tax), lines.Sum(l => l.Gross)));
    }

    public async Task<RecordResult<IReadOnlyList<DirectOrderCatalogItemDto>>> SearchCatalogAsync(string? term, int take, CancellationToken cancellationToken)
    {
        if (await RequireAnyAsync<IReadOnlyList<DirectOrderCatalogItemDto>>(cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!await CatalogOpenAsync(cancellationToken))
        {
            return RecordResult<IReadOnlyList<DirectOrderCatalogItemDto>>.Fail(RecordErrorCode.NotFound, OrdersMessages.Direct.CatalogUnavailable);
        }

        var result = await catalog!.SearchAsync(term, take, cancellationToken);
        return result is not null
            ? RecordResult<IReadOnlyList<DirectOrderCatalogItemDto>>.Ok([.. result.Select(ToDto)])
            : RecordResult<IReadOnlyList<DirectOrderCatalogItemDto>>.Fail(RecordErrorCode.NotFound, OrdersMessages.Direct.CatalogUnavailable);
    }

    public async Task<RecordResult<DirectOrderCatalogPriceDto>> PriceAsync(
        Guid productId, decimal quantity, string currency, Guid? partyId, bool priceIncludesTax, CancellationToken cancellationToken)
    {
        if (await RequireAnyAsync<DirectOrderCatalogPriceDto>(cancellationToken) is { } denied)
        {
            return denied;
        }

        if (quantity <= 0m || quantity > MaxValue)
        {
            return Invalid<DirectOrderCatalogPriceDto>("quantity", OrdersMessages.Direct.Quantity);
        }

        if (!await CatalogOpenAsync(cancellationToken))
        {
            return RecordResult<DirectOrderCatalogPriceDto>.Fail(RecordErrorCode.NotFound, OrdersMessages.Direct.CatalogUnavailable);
        }

        if (await catalog!.PriceAsync(productId, quantity, currency, partyId, cancellationToken) is not { } price)
        {
            return RecordResult<DirectOrderCatalogPriceDto>.Fail(RecordErrorCode.NotFound, OrdersMessages.Direct.ProductNotFound);
        }

        var warning = price.Warning switch
        {
            SaleCatalogWarnings.NotSellable => OrdersMessages.Direct.ProductNotSellable.Text,
            SaleCatalogWarnings.NoPrice => OrdersMessages.Direct.NoPrice.Text,
            SaleCatalogWarnings.NoPricePermission => OrdersMessages.Direct.NoPricePermission.Text,
            SaleCatalogWarnings.NoTaxRate => OrdersMessages.Direct.NoTaxRate.Text,
            _ => null,
        };
        return RecordResult<DirectOrderCatalogPriceDto>.Ok(new DirectOrderCatalogPriceDto(
            ToDto(price.Item), Convert(price, priceIncludesTax), price.PriceListName, warning));
    }

    private static DirectOrderCatalogItemDto ToDto(SaleCatalogItem i) =>
        new(i.ProductId, i.Code, i.Name, i.Kind, i.UnitName, i.TaxRatePercent, i.PriceIncludesTax);

    /// <summary>Katalog fiyatını siparişin vergi dahil/hariç kipine çevirir.</summary>
    private static decimal? Convert(SaleCatalogPrice price, bool orderIncludesTax)
    {
        if (price.UnitPrice is not { } value || price.Item.PriceIncludesTax == orderIncludesTax)
        {
            return price.UnitPrice;
        }

        var factor = 1m + (price.Item.TaxRatePercent ?? 0m) / 100m;
        return decimal.Round(orderIncludesTax ? value * factor : value / factor, 6);
    }

    private async Task<bool> CatalogOpenAsync(CancellationToken cancellationToken) =>
        catalog is not null && (features is null || await features.IsEntityOpenAsync(ISaleCatalog.ProductEntityKey, cancellationToken));

    private async Task<(List<Priced>? Lines, RecordError? Error)> BuildLinesAsync(
        SaveDirectOrderRequest request, IReadOnlyDictionary<Guid, RecordData> existing, bool requireName, CancellationToken cancellationToken)
    {
        var inputs = request.Lines ?? [];
        if (inputs.Count > MaxLines)
        {
            return (null, Error("lines", OrdersMessages.Direct.TooManyLines));
        }

        var seen = new HashSet<Guid>();
        var drafts = new List<Draft>();
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var prefix = $"lines[{i}].";
            if (input is null)
            {
                return (null, Error($"lines[{i}]", ServerMessages.Validation.Required));
            }

            RecordData? stored = null;

            // Önizlemede mevcut kalemler okunmaz (existing boştur); kimlik yalnızca kayıtta denetlenir.
            if (requireName && input.Id is { } lineId)
            {
                if (!existing.TryGetValue(lineId, out stored))
                {
                    return (null, Error(prefix + "id", OrdersMessages.NotFound.OrderLine));
                }

                if (!seen.Add(lineId))
                {
                    return (null, Error(prefix + "id", OrdersMessages.Direct.DuplicateLine));
                }
            }

            if (input.Quantity <= 0m || input.Quantity > MaxValue || decimal.Round(input.Quantity, 4) != input.Quantity)
            {
                return (null, Error(prefix + "quantity", OrdersMessages.Direct.Quantity));
            }

            var sameProduct = stored is not null && Text(stored, "productId") == input.ProductId?.ToString();
            var name = Blank(input.Name) ?? (sameProduct ? Text(stored!, "name") : null);
            var unitName = Blank(input.UnitName) ?? (sameProduct ? Text(stored!, "unitName") : null);
            var unitPrice = input.UnitPrice ?? (sameProduct ? Number(stored!, "unitPrice") : null);
            var taxRate = input.TaxRatePercent ?? (sameProduct ? Number(stored!, "taxRatePercent") : null);
            var code = sameProduct ? Text(stored!, "productCode") : null;
            var kind = sameProduct && input.ProductId is not null ? Text(stored!, "kind") : null;

            if (input.ProductId is { } productId)
            {
                // Yeni ürünlü kalemde katalog her zaman okunur (kod, ad, tür). Önizlemede yalnızca eksik tutar için.
                var needed = requireName ? !sameProduct : unitPrice is null || taxRate is null;
                if (needed)
                {
                    if (!await CatalogOpenAsync(cancellationToken))
                    {
                        return (null, Error(prefix + "productId", OrdersMessages.Direct.CatalogUnavailable));
                    }

                    if (await catalog!.PriceAsync(productId, input.Quantity, request.Currency.Trim().ToUpperInvariant(), request.PartyId, cancellationToken) is not { } price)
                    {
                        return (null, Error(prefix + "productId", OrdersMessages.Direct.ProductNotFound));
                    }

                    if (price.Warning == SaleCatalogWarnings.NotSellable)
                    {
                        return (null, Error(prefix + "productId", OrdersMessages.Direct.ProductNotSellable));
                    }

                    if (price.Warning == SaleCatalogWarnings.NoTaxRate && taxRate is null)
                    {
                        return (null, Error(prefix + "taxRatePercent", OrdersMessages.Direct.NoTaxRate));
                    }

                    name ??= price.Item.Name;
                    unitName ??= price.Item.UnitName;
                    code = price.Item.Code;
                    kind = price.Item.Kind;
                    taxRate ??= price.Item.TaxRatePercent;
                    unitPrice ??= Convert(price, request.PriceIncludesTax);
                }
            }
            else
            {
                kind = Blank(input.Kind) ?? (sameProduct ? Text(stored!, "kind") : LineKinds.Product);
                if (kind is not (LineKinds.Product or LineKinds.Service))
                {
                    return (null, Error(prefix + "kind", OrdersMessages.Direct.Kind));
                }
            }

            if (requireName && name is null)
            {
                return (null, Error(prefix + "name", ServerMessages.Validation.Required));
            }

            if (unitPrice is not { } amount)
            {
                return (null, Error(prefix + "unitPrice", OrdersMessages.Direct.UnitPriceRequired));
            }

            if (amount < 0m || amount > MaxValue || decimal.Round(amount, 6) != amount)
            {
                return (null, Error(prefix + "unitPrice", OrdersMessages.Direct.UnitPrice));
            }

            var rate = taxRate ?? 0m;
            if (rate is < 0m or > 100m || decimal.Round(rate, 4) != rate)
            {
                return (null, Error(prefix + "taxRatePercent", OrdersMessages.Direct.TaxRate));
            }

            var discount = input.DiscountPercent ?? 0m;
            if (discount is < 0m or > 100m)
            {
                return (null, Error(prefix + "discountPercent", OrdersMessages.Direct.Discount));
            }

            if (input.Quantity * amount > MaxLineAmount)
            {
                return (null, Error(prefix + "unitPrice", OrdersMessages.Direct.AmountTooLarge));
            }

            drafts.Add(new Draft(requireName ? input.Id : null, stored?.Version ?? 0, input.ProductId, code, kind ?? LineKinds.Product, name,
                Blank(input.Description), input.Quantity, unitName, amount, rate, discount, input.PlannedDate));
        }

        var keys = drafts.Select(_ => Guid.NewGuid()).ToList();
        var calculation = QuoteCalculator.Calculate(
            [.. drafts.Select((d, i) => new QuoteLineInput(keys[i], d.Quantity, d.UnitPrice, d.TaxRatePercent,
                DiscountKind: QuoteDiscountKind.Percent, DiscountValue: d.DiscountPercent))],
            new QuotePolicy(request.PriceIncludesTax));
        var results = calculation.Lines.ToDictionary(r => r.Id);
        return ([.. drafts.Select((d, i) => new Priced(d, results[keys[i]].ListAmount, results[keys[i]].LineDiscount,
            results[keys[i]].Net, results[keys[i]].Tax, results[keys[i]].Gross))], null);
    }

    private async Task<RecordResult<RecordData>?> AddLineAsync(Guid orderId, int position, Priced line, CancellationToken cancellationToken)
    {
        var values = LineValues(line);
        values["orderId"] = orderId.ToString();
        values["position"] = position;
        // Siparişte kalem anahtarı benzersizdir; doğrudan kalemin teklif karşılığı yoktur, her kalem kendi anahtarını alır.
        values["sourceQuoteLineKey"] = Guid.NewGuid().ToString();
        var added = await pipeline.CreateAsync(new RecordCommand(OrdersModule.Entities.OrderLine, null, values), cancellationToken);
        return added.IsSuccess ? null : RecordResult<RecordData>.Fail(added.Error!);
    }

    private static JsonObject LineValues(Priced priced)
    {
        var line = priced.Line;
        return new JsonObject
        {
            ["kind"] = line.Kind,
            ["productId"] = line.ProductId?.ToString(),
            ["productCode"] = line.ProductCode,
            ["name"] = line.Name,
            ["description"] = line.Description,
            ["quantity"] = line.Quantity,
            ["acceptedQuantity"] = line.Quantity,
            ["unitName"] = line.UnitName,
            ["unitPrice"] = line.UnitPrice,
            ["listAmount"] = priced.ListAmount,
            ["lineDiscount"] = priced.LineDiscount,
            ["taxRatePercent"] = line.TaxRatePercent,
            ["net"] = priced.Net,
            ["tax"] = priced.Tax,
            ["gross"] = priced.Gross,
            ["plannedDate"] = Date(line.PlannedDate),
        };
    }

    /// <summary>Genel oluşturma ve güncellemede ortak başlık alanları; toplamlar kalemlerden hesaplanır.</summary>
    private static JsonObject HeaderValues(SaveDirectOrderRequest request, IReadOnlyList<Priced> lines)
    {
        var values = new JsonObject
        {
            ["personId"] = request.PersonId?.ToString(),
            ["currency"] = request.Currency.Trim().ToUpperInvariant(),
            ["priceIncludesTax"] = request.PriceIncludesTax,
            ["deliveryAddress"] = Blank(request.DeliveryAddress),
            ["location"] = Blank(request.Location),
            ["plannedStartDate"] = Date(request.PlannedStartDate),
            ["plannedDeliveryDate"] = Date(request.PlannedDeliveryDate),
            ["paymentTerms"] = Blank(request.PaymentTerms),
            ["deliveryTerms"] = Blank(request.DeliveryTerms),
            ["commercialTerms"] = Blank(request.CommercialTerms),
            ["commitments"] = Blank(request.Commitments),
            ["operationsNotes"] = Blank(request.OperationsNotes),
            ["netTotal"] = lines.Sum(l => l.Net),
            ["taxTotal"] = lines.Sum(l => l.Tax),
            ["grossTotal"] = lines.Sum(l => l.Gross),
        };
        if (Blank(request.Title) is { } title)
        {
            values["title"] = title;
        }

        if (request.Custom is not null)
        {
            values[RecordFields.Custom] = request.Custom.DeepClone();
        }

        return values;
    }

    /// <summary>Müşteri ünvanı ve adresi siparişe kopyalanır; kart sonradan değişse de sipariş değişmez.</summary>
    private static void SnapshotParty(JsonObject values, SaveDirectOrderRequest request, RecordData party)
    {
        var name = Text(party, "name") ?? string.Empty;
        var address = string.Join(", ", new[] { Text(party, "address"), Text(party, "city") }.Where(p => !string.IsNullOrWhiteSpace(p)));
        var snapshot = address.Length == 0 ? null : Trim(address, SalesOrder.AddressMaxLength);
        values["customerName"] = Trim(name, SalesOrder.NameMaxLength);
        values["billingAddress"] = snapshot;
        values["deliveryAddress"] = Blank(request.DeliveryAddress) ?? snapshot;
        values["title"] = Blank(request.Title) ?? Trim(name, SalesOrder.TitleMaxLength);
    }

    private static RecordError? CheckHeader(SaveDirectOrderRequest request)
    {
        if (request.Currency?.Trim() is not { Length: SalesOrder.CurrencyLength } currency || !currency.All(char.IsAsciiLetter))
        {
            return Error("currency", ServerMessages.Validation.Currency);
        }

        return request.PlannedStartDate is { } start && request.PlannedDeliveryDate is { } delivery && delivery < start
            ? Error("plannedDeliveryDate", OrdersMessages.FromQuote.PlannedBeforeStart)
            : null;
    }

    /// <summary>Müşteri boru hattından okunur: başka tenant'ın ya da görünmeyen kaydı "bulunamadı" sayılır.</summary>
    private async Task<(RecordData? Party, RecordResult<RecordData>? Error)> PartyAsync(Guid partyId, CancellationToken cancellationToken)
    {
        var party = partyId == Guid.Empty ? null : await pipeline.GetAsync(new RecordRef(SharedEntities.Party, partyId), cancellationToken);
        return party is { IsSuccess: true }
            ? (party.Value, null)
            : (null, Invalid<RecordData>("partyId", OrdersMessages.NotFound.Customer));
    }

    /// <summary>Tutar yazıldığı için işlem izni ile birlikte finansal izin istenir.</summary>
    private async Task<RecordResult<T>?> RequireAsync<T>(string permission, CancellationToken cancellationToken)
    {
        var granted = await access.GetPermissionsAsync(cancellationToken);
        return granted.Contains(permission) && granted.Contains(OrdersModule.Permissions.FinancialsRead)
            ? null
            : RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, OrdersMessages.Direct.PermissionsNeeded(permission, OrdersModule.Permissions.FinancialsRead));
    }

    private async Task<RecordResult<T>?> RequireAnyAsync<T>(CancellationToken cancellationToken)
    {
        var granted = await access.GetPermissionsAsync(cancellationToken);
        var permission = granted.Contains(OrdersModule.Permissions.OrdersWrite) ? OrdersModule.Permissions.OrdersWrite : OrdersModule.Permissions.OrdersCreate;
        return await RequireAsync<T>(permission, cancellationToken);
    }

    private static RecordError Error(string field, ServerMessage message) =>
        RecordResult<bool>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]).Error!;

    private static RecordResult<T> Invalid<T>(string field, ServerMessage message) => RecordResult<T>.Fail(Error(field, message));

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Trim(string text, int max) => text.Length > max ? text[..max] : text;

    private static string? Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Text(RecordData data, string field) =>
        data.Values[field] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static decimal? Number(RecordData data, string field) => data.Values[field] is JsonValue v && v.TryGetValue<decimal>(out var n) ? n : null;
}

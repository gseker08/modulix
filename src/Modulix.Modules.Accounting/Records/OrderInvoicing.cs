using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Pricing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Orders.Contracts.Billing;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Siparişten satış faturası (dilim 5). Sipariş <see cref="IBillableOrderSource"/> ile okunur (görünürlük, veri kapsamı ve tutar görme izni sipariş
/// tarafında denetlenir); fatura taslağı kayıt boru hattından geçer ve faturalanan miktar aynı işlemde deftere rezerve edilir. Önizleme yazmaz.
/// Birim fiyat = vergisiz tutar / etkin miktar (4 ondalık), iskonto 0; kalem listesi verilmezse kalan bütün faturalanabilir kalemler alınır.
/// Daha önce kısmen faturalanmış kalemin kalanının tamamı faturalanırken birim fiyat kuruş farkını kapatacak biçimde bulunur (<see cref="BillingMath.FinalSlice"/>).
/// </summary>
public interface IOrderInvoicing
{
    Task<RecordResult<FromOrderPreviewDto>> PreviewAsync(FromOrderRequest request, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CreateAsync(FromOrderRequest request, CancellationToken cancellationToken);
}

internal sealed class OrderInvoicing(IRecordPipeline pipeline, IFeatureAccess features, InvoiceWorkflowGate gate, AccountingStoreContext context) : IOrderInvoicing
{
    private sealed record PlannedLine(BillableOrderLine Source, decimal Billed, decimal Remaining, decimal Quantity, decimal UnitPrice, decimal ExpectedNet);

    private sealed record Plan(BillableOrder Order, Account Account, string? AccountName, IReadOnlyList<PlannedLine> Lines, InvoiceTotals Totals, IReadOnlyList<string> Warnings)
    {
        /// <summary>Teslim ayarı açık mı (plan bu değerle yapıldı).</summary>
        public bool DeliveredOnly { get; init; }

        /// <summary>Kalem başına faturalanabilecek en çok toplam miktar; defter rezervi bununla denetlenir.</summary>
        public required IReadOnlyDictionary<Guid, decimal> Limits { get; init; }
    }

    public async Task<RecordResult<FromOrderPreviewDto>> PreviewAsync(FromOrderRequest request, CancellationToken cancellationToken)
    {
        RecordResult<Plan> planned = await PlanAsync(request, cancellationToken);
        if (!planned.IsSuccess)
        {
            return RecordResult<FromOrderPreviewDto>.Fail(planned.Error!);
        }

        Plan plan = planned.Value!;
        List<FromOrderPreviewLineDto> lines = [];
        for (int index = 0; index < plan.Lines.Count; index++)
        {
            PlannedLine line = plan.Lines[index];
            LineAmounts amounts = plan.Totals.Lines[index];
            lines.Add(new FromOrderPreviewLineDto(
                line.Source.Id, line.Source.Position, line.Source.Name, line.Source.UnitName, line.Source.Quantity, line.Billed, line.Remaining,
                line.Quantity, line.UnitPrice, line.Source.TaxRatePercent, amounts.Net, amounts.Tax, amounts.Gross)
            {
                DeliveredQuantity = plan.DeliveredOnly ? line.Source.DeliveredLimit : null,
            });
        }

        // Kur yokken taslak yine oluşur (kur kesimde zorunlu); önizleme yalnızca uyarır.
        List<string> warnings = [.. plan.Warnings];
        if (plan.Order.Currency != InvoiceRules.LocalCurrency)
        {
            DateOnly date = request.InvoiceDate ?? (await context.Clock.GetAsync(cancellationToken)).Today;
            if (await context.Rates.FindForInvoiceAsync(plan.Order.Currency, InvoiceRules.LocalCurrency, date, cancellationToken) is null)
            {
                warnings.Add(AccountingMessages.OrderBilling.NoRate(plan.Order.Currency).Text);
            }
        }

        return RecordResult<FromOrderPreviewDto>.Ok(new FromOrderPreviewDto(
            plan.Order.Id, plan.Order.Number, plan.Account.Id, plan.AccountName, plan.Order.Currency, lines,
            plan.Totals.Net, plan.Totals.Tax, plan.Totals.Gross, warnings)
        {
            DeliveredOnly = plan.DeliveredOnly,
        });
    }

    public async Task<RecordResult<RecordData>> CreateAsync(FromOrderRequest request, CancellationToken cancellationToken) =>
        await pipeline.RunAtomicAsync(async ct =>
        {
            // Kilit, sipariş ve defter okunmadan ve izlenen kayıt eklenmeden önce alınır (izleyiciyi temizler).
            await context.LockOrderBillingAsync(request.OrderId, ct);
            RecordResult<Plan> planned = await PlanAsync(request, ct);
            if (!planned.IsSuccess)
            {
                return RecordResult<RecordData>.Fail(planned.Error!);
            }

            Plan plan = planned.Value!;

            // Önce defter (kalan aşımı ve başka şirket denetimi, eşzamanlı rezervde sürüm belirteci); sonra fatura taslağı. Biri başarısızsa işlem geri alınır.
            Dictionary<Guid, decimal> quantities = plan.Lines.ToDictionary(l => l.Source.Id, l => l.Quantity);
            List<RecordFieldError> errors = await context.Billing.ReserveAsync(request.CompanyId, plan.Order.Id, quantities, plan.Limits, ct);
            if (errors.Count > 0)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);
            }

            JsonObject values = new()
            {
                ["companyId"] = request.CompanyId.ToString(),
                ["accountId"] = plan.Account.Id.ToString(),
                ["invoiceDate"] = (request.InvoiceDate ?? (await context.Clock.GetAsync(ct)).Today).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["lines"] = new JsonArray([.. plan.Lines.Select(ToJson)]),
            };
            if (request.DueDate is { } due)
            {
                values["dueDate"] = due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrWhiteSpace(request.Notes))
            {
                values["notes"] = request.Notes.Trim();
            }

            using (gate.OpenCreation(plan.Order.Id, plan.Order.Number))
            {
                return await pipeline.CreateAsync(new RecordCommand(AccountingModule.Entities.SalesInvoice, null, values) { Reason = "accounting.invoice.from-order" }, ct);
            }
        }, cancellationToken);

    private static JsonNode ToJson(PlannedLine line) => new JsonObject
    {
        ["name"] = Truncate(line.Source.Name, InvoiceLine.NameMaxLength),
        ["description"] = line.Source.ProductCode is { Length: > 0 } code ? Truncate(code, InvoiceLine.DescriptionMaxLength) : null,
        ["quantity"] = line.Quantity,
        ["unitName"] = line.Source.UnitName is { Length: > 0 } unit ? Truncate(unit, InvoiceLine.UnitMaxLength) : null,
        ["unitPrice"] = line.UnitPrice,
        ["discountPercent"] = 0m,
        ["taxRatePercent"] = line.Source.TaxRatePercent,
        ["sourceOrderLineId"] = line.Source.Id.ToString(),
    };

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>Doğrulamalar ve kalem planı (önizleme ve oluşturma ortak). Yazmaz.</summary>
    private async Task<RecordResult<Plan>> PlanAsync(FromOrderRequest request, CancellationToken cancellationToken)
    {
        if (!await features.IsEntityOpenAsync(AccountingModule.Entities.SalesInvoice, cancellationToken))
        {
            return RecordResult<Plan>.Fail(RecordErrorCode.FeatureNotLicensed, ServerMessages.Record.FeatureNotLicensed);
        }

        RecordResult<BillableOrder> loaded = await context.LoadBillableOrderAsync(request.OrderId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return RecordResult<Plan>.Fail(loaded.Error!);
        }

        BillableOrder order = loaded.Value!;
        List<RecordFieldError> errors = [];

        // Cari: siparişin firması, seçilen şirket ve siparişin para birimi (şirket süzgeci erişilemeyen şirketin carisini göstermez).
        // Eşleşen cari pasif ya da müşteri değilse başka para birimindeki cariye düşülmez.
        Account? account = await context.Data.Set<Account>().AsNoTracking()
            .Where(a => a.CompanyId == request.CompanyId && a.PartyId == order.PartyId && a.Currency == order.Currency)
            .SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return RecordResult<Plan>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("companyId", AccountingMessages.OrderBilling.AccountNotFound(order.Currency))]);
        }

        if (account.Status != Account.Statuses.Active)
        {
            errors.Add(new RecordFieldError("companyId", AccountingMessages.Invoice.AccountPassive));
        }
        else if (!account.IsCustomer)
        {
            errors.Add(new RecordFieldError("companyId", AccountingMessages.Invoice.AccountNotCustomer));
        }

        if (await context.Billing.BilledInOtherCompanyAsync(order.Id, request.CompanyId, cancellationToken))
        {
            errors.Add(new RecordFieldError("companyId", AccountingMessages.OrderBilling.OtherCompany));
        }

        Dictionary<Guid, decimal> billed = await context.Billing.BilledAsync(order.Id, cancellationToken);
        Dictionary<Guid, BillableOrderLine> byId = order.Lines.ToDictionary(l => l.Id);
        bool deliveredOnly = await context.DeliveredOnlyAsync(cancellationToken);
        Dictionary<Guid, decimal> limits = DeliveredOnlyBilling.Limits(order.Lines, deliveredOnly);
        List<(BillableOrderLine Line, decimal? Quantity)> chosen = [];
        if (request.Lines is { Count: > 0 } requested)
        {
            HashSet<Guid> seen = [];
            foreach (FromOrderLineRequest item in requested)
            {
                if (!byId.TryGetValue(item.OrderLineId, out BillableOrderLine? line) || !line.IsBillable)
                {
                    errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.LineUnknown));
                }
                else if (!seen.Add(line.Id))
                {
                    errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.LineDuplicate));
                }
                else
                {
                    chosen.Add((line, item.Quantity));
                }
            }
        }
        else
        {
            chosen.AddRange(order.Lines.Where(l => l.IsBillable && BillingMath.Remaining(limits[l.Id], billed.GetValueOrDefault(l.Id)) > 0m)
                .OrderBy(l => l.Position).Select(l => (l, (decimal?)null)));
        }

        // Sipariş miktarına göre kalan varken teslim sınırı yüzünden alınacak kalem yoksa neden açıkça söylenir.
        ServerMessage nothingLeft = deliveredOnly
            && order.Lines.Any(l => l.IsBillable && BillingMath.Remaining(l.Quantity, billed.GetValueOrDefault(l.Id)) > 0m)
                ? AccountingMessages.OrderBilling.NothingDelivered
                : AccountingMessages.OrderBilling.NoBillableLines;
        if (errors.Count == 0 && chosen.Count == 0)
        {
            errors.Add(new RecordFieldError("lines", nothingLeft));
        }

        if (chosen.Count > Invoice.MaxLines)
        {
            errors.Add(new RecordFieldError("lines", AccountingMessages.Invoice.TooManyLines(Invoice.MaxLines)));
        }

        ILookup<Guid, (decimal Quantity, decimal Net)> slices = await BilledSlicesAsync(order.Id, billed, cancellationToken);
        List<PlannedLine> planned = [];
        foreach ((BillableOrderLine line, decimal? requestedQuantity) in chosen)
        {
            decimal alreadyBilled = billed.GetValueOrDefault(line.Id);
            decimal remaining = BillingMath.Remaining(limits[line.Id], alreadyBilled);
            decimal quantity = requestedQuantity ?? remaining;
            if (quantity <= 0m || quantity > InvoiceLine.MaxQuantity || decimal.Round(quantity, 4) != quantity)
            {
                errors.Add(new RecordFieldError("lines", requestedQuantity is null ? nothingLeft : AccountingMessages.Line.Quantity));
                continue;
            }

            if (quantity > remaining)
            {
                errors.Add(new RecordFieldError("lines", deliveredOnly && line.DeliveredLimit is not null
                    ? AccountingMessages.OrderBilling.DeliveredExceeds(remaining)
                    : AccountingMessages.OrderBilling.QuantityExceeds(remaining)));
                continue;
            }

            if (!InvoiceRules.IsValidTaxRate(line.TaxRatePercent))
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.Line.TaxRate));
                continue;
            }

            decimal unitPrice = BillingMath.UnitPrice(line.Net, line.Quantity);
            decimal expectedNet = decimal.Round(line.Net * quantity / line.Quantity, 2, MidpointRounding.AwayFromZero);
            if (quantity == remaining && BillingMath.FinalSlice(line.Net, line.Quantity, quantity, [.. slices[line.Id]]) is { } final)
            {
                (unitPrice, expectedNet) = final;
            }

            if (unitPrice > InvoiceLine.MaxUnitPrice)
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.Line.UnitPrice));
                continue;
            }

            planned.Add(new PlannedLine(line, alreadyBilled, remaining, quantity, unitPrice, expectedNet));
        }

        if (errors.Count > 0)
        {
            return RecordResult<Plan>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);
        }

        InvoiceTotals totals = InvoiceCalculator.Calculate(planned.Select(l => new InvoiceLineInput(l.Quantity, l.UnitPrice, 0m, l.Source.TaxRatePercent)));
        List<string> warnings = [];
        for (int index = 0; index < planned.Count; index++)
        {
            if (totals.Lines[index].Net != planned[index].ExpectedNet)
            {
                warnings.Add(AccountingMessages.OrderBilling.PriceRounded.Text);
                break;
            }
        }

        string? name = await context.Data.Set<Party>().AsNoTracking().Where(p => p.Id == account.PartyId).Select(p => p.Name).SingleOrDefaultAsync(cancellationToken);
        return RecordResult<Plan>.Ok(new Plan(order, account, name, planned, totals, warnings) { DeliveredOnly = deliveredOnly, Limits = limits });
    }

    /// <summary>
    /// Siparişin iptal edilmemiş satış faturalarındaki (taslak ve kesilmiş) kalemler, sipariş kalemi başına. İade faturaları dilimlere katılmaz: iade defteri azaltır ama birim
    /// fiyat hesabı satış faturalarının kalemlerinden yapılır.
    /// </summary>
    private async Task<ILookup<Guid, (decimal Quantity, decimal Net)>> BilledSlicesAsync(
        Guid orderId, IReadOnlyDictionary<Guid, decimal> billed, CancellationToken cancellationToken)
    {
        if (!billed.Values.Any(quantity => quantity > 0m))
        {
            return Enumerable.Empty<(Guid Id, decimal Quantity, decimal Net)>().ToLookup(l => l.Id, l => (l.Quantity, l.Net));
        }

        IQueryable<Guid> invoices = context.Data.Set<Invoice>().AsNoTracking()
            .Where(i => i.SourceOrderId == orderId && i.Kind == Invoice.Kinds.Sales && i.Status != Invoice.Statuses.Cancelled).Select(i => i.Id);
        var lines = await context.Data.Set<InvoiceLine>().AsNoTracking()
            .Where(l => l.SourceOrderLineId != null && invoices.Contains(l.InvoiceId))
            .Select(l => new { Id = l.SourceOrderLineId!.Value, l.Quantity, l.Net })
            .ToListAsync(cancellationToken);
        return lines.ToLookup(l => l.Id, l => (l.Quantity, l.Net));
    }
}

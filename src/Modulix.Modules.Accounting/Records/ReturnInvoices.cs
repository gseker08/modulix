using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Pricing;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// İade faturalarının ortak deposu (dilim 4): satıştan iade ve alıştan iade aynı tablodadır (<c>Kind</c>). İade kesilmiş asıl faturadan açılır
/// (<c>originalInvoiceId</c>, oluştururken verilir, sonra değişmez); cari, para birimi ve şirket asıl faturadan gelir. Kalemler asıl kalemlere
/// bağlıdır (<c>lines</c>: <c>originalLineId</c> + <c>quantity</c>); ad, fiyat, iskonto ve KDV asıl kalemden kopyalanır. Taslak rezerv yapmaz:
/// kalan miktar taslakta erken, kesimde bağlayıcı denetlenir. Kesim ve iptal <see cref="InvoiceWorkflow"/> üzerindendir.
/// </summary>
internal abstract class ReturnInvoiceRecordStore(AccountingStoreContext context) : InvoiceRecordStore(context)
{
    /// <summary>Satıştan iadede müşterinin belge numarası alanı vardır; alıştan iadenin numarası kesimde seriden verilir.</summary>
    protected abstract bool HasCounterpartyDocument { get; }

    protected override RecordField<Invoice> AccountField() =>
        Field.Computed<Invoice>("accountId", i => i.AccountId == Guid.Empty ? null : i.AccountId.ToString());

    protected override RecordField<Invoice> LinesField() => ReturnLines.Field();

    protected override IEnumerable<RecordField<Invoice>> ExtraFields()
    {
        if (HasCounterpartyDocument)
        {
            yield return Field.Text<Invoice>("supplierDocumentNo", Invoice.SupplierDocumentNoMaxLength, i => i.SupplierDocumentNo,
                (i, v) => i.SupplierDocumentNo = string.IsNullOrEmpty(v) ? null : v);
        }

        yield return Field.Reference<Invoice, Invoice>("originalInvoiceId", AccountingMessages.Invoice.OriginalNotFound,
            i => i.OriginalInvoiceId, (i, v) => i.OriginalInvoiceId = v, required: true, createOnly: true);
        yield return Field.Computed<Invoice>("originalInvoiceNumber", i => i.OriginalInvoiceNumber);
        yield return Field.Computed<Invoice>("refundableAmount", i => JsonValue.Create(i.RefundableAmount));
    }

    protected override async Task DecorateAsync(IReadOnlyList<Invoice> entities, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. entities.Where(e => e.OriginalInvoiceId is not null).Select(e => e.OriginalInvoiceId!.Value).Distinct()];
        if (ids.Count == 0)
        {
            return;
        }

        var originals = await Context.Data.Set<Invoice>().AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, Number = i.Number ?? i.SupplierDocumentNo, i.GrossTotal, i.PaidAmount, i.ReturnedAmount })
            .ToDictionaryAsync(i => i.Id, cancellationToken);
        Dictionary<Guid, decimal> refunded = await ReturnCalculation.RefundedPerOriginalAsync(Context.Data, ids, Guid.Empty, cancellationToken);
        foreach (Invoice entity in entities)
        {
            if (entity.OriginalInvoiceId is not { } id || !originals.TryGetValue(id, out var original))
            {
                entity.OriginalInvoiceNumber = null;
                continue;
            }

            entity.OriginalInvoiceNumber = original.Number;
            entity.RefundableAmount = entity.Status == Invoice.Statuses.Issued
                ? RefundRules.Refundable(entity.GrossTotal, entity.PaidAmount,
                    RefundRules.Surplus(original.GrossTotal, original.PaidAmount, original.ReturnedAmount), refunded.GetValueOrDefault(id))
                : 0m;
        }
    }

    protected override async Task AppliedAsync(Invoice entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (Context.Gate.IsOpen && !isNew)
        {
            // İş akışı adımı (kesim/iptal) kendi kurallarını uygular.
            await base.AppliedAsync(entity, values, isNew, cancellationToken);
            return;
        }

        if (isNew)
        {
            entity.Kind = Kind;
            entity.OwnerId ??= Context.CurrentUserId;
        }

        List<RecordFieldError> errors = [];
        string originalKind = InvoiceRules.OriginalKindOf(Kind);
        Invoice? original = entity.OriginalInvoiceId is { } originalId
            ? await Context.Data.Set<Invoice>().AsNoTracking().Include(i => i.Lines)
                .SingleOrDefaultAsync(i => i.Id == originalId && i.Kind == originalKind, cancellationToken)
            : null;

        // Asıl fatura çağıranın okuma izni, bölümü ve kapsamıyla görülebilmeli (görmediği faturanın kalem ve fiyatlarını iadeye kopyalayamaz).
        if (original is not null && (isNew || values.ContainsKey("originalInvoiceId"))
            && !(await Context.Pipeline.GetAsync(new RecordRef(OriginalEntityKeyOf(Kind), original.Id), cancellationToken)).IsSuccess)
        {
            original = null;
        }

        if (original is null)
        {
            errors.Add(new RecordFieldError("originalInvoiceId", AccountingMessages.Invoice.OriginalNotFound));
        }
        else
        {
            if (original.Status != Invoice.Statuses.Issued)
            {
                errors.Add(new RecordFieldError("originalInvoiceId", AccountingMessages.Invoice.OriginalNotIssued));
            }

            if (original.CompanyId != entity.CompanyId)
            {
                errors.Add(new RecordFieldError("originalInvoiceId", AccountingMessages.Invoice.ReturnOtherCompany));
            }

            if (entity.InvoiceDate != default && entity.InvoiceDate < original.InvoiceDate)
            {
                errors.Add(new RecordFieldError("invoiceDate", AccountingMessages.Invoice.ReturnDateBeforeOriginal));
            }

            // Cari, para birimi ve unvan bilgisi asıl faturadan gelir (iade değiştirmez); pasif cariye de iade kesilebilir.
            entity.AccountId = original.AccountId;
            entity.Currency = original.Currency;
            entity.AccountName = original.AccountName;

            Dictionary<Guid, ReturnedSoFar> previous = await ReturnCalculation.PreviousAsync(Context.Data, original.Id, entity.Id, cancellationToken);
            errors.AddRange(ReturnCalculation.FillLines(entity, original, previous));
        }

        if (entity.DueDate is { } due && due < entity.InvoiceDate)
        {
            errors.Add(new RecordFieldError("dueDate", AccountingMessages.Invoice.DueBeforeInvoice));
        }

        if (HasCounterpartyDocument && entity.SupplierDocumentNo is { } documentNo && entity.AccountId != Guid.Empty)
        {
            string kind = entity.Kind;
            if (await DocumentNumberTakenAsync(entity, kind, documentNo, cancellationToken))
            {
                errors.Add(new RecordFieldError("supplierDocumentNo", AccountingMessages.Invoice.CustomerDocumentTaken));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    /// <summary>İade türünün asıl fatura kayıt türü; bilinmeyen tür açık hatadır.</summary>
    private static string OriginalEntityKeyOf(string kind) => kind switch
    {
        Invoice.Kinds.SalesReturn => AccountingModule.Entities.SalesInvoice,
        Invoice.Kinds.PurchaseReturn => AccountingModule.Entities.PurchaseInvoice,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Bilinmeyen iade türü."),
    };
}

/// <summary>Satıştan iadeler (<c>accounting.sales-return</c>): müşterinin belge numarasını taşır (kesimde zorunlu), kendi seri numarası yoktur.</summary>
internal sealed class SalesReturnRecordStore(AccountingStoreContext context) : ReturnInvoiceRecordStore(context)
{
    public override string EntityKey => AccountingModule.Entities.SalesReturn;

    protected override string Kind => Invoice.Kinds.SalesReturn;

    protected override bool HasCounterpartyDocument => true;

    protected override string ReadPermission => AccountingModule.Permissions.SalesReturnsRead;

    protected override string WritePermission => AccountingModule.Permissions.SalesReturnsWrite;
}

/// <summary>Alıştan iadeler (<c>accounting.purchase-return</c>): bizim belgemizdir; kesimde şirket başına yıllık seriden (<c>IF</c>) numara alır.</summary>
internal sealed class PurchaseReturnRecordStore(AccountingStoreContext context) : ReturnInvoiceRecordStore(context)
{
    public override string EntityKey => AccountingModule.Entities.PurchaseReturn;

    protected override string Kind => Invoice.Kinds.PurchaseReturn;

    protected override bool HasCounterpartyDocument => false;

    protected override string ReadPermission => AccountingModule.Permissions.PurchaseReturnsRead;

    protected override string WritePermission => AccountingModule.Permissions.PurchaseReturnsWrite;
}

/// <summary>
/// İade faturasının <c>lines</c> alanı: <c>[{ originalLineId, quantity }]</c>. Ad, açıklama, birim, fiyat, iskonto ve KDV asıl kalemden kopyalanır
/// (istemcinin gönderdiği bu alanlar yok sayılır); okumada tutarlar da döner.
/// </summary>
internal static class ReturnLines
{
    internal sealed record Input(Guid OriginalLineId, decimal Quantity);

    public static RecordField<Invoice> Field() => new("lines", required: false, nullable: true, Parse, Read, Write);

    private static JsonNode Read(Invoice invoice) =>
        new JsonArray([.. invoice.Lines.OrderBy(l => l.Position).Select(l => (JsonNode)new JsonObject
        {
            ["position"] = l.Position,
            ["originalLineId"] = l.OriginalLineId?.ToString(),
            ["name"] = l.Name,
            ["description"] = l.Description,
            ["quantity"] = l.Quantity,
            ["unitName"] = l.UnitName,
            ["unitPrice"] = l.UnitPrice,
            ["discountPercent"] = l.DiscountPercent,
            ["taxRatePercent"] = l.TaxRatePercent,
            ["net"] = l.Net,
            ["tax"] = l.Tax,
            ["gross"] = l.Gross,
        })]);

    private static void Write(Invoice invoice, object? value)
    {
        invoice.Lines.Clear();
        int position = 1;
        foreach (Input input in value as IReadOnlyList<Input> ?? [])
        {
            invoice.Lines.Add(new InvoiceLine
            {
                InvoiceId = invoice.Id,
                CompanyId = invoice.CompanyId,
                Position = position++,
                OriginalLineId = input.OriginalLineId,
                Quantity = input.Quantity,
            });
        }
    }

    internal static ParsedValue Parse(JsonNode node)
    {
        if (node is not JsonArray array)
        {
            return ParsedValue.Fail(AccountingMessages.Invoice.ReturnLineFormat);
        }

        if (array.Count > Invoice.MaxLines)
        {
            return ParsedValue.Fail(AccountingMessages.Invoice.TooManyLines(Invoice.MaxLines));
        }

        List<Input> lines = [];
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject line
                || line["originalLineId"] is not JsonValue idValue || idValue.GetValueKind() != JsonValueKind.String
                || !Guid.TryParse(idValue.GetValue<string>(), out Guid originalLineId) || originalLineId == Guid.Empty)
            {
                return ParsedValue.Fail(AccountingMessages.Invoice.ReturnLineFormat);
            }

            if (line["quantity"] is not JsonValue quantityValue || quantityValue.GetValueKind() != JsonValueKind.Number
                || !quantityValue.TryGetValue(out decimal quantity) || quantity <= 0 || quantity > InvoiceLine.MaxQuantity || decimal.Round(quantity, 4) != quantity)
            {
                return ParsedValue.Fail(AccountingMessages.Line.Quantity);
            }

            lines.Add(new Input(originalLineId, quantity));
        }

        return ParsedValue.Of(lines);
    }
}

/// <summary>İade kalemi hesabı için veri yardımcıları (kayıt deposu, kesim ve "iade edilebilir kalemler" ortak kullanır).</summary>
internal static class ReturnCalculation
{
    public static ReturnOriginalLine ToOriginal(InvoiceLine l) =>
        new(l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRatePercent, l.Net, l.Tax, l.Gross);

    /// <summary>
    /// Asıl faturaya karşı kesilmiş (iptal edilmemiş) diğer iadelerin kalem bazında toplamı. <paramref name="exceptInvoiceId"/> iadenin kendisini
    /// dışarıda bırakır; taslaklar sayılmaz (rezerv yoktur).
    /// </summary>
    public static async Task<Dictionary<Guid, ReturnedSoFar>> PreviousAsync(
        IModuleData data, Guid originalInvoiceId, Guid exceptInvoiceId, CancellationToken cancellationToken)
    {
        var rows = await data.Set<Invoice>().AsNoTracking()
            .Where(i => i.OriginalInvoiceId == originalInvoiceId && i.Id != exceptInvoiceId && i.Status == Invoice.Statuses.Issued)
            .SelectMany(i => i.Lines)
            .Where(l => l.OriginalLineId != null)
            .Select(l => new { LineId = l.OriginalLineId!.Value, l.Quantity, l.Net, l.Tax, l.Gross })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.LineId).ToDictionary(
            g => g.Key, g => new ReturnedSoFar(g.Sum(r => r.Quantity), g.Sum(r => r.Net), g.Sum(r => r.Tax), g.Sum(r => r.Gross)));
    }

    /// <summary>
    /// Asıl fatura başına, kesilmiş iadelerinden geri ödenen toplam (iadenin <c>PaidAmount</c> alanı). <paramref name="exceptReturnId"/>
    /// verilen iadeyi dışarıda bırakır.
    /// </summary>
    public static async Task<Dictionary<Guid, decimal>> RefundedPerOriginalAsync(
        IModuleData data, IReadOnlyCollection<Guid> originalInvoiceIds, Guid exceptReturnId, CancellationToken cancellationToken)
    {
        List<Guid?> ids = [.. originalInvoiceIds.Select(id => (Guid?)id)];
        var rows = await data.Set<Invoice>().AsNoTracking()
            .Where(i => ids.Contains(i.OriginalInvoiceId) && i.Id != exceptReturnId && i.Status == Invoice.Statuses.Issued && i.PaidAmount > 0m)
            .GroupBy(i => i.OriginalInvoiceId)
            .Select(g => new { OriginalId = g.Key!.Value, Total = g.Sum(i => i.PaidAmount) })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.OriginalId, r => r.Total);
    }

    /// <summary>
    /// İade kalemlerini asıl kalemden doldurur, tutarları ve belge toplamını hesaplar. Hata varsa (bilinmeyen/yinelenen kalem, kalan miktar
    /// aşımı) hata listesi döner ve toplamlar yazılmaz.
    /// </summary>
    public static List<RecordFieldError> FillLines(Invoice entity, Invoice original, IReadOnlyDictionary<Guid, ReturnedSoFar> previous)
    {
        List<RecordFieldError> errors = [];
        Dictionary<Guid, InvoiceLine> sources = original.Lines.ToDictionary(l => l.Id);
        HashSet<Guid> seen = [];
        List<LineAmounts> amounts = [];
        foreach (InvoiceLine line in entity.Lines.OrderBy(l => l.Position))
        {
            if (line.OriginalLineId is not { } sourceId || !sources.TryGetValue(sourceId, out InvoiceLine? source))
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.Invoice.ReturnLineUnknown));
                continue;
            }

            if (!seen.Add(sourceId))
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.Invoice.ReturnLineDuplicate));
                continue;
            }

            ReturnOriginalLine originalLine = ToOriginal(source);
            ReturnedSoFar returned = previous.GetValueOrDefault(sourceId, ReturnedSoFar.None);
            if (ReturnRules.ExceedsRemaining(originalLine, returned, line.Quantity))
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.Invoice.ReturnQuantityExceeds(ReturnRules.Remaining(originalLine, returned))));
                continue;
            }

            line.CompanyId = entity.CompanyId;
            line.Name = source.Name;
            line.Description = source.Description;
            line.UnitName = source.UnitName;
            line.UnitPrice = source.UnitPrice;
            line.DiscountPercent = source.DiscountPercent;
            line.TaxRatePercent = source.TaxRatePercent;
            LineAmounts lineAmounts = ReturnRules.Amounts(originalLine, returned, line.Quantity);
            (line.Net, line.Tax, line.Gross) = (lineAmounts.Net, lineAmounts.Tax, lineAmounts.Gross);
            amounts.Add(lineAmounts);
        }

        if (errors.Count == 0)
        {
            LineAmounts total = LineTotals.Sum(amounts);
            (entity.NetTotal, entity.TaxTotal, entity.GrossTotal) = (total.Net, total.Tax, total.Gross);
        }

        return errors;
    }
}

/// <summary>
/// İade kesimi ve iptalinin asıl faturaya etkisi (kesim/iptal adımlarında, kayıtla aynı işlemde çalışır). Asıl fatura izlenen (tracked) kayıttır:
/// sürümü artar, eşzamanlı iade ya da tahsilat kaydetmede 409 olur.
/// </summary>
internal static class ReturnWorkflow
{
    /// <summary>Kesim: bağlayıcı denetimler, asıl faturadan kopyalanan kur ve cari bilgisi, toplamlar; asıl faturanın iade edilen tutarını artırır.</summary>
    public static async Task IssueAsync(AccountingStoreContext store, Invoice invoice, CancellationToken cancellationToken)
    {
        string originalKind = InvoiceRules.OriginalKindOf(invoice.Kind);
        Invoice? original = invoice.OriginalInvoiceId is { } originalId
            ? await store.Data.Set<Invoice>().Include(i => i.Lines).SingleOrDefaultAsync(i => i.Id == originalId && i.Kind == originalKind, cancellationToken)
            : null;
        List<RecordFieldError> errors = [];
        if (original is null)
        {
            throw new RecordValidationException([new RecordFieldError("originalInvoiceId", AccountingMessages.Invoice.OriginalNotFound)]);
        }

        if (original.Status != Invoice.Statuses.Issued)
        {
            errors.Add(new RecordFieldError("originalInvoiceId", AccountingMessages.Invoice.OriginalNotIssued));
        }

        if (original.CompanyId != invoice.CompanyId)
        {
            errors.Add(new RecordFieldError("originalInvoiceId", AccountingMessages.Invoice.ReturnOtherCompany));
        }

        if (invoice.InvoiceDate < original.InvoiceDate)
        {
            errors.Add(new RecordFieldError("invoiceDate", AccountingMessages.Invoice.ReturnDateBeforeOriginal));
        }

        if (invoice.Kind == Invoice.Kinds.SalesReturn && string.IsNullOrWhiteSpace(invoice.SupplierDocumentNo))
        {
            errors.Add(new RecordFieldError("supplierDocumentNo", AccountingMessages.Invoice.CustomerDocumentRequired));
        }

        Dictionary<Guid, ReturnedSoFar> previous = await ReturnCalculation.PreviousAsync(store.Data, original.Id, invoice.Id, cancellationToken);
        errors.AddRange(ReturnCalculation.FillLines(invoice, original, previous));
        if (errors.Count == 0 && ReturnRules.ExceedsOriginalTotal(original.GrossTotal, original.ReturnedAmount, invoice.GrossTotal))
        {
            errors.Add(new RecordFieldError("lines", AccountingMessages.Invoice.ReturnExceedsOriginal));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // Cari, para birimi ve kur asıl faturadan kopyalanır (yeni kur aranmaz); belge kesimde donar.
        invoice.AccountId = original.AccountId;
        invoice.Currency = original.Currency;
        invoice.ExchangeRate = original.ExchangeRate;
        invoice.ExchangeRateDate = original.ExchangeRateDate;
        invoice.GrossTotalLocal = original.ExchangeRate is { } rate ? InvoiceCalculator.ToLocal(invoice.GrossTotal, rate) : invoice.GrossTotal;
        invoice.AccountName = original.AccountName;
        invoice.TaxNumber = original.TaxNumber;
        invoice.TaxOffice = original.TaxOffice;
        invoice.Address = original.Address;

        invoice.Status = Invoice.Statuses.Issued;
        invoice.IssuedAt = DateTimeOffset.UtcNow;
        invoice.IssuedBy = store.CurrentUserId;

        original.ReturnedAmount += invoice.GrossTotal;
        original.UpdatedBy = store.CurrentUserId;
        original.Touch();

        // En son adım: numara kayıtla aynı işlemde alınır; yalnızca alıştan iade bizim belgemizdir (satıştan iadede müşterinin belge numarası var).
        if (invoice.Kind == Invoice.Kinds.PurchaseReturn)
        {
            invoice.Number = await store.Numbers.NextAsync(AccountingModule.PurchaseReturnNumberSeries, cancellationToken: cancellationToken, companyId: invoice.CompanyId);
        }

        await SyncOrderLedgerAsync(store, invoice, issuing: true, cancellationToken);
    }

    /// <summary>İptal: iade edilen tutarı asıl faturadan ve iade edilen miktarı sipariş faturalama defterinden geri alır.</summary>
    public static async Task ReleaseAsync(AccountingStoreContext store, Invoice invoice, CancellationToken cancellationToken)
    {
        Invoice? original = invoice.OriginalInvoiceId is { } originalId
            ? await store.Data.Set<Invoice>().SingleOrDefaultAsync(i => i.Id == originalId, cancellationToken)
            : null;
        if (original is null)
        {
            return;
        }

        // İade edilen tutar eksiye düşemez; düşecekse veri tutarsızdır, sessizce kırpılmaz (işlem geri alınır).
        if (original.ReturnedAmount < invoice.GrossTotal)
        {
            throw new RecordValidationException([new RecordFieldError("lines", AccountingMessages.Invoice.ReturnAmountMismatch)]);
        }

        original.ReturnedAmount -= invoice.GrossTotal;

        // Kardeş iadelerden geri ödenen tutar, bu iade olmadan kalan fazla ödemeyi aşamaz (asıl faturanın sürümü artar: eşzamanlı para iadesi 409).
        Dictionary<Guid, decimal> refunded = await ReturnCalculation.RefundedPerOriginalAsync(store.Data, [original.Id], invoice.Id, cancellationToken);
        if (refunded.GetValueOrDefault(original.Id) > RefundRules.Surplus(original.GrossTotal, original.PaidAmount, original.ReturnedAmount))
        {
            throw new RecordConflictException(AccountingMessages.Invoice.ReturnSiblingRefunded);
        }

        original.UpdatedBy = store.CurrentUserId;
        original.Touch();

        await SyncOrderLedgerAsync(store, invoice, issuing: false, cancellationToken);
    }

    /// <summary>
    /// Siparişten oluşan faturanın satıştan iadesinde sipariş faturalama defterini günceller: kesimde iade miktarı düşer, iptalde geri eklenir.
    /// Kaynak sipariş kalemi olmayan kalem atlanır; alıştan iade defter tutmaz. Çağıran sipariş faturalama kilidini almış olmalıdır.
    /// </summary>
    private static async Task SyncOrderLedgerAsync(AccountingStoreContext store, Invoice invoice, bool issuing, CancellationToken cancellationToken)
    {
        if (invoice.Kind != Invoice.Kinds.SalesReturn || invoice.OriginalInvoiceId is not { } originalId
            || await store.Data.Set<Invoice>().AsNoTracking().Where(i => i.Id == originalId).Select(i => i.SourceOrderId)
                .SingleOrDefaultAsync(cancellationToken) is not { } orderId)
        {
            return;
        }

        Guid companyId = invoice.CompanyId;
        IQueryable<Guid> sales = store.Data.Set<Invoice>().AsNoTracking()
            .Where(i => i.SourceOrderId == orderId && i.Kind == Invoice.Kinds.Sales && i.CompanyId == companyId && i.Status != Invoice.Statuses.Cancelled)
            .Select(i => i.Id);
        var salesLines = await store.Data.Set<InvoiceLine>().AsNoTracking()
            .Where(l => l.SourceOrderLineId != null && sales.Contains(l.InvoiceId))
            .Select(l => new { l.Id, OrderLineId = l.SourceOrderLineId!.Value, l.Quantity })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, Guid> orderLines = salesLines.ToDictionary(l => l.Id, l => l.OrderLineId);

        Dictionary<Guid, decimal> own = invoice.Lines
            .Where(l => l.OriginalLineId is { } lineId && orderLines.ContainsKey(lineId))
            .GroupBy(l => orderLines[l.OriginalLineId!.Value])
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        if (own.Count == 0)
        {
            return;
        }

        // İade iptalinde: sipariş bu arada başka şirkette faturalanmışsa miktar geri alınamaz (defter satırı tek şirketlidir).
        if (!issuing && await store.Billing.BilledInOtherCompanyAsync(orderId, companyId, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("lines", AccountingMessages.OrderBilling.ReturnCancelExceeds)]);
        }

        // Defter satırları hedeften önce ve izlenerek okunur: eşzamanlı değişiklik sürüm belirtecine takılır.
        List<Guid> ids = [.. own.Keys];
        Dictionary<Guid, decimal> billed = await store.Data.Set<OrderLineBilling>().Where(b => ids.Contains(b.OrderLineId))
            .ToDictionaryAsync(b => b.OrderLineId, b => b.BilledQuantity, cancellationToken);

        var returnLines = await store.Data.Set<Invoice>().AsNoTracking()
            .Where(i => i.Kind == Invoice.Kinds.SalesReturn && i.Status == Invoice.Statuses.Issued && i.Id != invoice.Id
                && i.OriginalInvoiceId != null && sales.Contains(i.OriginalInvoiceId.Value))
            .SelectMany(i => i.Lines)
            .Where(l => l.OriginalLineId != null)
            .Select(l => new { LineId = l.OriginalLineId!.Value, l.Quantity })
            .ToListAsync(cancellationToken);

        Dictionary<Guid, decimal> changes = [];
        foreach ((Guid orderLineId, decimal quantity) in own)
        {
            // İşlem sonrası hedef: kesimde bu iade de sayılır, iptalde sayılmaz.
            decimal target = salesLines.Where(l => l.OrderLineId == orderLineId).Sum(l => l.Quantity)
                - returnLines.Where(r => orderLines.GetValueOrDefault(r.LineId) == orderLineId).Sum(r => r.Quantity)
                - (issuing ? quantity : 0m);
            decimal current = billed.GetValueOrDefault(orderLineId);
            decimal change = issuing ? BillingMath.ReturnDeduction(current, target) : BillingMath.ReturnRestore(current, target, quantity);
            if (change < 0m)
            {
                throw new RecordValidationException([new RecordFieldError("lines", AccountingMessages.OrderBilling.LedgerMismatch)]);
            }

            if (change > 0m)
            {
                changes[orderLineId] = change;
            }
        }

        if (issuing)
        {
            await store.Billing.ReleaseAsync(changes, cancellationToken);
        }
        else if (changes.Count > 0)
        {
            await store.ReserveReturnedQuantityAsync(companyId, orderId, changes, cancellationToken);
        }
    }

    /// <summary>Asıl faturaya karşı kesilmiş (iptal edilmemiş) iade var mı? Varsa asıl fatura iptal edilemez.</summary>
    public static Task<bool> HasIssuedReturnsAsync(AccountingStoreContext store, Guid originalInvoiceId, CancellationToken cancellationToken) =>
        store.Data.Set<Invoice>().AsNoTracking()
            .AnyAsync(i => i.OriginalInvoiceId == originalInvoiceId && i.Status == Invoice.Statuses.Issued, cancellationToken);
}

/// <summary>
/// "İade edilebilir kalemler" (yazmaz): asıl faturanın kalemleri, kesilmiş iadelerin kalem bazında toplamı ve kalan miktar. Asıl fatura kayıt
/// boru hattıyla okunur (okuma izni, şirket, veri kapsamı, bölüm); çağıran ayrıca iade yazma iznine sahip olmalı ve iade bölümü açık olmalıdır.
/// </summary>
public interface IReturnableLines
{
    Task<RecordResult<ReturnableLinesDto>> GetAsync(string originalEntityKey, Guid invoiceId, CancellationToken cancellationToken);
}

internal sealed class ReturnableLines(IRecordPipeline pipeline, ICurrentAccess access, IFeatureAccess features, AccountingStoreContext context) : IReturnableLines
{
    public async Task<RecordResult<ReturnableLinesDto>> GetAsync(string originalEntityKey, Guid invoiceId, CancellationToken cancellationToken)
    {
        (string ReturnEntity, string WritePermission)? target = originalEntityKey switch
        {
            AccountingModule.Entities.SalesInvoice => (AccountingModule.Entities.SalesReturn, AccountingModule.Permissions.SalesReturnsWrite),
            AccountingModule.Entities.PurchaseInvoice => (AccountingModule.Entities.PurchaseReturn, AccountingModule.Permissions.PurchaseReturnsWrite),
            _ => null,
        };
        if (target is not { } returns)
        {
            return RecordResult<ReturnableLinesDto>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(originalEntityKey, invoiceId), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return RecordResult<ReturnableLinesDto>.Fail(loaded.Error!.Code, loaded.Error.Message, loaded.Error.FieldErrors);
        }

        if (!await access.HasPermissionAsync(returns.WritePermission, cancellationToken))
        {
            return RecordResult<ReturnableLinesDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(returns.WritePermission));
        }

        if (!await features.IsEntityOpenAsync(returns.ReturnEntity, cancellationToken))
        {
            return RecordResult<ReturnableLinesDto>.Fail(RecordErrorCode.FeatureNotLicensed, ServerMessages.Record.FeatureNotLicensed);
        }

        Invoice original = await context.Data.Set<Invoice>().AsNoTracking().Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId, cancellationToken);
        Dictionary<Guid, ReturnedSoFar> previous = await ReturnCalculation.PreviousAsync(context.Data, original.Id, Guid.Empty, cancellationToken);
        List<ReturnableLineDto> lines = [];
        foreach (InvoiceLine line in original.Lines.OrderBy(l => l.Position))
        {
            ReturnedSoFar returned = previous.GetValueOrDefault(line.Id, ReturnedSoFar.None);
            lines.Add(new ReturnableLineDto(
                line.Id, line.Position, line.Name, line.UnitName, line.Quantity, returned.Quantity,
                ReturnRules.Remaining(ReturnCalculation.ToOriginal(line), returned), line.UnitPrice, line.DiscountPercent, line.TaxRatePercent));
        }

        bool canReturn = original.Status == Invoice.Statuses.Issued && lines.Any(l => l.RemainingQuantity > 0m);
        return RecordResult<ReturnableLinesDto>.Ok(new ReturnableLinesDto(original.Id, original.Currency, canReturn, lines));
    }
}

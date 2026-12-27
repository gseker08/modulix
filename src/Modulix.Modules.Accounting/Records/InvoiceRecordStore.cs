using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Faturaların ortak deposu (satış ve alış aynı tablodadır, türle ayrılır). Taslak serbestçe düzenlenir: kalemler <c>lines</c> dizisiyle bir
/// bütün olarak yazılır, toplamlar her yazmada sunucuda yeniden hesaplanır, para birimi cariden gelir. Durum, numara, kur ve kesim bilgileri
/// yalnızca iş akışı kapısı açıkken yazılır (<see cref="InvoiceWorkflow"/>). Taslak dışındaki fatura değiştirilemez ve silinemez.
/// </summary>
internal abstract class InvoiceRecordStore(AccountingStoreContext context) : AccountingRecordStore<Invoice>(context)
{
    protected abstract string Kind { get; }

    protected override bool HasOwner => true;

    protected virtual bool IsPurchase => false;

    protected override IReadOnlyList<RecordField<Invoice>> Fields => fields ??= BuildFields();

    private IReadOnlyList<RecordField<Invoice>>? fields;

    /// <summary>Cari alanı: faturada seçilir; iadede asıl faturadan gelir (yalnızca okunur).</summary>
    protected virtual RecordField<Invoice> AccountField() =>
        Field.Reference<Invoice, Account>("accountId", AccountingMessages.Account.NotFound, i => i.AccountId == Guid.Empty ? null : i.AccountId, (i, v) => i.AccountId = v ?? Guid.Empty, required: true);

    /// <summary>Kalem alanı: faturada kalemin tamamı yazılır; iadede asıl kalem kimliği ve miktar.</summary>
    protected virtual RecordField<Invoice> LinesField() => InvoiceLines.Field();

    /// <summary>Türe özgü alanlar (belge numarası, asıl fatura); durum alanından sonra eklenir.</summary>
    protected virtual IEnumerable<RecordField<Invoice>> ExtraFields() => IsPurchase
        ? [Field.Text<Invoice>("supplierDocumentNo", Invoice.SupplierDocumentNoMaxLength, i => i.SupplierDocumentNo,
            (i, v) => i.SupplierDocumentNo = string.IsNullOrEmpty(v) ? null : v)]
        : [];

    private IReadOnlyList<RecordField<Invoice>> BuildFields()
    {
        List<RecordField<Invoice>> list =
        [
            Field.Company<Invoice>(CompanyField, i => i.CompanyId, (i, v) => i.CompanyId = v),
            AccountField(),
            Field.Computed<Invoice>("kind", i => i.Kind),
            Field.Computed<Invoice>("number", i => i.Number),
            Field.Computed<Invoice>("status", i => i.Status),
            Field.Date<Invoice>("invoiceDate", i => i.InvoiceDate == default ? null : i.InvoiceDate, (i, v) => i.InvoiceDate = v ?? default, required: true),
            Field.Date<Invoice>("dueDate", i => i.DueDate, (i, v) => i.DueDate = v),
            Field.Computed<Invoice>("currency", i => i.Currency),
            Field.Computed<Invoice>("exchangeRate", i => i.ExchangeRate is { } rate ? JsonValue.Create(rate) : null),
            Field.Computed<Invoice>("exchangeRateDate", i => i.ExchangeRateDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            Field.Computed<Invoice>("netTotal", i => JsonValue.Create(i.NetTotal)),
            Field.Computed<Invoice>("taxTotal", i => JsonValue.Create(i.TaxTotal)),
            Field.Computed<Invoice>("grossTotal", i => JsonValue.Create(i.GrossTotal)),
            Field.Computed<Invoice>("grossTotalLocal", i => i.GrossTotalLocal is { } local ? JsonValue.Create(local) : null),
            Field.Computed<Invoice>("paidAmount", i => JsonValue.Create(i.PaidAmount)),
            Field.Computed<Invoice>("openAmount", i => JsonValue.Create(i.OpenAmount)),
            Field.Computed<Invoice>("returnedAmount", i => JsonValue.Create(i.ReturnedAmount)),
            Field.Computed<Invoice>("paymentStatus", i => InvoiceRules.IsReturnKind(i.Kind) ? null : InvoiceRules.PaymentStatus(i.Status, i.GrossTotal, i.PaidAmount, i.ReturnedAmount)),
            Field.Computed<Invoice>("accountName", i => i.AccountName),
            Field.Computed<Invoice>("taxNumber", i => i.TaxNumber),
            Field.Computed<Invoice>("taxOffice", i => i.TaxOffice),
            Field.Computed<Invoice>("address", i => i.Address),
            Field.Owner<Invoice>(OwnerField, i => i.OwnerId, (i, v) => i.OwnerId = v),
            Field.Text<Invoice>("notes", Invoice.NotesMaxLength, i => i.Notes, (i, v) => i.Notes = string.IsNullOrEmpty(v) ? null : v),
            Field.Computed<Invoice>("issuedAt", i => i.IssuedAt is { } at ? JsonValue.Create(at) : null),
            Field.Computed<Invoice>("issuedBy", i => i.IssuedBy?.ToString()),
            Field.Computed<Invoice>("cancelledAt", i => i.CancelledAt is { } at ? JsonValue.Create(at) : null),
            Field.Computed<Invoice>("cancelledBy", i => i.CancelledBy?.ToString()),
            Field.Computed<Invoice>("cancelReason", i => i.CancelReason),
            Field.Computed<Invoice>("createdBy", i => i.CreatedBy?.ToString()),
            LinesField(),
        ];

        list.InsertRange(4, ExtraFields());
        return list;
    }

    // İade türleri ödeme durumu taşımaz; ödeme durumu süzgeçleri yalnızca satış ve alış faturalarına uygulanır.
    private static readonly string[] ReturnKinds = [Invoice.Kinds.SalesReturn, Invoice.Kinds.PurchaseReturn];

    protected override IReadOnlyDictionary<string, RecordFilter<Invoice>> Filters => filters ??= BuildFilters();

    private IReadOnlyDictionary<string, RecordFilter<Invoice>>? filters;

    private IReadOnlyDictionary<string, RecordFilter<Invoice>> BuildFilters() => new Dictionary<string, RecordFilter<Invoice>>
    {
        // Müşteri zaman çizelgesi (ADR-0053): carisi bu ortak taraf kaydına bağlı olanlar ve sayfalama imleci (sınır hariç).
        ["partyId"] = (q, v) =>
        {
            if (FilterValue.Id(v) is not { } id)
            {
                return null;
            }

            IQueryable<Guid> accounts = Context.Data.Set<Account>().AsNoTracking().Where(a => a.PartyId == id).Select(a => a.Id);
            return q.Where(i => accounts.Contains(i.AccountId));
        },
        ["createdBefore"] = (q, v) => FilterValue.Time(v) is { } time ? q.Where(i => i.CreatedAt < time) : null,
        ["originalInvoiceId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(i => i.OriginalInvoiceId == id) : null,
        ["status"] = (q, v) => Invoice.Statuses.All.Contains(v) ? q.Where(i => i.Status == v) : null,
        ["accountId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(i => i.AccountId == id) : null,
        ["ownerId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(i => i.OwnerId == id) : null,
        ["currency"] = (q, v) => v.Length == 3 ? q.Where(i => i.Currency == v.ToUpperInvariant()) : null,
        ["dateFrom"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(i => i.InvoiceDate >= day) : null,
        ["dateTo"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(i => i.InvoiceDate <= day) : null,

        // Ödeme durumu (dilim 2): yalnızca kesilmiş faturalar; "open" ödenmemiş ya da kısmi ödenmiş (açık tutarı olan) faturalardır.
        ["paymentStatus"] = (q, v) => v switch
        {
            InvoiceRules.PaymentStatuses.Unpaid => q.Where(i => i.Status == Invoice.Statuses.Issued && !ReturnKinds.Contains(i.Kind)
                && i.PaidAmount == 0m && i.ReturnedAmount == 0m && i.GrossTotal > 0m),
            InvoiceRules.PaymentStatuses.Partial => q.Where(i => i.Status == Invoice.Statuses.Issued && !ReturnKinds.Contains(i.Kind)
                && i.PaidAmount + i.ReturnedAmount > 0m && i.PaidAmount + i.ReturnedAmount < i.GrossTotal),
            InvoiceRules.PaymentStatuses.Paid => q.Where(i => i.Status == Invoice.Statuses.Issued && !ReturnKinds.Contains(i.Kind)
                && i.PaidAmount + i.ReturnedAmount >= i.GrossTotal),
            "open" => q.Where(i => i.Status == Invoice.Statuses.Issued && !ReturnKinds.Contains(i.Kind) && i.PaidAmount + i.ReturnedAmount < i.GrossTotal),
            _ => null,
        },
        ["dueTo"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(i => i.DueDate != null && i.DueDate <= day) : null,
    };

    protected override IQueryable<Invoice> Restrict(IQueryable<Invoice> source)
    {
        string kind = Kind;
        return source.Where(i => i.Kind == kind);
    }

    protected override IQueryable<Invoice> Load(IQueryable<Invoice> source) => source.Include(i => i.Lines);

    protected override IQueryable<Invoice> ScopeToOwners(IQueryable<Invoice> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = [.. owners.Select(id => (Guid?)id)];
        return source.Where(i => ids.Contains(i.OwnerId));
    }

    // Varsayılan: en yeni fatura üstte.
    protected override IOrderedQueryable<Invoice> Order(IQueryable<Invoice> source) =>
        source.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("invoiceDate", "number", "dueDate", "grossTotal", "status", "createdAt", "openAmount");

    protected override IOrderedQueryable<Invoice> Order(IQueryable<Invoice> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "invoiceDate" => By(source, i => i.InvoiceDate, desc).ThenByDescending(i => i.CreatedAt),
            "number" => By(source, i => i.Number, desc),
            "dueDate" => By(source, i => i.DueDate, desc),
            "grossTotal" => By(source, i => i.GrossTotal, desc),
            "status" => By(source, i => i.Status, desc),
            "createdAt" => By(source, i => i.CreatedAt, desc),
            "openAmount" => By(source, i => i.GrossTotal - i.PaidAmount - i.ReturnedAmount, desc),
            _ => Order(source),
        };
    }

    // Numara, tedarikçi belge numarası, kesimdeki ünvan ve carinin firma ünvanıyla aranır.
    protected override IQueryable<Invoice> Search(IQueryable<Invoice> source, string term)
    {
        IQueryable<Guid> parties = Context.Data.Set<Core.Contracts.SharedRecords.Party>().AsNoTracking().Where(p => p.Name.Contains(term)).Select(p => p.Id);
        IQueryable<Guid> accounts = Context.Data.Set<Account>().AsNoTracking().Where(a => parties.Contains(a.PartyId)).Select(a => a.Id);
        return source.Where(i => (i.Number != null && i.Number.Contains(term))
            || (i.SupplierDocumentNo != null && i.SupplierDocumentNo.Contains(term))
            || (i.AccountName != null && i.AccountName.Contains(term))
            || accounts.Contains(i.AccountId));
    }

    // Siparişten oluşan satış taslağının kalemleri değişirken sipariş kilidi alınır (sipariş iptali ve miktar azaltmayla yarışmasın).
    protected override async Task BeforeLoadForUpdateAsync(Guid id, JsonObject values, CancellationToken cancellationToken)
    {
        if (Kind != Invoice.Kinds.Sales || !values.ContainsKey("lines"))
        {
            return;
        }

        Guid? orderId = await Restrict(Context.Data.Set<Invoice>().AsNoTracking()).Where(i => i.Id == id)
            .Select(i => i.SourceOrderId).SingleOrDefaultAsync(cancellationToken);
        if (orderId is { } source)
        {
            await Context.LockOrderBillingAsync(source, cancellationToken);
        }
    }

    protected override void BeforeUpdate(Invoice entity, JsonObject values)
    {
        if (!Context.Gate.IsOpen && !InvoiceRules.IsEditable(entity.Status))
        {
            throw new RecordConflictException(AccountingMessages.Invoice.Locked);
        }
    }

    protected override async Task BeforeDeleteAsync(Invoice entity, CancellationToken cancellationToken)
    {
        if (!InvoiceRules.IsEditable(entity.Status))
        {
            throw new RecordConflictException(AccountingMessages.Invoice.Locked);
        }

        // Siparişten oluşan taslak silinince rezerve edilen miktar serbest kalır (dilim 5; yalnız satış faturası defter tutar).
        if (entity.Kind == Invoice.Kinds.Sales)
        {
            await Context.Billing.ReleaseAsync(BillingMath.SumBySource(entity.Lines), cancellationToken);
        }
    }

    protected override async Task AppliedAsync(Invoice entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (Context.Gate.IsOpen && !isNew)
        {
            // İş akışı adımı (kesim/iptal) kendi kurallarını uygular; genel alan kuralları taslak içindir.
            if (Context.Gate.Effect is { } effect)
            {
                await effect(Context, entity, cancellationToken);
            }

            return;
        }

        if (isNew)
        {
            entity.Kind = Kind;
            entity.OwnerId ??= Context.CurrentUserId;
        }

        List<RecordFieldError> errors = [];
        Account? account = await Context.Data.Set<Account>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == entity.AccountId, cancellationToken);
        if (account is null || account.CompanyId != entity.CompanyId)
        {
            errors.Add(new RecordFieldError("accountId", account is null ? AccountingMessages.Account.NotFound : AccountingMessages.Invoice.AccountOtherCompany));
        }
        else
        {
            if (isNew || values.ContainsKey("accountId"))
            {
                if (account.Status != Account.Statuses.Active)
                {
                    errors.Add(new RecordFieldError("accountId", AccountingMessages.Invoice.AccountPassive));
                }
                else if (IsPurchase ? !account.IsSupplier : !account.IsCustomer)
                {
                    errors.Add(new RecordFieldError("accountId", IsPurchase ? AccountingMessages.Invoice.AccountNotSupplier : AccountingMessages.Invoice.AccountNotCustomer));
                }
            }

            entity.Currency = account.Currency;

            // Taslakta listede görünsün diye carinin güncel adı yazılır; kesimde tam snapshot (ad, vergi, adres) yeniden alınır.
            if (isNew || values.ContainsKey("accountId"))
            {
                entity.AccountName = await Context.Data.Set<Party>().AsNoTracking()
                    .Where(p => p.Id == account.PartyId).Select(p => p.Name).SingleOrDefaultAsync(cancellationToken);
            }

            if (isNew && entity.DueDate is null && !values.ContainsKey("dueDate") && account.PaymentTermDays > 0)
            {
                entity.DueDate = entity.InvoiceDate.AddDays(account.PaymentTermDays);
            }
        }

        if (entity.DueDate is { } due && due < entity.InvoiceDate)
        {
            errors.Add(new RecordFieldError("dueDate", AccountingMessages.Invoice.DueBeforeInvoice));
        }

        string kind = entity.Kind;
        if (IsPurchase && entity.SupplierDocumentNo is { } documentNo && await DocumentNumberTakenAsync(entity, kind, documentNo, cancellationToken))
        {
            errors.Add(new RecordFieldError("supplierDocumentNo", AccountingMessages.Invoice.SupplierDocumentTaken));
        }

        if (entity.Kind == Invoice.Kinds.Sales || values.ContainsKey("lines"))
        {
            errors.AddRange(await BindSourceOrderAsync(entity, values, isNew, cancellationToken));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        Recalculate(entity);
    }

    /// <summary>
    /// Karşı tarafın belge numarası cariye değil firmaya göre tektir: aynı şirkette firmanın bütün carilerine (para birimi başına bir cari)
    /// bakılır. Veritabanı dizini yalnız cari bazındadır.
    /// </summary>
    protected Task<bool> DocumentNumberTakenAsync(Invoice entity, string kind, string documentNo, CancellationToken cancellationToken)
    {
        IQueryable<Account> accounts = Context.Data.Set<Account>().AsNoTracking();
        IQueryable<Guid> siblings = accounts
            .Where(a => a.CompanyId == entity.CompanyId && accounts.Any(own => own.Id == entity.AccountId && own.PartyId == a.PartyId))
            .Select(a => a.Id);
        return Context.Data.Set<Invoice>().AsNoTracking()
            .AnyAsync(i => i.Id != entity.Id && siblings.Contains(i.AccountId) && i.Kind == kind && i.SupplierDocumentNo == documentNo, cancellationToken);
    }

    /// <summary>
    /// Kaynak sipariş bağı (dilim 5, yalnız satış faturası): yeni faturada bağ yalnız siparişten oluşturma kapsamında yazılır (defteri çağıran rezerve
    /// etmiştir). Taslak kalem değişiminde istemci yeni <c>sourceOrderLineId</c> uyduramaz: yalnız faturanın mevcut kaynak kalemleri korunur; miktar
    /// farkı deftere yansır (artış kalanı aşamaz).
    /// </summary>
    private async Task<List<RecordFieldError>> BindSourceOrderAsync(Invoice entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        bool hasSource = entity.Lines.Any(l => l.SourceOrderLineId is not null);
        if (entity.Kind != Invoice.Kinds.Sales)
        {
            if (hasSource)
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.SourceLineForged));
            }

            return errors;
        }

        if (isNew)
        {
            if (Context.Gate.CreationSource is { } source)
            {
                entity.SourceOrderId = source.OrderId;
                entity.SourceOrderNumber = source.Number;
            }
            else if (hasSource)
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.SourceLineForged));
            }

            return errors;
        }

        // Siparişten oluşan taslakta cari ve şirket değişmez: sipariş bağı ve defter kaydı ilk cari/şirkete göre tutulur.
        if (entity.SourceOrderId is not null && (values.ContainsKey("accountId") || values.ContainsKey("companyId")))
        {
            Guid invoiceId = entity.Id;
            var stored = await Context.Data.Set<Invoice>().AsNoTracking().Where(i => i.Id == invoiceId)
                .Select(i => new { i.AccountId, i.CompanyId }).SingleOrDefaultAsync(cancellationToken);
            if (stored is not null)
            {
                if (stored.AccountId != entity.AccountId)
                {
                    errors.Add(new RecordFieldError("accountId", AccountingMessages.OrderBilling.AccountLocked));
                }

                if (stored.CompanyId != entity.CompanyId)
                {
                    errors.Add(new RecordFieldError("companyId", AccountingMessages.OrderBilling.CompanyLocked));
                }

                if (errors.Count > 0)
                {
                    return errors;
                }
            }
        }

        if (!values.ContainsKey("lines"))
        {
            return errors;
        }

        Guid entityId = entity.Id;
        Dictionary<Guid, decimal> before = (await Context.Data.Set<InvoiceLine>().AsNoTracking()
                .Where(l => l.InvoiceId == entityId && l.SourceOrderLineId != null).ToListAsync(cancellationToken))
            .GroupBy(l => l.SourceOrderLineId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        Dictionary<Guid, decimal> after = BillingMath.SumBySource(entity.Lines);
        if (entity.SourceOrderId is not { } orderId)
        {
            if (after.Count > 0)
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.SourceLineForged));
            }

            return errors;
        }

        if (after.Keys.Any(k => !before.ContainsKey(k)))
        {
            errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.SourceLineForged));
            return errors;
        }

        // Artış teslim sınırına takılıyorsa deftere dokunmadan teslimat nedeni söylenir. Sipariş yalnız artış varsa okunur.
        RecordResult<Modulix.Modules.Orders.Contracts.Billing.BillableOrder>? order = null;
        Dictionary<Guid, decimal> increases = BillingMath.Deltas(before, after).Where(d => d.Value > 0m).ToDictionary(d => d.Key, d => d.Value);
        if (increases.Count > 0 && await Context.DeliveredOnlyAsync(cancellationToken))
        {
            order = await Context.LoadBillableOrderAsync(orderId, cancellationToken);
            if (order.IsSuccess)
            {
                Dictionary<Guid, decimal> limits = DeliveredOnlyBilling.Limits(order.Value!.Lines, deliveredOnly: true);
                Dictionary<Guid, decimal> billed = await Context.Billing.BilledAsync(orderId, cancellationToken);
                foreach (var line in order.Value.Lines.Where(l => l.DeliveredLimit is not null && increases.ContainsKey(l.Id)))
                {
                    if (!BillingMath.Fits(limits[line.Id], billed.GetValueOrDefault(line.Id), increases[line.Id]))
                    {
                        decimal remaining = BillingMath.Remaining(limits[line.Id], billed.GetValueOrDefault(line.Id));
                        errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.DeliveredExceeds(remaining)));
                    }
                }

                if (errors.Count > 0)
                {
                    return errors;
                }
            }
        }

        return await Context.Billing.AdjustAsync(entity.CompanyId, orderId, before, after, async ct =>
        {
            order ??= await Context.LoadBillableOrderAsync(orderId, ct);
            return order.IsSuccess
                ? (DeliveredOnlyBilling.Limits(order.Value!.Lines, await Context.DeliveredOnlyAsync(ct)), null)
                : (null, order.Error);
        }, cancellationToken);
    }

    /// <summary>Kalem tutarlarını ve belge toplamını yeniden hesaplar; kalemlerin şirketini faturanınkiyle eşler.</summary>
    internal static void Recalculate(Invoice entity)
    {
        List<InvoiceLine> lines = [.. entity.Lines.OrderBy(l => l.Position)];
        InvoiceTotals totals = InvoiceCalculator.Calculate(lines.Select(l => new InvoiceLineInput(l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRatePercent)));
        for (int index = 0; index < lines.Count; index++)
        {
            InvoiceLine line = lines[index];
            line.CompanyId = entity.CompanyId;
            (line.Net, line.Tax, line.Gross) = (totals.Lines[index].Net, totals.Lines[index].Tax, totals.Lines[index].Gross);
        }

        (entity.NetTotal, entity.TaxTotal, entity.GrossTotal) = (totals.Net, totals.Tax, totals.Gross);
    }
}

/// <summary>Satış faturaları (<c>accounting.sales-invoice</c>): kesimde boşluksuz seriden numara alır.</summary>
internal sealed class SalesInvoiceRecordStore(AccountingStoreContext context) : InvoiceRecordStore(context)
{
    public override string EntityKey => AccountingModule.Entities.SalesInvoice;

    protected override string Kind => Invoice.Kinds.Sales;

    protected override IEnumerable<RecordField<Invoice>> ExtraFields() =>
    [
        Field.Computed<Invoice>("sourceOrderId", i => i.SourceOrderId?.ToString()),
        Field.Computed<Invoice>("sourceOrderNumber", i => i.SourceOrderNumber),
    ];

    /// <summary>
    /// Listede e-belge durumu (<c>eDocumentStatus</c>): faturanın etkin e-belgesinin, yoksa en son e-belgesinin durumu; hiç yoksa null.
    /// e-belge bölümü kapalıysa ya da kullanıcı e-belgeyi göremiyorsa alan hiç eklenmez. Sayfa başına tek sorgu.
    /// </summary>
    protected override async Task ExtendPageAsync(IReadOnlyList<RecordData> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0 || !await Context.CanSeeEDocumentsAsync(cancellationToken))
        {
            return;
        }

        List<Guid> ids = [.. records.Select(r => r.Id)];
        var documents = await Context.Data.Set<EDocument>().AsNoTracking()
            .Where(d => ids.Contains(d.InvoiceId))
            .Select(d => new { d.InvoiceId, d.Status, d.CreatedAt })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, string> statuses = documents.GroupBy(d => d.InvoiceId).ToDictionary(
            g => g.Key,
            g => g.OrderByDescending(d => EDocumentRules.IsActive(d.Status)).ThenByDescending(d => d.CreatedAt).First().Status);
        foreach (RecordData record in records)
        {
            record.Values["eDocumentStatus"] = statuses.GetValueOrDefault(record.Id);
        }
    }

    protected override string ReadPermission => AccountingModule.Permissions.SalesInvoicesRead;

    protected override string WritePermission => AccountingModule.Permissions.SalesInvoicesWrite;
}

/// <summary>Alış faturaları (<c>accounting.purchase-invoice</c>): tedarikçinin belge numarasını taşır, kendi seri numarası yoktur.</summary>
internal sealed class PurchaseInvoiceRecordStore(AccountingStoreContext context) : InvoiceRecordStore(context)
{
    public override string EntityKey => AccountingModule.Entities.PurchaseInvoice;

    protected override string Kind => Invoice.Kinds.Purchase;

    protected override bool IsPurchase => true;

    protected override string ReadPermission => AccountingModule.Permissions.PurchaseInvoicesRead;

    protected override string WritePermission => AccountingModule.Permissions.PurchaseInvoicesWrite;
}

/// <summary>
/// Faturanın <c>lines</c> alanı: kalemlerin tamamı tek dizi olarak okunur ve yazılır (taslakta dizi bütünüyle değişir). Her kalem
/// <c>name</c>, <c>description</c>, <c>quantity</c>, <c>unitName</c>, <c>unitPrice</c>, <c>discountPercent</c>, <c>taxRatePercent</c> taşır;
/// okumada <c>net</c>, <c>tax</c>, <c>gross</c> eklenir (istemcinin gönderdiği tutarlar yok sayılır).
/// </summary>
internal static class InvoiceLines
{
    internal sealed record Input(
        string Name, string? Description, decimal Quantity, string? UnitName, decimal UnitPrice, decimal DiscountPercent, decimal TaxRatePercent,
        Guid? SourceOrderLineId = null);

    public static RecordField<Invoice> Field() =>
        new("lines", required: false, nullable: true, Parse, Read, Write);

    private static JsonNode Read(Invoice invoice) =>
        new JsonArray([.. invoice.Lines.OrderBy(l => l.Position).Select(l => (JsonNode)new JsonObject
        {
            ["position"] = l.Position,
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
            ["sourceOrderLineId"] = l.SourceOrderLineId?.ToString(),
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
                SourceOrderLineId = input.SourceOrderLineId,
                Name = input.Name,
                Description = input.Description,
                Quantity = input.Quantity,
                UnitName = input.UnitName,
                UnitPrice = input.UnitPrice,
                DiscountPercent = input.DiscountPercent,
                TaxRatePercent = input.TaxRatePercent,
            });
        }
    }

    /// <summary>Kalem dizisini doğrular; ilk hatada durur (kalem sırası iletide değil, alan adında: <c>lines</c>).</summary>
    internal static ParsedValue Parse(JsonNode node)
    {
        if (node is not JsonArray array)
        {
            return ParsedValue.Fail(AccountingMessages.Line.Format);
        }

        if (array.Count > Invoice.MaxLines)
        {
            return ParsedValue.Fail(AccountingMessages.Invoice.TooManyLines(Invoice.MaxLines));
        }

        List<Input> lines = [];
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject line)
            {
                return ParsedValue.Fail(AccountingMessages.Line.Format);
            }

            string? name = Text(line, "name");
            if (string.IsNullOrWhiteSpace(name) || name.Length > InvoiceLine.NameMaxLength)
            {
                return ParsedValue.Fail(AccountingMessages.Line.NameRequired);
            }

            string? description = Text(line, "description");
            string? unit = Text(line, "unitName");
            if (description is { Length: > InvoiceLine.DescriptionMaxLength } || unit is { Length: > InvoiceLine.UnitMaxLength })
            {
                return ParsedValue.Fail(AccountingMessages.Line.Format);
            }

            if (Number(line, "quantity") is not { } quantity || quantity <= 0 || quantity > InvoiceLine.MaxQuantity || decimal.Round(quantity, 4) != quantity)
            {
                return ParsedValue.Fail(AccountingMessages.Line.Quantity);
            }

            if (Number(line, "unitPrice") is not { } price || price < 0 || price > InvoiceLine.MaxUnitPrice || decimal.Round(price, 4) != price)
            {
                return ParsedValue.Fail(AccountingMessages.Line.UnitPrice);
            }

            decimal discount = Number(line, "discountPercent", 0m) ?? -1m;
            if (discount is < 0 or > 100 || decimal.Round(discount, 2) != discount)
            {
                return ParsedValue.Fail(AccountingMessages.Line.Discount);
            }

            if (Number(line, "taxRatePercent") is not { } rate || !InvoiceRules.IsValidTaxRate(rate))
            {
                return ParsedValue.Fail(AccountingMessages.Line.TaxRate);
            }

            Guid? sourceLine = null;
            if (line.TryGetPropertyValue("sourceOrderLineId", out JsonNode? sourceNode) && sourceNode is not null)
            {
                if (sourceNode.GetValueKind() != JsonValueKind.String || !Guid.TryParse(sourceNode.GetValue<string>(), out Guid parsed) || parsed == Guid.Empty)
                {
                    return ParsedValue.Fail(AccountingMessages.OrderBilling.SourceLineForged);
                }

                sourceLine = parsed;
            }

            lines.Add(new Input(name.Trim(), string.IsNullOrWhiteSpace(description) ? null : description.Trim(), quantity,
                string.IsNullOrWhiteSpace(unit) ? null : unit.Trim(), price, discount, rate, sourceLine));
        }

        return ParsedValue.Of(lines);
    }

    private static string? Text(JsonObject line, string name) =>
        line[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>Sayı alanı; verilmemişse <paramref name="missing"/>, sayı değilse null.</summary>
    private static decimal? Number(JsonObject line, string name, decimal? missing = null)
    {
        if (!line.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return missing;
        }

        return node.GetValueKind() == JsonValueKind.Number && node.AsValue().TryGetValue(out decimal value) ? value : null;
    }
}

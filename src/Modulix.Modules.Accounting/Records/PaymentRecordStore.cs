using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Tahsilat ve ödemelerin ortak deposu (aynı tablo, türle ayrılır; dilim 2). Kayıt oluşturulurken cari, tarih, tutar, yöntem ve eşlemeler
/// bir kez verilir: tutar açık faturalara eşlenir (<c>allocations</c> verilmezse vadesi en eski faturadan başlayarak otomatik; boş dizi
/// verilirse hiç eşlenmez), kalan avans olarak caride kalır; makbuz numarası şirket başına seriden aynı işlemde alınır. Eşlenen her faturanın
/// ödenen tutarı artar ve sürümü değişir; aynı faturaya eşzamanlı eşleme 409 ile durur. Sonra yalnızca referans, not ve sorumlu düzeltilir;
/// kayıt silinmez, gerekçeyle iptal edilir (<see cref="PaymentWorkflow"/>). Para iadeleri (<see cref="RefundRecordStore"/>) faturaya değil
/// kesilmiş iade faturalarına bağlanır.
/// </summary>
internal abstract class PaymentRecordStore(AccountingStoreContext context) : AccountingRecordStore<Payment>(context)
{
    /// <summary>Kayıttan sonra genel uçtan değişebilen alanlar.</summary>
    private static readonly HashSet<string> EditableFields = ["reference", "notes", OwnerField, RecordFields.Custom];

    protected abstract string Kind { get; }

    /// <summary>Eşlenebilen fatura türü: tahsilatta satış, ödemede alış faturası.</summary>
    protected abstract string InvoiceKind { get; }

    protected abstract string NumberSeries { get; }

    protected override bool HasOwner => true;

    protected override IReadOnlyList<RecordField<Payment>> Fields { get; } =
    [
        Field.Company<Payment>(CompanyField, p => p.CompanyId, (p, v) => p.CompanyId = v),
        Field.Reference<Payment, Account>("accountId", AccountingMessages.Account.NotFound, p => p.AccountId == Guid.Empty ? null : p.AccountId, (p, v) => p.AccountId = v ?? Guid.Empty, required: true),
        Field.Computed<Payment>("kind", p => p.Kind),
        Field.Computed<Payment>("number", p => p.Number),
        Field.Computed<Payment>("status", p => p.Status),
        Field.Date<Payment>("paymentDate", p => p.PaymentDate == default ? null : p.PaymentDate, (p, v) => p.PaymentDate = v ?? default, required: true),
        Field.Decimal<Payment>("amount", p => p.Amount == 0m ? null : p.Amount, (p, v) => p.Amount = v ?? 0m, 2, 0.01m, Payment.MaxAmount, required: true),
        Field.Computed<Payment>("currency", p => p.Currency),
        Field.Choice<Payment>("method", Payment.Methods.All, p => p.Method, (p, v) => p.Method = v),
        Field.Text<Payment>("reference", Payment.ReferenceMaxLength, p => p.Reference, (p, v) => p.Reference = string.IsNullOrEmpty(v) ? null : v),
        Field.Text<Payment>("notes", Payment.NotesMaxLength, p => p.Notes, (p, v) => p.Notes = string.IsNullOrEmpty(v) ? null : v),
        Field.Computed<Payment>("allocatedAmount", p => JsonValue.Create(p.AllocatedAmount)),
        Field.Computed<Payment>("unallocatedAmount", p => JsonValue.Create(p.Status == Payment.Statuses.Recorded ? p.Amount - p.AllocatedAmount : 0m)),
        Field.Computed<Payment>("accountName", p => p.AccountName),
        Field.Computed<Payment>("exchangeRate", p => p.ExchangeRate is { } rate ? JsonValue.Create(rate) : null),
        Field.Computed<Payment>("exchangeRateDate", p => p.ExchangeRateDate is { } date ? JsonValue.Create(date.ToString("yyyy-MM-dd")) : null),
        Field.Computed<Payment>("fxDifferenceLocal", p => p.Allocations.Any(a => a.FxDifferenceLocal != null) ? JsonValue.Create(p.Allocations.Sum(a => a.FxDifferenceLocal ?? 0m)) : null),
        Field.Owner<Payment>(OwnerField, p => p.OwnerId, (p, v) => p.OwnerId = v),
        Field.Computed<Payment>("cancelledAt", p => p.CancelledAt is { } at ? JsonValue.Create(at) : null),
        Field.Computed<Payment>("cancelledBy", p => p.CancelledBy?.ToString()),
        Field.Computed<Payment>("cancelReason", p => p.CancelReason),
        Field.Computed<Payment>("createdBy", p => p.CreatedBy?.ToString()),
        PaymentAllocations.Field(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Payment>> Filters => filters ??= BuildFilters();

    private IReadOnlyDictionary<string, RecordFilter<Payment>>? filters;

    private IReadOnlyDictionary<string, RecordFilter<Payment>> BuildFilters() => new Dictionary<string, RecordFilter<Payment>>
    {
        // Müşteri zaman çizelgesi (ADR-0053): carisi bu ortak taraf kaydına bağlı olanlar ve sayfalama imleci (sınır hariç).
        ["partyId"] = (q, v) =>
        {
            if (FilterValue.Id(v) is not { } id)
            {
                return null;
            }

            IQueryable<Guid> accounts = Context.Data.Set<Account>().AsNoTracking().Where(a => a.PartyId == id).Select(a => a.Id);
            return q.Where(p => accounts.Contains(p.AccountId));
        },
        ["createdBefore"] = (q, v) => FilterValue.Time(v) is { } time ? q.Where(p => p.CreatedAt < time) : null,
        ["status"] = (q, v) => Payment.Statuses.All.Contains(v) ? q.Where(p => p.Status == v) : null,
        ["accountId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(p => p.AccountId == id) : null,
        ["ownerId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(p => p.OwnerId == id) : null,
        ["method"] = (q, v) => Payment.Methods.All.Contains(v) ? q.Where(p => p.Method == v) : null,
        ["invoiceId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(p => p.Allocations.Any(a => a.InvoiceId == id)) : null,
        ["dateFrom"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(p => p.PaymentDate >= day) : null,
        ["dateTo"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(p => p.PaymentDate <= day) : null,
    };

    protected override IQueryable<Payment> Restrict(IQueryable<Payment> source)
    {
        string kind = Kind;
        return source.Where(p => p.Kind == kind);
    }

    protected override IQueryable<Payment> Load(IQueryable<Payment> source) => source.Include(p => p.Allocations);

    protected override IQueryable<Payment> ScopeToOwners(IQueryable<Payment> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = [.. owners.Select(id => (Guid?)id)];
        return source.Where(p => ids.Contains(p.OwnerId));
    }

    protected override IOrderedQueryable<Payment> Order(IQueryable<Payment> source) =>
        source.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("paymentDate", "number", "amount", "status", "method", "createdAt");

    protected override IOrderedQueryable<Payment> Order(IQueryable<Payment> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "paymentDate" => By(source, p => p.PaymentDate, desc).ThenByDescending(p => p.CreatedAt),
            "number" => By(source, p => p.Number, desc),
            "amount" => By(source, p => p.Amount, desc),
            "status" => By(source, p => p.Status, desc),
            "method" => By(source, p => p.Method, desc),
            "createdAt" => By(source, p => p.CreatedAt, desc),
            _ => Order(source),
        };
    }

    // Numara, referans, kayıttaki ünvan ve carinin firma ünvanıyla aranır.
    protected override IQueryable<Payment> Search(IQueryable<Payment> source, string term)
    {
        IQueryable<Guid> parties = Context.Data.Set<Party>().AsNoTracking().Where(p => p.Name.Contains(term)).Select(p => p.Id);
        IQueryable<Guid> accounts = Context.Data.Set<Account>().AsNoTracking().Where(a => parties.Contains(a.PartyId)).Select(a => a.Id);
        return source.Where(p => (p.Number != null && p.Number.Contains(term))
            || (p.Reference != null && p.Reference.Contains(term))
            || (p.AccountName != null && p.AccountName.Contains(term))
            || accounts.Contains(p.AccountId));
    }

    protected override void BeforeUpdate(Payment entity, JsonObject values)
    {
        if (Context.Gate.IsOpen)
        {
            return;
        }

        if (entity.Status != Payment.Statuses.Recorded)
        {
            throw new RecordConflictException(AccountingMessages.Payment.CancelledLocked);
        }

        List<RecordFieldError> errors = [.. values.Select(v => v.Key).Where(k => !EditableFields.Contains(k))
            .Select(k => new RecordFieldError(k, AccountingMessages.Payment.Locked))];
        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override Task BeforeDeleteAsync(Payment entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(AccountingMessages.Payment.NoDelete);

    /// <summary>Yazmadan önce ek denetim (para iadesinde salt okunur lisans).</summary>
    protected virtual Task EnsureWritableAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected override async Task AppliedAsync(Payment entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        await EnsureWritableAsync(cancellationToken);

        if (Context.Gate.IsOpen && !isNew)
        {
            if (Context.Gate.Effect is { } effect)
            {
                await effect(Context, entity, cancellationToken);
            }

            return;
        }

        if (!isNew)
        {
            return;
        }

        entity.Kind = Kind;
        entity.Status = Payment.Statuses.Recorded;
        entity.OwnerId ??= Context.CurrentUserId;

        List<RecordFieldError> errors = [];
        Account? account = await Context.Data.Set<Account>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == entity.AccountId, cancellationToken);
        if (account is null || account.CompanyId != entity.CompanyId)
        {
            errors.Add(new RecordFieldError("accountId", account is null ? AccountingMessages.Account.NotFound : AccountingMessages.Payment.AccountOtherCompany));
        }
        else if (!Payment.Kinds.IsRefund(Kind))
        {
            // Para iadesi mevcut bir borcu kapatır: pasif caride de yapılır, rol bayrağı aranmaz (tür iade faturasından gelir).
            bool supplierSide = Payment.Kinds.IsSupplierSide(Kind);
            if (account.Status != Account.Statuses.Active)
            {
                errors.Add(new RecordFieldError("accountId", AccountingMessages.Payment.AccountPassive));
            }
            else if (supplierSide ? !account.IsSupplier : !account.IsCustomer)
            {
                errors.Add(new RecordFieldError("accountId", supplierSide ? AccountingMessages.Payment.AccountNotSupplier : AccountingMessages.Payment.AccountNotCustomer));
            }
        }

        DateOnly today = (await Context.Clock.GetAsync(cancellationToken)).Today;
        if (entity.PaymentDate > today)
        {
            errors.Add(new RecordFieldError("paymentDate", AccountingMessages.Payment.DateInFuture));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        entity.Currency = account!.Currency;
        entity.AccountName = await Context.Data.Set<Party>().AsNoTracking()
            .Where(p => p.Id == account.PartyId).Select(p => p.Name).SingleOrDefaultAsync(cancellationToken);

        await AllocateAsync(entity, explicitAllocations: values.ContainsKey(PaymentAllocations.Name), cancellationToken);

        // Numara en son alınır: sayaç satırı işlem sonuna dek kilitli kalır, bu yüzden önce bütün denetimler (fişin kur ve hesap denetimi dahil)
        // geçmelidir. Otomatik yevmiye fişi (ayar açıksa) aynı kayıtta yazılır ve numarayı taşır.
        async Task<string> AssignNumberAsync(CancellationToken ct) =>
            entity.Number = await Context.Numbers.NextAsync(NumberSeries, cancellationToken: ct, companyId: entity.CompanyId);

        await Context.AutoJournal.PaymentRecordedAsync(Context, entity, AssignNumberAsync, cancellationToken);

        // Fiş yazılmadıysa numara burada verilir.
        entity.Number ??= await AssignNumberAsync(cancellationToken);
    }

    /// <summary>
    /// Eşlemeleri doğrular (ya da otomatik kurar) ve faturaların ödenen tutarını artırır. Fatura izlenen (tracked) kayıttır: sürümü artar,
    /// eşzamanlı eşleme kaydetmede 409 olur.
    /// </summary>
    protected virtual async Task AllocateAsync(Payment entity, bool explicitAllocations, CancellationToken cancellationToken)
    {
        string invoiceKind = InvoiceKind;
        Guid accountId = entity.AccountId;
        IQueryable<Invoice> open = Context.Data.Set<Invoice>()
            .Where(i => i.AccountId == accountId && i.Kind == invoiceKind && i.Status == Invoice.Statuses.Issued);

        if (!explicitAllocations)
        {
            List<Invoice> candidates = await open.Where(i => i.GrossTotal > i.PaidAmount + i.ReturnedAmount && i.Currency == entity.Currency)
                .OrderBy(i => i.DueDate ?? i.InvoiceDate).ThenBy(i => i.InvoiceDate).ThenBy(i => i.CreatedAt)
                .Take(Payment.MaxAllocations)
                .ToListAsync(cancellationToken);
            Dictionary<Guid, decimal> plan = PaymentRules.AutoAllocate(entity.Amount, candidates.Select(i => (i.Id, i.OpenAmount)));
            entity.Allocations.Clear();
            entity.Allocations.AddRange(plan.Select(p => new PaymentAllocation { InvoiceId = p.Key, Amount = p.Value }));
            Apply(entity, candidates);
            return;
        }

        List<RecordFieldError> errors = [];
        List<Guid> ids = [.. entity.Allocations.Select(a => a.InvoiceId)];
        if (ids.Distinct().Count() != ids.Count)
        {
            errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.AllocationDuplicate));
        }

        List<Invoice> invoices = await open.Where(i => ids.Contains(i.Id)).ToListAsync(cancellationToken);
        Dictionary<Guid, Invoice> byId = invoices.ToDictionary(i => i.Id);
        foreach (PaymentAllocation allocation in entity.Allocations)
        {
            if (!byId.TryGetValue(allocation.InvoiceId, out Invoice? invoice))
            {
                errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.AllocationInvoiceInvalid));
            }
            else if (invoice.Currency != entity.Currency)
            {
                errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.AllocationCurrency));
            }
            else if (allocation.Amount > invoice.OpenAmount)
            {
                errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.AllocationExceedsInvoice));
            }
        }

        if (entity.Allocations.Sum(a => a.Amount) > entity.Amount)
        {
            errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.AllocationExceedsAmount));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException([.. errors.DistinctBy(e => e.Message)]);
        }

        Apply(entity, invoices);
    }

    protected void Apply(Payment entity, IReadOnlyCollection<Invoice> invoices)
    {
        Dictionary<Guid, Invoice> byId = invoices.ToDictionary(i => i.Id);
        foreach (PaymentAllocation allocation in entity.Allocations)
        {
            Invoice invoice = byId[allocation.InvoiceId];
            allocation.CompanyId = entity.CompanyId;
            allocation.PaymentId = entity.Id;
            allocation.InvoiceNumber = invoice.Number ?? invoice.SupplierDocumentNo;
            allocation.InvoiceExchangeRate = invoice.ExchangeRate;
            invoice.PaidAmount += allocation.Amount;
            invoice.UpdatedBy = Context.CurrentUserId;
            invoice.Touch();
        }

        entity.AllocatedAmount = entity.Allocations.Sum(a => a.Amount);
    }
}

/// <summary>Tahsilatlar (<c>accounting.receipt</c>): müşteriden alınır, satış faturalarına eşlenir.</summary>
internal sealed class ReceiptRecordStore(AccountingStoreContext context) : PaymentRecordStore(context)
{
    public override string EntityKey => AccountingModule.Entities.Receipt;

    protected override string Kind => Payment.Kinds.Receipt;

    protected override string InvoiceKind => Invoice.Kinds.Sales;

    protected override string NumberSeries => AccountingModule.ReceiptNumberSeries;

    protected override string ReadPermission => AccountingModule.Permissions.ReceiptsRead;

    protected override string WritePermission => AccountingModule.Permissions.ReceiptsWrite;
}

/// <summary>Ödemeler (<c>accounting.disbursement</c>): tedarikçiye yapılır, alış faturalarına eşlenir.</summary>
internal sealed class DisbursementRecordStore(AccountingStoreContext context) : PaymentRecordStore(context)
{
    public override string EntityKey => AccountingModule.Entities.Disbursement;

    protected override string Kind => Payment.Kinds.Disbursement;

    protected override string InvoiceKind => Invoice.Kinds.Purchase;

    protected override string NumberSeries => AccountingModule.DisbursementNumberSeries;

    protected override string ReadPermission => AccountingModule.Permissions.DisbursementsRead;

    protected override string WritePermission => AccountingModule.Permissions.DisbursementsWrite;
}

/// <summary>
/// Para iadelerinin ortak deposu: kesilmiş iade faturalarına karşılık müşteriye ödeme ya da tedarikçiden tahsil. Bağlama zorunludur ve
/// toplamı tutara eşittir (otomatik eşleme ve bağlanmamış para iadesi yoktur). Geri ödenen tutar iadenin <c>PaidAmount</c> alanında toplanır;
/// sınır <see cref="RefundRules"/> ile asıl faturanın fazla ödemesinden gelir. İade ve asıl faturanın sürümü birlikte artar: eşzamanlı para
/// iadesi (kardeş iadeler dahil) 409 olur.
/// </summary>
internal abstract class RefundRecordStore(AccountingStoreContext context, IModuleWriteAccess writeAccess, ITenantContextAccessor tenant)
    : PaymentRecordStore(context)
{
    protected abstract string ReturnEntityKey { get; }

    // Genel kayıt ucu lisans evresini sormaz: salt okunur modülde para iadesi yazılamaz (403).
    protected override async Task EnsureWritableAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current || !await writeAccess.IsWritableAsync(current.TenantId, AccountingModule.ModuleKey, cancellationToken))
        {
            throw new RecordAccessDeniedException(ServerMessages.Access.ModuleReadOnly(AccountingModule.ModuleKey));
        }
    }

    protected override async Task AllocateAsync(Payment entity, bool explicitAllocations, CancellationToken cancellationToken)
    {
        if (!explicitAllocations || entity.Allocations.Count == 0)
        {
            throw new RecordValidationException([new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.RefundAllocationRequired)]);
        }

        List<Guid> ids = [.. entity.Allocations.Select(a => a.InvoiceId)];
        if (ids.Distinct().Count() != ids.Count)
        {
            throw new RecordValidationException([new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.AllocationDuplicate)]);
        }

        // Önce iadeler ve asıl faturalar izlenen (tracked) olarak okunur, sonra geri ödenen toplamlar: araya giren kayıt sürümü değiştirir (409).
        string returnKind = InvoiceKind;
        Guid accountId = entity.AccountId;
        Guid companyId = entity.CompanyId;
        List<Invoice> returns = await Context.Data.Set<Invoice>()
            .Where(i => ids.Contains(i.Id) && i.AccountId == accountId && i.CompanyId == companyId && i.Kind == returnKind
                && i.Status == Invoice.Statuses.Issued && i.OriginalInvoiceId != null)
            .ToListAsync(cancellationToken);
        List<Guid> originalIds = [.. returns.Select(r => r.OriginalInvoiceId!.Value).Distinct()];
        Dictionary<Guid, Invoice> originals = await Context.Data.Set<Invoice>()
            .Where(i => originalIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, cancellationToken);
        Dictionary<Guid, decimal> refunded = await ReturnCalculation.RefundedPerOriginalAsync(Context.Data, originalIds, Guid.Empty, cancellationToken);

        Dictionary<Guid, Invoice> byId = returns.ToDictionary(r => r.Id);
        List<RecordFieldError> errors = [];
        foreach (PaymentAllocation allocation in entity.Allocations)
        {
            // İade çağıranın okuma izni, bölümü ve veri kapsamıyla görülebilmeli.
            if (!byId.TryGetValue(allocation.InvoiceId, out Invoice? document)
                || !(await Context.Pipeline.GetAsync(new RecordRef(ReturnEntityKey, document.Id), cancellationToken)).IsSuccess)
            {
                errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.RefundReturnInvalid));
                continue;
            }

            if (document.Currency != entity.Currency)
            {
                errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.AllocationCurrency));
                continue;
            }

            if (entity.PaymentDate < document.InvoiceDate)
            {
                errors.Add(new RecordFieldError("paymentDate", AccountingMessages.Payment.RefundBeforeReturn));
            }

            Invoice original = originals[document.OriginalInvoiceId!.Value];
            decimal refundedOnOriginal = refunded.GetValueOrDefault(original.Id);
            decimal limit = RefundRules.Refundable(document.GrossTotal, document.PaidAmount,
                RefundRules.Surplus(original.GrossTotal, original.PaidAmount, original.ReturnedAmount), refundedOnOriginal);
            if (allocation.Amount > limit)
            {
                errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.RefundExceeds));
                continue;
            }

            // Aynı asıl faturanın kardeş iadeleri aynı fazla ödemeyi paylaşır.
            refunded[original.Id] = refundedOnOriginal + allocation.Amount;
        }

        if (errors.Count == 0 && entity.Allocations.Sum(a => a.Amount) != entity.Amount)
        {
            errors.Add(new RecordFieldError(PaymentAllocations.Name, AccountingMessages.Payment.RefundAllocationMismatch));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException([.. errors.DistinctBy(e => e.Message)]);
        }

        Apply(entity, returns);
        foreach (Invoice original in originals.Values)
        {
            original.UpdatedBy = Context.CurrentUserId;
            original.Touch();
        }
    }
}

/// <summary>Müşteriye para iadeleri (<c>accounting.sales-refund</c>): satıştan iadelere bağlanır.</summary>
internal sealed class SalesRefundRecordStore(AccountingStoreContext context, IModuleWriteAccess writeAccess, ITenantContextAccessor tenant)
    : RefundRecordStore(context, writeAccess, tenant)
{
    public override string EntityKey => AccountingModule.Entities.SalesRefund;

    protected override string Kind => Payment.Kinds.SalesRefund;

    protected override string InvoiceKind => Invoice.Kinds.SalesReturn;

    protected override string ReturnEntityKey => AccountingModule.Entities.SalesReturn;

    protected override string NumberSeries => AccountingModule.SalesRefundNumberSeries;

    protected override string ReadPermission => AccountingModule.Permissions.SalesRefundsRead;

    protected override string WritePermission => AccountingModule.Permissions.SalesRefundsWrite;
}

/// <summary>Tedarikçiden para iadeleri (<c>accounting.purchase-refund</c>): alıştan iadelere bağlanır.</summary>
internal sealed class PurchaseRefundRecordStore(AccountingStoreContext context, IModuleWriteAccess writeAccess, ITenantContextAccessor tenant)
    : RefundRecordStore(context, writeAccess, tenant)
{
    public override string EntityKey => AccountingModule.Entities.PurchaseRefund;

    protected override string Kind => Payment.Kinds.PurchaseRefund;

    protected override string InvoiceKind => Invoice.Kinds.PurchaseReturn;

    protected override string ReturnEntityKey => AccountingModule.Entities.PurchaseReturn;

    protected override string NumberSeries => AccountingModule.PurchaseRefundNumberSeries;

    protected override string ReadPermission => AccountingModule.Permissions.PurchaseRefundsRead;

    protected override string WritePermission => AccountingModule.Permissions.PurchaseRefundsWrite;
}

/// <summary>
/// Kaydın <c>allocations</c> alanı: <c>[{ invoiceId, amount }]</c>. Yalnızca oluştururken yazılır (sonra değişmez; depo reddeder); okumada
/// <c>invoiceNumber</c> eklenir.
/// </summary>
internal static class PaymentAllocations
{
    public const string Name = "allocations";

    internal sealed record Input(Guid InvoiceId, decimal Amount);

    public static RecordField<Payment> Field() => new(Name, required: false, nullable: true, Parse, Read, Write);

    private static JsonNode Read(Payment payment) =>
        new JsonArray([.. payment.Allocations.OrderBy(a => a.InvoiceNumber).Select(a => (JsonNode)new JsonObject
        {
            ["invoiceId"] = a.InvoiceId.ToString(),
            ["invoiceNumber"] = a.InvoiceNumber,
            ["amount"] = a.Amount,
            ["invoiceExchangeRate"] = a.InvoiceExchangeRate,
            ["fxDifferenceLocal"] = a.FxDifferenceLocal,
        })]);

    private static void Write(Payment payment, object? value)
    {
        payment.Allocations.Clear();
        foreach (Input input in value as IReadOnlyList<Input> ?? [])
        {
            payment.Allocations.Add(new PaymentAllocation { InvoiceId = input.InvoiceId, Amount = input.Amount });
        }
    }

    internal static ParsedValue Parse(JsonNode node)
    {
        if (node is not JsonArray array)
        {
            return ParsedValue.Fail(AccountingMessages.Payment.AllocationFormat);
        }

        if (array.Count > Payment.MaxAllocations)
        {
            return ParsedValue.Fail(AccountingMessages.Payment.TooManyAllocations(Payment.MaxAllocations));
        }

        List<Input> items = [];
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject allocation
                || allocation["invoiceId"] is not JsonValue idValue || idValue.GetValueKind() != JsonValueKind.String
                || !Guid.TryParse(idValue.GetValue<string>(), out Guid invoiceId) || invoiceId == Guid.Empty
                || allocation["amount"] is not JsonValue amountValue || amountValue.GetValueKind() != JsonValueKind.Number
                || !amountValue.TryGetValue(out decimal amount) || amount <= 0m || amount > Payment.MaxAmount || decimal.Round(amount, 2) != amount)
            {
                return ParsedValue.Fail(AccountingMessages.Payment.AllocationFormat);
            }

            items.Add(new Input(invoiceId, amount));
        }

        return ParsedValue.Of(items);
    }
}

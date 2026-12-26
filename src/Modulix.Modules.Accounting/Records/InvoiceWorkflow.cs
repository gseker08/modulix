using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>Kesim sonucu: kesilen fatura ve (varsa) bilgi amaçlı uyarı (risk limiti; dilim 1'de kesimi engellemez).</summary>
public sealed record InvoiceIssueResult(RecordData Invoice, string? Warning);

/// <summary>
/// Fatura iş akışı: kesme ve iptal. Tek yazma yolu kayıt boru hattıdır; kapı eylemin izniyle açılır, kapsam, şirket, bölüm, audit, olay ve
/// sürüm denetimi (409) boru hattında uygulanır. Kesim tek işlemdedir: denetimler, cari snapshot'ı, kur ve toplamlar önce; satış faturasının
/// numarası en son alınır. Satıştan iade ve alıştan iade aynı adımlardan geçer; iade kesimi asıl faturanın iade edilen tutarını artırır, iptali geri alır.
/// Herhangi bir hata işlemi geri alır ve numara harcanmaz (seri boşluksuz kalır).
/// </summary>
public interface IInvoiceWorkflow
{
    Task<RecordResult<InvoiceIssueResult>> IssueAsync(string entityKey, Guid id, long version, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CancelAsync(string entityKey, Guid id, long version, string? reason, CancellationToken cancellationToken);
}

internal sealed class InvoiceWorkflow(
    IRecordPipeline pipeline, ICurrentAccess access, InvoiceWorkflowGate gate, AccountingStoreContext context, ITransactionLock locks,
    ITenantContextAccessor tenant) : IInvoiceWorkflow
{
    public async Task<RecordResult<InvoiceIssueResult>> IssueAsync(string entityKey, Guid id, long version, CancellationToken cancellationToken)
    {
        if (PermissionsOf(entityKey) is not { } permissions)
        {
            return RecordResult<InvoiceIssueResult>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            // Sipariş kaynaklı satış faturasında sipariş kilidi, izlenen kayıt yüklenmeden önce alınır (izleyiciyi temizler).
            if (entityKey == AccountingModule.Entities.SalesInvoice
                && await context.Data.Set<Invoice>().AsNoTracking().Where(i => i.Id == id && i.Kind == Invoice.Kinds.Sales)
                    .Select(i => i.SourceOrderId).SingleOrDefaultAsync(ct) is { } orderId)
            {
                await context.LockOrderBillingAsync(orderId, ct);
            }
            else if (entityKey == AccountingModule.Entities.SalesReturn && await SourceOrderOfReturnAsync(id, ct) is { } returnedOrderId)
            {
                await context.LockOrderBillingAsync(returnedOrderId, ct);
            }

            RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(entityKey, id), ct);
            if (!loaded.IsSuccess)
            {
                return Fail<InvoiceIssueResult>(loaded);
            }

            if (!await access.HasPermissionAsync(permissions.Issue, ct))
            {
                return RecordResult<InvoiceIssueResult>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(permissions.Issue));
            }

            RecordResult<RecordData> updated;
            using (gate.Open<Invoice>([permissions.Issue], IssueEffectAsync))
            {
                updated = await pipeline.UpdateAsync(
                    new RecordCommand(entityKey, id, new JsonObject { ["status"] = Invoice.Statuses.Issued }, version) { Reason = "accounting.invoice.issue" }, ct);
            }

            if (!updated.IsSuccess)
            {
                return Fail<InvoiceIssueResult>(updated);
            }

            // İadenin geri ödenebilir tutarı asıl faturanın kaydedilmiş haline bağlıdır: kesimden sonra yeniden okunur.
            if (entityKey is AccountingModule.Entities.SalesReturn or AccountingModule.Entities.PurchaseReturn)
            {
                updated = await pipeline.GetAsync(new RecordRef(entityKey, id), ct);
                if (!updated.IsSuccess)
                {
                    return Fail<InvoiceIssueResult>(updated);
                }
            }

            return RecordResult<InvoiceIssueResult>.Ok(new InvoiceIssueResult(updated.Value!, await RiskWarningAsync(id, ct)));
        }, cancellationToken);
    }

    public async Task<RecordResult<RecordData>> CancelAsync(string entityKey, Guid id, long version, string? reason, CancellationToken cancellationToken)
    {
        if (PermissionsOf(entityKey) is not { } permissions)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(entityKey, id), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded;
        }

        if (!await access.HasPermissionAsync(permissions.Cancel, cancellationToken))
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(permissions.Cancel));
        }

        string? text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        async Task CancelEffectAsync(AccountingStoreContext store, Invoice invoice, CancellationToken ct)
        {
            if (InvoiceRules.CanCancel(invoice.Status, text) is { } denied)
            {
                throw denied.Field == "status"
                    ? new RecordConflictException(denied.Message)
                    : new RecordValidationException([new RecordFieldError(denied.Field, denied.Message)]);
            }

            bool isReturn = InvoiceRules.IsReturnKind(invoice.Kind);

            // Para iadesi yapılmış iade iptal edilmez: önce para iadesi iptal edilir.
            if (isReturn && invoice.PaidAmount > 0m)
            {
                throw new RecordConflictException(AccountingMessages.Invoice.ReturnHasRefunds);
            }

            if (!isReturn)
            {
                // Tahsilatı/ödemesi eşlenmiş fatura iptal edilmez: önce eşlenen tahsilat ya da ödeme iptal edilir (bakiye tutarlı kalır).
                if (invoice.PaidAmount > 0m)
                {
                    throw new RecordConflictException(AccountingMessages.Invoice.HasPayments);
                }

                // Kesilmiş (iptal edilmemiş) iadesi olan fatura iptal edilmez: önce iade iptal edilir.
                if (invoice.ReturnedAmount > 0m || await ReturnWorkflow.HasIssuedReturnsAsync(store, invoice.Id, ct))
                {
                    throw new RecordConflictException(AccountingMessages.Invoice.HasReturns);
                }
            }

            // Etkin e-belgesi (reddedilmemiş, iptal edilmemiş) olan satış faturası iptal edilmez: önce e-belge iptal edilir ya da geri çekilir (dilim 7).
            if (invoice.Kind == Invoice.Kinds.Sales)
            {
                Guid invoiceId = invoice.Id;
                if (await store.Data.Set<EDocument>().AsNoTracking().Where(d => d.InvoiceId == invoiceId)
                        .AnyAsync(d => d.Status != EDocument.Statuses.Rejected && d.Status != EDocument.Statuses.Cancelled, ct))
                {
                    throw new RecordConflictException(EDocuments.EDocumentMessages.InvoiceHasEDocument);
                }
            }

            // Siparişten oluşan satış faturası iptal edilince faturalanan miktar siparişe geri verilir (dilim 5; iadenin etkisi ReturnWorkflow'dadır).
            if (invoice.Kind == Invoice.Kinds.Sales)
            {
                await store.Billing.ReleaseAsync(BillingMath.SumBySource(invoice.Lines), ct);
            }

            invoice.Status = Invoice.Statuses.Cancelled;
            invoice.CancelledAt = DateTimeOffset.UtcNow;
            invoice.CancelledBy = store.CurrentUserId;
            invoice.CancelReason = text;

            // Faturanın otomatik fişi varsa ters kayıtla sıfırlanır.
            if (isReturn)
            {
                // İade edilen tutar asıl faturadan geri alınır (asıl fatura sürümü artar; eşzamanlı değişiklik 409).
                await ReturnWorkflow.ReleaseAsync(store, invoice, ct);
            }

            await store.AutoJournal.SourceCancelledAsync(store, JournalSourceOf(invoice.Kind), invoice.Id, text!, ct);
        }

        async Task<RecordResult<RecordData>> CancelCoreAsync(CancellationToken ct)
        {
            using (gate.Open<Invoice>([permissions.Cancel], CancelEffectAsync))
            {
                return await pipeline.UpdateAsync(
                    new RecordCommand(entityKey, id, new JsonObject { ["status"] = Invoice.Statuses.Cancelled, ["cancelReason"] = text }, version)
                    {
                        Reason = "accounting.invoice.cancel",
                    },
                    ct);
            }
        }

        // Siparişli faturanın satıştan iadesi iptal edilirken sipariş faturalama kilidi, izlenen kayıt yüklenmeden önce alınır.
        if (entityKey == AccountingModule.Entities.SalesReturn && await SourceOrderOfReturnAsync(id, cancellationToken) is { } orderId)
        {
            return await pipeline.RunAtomicAsync(
                async ct =>
                {
                    await context.LockOrderBillingAsync(orderId, ct);
                    return await CancelCoreAsync(ct);
                },
                cancellationToken);
        }

        // Satış faturasının iptali, şirketin e-belge gönderimiyle aynı kilidi alır (EDocumentWorkflow.SendAsync): iptal ile e-belge gönderimi
        // aynı anda geçemez; kilidi sonra alan, ötekinin yazdığını (iptal edilmiş faturayı ya da yeni e-belgeyi) görür.
        if (entityKey != AccountingModule.Entities.SalesInvoice || !Guid.TryParse(loaded.Value!.Values["companyId"]?.GetValue<string>(), out Guid companyId))
        {
            return await CancelCoreAsync(cancellationToken);
        }

        return await pipeline.RunAtomicAsync(
            async ct =>
            {
                await locks.AcquireAsync(EDocuments.EDocumentLocks.Company(tenant.Current?.TenantId, companyId), ct);
                return await CancelCoreAsync(ct);
            },
            cancellationToken);
    }

    /// <summary>Satıştan iadenin asıl faturasının kaynak siparişi (izlenmeden okunur); siparişten oluşmadıysa null.</summary>
    private async Task<Guid?> SourceOrderOfReturnAsync(Guid returnId, CancellationToken cancellationToken)
    {
        Guid? originalId = await context.Data.Set<Invoice>().AsNoTracking().Where(i => i.Id == returnId && i.Kind == Invoice.Kinds.SalesReturn)
            .Select(i => i.OriginalInvoiceId).SingleOrDefaultAsync(cancellationToken);
        return originalId is null
            ? null
            : await context.Data.Set<Invoice>().AsNoTracking().Where(i => i.Id == originalId && i.Kind == Invoice.Kinds.Sales)
                .Select(i => i.SourceOrderId).SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Kesim adımı (fatura deposunda, alanlar yazıldıktan sonra çalışır). Sıra önemlidir: numara almadan önce bütün denetimler ve kur; satış
    /// numarası en son alınır. Hata istisnayla bildirilir; boru hattı sonuca çevirir, işlem geri alınır.
    /// </summary>
    private static async Task IssueEffectAsync(AccountingStoreContext store, Invoice invoice, CancellationToken cancellationToken)
    {
        DateOnly today = (await store.Clock.GetAsync(cancellationToken)).Today;
        if (InvoiceRules.CanIssue(invoice.Status, invoice.Lines.Count, invoice.InvoiceDate, today) is { } denied)
        {
            throw denied.Field == "status"
                ? new RecordConflictException(denied.Message)
                : new RecordValidationException([new RecordFieldError(denied.Field, denied.Message)]);
        }

        // İade (bilinmeyen tür burada açık hatadır): asıl faturadan kopyalanan cari/kur ve kalem kuralları; fişi iade yöntemi yazar.
        if (InvoiceRules.IsReturnKind(invoice.Kind))
        {
            await ReturnWorkflow.IssueAsync(store, invoice, cancellationToken);
            await store.AutoJournal.ReturnIssuedAsync(store, invoice, cancellationToken);
            return;
        }

        // Kaynak sipariş, numara ve fişten önce yeniden denetlenir (iptal edilmiş ya da miktarı azalmış olabilir).
        if (invoice.Kind == Invoice.Kinds.Sales && BillingMath.SumBySource(invoice.Lines) is { Count: > 0 } sources)
        {
            await store.EnsureSourceOrderBillableAsync(invoice.SourceOrderId, sources, cancellationToken);
        }

        Account account = await store.Data.Set<Account>().AsNoTracking().SingleAsync(a => a.Id == invoice.AccountId, cancellationToken);
        bool purchase = invoice.Kind == Invoice.Kinds.Purchase;
        List<RecordFieldError> errors = [];
        if (account.Status != Account.Statuses.Active)
        {
            errors.Add(new RecordFieldError("accountId", AccountingMessages.Invoice.AccountPassive));
        }
        else if (purchase ? !account.IsSupplier : !account.IsCustomer)
        {
            errors.Add(new RecordFieldError("accountId", purchase ? AccountingMessages.Invoice.AccountNotSupplier : AccountingMessages.Invoice.AccountNotCustomer));
        }

        if (purchase && string.IsNullOrWhiteSpace(invoice.SupplierDocumentNo))
        {
            errors.Add(new RecordFieldError("supplierDocumentNo", AccountingMessages.Invoice.SupplierDocumentRequired));
        }

        // Para birimi kesim anında carininkiyle eşitlenir; TRY dışında firmanın fatura kuru kuralıyla kur bulunmalı (uydurulmaz).
        invoice.Currency = account.Currency;
        ExchangeRateQuote? quote = null;
        if (invoice.Currency != InvoiceRules.LocalCurrency)
        {
            quote = await store.Rates.FindForInvoiceAsync(invoice.Currency, InvoiceRules.LocalCurrency, invoice.InvoiceDate, cancellationToken);
            if (quote is null)
            {
                errors.Add(new RecordFieldError("currency", AccountingMessages.Invoice.NoExchangeRate(invoice.Currency)));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // Cari kartının snapshot'ı: kart sonradan değişse de kesilmiş belge değişmez.
        Party party = await store.Data.Set<Party>().AsNoTracking().SingleAsync(p => p.Id == account.PartyId, cancellationToken);
        invoice.AccountName = party.Name;
        invoice.TaxNumber = party.TaxNumber;
        invoice.TaxOffice = party.TaxOffice;
        invoice.Address = party.Address;

        InvoiceRecordStore.Recalculate(invoice);
        invoice.ExchangeRate = quote?.Rate;
        invoice.ExchangeRateDate = quote?.RateDate;
        invoice.GrossTotalLocal = quote is null ? invoice.GrossTotal : InvoiceCalculator.ToLocal(invoice.GrossTotal, quote.Rate);

        invoice.Status = Invoice.Statuses.Issued;
        invoice.IssuedAt = DateTimeOffset.UtcNow;
        invoice.IssuedBy = store.CurrentUserId;

        // En son adım: numara kayıtla aynı işlemde alınır; işlem geri alınırsa numara da geri döner.
        if (!purchase)
        {
            invoice.Number = await store.Numbers.NextAsync(AccountingModule.SalesInvoiceNumberSeries, cancellationToken: cancellationToken, companyId: invoice.CompanyId);
        }

        // Otomatik yevmiye fişi (ayar açıksa) faturanın numarasıyla aynı işlemde yazılır; eşlenen hesap yoksa kesim durur.
        await store.AutoJournal.InvoiceIssuedAsync(store, invoice, cancellationToken);
    }

    /// <summary>Satış faturasında carinin kesilmiş açık faturaları risk limitini aşıyor mu? Yalnızca bilgi; kesimi engellemez.</summary>
    private async Task<string?> RiskWarningAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        Invoice? invoice = await context.Data.Set<Invoice>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (invoice is null || invoice.Kind != Invoice.Kinds.Sales)
        {
            return null;
        }

        Account? account = await context.Data.Set<Account>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == invoice.AccountId, cancellationToken);
        if (account?.RiskLimit is not { } limit)
        {
            return null;
        }

        decimal open = await context.Data.Set<Invoice>().AsNoTracking()
            .Where(i => i.AccountId == account.Id && i.Kind == Invoice.Kinds.Sales && i.Status == Invoice.Statuses.Issued)
            .SumAsync(i => i.GrossTotal - i.PaidAmount - i.ReturnedAmount, cancellationToken);
        return open > limit ? AccountingMessages.Invoice.RiskLimitExceeded.Text : null;
    }

    private static (string Issue, string Cancel)? PermissionsOf(string entityKey) => entityKey switch
    {
        AccountingModule.Entities.SalesInvoice => (AccountingModule.Permissions.SalesInvoicesIssue, AccountingModule.Permissions.SalesInvoicesCancel),
        AccountingModule.Entities.PurchaseInvoice => (AccountingModule.Permissions.PurchaseInvoicesIssue, AccountingModule.Permissions.PurchaseInvoicesCancel),
        AccountingModule.Entities.SalesReturn => (AccountingModule.Permissions.SalesReturnsIssue, AccountingModule.Permissions.SalesReturnsCancel),
        AccountingModule.Entities.PurchaseReturn => (AccountingModule.Permissions.PurchaseReturnsIssue, AccountingModule.Permissions.PurchaseReturnsCancel),
        _ => null,
    };

    /// <summary>Belge türünün otomatik fiş kaynağı; bilinmeyen tür açık hatadır.</summary>
    private static string JournalSourceOf(string kind) => kind switch
    {
        Invoice.Kinds.Sales => JournalEntry.Sources.SalesInvoice,
        Invoice.Kinds.Purchase => JournalEntry.Sources.PurchaseInvoice,
        Invoice.Kinds.SalesReturn => JournalEntry.Sources.SalesReturn,
        Invoice.Kinds.PurchaseReturn => JournalEntry.Sources.PurchaseReturn,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Bilinmeyen fatura türü."),
    };

    private static RecordResult<T> Fail<T>(RecordResult<RecordData> result) =>
        RecordResult<T>.Fail(result.Error!.Code, result.Error.Message, result.Error.FieldErrors);
}

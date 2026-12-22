using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Tahsilat/ödeme ve para iadesi iptali (dilim 2). Tek yazma yolu kayıt boru hattıdır: kapı iptal izniyle açılır; kapsam, şirket, bölüm, audit, olay ve sürüm
/// denetimi (409) boru hattında uygulanır. İptal eşlenen faturaların (para iadesinde iadelerin) ödenen tutarını geri alır (fatura sürümleri de artar) ve numarayı korur;
/// eşleme satırları geçmiş için kalır.
/// </summary>
public interface IPaymentWorkflow
{
    Task<RecordResult<RecordData>> CancelAsync(string entityKey, Guid id, long version, string? reason, CancellationToken cancellationToken);
}

internal sealed class PaymentWorkflow(IRecordPipeline pipeline, ICurrentAccess access, InvoiceWorkflowGate gate) : IPaymentWorkflow
{
    public async Task<RecordResult<RecordData>> CancelAsync(string entityKey, Guid id, long version, string? reason, CancellationToken cancellationToken)
    {
        string? permission = entityKey switch
        {
            AccountingModule.Entities.Receipt => AccountingModule.Permissions.ReceiptsCancel,
            AccountingModule.Entities.Disbursement => AccountingModule.Permissions.DisbursementsCancel,
            AccountingModule.Entities.SalesRefund => AccountingModule.Permissions.SalesRefundsCancel,
            AccountingModule.Entities.PurchaseRefund => AccountingModule.Permissions.PurchaseRefundsCancel,
            _ => null,
        };
        if (permission is null)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(entityKey, id), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded;
        }

        if (!await access.HasPermissionAsync(permission, cancellationToken))
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(permission));
        }

        string? text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        async Task CancelEffectAsync(AccountingStoreContext store, Payment payment, CancellationToken ct)
        {
            if (PaymentRules.CanCancel(payment.Status, text) is { } denied)
            {
                throw denied.Field == "status"
                    ? new RecordConflictException(denied.Message)
                    : new RecordValidationException([new RecordFieldError(denied.Field, denied.Message)]);
            }

            List<Guid> invoiceIds = [.. payment.Allocations.Select(a => a.InvoiceId)];
            Dictionary<Guid, Invoice> invoices = await store.Data.Set<Invoice>().Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
            foreach (PaymentAllocation allocation in payment.Allocations)
            {
                if (invoices.TryGetValue(allocation.InvoiceId, out Invoice? invoice))
                {
                    // Ödenen tutar eşlemelerin toplamıdır; eşlemeden küçükse veri tutarsızdır, sessizce düzeltilmez.
                    if (invoice.PaidAmount < allocation.Amount)
                    {
                        throw new RecordConflictException(ServerMessages.Record.Concurrency);
                    }

                    invoice.PaidAmount -= allocation.Amount;
                    invoice.UpdatedBy = store.CurrentUserId;
                    invoice.Touch();
                }
            }

            // Tahsilat/ödeme iptali, asıl faturanın iadelerinden zaten geri ödenen tutarı karşılıksız bırakamaz.
            if (!Payment.Kinds.IsRefund(payment.Kind) && invoices.Count > 0)
            {
                Dictionary<Guid, decimal> refunded = await ReturnCalculation.RefundedPerOriginalAsync(store.Data, invoices.Keys, Guid.Empty, ct);
                if (refunded.Any(r => r.Value > RefundRules.Surplus(invoices[r.Key].GrossTotal, invoices[r.Key].PaidAmount, invoices[r.Key].ReturnedAmount)))
                {
                    throw new RecordConflictException(AccountingMessages.Payment.RefundDependsOnPayment);
                }
            }

            payment.Status = Payment.Statuses.Cancelled;
            payment.CancelledAt = DateTimeOffset.UtcNow;
            payment.CancelledBy = store.CurrentUserId;
            payment.CancelReason = text;

            // Kaydın otomatik fişi varsa ters kayıtla sıfırlanır.
            await store.AutoJournal.SourceCancelledAsync(store, JournalEntry.Sources.OfPayment(payment.Kind), payment.Id, text!, ct);
        }

        using (gate.Open<Payment>([permission], CancelEffectAsync))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(entityKey, id, new JsonObject { ["status"] = Payment.Statuses.Cancelled, ["cancelReason"] = text }, version)
                {
                    Reason = "accounting.payment.cancel",
                },
                cancellationToken);
        }
    }
}

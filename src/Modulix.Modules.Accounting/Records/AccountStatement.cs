using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Cari ekstresi (dilim 2). Hareketler: kesilmiş satış faturası, alıştan iade, ödeme ve müşteriye para iadesi borç; tahsilat, kesinleşmiş alış
/// faturası, satıştan iade ve tedarikçiden para iadesi alacak yazar (iade işareti <see cref="InvoiceRules.BalanceSign"/>); taslak ve iptal edilmiş belgeler hareket değildir. Cari ve her hareket türü kayıt boru hattıyla okunur: çağıranın okuma izni, kapalı bölüm (ADR-0062),
/// şirket ve veri kapsamı (kendi/ekip/birim) her tür için ayrı uygulanır. Okunamayan tür ekstreye girmez ve <c>ExcludedTypes</c> ile bildirilir
/// (ekstre o zaman kısmidir; uydurulmaz).
/// </summary>
public interface IAccountStatement
{
    Task<RecordResult<AccountStatementDto>> GetAsync(Guid accountId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken);
}

internal sealed class AccountStatement(IRecordPipeline pipeline, AccountingStoreContext context) : IAccountStatement
{
    /// <summary>Tür başına okunan en çok hareket; aşılırsa ekstre <c>Truncated</c> olur.</summary>
    public const int MaxLinesPerType = 2000;

    private sealed record Movement(string DocumentType, int TypeOrder, Guid DocumentId, DateOnly Date, string? Number, DateOnly? DueDate, decimal Debit, decimal Credit);

    private sealed record MovementSource(string DocumentType, string EntityKey, string Status, string DateField, string NumberField, string AmountField, bool IsDebit);

    // Sıra aynı gündeki hareketlerin sırasıdır: önce faturalar, sonra tahsilat/ödeme.
    private static readonly MovementSource[] Sources =
    [
        new("sales-invoice", AccountingModule.Entities.SalesInvoice, Invoice.Statuses.Issued, "invoiceDate", "number", "grossTotal", IsDebit: InvoiceRules.BalanceSign(Invoice.Kinds.Sales) > 0),
        new("purchase-invoice", AccountingModule.Entities.PurchaseInvoice, Invoice.Statuses.Issued, "invoiceDate", "supplierDocumentNo", "grossTotal", IsDebit: InvoiceRules.BalanceSign(Invoice.Kinds.Purchase) > 0),
        new("sales-return", AccountingModule.Entities.SalesReturn, Invoice.Statuses.Issued, "invoiceDate", "supplierDocumentNo", "grossTotal", IsDebit: InvoiceRules.BalanceSign(Invoice.Kinds.SalesReturn) > 0),
        new("purchase-return", AccountingModule.Entities.PurchaseReturn, Invoice.Statuses.Issued, "invoiceDate", "number", "grossTotal", IsDebit: InvoiceRules.BalanceSign(Invoice.Kinds.PurchaseReturn) > 0),
        new("receipt", AccountingModule.Entities.Receipt, Payment.Statuses.Recorded, "paymentDate", "number", "amount", IsDebit: false),
        new("disbursement", AccountingModule.Entities.Disbursement, Payment.Statuses.Recorded, "paymentDate", "number", "amount", IsDebit: true),
        new(Payment.Kinds.SalesRefund, AccountingModule.Entities.SalesRefund, Payment.Statuses.Recorded, "paymentDate", "number", "amount", IsDebit: true),
        new(Payment.Kinds.PurchaseRefund, AccountingModule.Entities.PurchaseRefund, Payment.Statuses.Recorded, "paymentDate", "number", "amount", IsDebit: false),
    ];

    public async Task<RecordResult<AccountStatementDto>> GetAsync(Guid accountId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(AccountingModule.Entities.Account, accountId), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return RecordResult<AccountStatementDto>.Fail(loaded.Error!);
        }

        Account account = await context.Data.Set<Account>().AsNoTracking().SingleAsync(a => a.Id == accountId, cancellationToken);
        string? name = loaded.Value!.Values["name"]?.GetValue<string>();

        List<Movement> movements = [];
        List<string> excluded = [];
        bool truncated = false;
        for (int order = 0; order < Sources.Length; order++)
        {
            MovementSource source = Sources[order];
            // En eskiden okunur: sınır aşılırsa düşen hareketler en yenilerdir (devir doğru kalır, ekstre "kesik" işaretlenir).
            Dictionary<string, string> filters = new() { ["accountId"] = accountId.ToString(), ["status"] = source.Status, ["sort"] = source.DateField };
            if (to is { } end)
            {
                filters["dateTo"] = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            int read = 0;
            for (int page = 1; read < MaxLinesPerType; page++)
            {
                RecordResult<RecordPage> result = await pipeline.QueryAsync(
                    new RecordQuery(source.EntityKey, page, RecordQuery.MaxBulkPageSize, null, filters) { Bulk = true }, cancellationToken);
                if (!result.IsSuccess)
                {
                    if (result.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed)
                    {
                        excluded.Add(source.DocumentType);
                        break;
                    }

                    return RecordResult<AccountStatementDto>.Fail(result.Error);
                }

                RecordPage records = result.Value!;

                // Tutar alanı alan seviyesi yetkiyle gizliyse hareket 0 sayılmaz: tür ekstreye girmez (yanlış bakiye gösterilmez).
                if (records.Items.Any(r => r.Values[source.AmountField] is null))
                {
                    movements.RemoveAll(m => m.TypeOrder == order);
                    excluded.Add(source.DocumentType);
                    break;
                }

                foreach (RecordData record in records.Items.Take(MaxLinesPerType - read))
                {
                    movements.Add(ToMovement(source, order, record));
                }

                read += records.Items.Count;
                if (records.TotalCount > MaxLinesPerType)
                {
                    truncated = true;
                }

                if (page * records.PageSize >= records.TotalCount)
                {
                    break;
                }
            }
        }

        // Okunamayan para iadesi türü, carinin o türde kaydı yoksa eksik sayılmaz (ekstre kısmi değildir).
        foreach (string refundKind in new[] { Payment.Kinds.SalesRefund, Payment.Kinds.PurchaseRefund })
        {
            if (excluded.Contains(refundKind) && !await context.Data.Set<Payment>().AsNoTracking()
                    .AnyAsync(p => p.AccountId == accountId && p.Kind == refundKind && p.Status == Payment.Statuses.Recorded, cancellationToken))
            {
                excluded.Remove(refundKind);
            }
        }

        decimal opening = 0m;
        List<AccountStatementLineDto> lines = [];
        decimal running = 0m;
        foreach (Movement movement in movements.OrderBy(m => m.Date).ThenBy(m => m.TypeOrder).ThenBy(m => m.Number, StringComparer.Ordinal))
        {
            if (from is { } start && movement.Date < start)
            {
                opening += movement.Debit - movement.Credit;
                running = opening;
                continue;
            }

            running = (lines.Count == 0 ? opening : running) + movement.Debit - movement.Credit;
            lines.Add(new AccountStatementLineDto(movement.DocumentType, movement.DocumentId, movement.Date, movement.Number, movement.DueDate,
                movement.Debit, movement.Credit, running));
        }

        decimal debit = lines.Sum(l => l.Debit);
        decimal credit = lines.Sum(l => l.Credit);
        return RecordResult<AccountStatementDto>.Ok(new AccountStatementDto(
            accountId, name, account.Currency, from, to, opening, lines, debit, credit, opening + debit - credit, truncated, excluded));
    }

    private static Movement ToMovement(MovementSource source, int order, RecordData record)
    {
        decimal amount = record.Values[source.AmountField]?.GetValue<decimal>() ?? 0m;
        return new Movement(
            source.DocumentType, order, record.Id, Day(record.Values[source.DateField]) ?? default, Text(record.Values[source.NumberField]),
            record.Values.ContainsKey("dueDate") ? Day(record.Values["dueDate"]) : null,
            source.IsDebit ? amount : 0m, source.IsDebit ? 0m : amount);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static DateOnly? Day(JsonNode? node) =>
        Text(node) is { } text && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null;
}

/// <summary>
/// Cari bakiyesinin görünürlüğü: bakiye bütün hareket türlerinden hesaplanır, bu yüzden yalnızca dört türün hepsini ve bölümü açık olan iade
/// türlerini okuyabilen (izin, açık bölüm) ve kayıt kapsamı "tümü" olan kullanıcıya gösterilir; diğerlerine boş döner (kısmi bakiye yanıltıcı
/// olur, gizli veri sızmaz). Kapalı iade bölümünün verisi ekstreye ve bakiyeye girmez, o yüzden izni de aranmaz.
/// </summary>
internal sealed class BalanceVisibility(ICurrentAccess access, IFeatureAccess features)
{
    private static readonly (string Entity, string Permission, bool OptionalSection)[] Types =
    [
        (AccountingModule.Entities.SalesInvoice, AccountingModule.Permissions.SalesInvoicesRead, false),
        (AccountingModule.Entities.PurchaseInvoice, AccountingModule.Permissions.PurchaseInvoicesRead, false),
        (AccountingModule.Entities.Receipt, AccountingModule.Permissions.ReceiptsRead, false),
        (AccountingModule.Entities.Disbursement, AccountingModule.Permissions.DisbursementsRead, false),
        (AccountingModule.Entities.SalesReturn, AccountingModule.Permissions.SalesReturnsRead, true),
        (AccountingModule.Entities.PurchaseReturn, AccountingModule.Permissions.PurchaseReturnsRead, true),
    ];

    private static readonly (string Kind, string Entity, string Permission)[] Refunds =
    [
        (Payment.Kinds.SalesRefund, AccountingModule.Entities.SalesRefund, AccountingModule.Permissions.SalesRefundsRead),
        (Payment.Kinds.PurchaseRefund, AccountingModule.Entities.PurchaseRefund, AccountingModule.Permissions.PurchaseRefundsRead),
    ];

    private bool? visible;

    private IReadOnlyList<string>? unreadableRefunds;

    /// <summary>
    /// Bölümü açık olup çağıranın okuyamadığı para iadesi türleri. Bakiye yalnızca bu türde kaydı olan caride gizlenir (yeni izin, hiç para
    /// iadesi yapılmamış carinin bakiyesini gizlemez).
    /// </summary>
    public async Task<IReadOnlyList<string>> UnreadableRefundKindsAsync(CancellationToken cancellationToken)
    {
        if (unreadableRefunds is { } known)
        {
            return known;
        }

        List<string> kinds = [];
        foreach ((string kind, string entity, string permission) in Refunds)
        {
            if (await features.IsEntityOpenAsync(entity, cancellationToken) && !await access.HasPermissionAsync(permission, cancellationToken))
            {
                kinds.Add(kind);
            }
        }

        return unreadableRefunds = kinds;
    }

    /// <summary>Bölümü kapalı iade ve para iadesi türleri (belgeleri ekstreye ve bakiyeye girmez).</summary>
    public async Task<IReadOnlyList<string>> HiddenKindsAsync(CancellationToken cancellationToken)
    {
        List<string> hidden = [];
        if (!await features.IsEntityOpenAsync(AccountingModule.Entities.SalesReturn, cancellationToken))
        {
            hidden.Add(Invoice.Kinds.SalesReturn);
            hidden.Add(Payment.Kinds.SalesRefund);
        }

        if (!await features.IsEntityOpenAsync(AccountingModule.Entities.PurchaseReturn, cancellationToken))
        {
            hidden.Add(Invoice.Kinds.PurchaseReturn);
            hidden.Add(Payment.Kinds.PurchaseRefund);
        }

        return hidden;
    }

    public async Task<bool> IsVisibleAsync(CancellationToken cancellationToken)
    {
        if (visible is { } known)
        {
            return known;
        }

        bool result = await access.GetScopeAsync(cancellationToken) == RecordScope.All;
        foreach ((string entity, string permission, bool optionalSection) in Types)
        {
            bool open = await features.IsEntityOpenAsync(entity, cancellationToken);
            if (optionalSection && open)
            {
                // İade bölümü açıksa verisi bakiyeye girer: okuma izni de aranır.
                result = result && await access.HasPermissionAsync(permission, cancellationToken);
            }
            else if (!optionalSection)
            {
                result = result && open && await access.HasPermissionAsync(permission, cancellationToken);
            }
        }

        visible = result;
        return result;
    }
}

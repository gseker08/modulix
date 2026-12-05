using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Cari ekstresi ve bakiye (dilim 2). Hareketler: kesilmiş satış faturası ve ödeme borç, tahsilat ve kesinleşmiş alış faturası alacak yazar;
/// taslak ve iptal edilmiş belgeler hareket değildir. Cari, kayıt boru hattıyla okunur: kapsam ve şirket erişimi orada denetlenir; cariyi
/// okuyamayan ekstresini de göremez.
/// </summary>
public interface IAccountStatement
{
    Task<RecordResult<AccountStatementDto>> GetAsync(Guid accountId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken);
}

internal sealed class AccountStatement(IRecordPipeline pipeline, AccountingStoreContext context) : IAccountStatement
{
    public const int MaxLines = 2000;

    private sealed record Movement(string DocumentType, Guid DocumentId, DateOnly Date, string? Number, DateOnly? DueDate, decimal Debit, decimal Credit, DateTimeOffset CreatedAt);

    public async Task<RecordResult<AccountStatementDto>> GetAsync(Guid accountId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(AccountingModule.Entities.Account, accountId), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return RecordResult<AccountStatementDto>.Fail(loaded.Error!);
        }

        Account account = await context.Data.Set<Account>().AsNoTracking().SingleAsync(a => a.Id == accountId, cancellationToken);
        string? name = loaded.Value!.Values["name"]?.GetValue<string>();

        IQueryable<Invoice> invoices = context.Data.Set<Invoice>().AsNoTracking().Where(i => i.AccountId == accountId && i.Status == Invoice.Statuses.Issued);
        IQueryable<Payment> payments = context.Data.Set<Payment>().AsNoTracking().Where(p => p.AccountId == accountId && p.Status == Payment.Statuses.Recorded);

        decimal opening = 0m;
        if (from is { } start)
        {
            opening = await BalanceAsync(invoices.Where(i => i.InvoiceDate < start), payments.Where(p => p.PaymentDate < start), cancellationToken);
            invoices = invoices.Where(i => i.InvoiceDate >= start);
            payments = payments.Where(p => p.PaymentDate >= start);
        }

        if (to is { } end)
        {
            invoices = invoices.Where(i => i.InvoiceDate <= end);
            payments = payments.Where(p => p.PaymentDate <= end);
        }

        List<Movement> movements =
        [
            .. (await invoices.OrderBy(i => i.InvoiceDate).Take(MaxLines + 1)
                .Select(i => new { i.Kind, i.Id, i.InvoiceDate, i.Number, i.SupplierDocumentNo, i.DueDate, i.GrossTotal, i.CreatedAt })
                .ToListAsync(cancellationToken))
                .Select(i => i.Kind == Invoice.Kinds.Sales
                    ? new Movement("sales-invoice", i.Id, i.InvoiceDate, i.Number, i.DueDate, i.GrossTotal, 0m, i.CreatedAt)
                    : new Movement("purchase-invoice", i.Id, i.InvoiceDate, i.SupplierDocumentNo, i.DueDate, 0m, i.GrossTotal, i.CreatedAt)),
            .. (await payments.OrderBy(p => p.PaymentDate).Take(MaxLines + 1)
                .Select(p => new { p.Kind, p.Id, p.PaymentDate, p.Number, p.Amount, p.CreatedAt })
                .ToListAsync(cancellationToken))
                .Select(p => p.Kind == Payment.Kinds.Disbursement
                    ? new Movement("disbursement", p.Id, p.PaymentDate, p.Number, null, p.Amount, 0m, p.CreatedAt)
                    : new Movement("receipt", p.Id, p.PaymentDate, p.Number, null, 0m, p.Amount, p.CreatedAt)),
        ];

        bool truncated = movements.Count > MaxLines;
        decimal running = opening;
        List<AccountStatementLineDto> lines = [];
        foreach (Movement movement in movements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).Take(MaxLines))
        {
            running += movement.Debit - movement.Credit;
            lines.Add(new AccountStatementLineDto(movement.DocumentType, movement.DocumentId, movement.Date, movement.Number, movement.DueDate,
                movement.Debit, movement.Credit, running));
        }

        decimal debit = lines.Sum(l => l.Debit);
        decimal credit = lines.Sum(l => l.Credit);
        return RecordResult<AccountStatementDto>.Ok(new AccountStatementDto(
            accountId, name, account.Currency, from, to, opening, lines, debit, credit, opening + debit - credit, truncated));
    }

    /// <summary>Hareket toplamından bakiye (pozitif: cari bize borçlu).</summary>
    internal static async Task<decimal> BalanceAsync(IQueryable<Invoice> invoices, IQueryable<Payment> payments, CancellationToken cancellationToken)
    {
        decimal sales = await invoices.Where(i => i.Kind == Invoice.Kinds.Sales).SumAsync(i => i.GrossTotal, cancellationToken);
        decimal purchases = await invoices.Where(i => i.Kind == Invoice.Kinds.Purchase).SumAsync(i => i.GrossTotal, cancellationToken);
        decimal disbursements = await payments.Where(p => p.Kind == Payment.Kinds.Disbursement).SumAsync(p => p.Amount, cancellationToken);
        decimal receipts = await payments.Where(p => p.Kind == Payment.Kinds.Receipt).SumAsync(p => p.Amount, cancellationToken);
        return sales + disbursements - receipts - purchases;
    }
}

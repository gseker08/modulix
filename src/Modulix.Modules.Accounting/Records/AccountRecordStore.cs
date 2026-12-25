using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Cari hesaplar (yol haritası M5.1). Firma (ortak taraf) ve şirket oluştururken seçilir, sonra değişmez; bir şirkette bir firmanın para birimi başına
/// tek carisi olur (pasifler de sayılır). Cari müşteri, tedarikçi ya da ikisi birden olmalıdır. Faturası olan carinin para birimi değişmez ve cari silinmez (pasife alınır).
/// </summary>
internal sealed partial class AccountRecordStore(AccountingStoreContext context) : AccountingRecordStore<Account>(context)
{
    public override string EntityKey => AccountingModule.Entities.Account;

    protected override string ReadPermission => AccountingModule.Permissions.AccountsRead;

    protected override string WritePermission => AccountingModule.Permissions.AccountsWrite;

    protected override IReadOnlyList<RecordField<Account>> Fields { get; } =
    [
        Field.Company<Account>(CompanyField, a => a.CompanyId, (a, v) => a.CompanyId = v),
        Field.PartyRef<Account>("partyId", AccountingMessages.Account.PartyNotFound, a => a.PartyId == Guid.Empty ? null : a.PartyId, (a, v) => a.PartyId = v ?? Guid.Empty, required: true, createOnly: true),
        Field.Text<Account>("code", Account.CodeMaxLength, a => a.Code, (a, v) => a.Code = string.IsNullOrEmpty(v) ? null : v, upperCase: true),
        Field.Flag<Account>("isCustomer", a => a.IsCustomer, (a, v) => a.IsCustomer = v),
        Field.Flag<Account>("isSupplier", a => a.IsSupplier, (a, v) => a.IsSupplier = v),
        Field.Text<Account>("currency", 3, a => a.Currency, (a, v) => a.Currency = string.IsNullOrEmpty(v) ? InvoiceRules.LocalCurrency : v, upperCase: true),
        Field.Integer<Account>("paymentTermDays", a => a.PaymentTermDays, (a, v) => a.PaymentTermDays = v ?? 0, 0, Account.MaxPaymentTermDays),
        Field.Decimal<Account>("riskLimit", a => a.RiskLimit, (a, v) => a.RiskLimit = v, 2, 0m, Account.MaxRiskLimit),
        Field.Choice<Account>("status", Account.Statuses.All, a => a.Status, (a, v) => a.Status = v),
        Field.Text<Account>("notes", Account.NotesMaxLength, a => a.Notes, (a, v) => a.Notes = string.IsNullOrEmpty(v) ? null : v),
        Field.Computed<Account>("name", a => a.PartyName),
        Field.Computed<Account>("taxNumber", a => a.PartyTaxNumber),
        Field.Computed<Account>("balance", a => a.Balance is { } balance ? JsonValue.Create(balance) : null),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Account>> Filters { get; } = new Dictionary<string, RecordFilter<Account>>
    {
        ["status"] = (q, v) => Account.Statuses.All.Contains(v) ? q.Where(a => a.Status == v) : null,
        ["partyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(a => a.PartyId == id) : null,
        ["role"] = (q, v) => v switch
        {
            "customer" => q.Where(a => a.IsCustomer),
            "supplier" => q.Where(a => a.IsSupplier),
            _ => null,
        },
    };

    protected override IOrderedQueryable<Account> Order(IQueryable<Account> source) => source.OrderBy(a => a.Code == null).ThenBy(a => a.Code).ThenBy(a => a.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("code", "currency", "createdAt");

    protected override IOrderedQueryable<Account> Order(IQueryable<Account> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "code" => By(source, a => a.Code, desc),
            "currency" => By(source, a => a.Currency, desc),
            "createdAt" => By(source, a => a.CreatedAt, desc),
            _ => Order(source),
        };
    }

    // Firma ünvanı, vergi numarası ve cari koduyla aranır.
    protected override IQueryable<Account> Search(IQueryable<Account> source, string term)
    {
        IQueryable<Guid> parties = Context.Data.Set<Party>().AsNoTracking()
            .Where(p => p.Name.Contains(term) || (p.TaxNumber != null && p.TaxNumber.Contains(term)))
            .Select(p => p.Id);
        return source.Where(a => parties.Contains(a.PartyId) || (a.Code != null && a.Code.Contains(term)));
    }

    protected override async Task DecorateAsync(IReadOnlyList<Account> entities, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. entities.Select(a => a.PartyId).Distinct()];
        Dictionary<Guid, (string Name, string? TaxNumber)> parties = await Context.Data.Set<Party>().AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => (p.Name, p.TaxNumber), cancellationToken);
        foreach (Account account in entities)
        {
            if (parties.TryGetValue(account.PartyId, out (string Name, string? TaxNumber) party))
            {
                (account.PartyName, account.PartyTaxNumber) = party;
            }
        }

        await DecorateBalancesAsync(entities, cancellationToken);
    }

    /// <summary>
    /// Cari bakiyeleri (kesilmiş faturalar ve kayıtlı tahsilat/ödemeler; pozitif: cari bize borçlu) sayfadaki cariler için toplu hesaplanır;
    /// yalnızca bütün hareket türlerini okuyabilen ve kapsamı "tümü" olan kullanıcıya (<see cref="BalanceVisibility"/>).
    /// </summary>
    private async Task DecorateBalancesAsync(IReadOnlyList<Account> entities, CancellationToken cancellationToken)
    {
        // Bakiye bütün hareket türlerinden toplanır; türlerden birini göremeyen kullanıcıya gösterilmez (sızıntı ve yanıltıcı kısmi bakiye yok).
        if (entities.Count == 0 || Context.CurrentUserId is null || !await Context.Balances.IsVisibleAsync(cancellationToken))
        {
            return;
        }

        List<Guid> ids = [.. entities.Select(a => a.Id)];

        // Kapalı iade bölümünün belgeleri ekstreye girmez; bakiye de onları saymaz (bakiye = ekstre toplamı).
        List<string> hiddenKinds = [.. await Context.Balances.HiddenKindsAsync(cancellationToken)];
        List<BalanceRow> invoices = await Context.Data.Set<Invoice>().AsNoTracking()
            .Where(i => ids.Contains(i.AccountId) && i.Status == Invoice.Statuses.Issued && !hiddenKinds.Contains(i.Kind))
            .GroupBy(i => new { i.AccountId, i.Kind })
            .Select(g => new BalanceRow(g.Key.AccountId, g.Key.Kind, g.Sum(i => i.GrossTotal)))
            .ToListAsync(cancellationToken);
        List<BalanceRow> payments = await Context.Data.Set<Payment>().AsNoTracking()
            .Where(p => ids.Contains(p.AccountId) && p.Status == Payment.Statuses.Recorded && !hiddenKinds.Contains(p.Kind))
            .GroupBy(p => new { p.AccountId, p.Kind })
            .Select(g => new BalanceRow(g.Key.AccountId, g.Key.Kind, g.Sum(p => p.Amount)))
            .ToListAsync(cancellationToken);
        // Para iadesi okuma izni yalnızca carinin o türde kaydı varsa aranır: yoksa bakiye eksiksizdir.
        IReadOnlyList<string> unreadable = await Context.Balances.UnreadableRefundKindsAsync(cancellationToken);
        foreach (Account account in entities)
        {
            if (payments.Any(r => r.AccountId == account.Id && unreadable.Contains(r.Kind)))
            {
                continue;
            }

            decimal balance = 0m;
            foreach (BalanceRow row in invoices.Where(r => r.AccountId == account.Id))
            {
                // İşaret ekstreyle aynı yardımcıdan gelir (bakiye = ekstre toplamı): satış +, alış −, satıştan iade −, alıştan iade +.
                balance += InvoiceRules.BalanceSign(row.Kind) * row.Total;
            }

            foreach (BalanceRow row in payments.Where(r => r.AccountId == account.Id))
            {
                balance += Payment.Kinds.IsMoneyOut(row.Kind) ? row.Total : -row.Total;
            }

            account.Balance = balance;
        }
    }

    protected override async Task AppliedAsync(Account entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        if (!entity.IsCustomer && !entity.IsSupplier)
        {
            errors.Add(new RecordFieldError("isCustomer", AccountingMessages.Account.RoleRequired));
        }

        if (!CurrencyPattern().IsMatch(entity.Currency))
        {
            errors.Add(new RecordFieldError("currency", ServerMessages.Validation.Currency));
        }
        else if (!isNew && values.ContainsKey("currency")
            && (await Context.Data.Set<Invoice>().AsNoTracking().AnyAsync(i => i.AccountId == entity.Id && i.Currency != entity.Currency, cancellationToken)
                || await Context.Data.Set<Payment>().AsNoTracking().AnyAsync(p => p.AccountId == entity.Id && p.Currency != entity.Currency, cancellationToken)))
        {
            errors.Add(new RecordFieldError("currency", AccountingMessages.Account.CurrencyLocked));
        }

        // Firma + şirket + para birimi tekildir; güncellemede yalnızca para birimi gönderilirse denetlenir.
        if ((isNew || values.ContainsKey("currency")) && await Context.Data.Set<Account>().AsNoTracking()
                .AnyAsync(a => a.Id != entity.Id && a.CompanyId == entity.CompanyId && a.PartyId == entity.PartyId && a.Currency == entity.Currency, cancellationToken))
        {
            errors.Add(new RecordFieldError(isNew ? "partyId" : "currency", AccountingMessages.Account.PartyTaken(entity.Currency)));
        }

        if (entity.Code is { } code && await Context.Data.Set<Account>().AsNoTracking()
                .AnyAsync(a => a.Id != entity.Id && a.CompanyId == entity.CompanyId && a.Code == code, cancellationToken))
        {
            errors.Add(new RecordFieldError("code", AccountingMessages.Account.CodeTaken));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(Account entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<Invoice>().AsNoTracking().AnyAsync(i => i.AccountId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(AccountingMessages.Account.NoDelete);
        }

        if (await Context.Data.Set<Payment>().AsNoTracking().AnyAsync(p => p.AccountId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(AccountingMessages.Account.HasPaymentsNoDelete);
        }

        if (await Context.Data.Set<JournalLine>().AsNoTracking().AnyAsync(l => l.AccountId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(AccountingMessages.Account.HasJournalNoDelete);
        }
    }

    private sealed record BalanceRow(Guid AccountId, string Kind, decimal Total);

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyPattern();
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Fiş kesinleştirme ve ters kayıt adımları (elle ve otomatik fiş ortak). Numara şirket başına yıllık seriden (<c>YF</c>), çağıranın işlemi içinde
/// ve en son alınır; işlem geri alınırsa numara da geri döner.
/// </summary>
internal static class JournalPoster
{
    public static void Total(JournalEntry entry)
    {
        entry.TotalDebit = entry.Lines.Sum(l => l.Debit);
        entry.TotalCredit = entry.Lines.Sum(l => l.Credit);
    }

    /// <summary>Satır hesapları fişin şirketinde, etkin ve hareket görebilir olmalı.</summary>
    public static async Task EnsurePostableAsync(AccountingStoreContext store, JournalEntry entry, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. entry.Lines.Select(l => l.LedgerAccountId).Distinct()];
        Guid companyId = entry.CompanyId;
        List<LedgerAccount> accounts = await store.Data.Set<LedgerAccount>().AsNoTracking()
            .Where(a => ids.Contains(a.Id) && a.CompanyId == companyId)
            .ToListAsync(cancellationToken);
        if (accounts.Count != ids.Count)
        {
            throw new RecordValidationException([new RecordFieldError(JournalLines.Name, AccountingMessages.Journal.LineAccountInvalid)]);
        }

        if (accounts.Any(a => !a.AllowsPosting || a.Status != LedgerAccount.Statuses.Active))
        {
            throw new RecordValidationException([new RecordFieldError(JournalLines.Name, AccountingMessages.Journal.LineAccountNotPostable)]);
        }
    }

    /// <summary>Fişi kesinleştirir: durum, zaman, kullanıcı ve en son numara.</summary>
    public static async Task PostAsync(AccountingStoreContext store, JournalEntry entry, CancellationToken cancellationToken)
    {
        Total(entry);
        entry.Status = JournalEntry.Statuses.Posted;
        entry.PostedAt = DateTimeOffset.UtcNow;
        entry.PostedBy = store.CurrentUserId;
        entry.Number = await store.Numbers.NextAsync(AccountingModule.JournalNumberSeries, cancellationToken: cancellationToken, companyId: entry.CompanyId);
    }

    /// <summary>
    /// Ters kayıt: satırları borç/alacak yer değiştirerek yeni bir kesinleşmiş fişe yazar (tarih: <paramref name="entryDate"/>, verilmezse bugün) ve asıl
    /// fişi "ters kaydı alındı" yapar.
    /// Hesap pasife alınmış olsa da ters kayıt yapılır (asıl kaydı sıfırlamak her zaman mümkün olmalı).
    /// </summary>
    public static async Task<JournalEntry> ReverseAsync(
        AccountingStoreContext store, JournalEntry original, string reason, CancellationToken cancellationToken, DateOnly? entryDate = null)
    {
        DateOnly date = entryDate ?? (await store.Clock.GetAsync(cancellationToken)).Today;
        JournalEntry reversal = new()
        {
            CompanyId = original.CompanyId,
            CreatedBy = store.CurrentUserId,
            UpdatedBy = store.CurrentUserId,
            EntryDate = date,
            Description = original.Description,
            Source = JournalEntry.Sources.Reversal,
            SourceId = original.SourceId,
            SourceNumber = original.Number,
            ReversalOfId = original.Id,
        };
        int position = 1;
        foreach (JournalLine line in original.Lines.OrderBy(l => l.Position))
        {
            reversal.Lines.Add(new JournalLine
            {
                CompanyId = reversal.CompanyId,
                JournalEntryId = reversal.Id,
                Position = position++,
                LedgerAccountId = line.LedgerAccountId,
                Debit = line.Credit,
                Credit = line.Debit,
                Description = line.Description,
                AccountId = line.AccountId,
            });
        }

        original.Status = JournalEntry.Statuses.Reversed;
        original.ReversedById = reversal.Id;
        original.ReverseReason = reason;
        await PostAsync(store, reversal, cancellationToken);
        store.Data.Set<JournalEntry>().Add(reversal);
        return reversal;
    }
}

/// <summary>Otomatik fiş satırı: hesap kodu (eşlemeden), borç, alacak ve isteğe bağlı cari.</summary>
internal sealed record AutoLine(string Code, decimal Debit, decimal Credit, Guid? AccountId = null);

/// <summary>
/// Faturadan, tahsilattan ve ödemeden otomatik yevmiye fişi (dilim 3). Kaynak belgenin iş akışı adımında, aynı işlem içinde yazılır; belge
/// kaydedilemezse fiş de yazılmaz. Çalışma koşulu: "otomatik fiş" ayarı açık, genel muhasebe bölümü açık ve belgenin şirketinde hesap planı
/// yüklü. Eşlenen hesap yoksa (ya da pasif/grup hesabıysa) belge açık bir doğrulama hatasıyla durur. İptal edilen belgenin otomatik fişi
/// (ayar sonradan kapatılmış olsa da) ters kayıtla sıfırlanır. Tutarlar TRY'dir: faturada kesim kuru, dövizli tahsilat/ödemede belge tarihinin
/// fatura kuru kullanılır.
/// </summary>
internal sealed class AutoJournal(IServiceProvider services)
{
    public const string ErrorField = "journal";

    public async Task InvoiceIssuedAsync(AccountingStoreContext store, Invoice invoice, CancellationToken cancellationToken)
    {
        if (await MappingAsync(store, invoice.CompanyId, cancellationToken) is not { } map)
        {
            return;
        }

        decimal gross = invoice.GrossTotalLocal ?? invoice.GrossTotal;
        decimal net = invoice.ExchangeRate is { } rate ? InvoiceCalculator.ToLocal(invoice.NetTotal, rate) : invoice.NetTotal;
        decimal tax = gross - net;
        if (tax < 0m)
        {
            // Yuvarlama artığı: net karşılığı genel toplamı aşamaz (fiş denk ve satırlar pozitif kalır).
            (net, tax) = (gross, 0m);
        }
        bool purchase = invoice.Kind == Invoice.Kinds.Purchase;
        List<AutoLine> lines = purchase
            ? [new(map.Purchase, net, 0m), new(map.PurchaseTax, tax, 0m), new(map.Payable, 0m, gross, invoice.AccountId)]
            : [new(map.Receivable, gross, 0m, invoice.AccountId), new(map.Sales, 0m, net), new(map.SalesTax, 0m, tax)];
        await WriteAsync(store, invoice.CompanyId, invoice.InvoiceDate, purchase ? JournalEntry.Sources.PurchaseInvoice : JournalEntry.Sources.SalesInvoice,
            invoice.Id, purchase ? invoice.SupplierDocumentNo : invoice.Number, invoice.AccountName, lines, cancellationToken);
    }

    /// <summary>
    /// İade faturasından fiş (dilim 4). Satıştan iade: Borç satıştan iadeler (610, net) + Borç hesaplanan KDV / Alacak alıcılar (brüt, cari bağlı).
    /// Alıştan iade: Borç satıcılar (brüt, cari bağlı) / Alacak alışlar (net) + Alacak indirilecek KDV. Net ve KDV yuvarlaması fatura kesimiyle aynıdır
    /// (TRY karşılığı; net karşılığı genel toplamı aşamaz). Bilinmeyen tür açık hatadır.
    /// </summary>
    public async Task ReturnIssuedAsync(AccountingStoreContext store, Invoice invoice, CancellationToken cancellationToken)
    {
        bool salesReturn = invoice.Kind switch
        {
            Invoice.Kinds.SalesReturn => true,
            Invoice.Kinds.PurchaseReturn => false,
            _ => throw new ArgumentOutOfRangeException(nameof(invoice), invoice.Kind, "İade fişi yalnızca iade türleri içindir."),
        };
        if (await MappingAsync(store, invoice.CompanyId, cancellationToken) is not { } map)
        {
            return;
        }

        decimal gross = invoice.GrossTotalLocal ?? invoice.GrossTotal;
        decimal net = invoice.ExchangeRate is { } rate ? InvoiceCalculator.ToLocal(invoice.NetTotal, rate) : invoice.NetTotal;
        decimal tax = gross - net;
        if (tax < 0m)
        {
            (net, tax) = (gross, 0m);
        }

        List<AutoLine> lines;
        if (salesReturn)
        {
            ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
            string salesReturnCode = (await settings.GetValueAsync(AccountingModule.SettingKeys.MapSalesReturn, cancellationToken)).Trim() is { Length: > 0 } code
                ? code
                : DefaultSalesReturnAccount;
            lines = [new(salesReturnCode, net, 0m), new(map.SalesTax, tax, 0m), new(map.Receivable, 0m, gross, invoice.AccountId)];
        }
        else
        {
            lines = [new(map.Payable, gross, 0m, invoice.AccountId), new(map.Purchase, 0m, net), new(map.PurchaseTax, 0m, tax)];
        }

        await WriteAsync(store, invoice.CompanyId, invoice.InvoiceDate, salesReturn ? JournalEntry.Sources.SalesReturn : JournalEntry.Sources.PurchaseReturn,
            invoice.Id, salesReturn ? invoice.SupplierDocumentNo : invoice.Number, invoice.AccountName, lines, cancellationToken);
    }

    /// <summary>Satıştan iade hesabı eşlemesi boşsa kullanılan Tekdüzen varsayılanı.</summary>
    public const string DefaultSalesReturnAccount = "610";

    /// <summary>Kur farkı kârı/zararı eşlemesi boşsa kullanılan Tekdüzen varsayılanları.</summary>
    public const string DefaultFxGainAccount = "646";

    public const string DefaultFxLossAccount = "656";

    /// <summary><paramref name="assignNumber"/> belge numarasını bütün fiş denetimleri geçtikten sonra verir (başarısız kayıt numara harcamaz).</summary>
    public async Task PaymentRecordedAsync(
        AccountingStoreContext store, Payment payment, Func<CancellationToken, Task<string>> assignNumber, CancellationToken cancellationToken)
    {
        if (await MappingAsync(store, payment.CompanyId, cancellationToken) is not { } map)
        {
            return;
        }

        bool moneyOut = Payment.Kinds.IsMoneyOut(payment.Kind);
        bool supplierSide = Payment.Kinds.IsSupplierSide(payment.Kind);
        decimal amount = payment.Amount;
        decimal counterpart = amount;
        decimal fxNet = 0m;
        if (payment.Currency != InvoiceRules.LocalCurrency)
        {
            ExchangeRateQuote? quote = await store.Rates.FindForInvoiceAsync(payment.Currency, InvoiceRules.LocalCurrency, payment.PaymentDate, cancellationToken)
                ?? throw new RecordValidationException([new RecordFieldError(ErrorField, AccountingMessages.Journal.AutoNoExchangeRate(payment.Currency))]);
            List<PaymentAllocation> allocations = [.. payment.Allocations];
            RealizedFxResult fx = RealizedFxCalculator.Calculate(
                payment.Amount, quote.Rate, [.. allocations.Select(a => new FxAllocationInput(a.Amount, a.InvoiceExchangeRate))], moneyOut);
            amount = fx.Bank;
            counterpart = fx.Counterpart;
            fxNet = fx.Net;
            payment.ExchangeRate = quote.Rate;
            payment.ExchangeRateDate = payment.PaymentDate;
            for (int i = 0; i < allocations.Count; i++)
            {
                allocations[i].FxDifferenceLocal = fx.AllocationDifferences[i];
            }
        }

        // Yön paranın çıkıp çıkmadığından, cari hesabı (120/320) tedarikçi tarafı olup olmadığından gelir.
        string cash = map.CashAccountFor(payment.Method, moneyOut);
        string counter = supplierSide ? map.Payable : map.Receivable;
        List<AutoLine> lines = moneyOut
            ? [new(counter, counterpart, 0m, payment.AccountId), new(cash, 0m, amount)]
            : [new(cash, amount, 0m), new(counter, 0m, counterpart, payment.AccountId)];
        if (fxNet != 0m)
        {
            ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
            string gainCode = (await settings.GetValueAsync(AccountingModule.SettingKeys.MapFxGain, cancellationToken)).Trim() is { Length: > 0 } g ? g : DefaultFxGainAccount;
            string lossCode = (await settings.GetValueAsync(AccountingModule.SettingKeys.MapFxLoss, cancellationToken)).Trim() is { Length: > 0 } l ? l : DefaultFxLossAccount;
            lines.Add(fxNet > 0m ? new AutoLine(gainCode, 0m, fxNet) : new AutoLine(lossCode, -fxNet, 0m));
        }

        await WriteAsync(store, payment.CompanyId, payment.PaymentDate, JournalEntry.Sources.OfPayment(payment.Kind),
            payment.Id, payment.Number, payment.AccountName, lines, cancellationToken, assignNumber);
    }

    /// <summary>İptal edilen belgenin kesinleşmiş otomatik fişlerini ters kayıtla sıfırlar (fiş yoksa bir şey yapmaz).</summary>
    public async Task SourceCancelledAsync(AccountingStoreContext store, string source, Guid sourceId, string reason, CancellationToken cancellationToken)
    {
        List<JournalEntry> entries = await store.Data.Set<JournalEntry>().Include(e => e.Lines)
            .Where(e => e.Source == source && e.SourceId == sourceId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null)
            .ToListAsync(cancellationToken);
        foreach (JournalEntry entry in entries)
        {
            await JournalPoster.ReverseAsync(store, entry, reason, cancellationToken);
            entry.UpdatedBy = store.CurrentUserId;
            entry.Touch();
        }
    }

    /// <summary>Otomatik fiş bu şirkette çalışır mı? Ayar açık, genel muhasebe bölümü açık ve şirkette hesap planı yüklü olmalı.</summary>
    internal async Task<bool> IsActiveAsync(AccountingStoreContext store, Guid companyId, CancellationToken cancellationToken)
    {
        ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
        return string.Equals(await settings.GetValueAsync(AccountingModule.SettingKeys.AutoPost, cancellationToken), "true", StringComparison.OrdinalIgnoreCase)
            && await services.GetRequiredService<IFeatureAccess>().IsFeatureOpenAsync(AccountingModule.Features.GeneralLedger, cancellationToken)
            && await store.Data.Set<LedgerAccount>().AsNoTracking().AnyAsync(a => a.CompanyId == companyId, cancellationToken);
    }

    /// <summary>Otomatik fiş bu şirkette çalışır mı? Çalışıyorsa eşlemeler; değilse null.</summary>
    private async Task<JournalMapping?> MappingAsync(AccountingStoreContext store, Guid companyId, CancellationToken cancellationToken)
    {
        if (!await IsActiveAsync(store, companyId, cancellationToken))
        {
            return null;
        }

        ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
        async Task<string> CodeAsync(string key, string fallback) =>
            (await settings.GetValueAsync(key, cancellationToken)).Trim() is { Length: > 0 } code ? code : fallback;

        JournalMapping d = JournalMapping.Default;
        return new JournalMapping(
            await CodeAsync(AccountingModule.SettingKeys.MapReceivable, d.Receivable),
            await CodeAsync(AccountingModule.SettingKeys.MapSales, d.Sales),
            await CodeAsync(AccountingModule.SettingKeys.MapSalesTax, d.SalesTax),
            await CodeAsync(AccountingModule.SettingKeys.MapPayable, d.Payable),
            await CodeAsync(AccountingModule.SettingKeys.MapPurchase, d.Purchase),
            await CodeAsync(AccountingModule.SettingKeys.MapPurchaseTax, d.PurchaseTax),
            await CodeAsync(AccountingModule.SettingKeys.MapCash, d.Cash),
            await CodeAsync(AccountingModule.SettingKeys.MapBank, d.Bank),
            await CodeAsync(AccountingModule.SettingKeys.MapCard, d.Card),
            await CodeAsync(AccountingModule.SettingKeys.MapCheckReceived, d.CheckReceived),
            await CodeAsync(AccountingModule.SettingKeys.MapCheckGiven, d.CheckGiven),
            await CodeAsync(AccountingModule.SettingKeys.MapOther, d.Other));
    }

    internal static async Task<JournalEntry?> WriteAsync(
        AccountingStoreContext store, Guid companyId, DateOnly date, string source, Guid sourceId, string? sourceNumber, string? accountName,
        IReadOnlyList<AutoLine> lines, CancellationToken cancellationToken, Func<CancellationToken, Task<string>>? assignSourceNumber = null)
    {
        List<AutoLine> used = [.. lines.Where(l => l.Debit != 0m || l.Credit != 0m)];
        if (used.Count < 2)
        {
            return null;
        }

        List<string> codes = [.. used.Select(l => l.Code).Distinct()];
        Dictionary<string, Guid> accounts = await store.Data.Set<LedgerAccount>().AsNoTracking()
            .Where(a => a.CompanyId == companyId && codes.Contains(a.Code) && a.AllowsPosting && a.Status == LedgerAccount.Statuses.Active)
            .ToDictionaryAsync(a => a.Code, a => a.Id, cancellationToken);
        if (codes.FirstOrDefault(c => !accounts.ContainsKey(c)) is { } missing)
        {
            throw new RecordValidationException([new RecordFieldError(ErrorField, AccountingMessages.Journal.AutoAccountMissing(missing))]);
        }

        // Hesaplar doğrulandı: belge numarası artık alınabilir.
        if (assignSourceNumber is not null)
        {
            sourceNumber = await assignSourceNumber(cancellationToken);
        }

        JournalEntry entry = new()
        {
            CompanyId = companyId,
            CreatedBy = store.CurrentUserId,
            UpdatedBy = store.CurrentUserId,
            EntryDate = date,
            Description = string.Join(" · ", new[] { sourceNumber, accountName }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } text
                ? text[..Math.Min(text.Length, JournalEntry.DescriptionMaxLength)]
                : null,
            Source = source,
            SourceId = sourceId,
            SourceNumber = sourceNumber,
        };
        int position = 1;
        foreach (AutoLine line in used)
        {
            entry.Lines.Add(new JournalLine
            {
                CompanyId = companyId,
                JournalEntryId = entry.Id,
                Position = position++,
                LedgerAccountId = accounts[line.Code],
                Debit = line.Debit,
                Credit = line.Credit,
                AccountId = line.AccountId,
            });
        }

        await JournalPoster.PostAsync(store, entry, cancellationToken);
        store.Data.Set<JournalEntry>().Add(entry);
        return entry;
    }
}

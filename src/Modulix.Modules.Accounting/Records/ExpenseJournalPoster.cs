using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Masraf fişi (İK, sefer, filo sözleşmesi). Çağıranın işlemi içinde, kaydetmeden yazar. Koşul sağlanmıyorsa (modül yazılamıyor, genel muhasebe ya da
/// otomatik fiş kapalı, kaynak ayarı kapalı, TRY dışı, tutar yok, şirket ya da hesap planı yok) <c>Skipped</c>; tutar tutarsızsa ya da eşlenen hesap
/// kullanılamıyorsa <c>Failed</c> döner. Fiş: borç gider (KDV hariç) ve indirilecek KDV; alacak karşı hesap (brüt).
/// </summary>
internal sealed class ExpenseJournalPoster(
    AccountingStoreContext store, IModuleWriteAccess writeAccess, ITenantContextAccessor tenant, IServiceProvider services)
    : IExpenseJournalPoster
{
    public async Task<ExpenseJournalResult> PostAsync(ExpenseJournalRequest request, CancellationToken cancellationToken)
    {
        if (!await IsWritableAsync(cancellationToken))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedModule);
        }

        // Geçerli fiş başka tutar ya da tarihle duruyorsa (ör. tutar muhasebe yazılamıyorken silinmiş, ters kayıt atlanmış) eskisi terslenir, yenisi yazılır.
        bool stale = await store.Data.Set<JournalEntry>().AsNoTracking().AnyAsync(
            e => e.Source == request.Source && e.SourceId == request.SourceId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null
                && (e.TotalDebit != request.GrossAmount || e.EntryDate != request.EntryDate),
            cancellationToken);
        if (stale)
        {
            await ReverseEntriesAsync(request.Source, request.SourceId, AccountingMessages.Journal.ExpenseReplaced.Text, cancellationToken);
            return await WriteAsync(request, checkExisting: false, cancellationToken);
        }

        return await WriteAsync(request, checkExisting: true, cancellationToken);
    }

    public async Task<ExpenseJournalResult> PostPaymentAsync(ExpensePaymentJournalRequest request, CancellationToken cancellationToken)
    {
        if (request.Source != ExpenseJournalSources.HrExpense)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Source, "Ödeme fişi desteklenmeyen masraf kaynağı.");
        }

        if (!await IsWritableAsync(cancellationToken))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedModule);
        }

        if (!await services.GetRequiredService<IFeatureAccess>().IsFeatureOpenAsync(AccountingModule.Features.GeneralLedger, cancellationToken))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedLedgerClosed);
        }

        // Kaynak ayarı, para birimi ve şirket denetlenmez: tahakkuk yazılmışsa borç kapatılır.
        ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
        if (!string.Equals(await settings.GetValueAsync(AccountingModule.SettingKeys.AutoPost, cancellationToken), "true", StringComparison.OrdinalIgnoreCase))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedAutoPostOff);
        }

        JournalEntry? accrual = await store.Data.Set<JournalEntry>().AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(
            e => e.Source == request.Source && e.SourceId == request.SourceId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null,
            cancellationToken);
        if (accrual is null)
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedNoAccrual);
        }

        JournalEntry? existing = await store.Data.Set<JournalEntry>().AsNoTracking().FirstOrDefaultAsync(
            e => e.Source == JournalEntry.Sources.HrExpensePayment && e.SourceId == request.SourceId && e.Status == JournalEntry.Statuses.Posted
                && e.ReversalOfId == null,
            cancellationToken);
        if (existing is not null)
        {
            return ExpenseJournalResult.Posted(existing.Id, existing.Number);
        }

        // Borç hesabı ve tutar güncel eşlemeden değil, tahakkuk fişinin alacak satırından okunur.
        JournalLine credit = accrual.Lines.Single(l => l.Credit > 0m);
        string payable = await store.Data.Set<LedgerAccount>().AsNoTracking().Where(a => a.Id == credit.LedgerAccountId)
            .Select(a => a.Code).SingleAsync(cancellationToken);
        (string moneyKey, string moneyDefault) = request.Method == "cash"
            ? (AccountingModule.SettingKeys.MapCash, "100")
            : (AccountingModule.SettingKeys.MapBank, "102");
        string money = (await settings.GetValueAsync(moneyKey, cancellationToken)).Trim() is { Length: > 0 } code ? code : moneyDefault;

        try
        {
            JournalEntry? entry = await AutoJournal.WriteAsync(
                store, accrual.CompanyId, request.PaymentDate, JournalEntry.Sources.HrExpensePayment, request.SourceId, null,
                AccountingMessages.Journal.ExpensePaymentDescription.Text,
                [new(payable, credit.Credit, 0m), new(money, 0m, credit.Credit)], cancellationToken);
            return entry is null
                ? Skip(AccountingMessages.Journal.ExpenseSkippedZero)
                : ExpenseJournalResult.Posted(entry.Id, entry.Number);
        }
        catch (RecordValidationException ex)
        {
            return ExpenseJournalResult.Failed(AutoJournal.ErrorField, ex.Errors[0].Message, ex.Errors[0].MessageKey, ex.Errors[0].MessageArgs);
        }
    }

    public async Task<ExpenseJournalResult> ReplaceAsync(ExpenseJournalRequest request, CancellationToken cancellationToken)
    {
        if (!await IsWritableAsync(cancellationToken))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedModule);
        }

        // Hiç fişi olmamış kayda (özellikten önce girilmiş ya da fişi atlanmış) değişiklikle geriye dönük fiş yazılmaz.
        bool everWritten = await store.Data.Set<JournalEntry>().AsNoTracking()
            .AnyAsync(e => e.Source == request.Source && e.SourceId == request.SourceId && e.ReversalOfId == null, cancellationToken);
        if (!everWritten)
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedNoPrior);
        }

        await ReverseEntriesAsync(request.Source, request.SourceId, AccountingMessages.Journal.ExpenseReplaced.Text, cancellationToken);

        // Ters kayıt henüz kaydedilmedi: "geçerli fiş var mı" sorgusu onu göremeyeceği için yapılmaz.
        return await WriteAsync(request, checkExisting: false, cancellationToken);
    }

    public async Task<ExpenseJournalResult> ReverseAsync(string source, Guid sourceId, string reason, CancellationToken cancellationToken)
    {
        if (!await IsWritableAsync(cancellationToken))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedModule);
        }

        // Ters kayıt otomatik fiş ayarı sonradan kapatılmış olsa da yazılır.
        JournalEntry? reversal = await ReverseEntriesAsync(source, sourceId, reason, cancellationToken);
        return reversal is null
            ? Skip(AccountingMessages.Journal.ExpenseNothingToReverse)
            : ExpenseJournalResult.Posted(reversal.Id, reversal.Number);
    }

    private async Task<bool> IsWritableAsync(CancellationToken cancellationToken) =>
        tenant.Current is { } current && await writeAccess.IsWritableAsync(current.TenantId, AccountingModule.ModuleKey, cancellationToken);

    private async Task<ExpenseJournalResult> WriteAsync(ExpenseJournalRequest request, bool checkExisting, CancellationToken cancellationToken)
    {
        (string sourceKey, string expenseKey, string expenseDefault, string counterKey, string counterDefault) = request.Source switch
        {
            ExpenseJournalSources.HrExpense => (AccountingModule.SettingKeys.ExpenseHr,
                AccountingModule.SettingKeys.MapExpenseHr, "770", AccountingModule.SettingKeys.MapExpenseHrCounter, "335"),
            ExpenseJournalSources.TripExpense => (AccountingModule.SettingKeys.ExpenseTrip,
                AccountingModule.SettingKeys.MapExpenseTrip, "740", AccountingModule.SettingKeys.MapExpenseTripCounter, "336"),
            ExpenseJournalSources.FleetMaintenance => (AccountingModule.SettingKeys.ExpenseFleet,
                AccountingModule.SettingKeys.MapExpenseFleet, "740", AccountingModule.SettingKeys.MapExpenseFleetCounter, "320"),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Source, "Bilinmeyen masraf kaynağı."),
        };

        if (!await services.GetRequiredService<IFeatureAccess>().IsFeatureOpenAsync(AccountingModule.Features.GeneralLedger, cancellationToken))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedLedgerClosed);
        }

        ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
        async Task<bool> IsOnAsync(string key) =>
            string.Equals(await settings.GetValueAsync(key, cancellationToken), "true", StringComparison.OrdinalIgnoreCase);

        if (!await IsOnAsync(AccountingModule.SettingKeys.AutoPost))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedAutoPostOff);
        }

        if (!await IsOnAsync(sourceKey))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedSourceOff);
        }

        if (!string.Equals(request.Currency, InvoiceRules.LocalCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedCurrency);
        }

        if (request.GrossAmount == 0m)
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedZero);
        }

        List<Guid> charted = await store.Data.Set<LedgerAccount>().AsNoTracking().Select(a => a.CompanyId).Distinct().ToListAsync(cancellationToken);
        Guid companyId;
        if (request.CompanyId is { } requested)
        {
            if (!charted.Contains(requested))
            {
                return Skip(AccountingMessages.Journal.ExpenseSkippedNoChart);
            }

            companyId = requested;
        }
        else if (charted.Count == 1)
        {
            companyId = charted[0];
        }
        else if (charted.Count == 0)
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedNoChart);
        }
        else if (Guid.TryParse(await settings.GetValueAsync(AccountingModule.SettingKeys.ExpenseCompany, cancellationToken), out Guid chosen)
            && charted.Contains(chosen))
        {
            companyId = chosen;
        }
        else
        {
            return Skip(AccountingMessages.Journal.ExpenseSkippedNoCompany);
        }

        // Aynı kayıt için kesinleşmiş ve ters kaydı alınmamış fiş varsa ikincisi yazılmaz.
        if (checkExisting)
        {
            JournalEntry? existing = await store.Data.Set<JournalEntry>().AsNoTracking().FirstOrDefaultAsync(
                e => e.Source == request.Source && e.SourceId == request.SourceId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null,
                cancellationToken);
            if (existing is not null)
            {
                return ExpenseJournalResult.Posted(existing.Id, existing.Number);
            }
        }

        decimal vat = request.VatAmount ?? 0m;
        if (request.GrossAmount < 0m || vat < 0m || vat > request.GrossAmount)
        {
            return Fail(AccountingMessages.Journal.ExpenseAmountInvalid);
        }

        async Task<string> CodeAsync(string key, string fallback) =>
            (await settings.GetValueAsync(key, cancellationToken)).Trim() is { Length: > 0 } code ? code : fallback;

        IReadOnlyList<AutoLine> lines = Lines(
            request,
            await CodeAsync(expenseKey, expenseDefault),
            await CodeAsync(AccountingModule.SettingKeys.MapPurchaseTax, JournalMapping.Default.PurchaseTax),
            await CodeAsync(counterKey, counterDefault));

        try
        {
            // Açıklamaya yalnızca belge numarası gider (kişi adı ya da kayıt başlığı yazılmaz).
            JournalEntry? entry = await AutoJournal.WriteAsync(
                store, companyId, request.EntryDate, request.Source, request.SourceId, request.SourceNumber, null, lines, cancellationToken);
            return entry is null
                ? Skip(AccountingMessages.Journal.ExpenseSkippedZero)
                : ExpenseJournalResult.Posted(entry.Id, entry.Number);
        }
        catch (RecordValidationException ex)
        {
            return ExpenseJournalResult.Failed(AutoJournal.ErrorField, ex.Errors[0].Message, ex.Errors[0].MessageKey, ex.Errors[0].MessageArgs);
        }
    }

    /// <summary>Kaydın geçerli fişlerini asıl fiş tarihiyle tersler; son ters fişi (yoksa null) döndürür.</summary>
    private async Task<JournalEntry?> ReverseEntriesAsync(string source, Guid sourceId, string reason, CancellationToken cancellationToken)
    {
        List<JournalEntry> entries = await store.Data.Set<JournalEntry>().Include(e => e.Lines)
            .Where(e => e.Source == source && e.SourceId == sourceId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null)
            .ToListAsync(cancellationToken);
        string text = reason.Length > JournalEntry.ReasonMaxLength ? reason[..JournalEntry.ReasonMaxLength] : reason;
        JournalEntry? last = null;

        // İzlenen kayıtta henüz kaydedilmemiş ters varsa ikinci kez terslenmez.
        foreach (JournalEntry entry in entries.Where(e => e.Status == JournalEntry.Statuses.Posted))
        {
            last = await JournalPoster.ReverseAsync(store, entry, text, cancellationToken, entry.EntryDate);
            entry.UpdatedBy = store.CurrentUserId;
            entry.Touch();
        }

        return last;
    }

    private static ExpenseJournalResult Skip(ServerMessage message) => ExpenseJournalResult.Skipped(message.Text, message.Key);

    private static ExpenseJournalResult Fail(ServerMessage message) =>
        ExpenseJournalResult.Failed(AutoJournal.ErrorField, message.Text, message.Key, message.Args);

    /// <summary>Fiş satırları: borç gider (brüt - KDV) ve indirilecek KDV, alacak karşı hesap (brüt); sıfır tutarlı satır yazılmaz.</summary>
    internal static IReadOnlyList<AutoLine> Lines(ExpenseJournalRequest r, string expense, string tax, string counter)
    {
        decimal vat = r.VatAmount ?? 0m;
        AutoLine[] lines =
        [
            new(expense, r.GrossAmount - vat, 0m),
            new(tax, vat, 0m),
            new(counter, 0m, r.GrossAmount),
        ];
        return [.. lines.Where(l => l.Debit != 0m || l.Credit != 0m)];
    }
}

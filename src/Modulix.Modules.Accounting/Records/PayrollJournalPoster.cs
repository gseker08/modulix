using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Bordro tahakkuk fişi (İK sözleşmesi, ADR-0063 dilim 3). Çağıranın işlemi içinde, kaydetmeden (değişiklik izleyiciye ekleyerek) yazar; çağıran geri alırsa fiş de gider.
/// Koşul sağlanmıyorsa (modül yazılamıyor, genel muhasebe kapalı, otomatik fiş kapalı, hesap planı yok) <c>Skipped</c> döner; otomatik fiş açıkken
/// eşlenen hesap yoksa (pasif ya da grup hesabı dahil) ya da fiş denk değilse <c>Failed</c> döner. Fiş: borç gider hesabı; alacak ödenecek ücret,
/// vergi, SGK ve (varsa) kesinti hesapları. Kaynak <c>payroll</c>, kaynak kimliği dönem kimliği; aynı dönem için ikinci fiş yazılmaz.
/// </summary>
internal sealed class PayrollJournalPoster(
    AccountingStoreContext store, IModuleWriteAccess writeAccess, ITenantContextAccessor tenant, IServiceProvider services)
    : IPayrollJournalPoster
{
    public async Task<PayrollJournalResult> PostPayrollAsync(PayrollJournalRequest request, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current
            || !await writeAccess.IsWritableAsync(current.TenantId, AccountingModule.ModuleKey, cancellationToken))
        {
            return Skip(AccountingMessages.Journal.PayrollSkippedModule);
        }

        if (!await services.GetRequiredService<IFeatureAccess>().IsFeatureOpenAsync(AccountingModule.Features.GeneralLedger, cancellationToken))
        {
            return Skip(AccountingMessages.Journal.PayrollSkippedLedgerClosed);
        }

        ITenantSettingReader settings = services.GetRequiredService<ITenantSettingReader>();
        if (!string.Equals(await settings.GetValueAsync(AccountingModule.SettingKeys.AutoPost, cancellationToken), "true", StringComparison.OrdinalIgnoreCase))
        {
            return Skip(AccountingMessages.Journal.PayrollSkippedAutoPostOff);
        }

        if (!await store.Data.Set<LedgerAccount>().AsNoTracking().AnyAsync(a => a.CompanyId == request.CompanyId, cancellationToken))
        {
            return Skip(AccountingMessages.Journal.PayrollSkippedNoChart);
        }

        // Aynı dönem için kesinleşmiş ve ters kaydı alınmamış fiş varsa ikincisi yazılmaz.
        JournalEntry? existing = await store.Data.Set<JournalEntry>().AsNoTracking().FirstOrDefaultAsync(
            e => e.Source == JournalEntry.Sources.Payroll && e.SourceId == request.PeriodId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null,
            cancellationToken);
        if (existing is not null)
        {
            return PayrollJournalResult.Posted(existing.Id, existing.Number);
        }

        async Task<string> CodeAsync(string key, string fallback) =>
            (await settings.GetValueAsync(key, cancellationToken)).Trim() is { Length: > 0 } code ? code : fallback;

        string expense = await CodeAsync(AccountingModule.SettingKeys.MapPayrollExpense, "770");
        string payable = await CodeAsync(AccountingModule.SettingKeys.MapPayrollPayable, "335");
        string tax = await CodeAsync(AccountingModule.SettingKeys.MapPayrollTax, "360");
        string sgk = await CodeAsync(AccountingModule.SettingKeys.MapPayrollSgk, "361");
        string deduction = await CodeAsync(AccountingModule.SettingKeys.MapPayrollDeduction, string.Empty);

        IReadOnlyList<AutoLine> lines = Lines(request, expense, payable, tax, sgk, deduction);
        decimal debit = lines.Sum(l => l.Debit);
        decimal credit = lines.Sum(l => l.Credit);
        if (lines.Any(l => l.Debit < 0m || l.Credit < 0m) || debit != credit)
        {
            return Fail(AccountingMessages.Journal.Unbalanced(debit, credit));
        }

        try
        {
            JournalEntry? entry = await AutoJournal.WriteAsync(
                store, request.CompanyId, request.EntryDate, JournalEntry.Sources.Payroll, request.PeriodId, request.PeriodLabel,
                AccountingMessages.Journal.PayrollDescription.Text, lines, cancellationToken);
            return entry is null
                ? Skip(AccountingMessages.Journal.PayrollSkippedZero)
                : PayrollJournalResult.Posted(entry.Id, entry.Number);
        }
        catch (RecordValidationException ex)
        {
            return PayrollJournalResult.Failed(AutoJournal.ErrorField, ex.Errors[0].Message, ex.Errors[0].MessageKey, ex.Errors[0].MessageArgs);
        }
    }

    public async Task<PayrollJournalResult> ReversePayrollAsync(Guid periodId, string reason, CancellationToken cancellationToken)
    {
        List<JournalEntry> entries = await store.Data.Set<JournalEntry>().Include(e => e.Lines)
            .Where(e => e.Source == JournalEntry.Sources.Payroll && e.SourceId == periodId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null)
            .ToListAsync(cancellationToken);
        if (entries.Count == 0)
        {
            return Skip(AccountingMessages.Journal.PayrollNothingToReverse);
        }

        string text = reason.Length > JournalEntry.ReasonMaxLength ? reason[..JournalEntry.ReasonMaxLength] : reason;
        JournalEntry? last = null;
        foreach (JournalEntry entry in entries)
        {
            last = await JournalPoster.ReverseAsync(store, entry, text, cancellationToken);
            entry.UpdatedBy = store.CurrentUserId;
            entry.Touch();
        }

        return PayrollJournalResult.Posted(last!.Id, last.Number);
    }

    private static PayrollJournalResult Skip(Modulix.Core.Contracts.Localization.ServerMessage message) => PayrollJournalResult.Skipped(message.Text, message.Key);

    private static PayrollJournalResult Fail(Modulix.Core.Contracts.Localization.ServerMessage message) =>
        PayrollJournalResult.Failed(AutoJournal.ErrorField, message.Text, message.Key, message.Args);

    /// <summary>Fiş satırları (sıfır tutarlı satır yazılmaz; aynı hesaba düşen satırlar WriteAsync'te ayrı satır kalır).</summary>
    internal static IReadOnlyList<AutoLine> Lines(
        PayrollJournalRequest r, string expense, string payable, string tax, string sgk, string deduction)
    {
        bool separateDeduction = deduction.Length > 0;
        return
        [
            new(expense, r.TotalGross + r.SgkEmployer + r.UnemploymentEmployer, 0m),
            new(payable, 0m, separateDeduction ? r.NetPay : r.NetPay + r.DeductionsTotal),
            new(tax, 0m, r.IncomeTaxPayable + r.StampTax),
            new(sgk, 0m, r.SgkEmployee + r.UnemploymentEmployee + r.SgkEmployer + r.UnemploymentEmployer),
            new(separateDeduction ? deduction : payable, 0m, separateDeduction ? r.DeductionsTotal : 0m),
        ];
    }
}

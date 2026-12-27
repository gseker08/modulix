using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>Bordro ödeme fişi sunucu iletileri.</summary>
internal static class PayrollPaymentMessages
{
    public static ServerMessage Description => ServerMessage.Of("accounting.server.journal.payroll-payment-description", "Bordro maaş ödemesi");

    public static ServerMessage NothingToReverse =>
        ServerMessage.Of("accounting.server.journal.payroll-payment-nothing-to-reverse", "Dönem için ters kaydı alınacak ödeme fişi yok.");
}

/// <summary>
/// Bordro maaş ödemesi fişi (İK sözleşmesi, ADR-0063 dilim 4): borç ödenecek ücretler (335), alacak banka (102) ya da kasa (100); eşlemeler güncel
/// ayarlardan okunur. Atlama koşulları tahakkuk fişiyle aynıdır. Kaynak <c>payroll-payment</c>, kaynak kimliği ödeme (eski kayıtta dönem) kimliği; aynı kaynak için ikinci
/// fiş yazılmaz. Çağıranın işlemi içinde, kaydetmeden yazar.
/// </summary>
internal sealed class PayrollPaymentJournalPoster(
    AccountingStoreContext store, IModuleWriteAccess writeAccess, ITenantContextAccessor tenant, IServiceProvider services)
    : IPayrollPaymentJournalPoster
{
    public async Task<PayrollPeriodJournals> FindAsync(Guid periodId, CancellationToken cancellationToken)
    {
        if (!await services.GetRequiredService<ICurrentAccess>().IsModuleEnabledAsync(AccountingModule.ModuleKey, cancellationToken))
        {
            return new PayrollPeriodJournals(false, null, null);
        }

        List<JournalEntry> entries = await store.Data.Set<JournalEntry>().AsNoTracking()
            .Where(e => (e.Source == JournalEntry.Sources.Payroll || e.Source == JournalEntry.Sources.PayrollPayment)
                && e.SourceId == periodId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null)
            .ToListAsync(cancellationToken);
        PayrollJournalRef? Ref(string source) =>
            entries.FirstOrDefault(e => e.Source == source) is { } entry ? new PayrollJournalRef(entry.Id, entry.Number) : null;

        return new PayrollPeriodJournals(true, Ref(JournalEntry.Sources.Payroll), Ref(JournalEntry.Sources.PayrollPayment));
    }

    public async Task<IReadOnlyDictionary<Guid, PayrollJournalRef>> FindPaymentsAsync(
        IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken)
    {
        if (sourceIds.Count == 0
            || !await services.GetRequiredService<ICurrentAccess>().IsModuleEnabledAsync(AccountingModule.ModuleKey, cancellationToken))
        {
            return new Dictionary<Guid, PayrollJournalRef>();
        }

        List<Guid> ids = [.. sourceIds];
        List<JournalEntry> entries = await store.Data.Set<JournalEntry>().AsNoTracking()
            .Where(e => e.Source == JournalEntry.Sources.PayrollPayment && e.SourceId != null && ids.Contains(e.SourceId.Value)
                && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null)
            .ToListAsync(cancellationToken);
        return entries.GroupBy(e => (Guid)e.SourceId!).ToDictionary(g => g.Key, g => new PayrollJournalRef(g.First().Id, g.First().Number));
    }

    public async Task<PayrollJournalResult> PostPaymentAsync(PayrollPaymentJournalRequest request, CancellationToken cancellationToken)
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

        Guid sourceId = request.PaymentId ?? request.PeriodId;
        JournalEntry? existing = await store.Data.Set<JournalEntry>().AsNoTracking().FirstOrDefaultAsync(
            e => e.Source == JournalEntry.Sources.PayrollPayment && e.SourceId == sourceId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null,
            cancellationToken);
        if (existing is not null)
        {
            return PayrollJournalResult.Posted(existing.Id, existing.Number);
        }

        // Negatif tutar ters yönlü satır üretir; sıfırda yazılacak fiş yoktur.
        if (request.NetPay < 0m)
        {
            ServerMessage unbalanced = AccountingMessages.Journal.Unbalanced(request.NetPay, request.NetPay);
            return PayrollJournalResult.Failed(AutoJournal.ErrorField, unbalanced.Text, unbalanced.Key, unbalanced.Args);
        }

        if (request.NetPay == 0m)
        {
            return Skip(AccountingMessages.Journal.PayrollSkippedZero);
        }

        async Task<string> CodeAsync(string key, string fallback) =>
            (await settings.GetValueAsync(key, cancellationToken)).Trim() is { Length: > 0 } code ? code : fallback;

        string payable = await CodeAsync(AccountingModule.SettingKeys.MapPayrollPayable, "335");
        string money = request.Method == "cash"
            ? await CodeAsync(AccountingModule.SettingKeys.MapCash, "100")
            : await CodeAsync(AccountingModule.SettingKeys.MapBank, "102");

        try
        {
            JournalEntry? entry = await AutoJournal.WriteAsync(
                store, request.CompanyId, request.PaymentDate, JournalEntry.Sources.PayrollPayment, sourceId, request.PeriodLabel,
                PayrollPaymentMessages.Description.Text, [new(payable, request.NetPay, 0m), new(money, 0m, request.NetPay)], cancellationToken);
            return entry is null
                ? Skip(AccountingMessages.Journal.PayrollSkippedZero)
                : PayrollJournalResult.Posted(entry.Id, entry.Number);
        }
        catch (RecordValidationException ex)
        {
            return PayrollJournalResult.Failed(AutoJournal.ErrorField, ex.Errors[0].Message, ex.Errors[0].MessageKey, ex.Errors[0].MessageArgs);
        }
    }

    public async Task<PayrollJournalResult> ReversePaymentAsync(Guid sourceId, string reason, CancellationToken cancellationToken)
    {
        List<JournalEntry> entries = await store.Data.Set<JournalEntry>().Include(e => e.Lines)
            .Where(e => e.Source == JournalEntry.Sources.PayrollPayment && e.SourceId == sourceId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null)
            .ToListAsync(cancellationToken);
        if (entries.Count == 0)
        {
            return Skip(PayrollPaymentMessages.NothingToReverse);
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

    private static PayrollJournalResult Skip(ServerMessage message) => PayrollJournalResult.Skipped(message.Text, message.Key);
}

using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Dönem sonu kur değerlemesi: değerleme tarihinde açık olan dövizli faturaların TRY karşılığı girilen kurla yeniden hesaplanır; onayda değerleme
/// fişi (tarih D) ve tersi (D+1) aynı işlemde, kayıt boru hattından kesinleşmiş olarak yazılır. Böylece D tarihli mizan farkı gösterir, sonraki
/// tahsilatın realize kur farkı değişmez. Açık tutar güncel bakiyeden değil D tarihine kadarki belgelerden bulunur; D'den sonra iptal edilen belge
/// (defterde D tarihinde hâlâ görünse de) hesaba katılmaz. Geriye dönük belge girilirse değerleme iptal edilip yeniden yapılır.
/// </summary>
public interface IFxRevaluation
{
    Task<RecordResult<FxRevaluationPreviewDto>> PreviewAsync(FxRevaluationRequest request, CancellationToken cancellationToken);

    Task<RecordResult<FxRevaluationResultDto>> ConfirmAsync(FxRevaluationRequest request, CancellationToken cancellationToken);

    Task<RecordResult<FxRevaluationResultDto>> CancelAsync(Guid runId, string? reason, CancellationToken cancellationToken);
}

internal sealed class FxRevaluation(
    AccountingStoreContext context, IFeatureAccess features, ICompanyContextAccessor companies, IRecordPipeline pipeline, InvoiceWorkflowGate gate,
    ITransactionLock locks, ITenantContextAccessor tenant, ITenantSettingReader settings) : IFxRevaluation
{
    private const string EntityKey = AccountingModule.Entities.JournalEntry;
    private const decimal MaxRate = 1_000_000_000m;

    public const string NoJournal = "no-journal";
    public const string NoRate = "no-rate";
    public const string Advance = "advance";
    public const string ReturnSurplus = "return-surplus";

    private sealed record Codes(string Receivable, string Payable, string Gain, string Loss);

    private sealed record Plan(
        IReadOnlyList<FxRateDto> Rates, Dictionary<string, decimal> Used, IReadOnlyList<FxRevaluationRow> Rows, IReadOnlyList<FxExcludedDto> Excluded,
        Codes Codes, Dictionary<string, Guid> Accounts)
    {
        public IReadOnlyList<string> MissingAccounts => [.. new[] { Codes.Receivable, Codes.Payable, Codes.Gain, Codes.Loss }
            .Distinct().Where(c => !Accounts.ContainsKey(c))];
    }

    public async Task<RecordResult<FxRevaluationPreviewDto>> PreviewAsync(FxRevaluationRequest request, CancellationToken cancellationToken)
    {
        RecordResult<(Guid Company, DateOnly Date)> checkedRequest = await CheckAsync(request, cancellationToken);
        if (!checkedRequest.IsSuccess)
        {
            return RecordResult<FxRevaluationPreviewDto>.Fail(checkedRequest.Error!);
        }

        (Guid companyId, DateOnly date) = checkedRequest.Value;
        Plan plan = await PlanAsync(companyId, date, request.Rates, prefill: true, cancellationToken);
        IReadOnlyList<FxRevaluationChunk> chunks = FxRevaluationCalculator.Chunks(plan.Rows, plan.Used);
        JournalEntry? active = await ActiveEntries(companyId, date).OrderBy(e => e.Number).FirstOrDefaultAsync(cancellationToken);

        return RecordResult<FxRevaluationPreviewDto>.Ok(new FxRevaluationPreviewDto(
            companyId, date, plan.Rates,
            [.. plan.Rows.Select(r => new FxRevaluationRowDto(
                r.Payable ? "payable" : "receivable", r.AccountId, r.AccountName, r.Currency, r.Open, r.BookValue, r.Valued, r.Difference))],
            plan.Excluded, plan.MissingAccounts,
            active is { SourceId: { } runId } ? new FxRevaluationRunDto(runId, active.Id) : null,
            chunks.Sum(c => c.Gain), chunks.Sum(c => c.Loss), chunks.Count > 0));
    }

    public async Task<RecordResult<FxRevaluationResultDto>> ConfirmAsync(FxRevaluationRequest request, CancellationToken cancellationToken)
    {
        RecordResult<(Guid Company, DateOnly Date)> checkedRequest = await CheckAsync(request, cancellationToken);
        if (!checkedRequest.IsSuccess)
        {
            return RecordResult<FxRevaluationResultDto>.Fail(checkedRequest.Error!);
        }

        (Guid companyId, DateOnly date) = checkedRequest.Value;
        return await pipeline.RunAtomicAsync(async ct =>
        {
            // Eşzamanlı onaylar sıraya girer: ikincisi birincinin yazdığını görür (benzersiz dizin yok).
            await LockAsync(companyId, ct);
            if (await ActiveEntries(companyId, date).AnyAsync(ct))
            {
                return RecordResult<FxRevaluationResultDto>.Fail(RecordErrorCode.Conflict, AccountingMessages.FxRevaluation.AlreadyExists);
            }

            // Sunucu yeniden hesaplar; onayda kur yalnızca istekten alınır (önizlemeden sonra değişen kayıtlı kur sessizce uygulanmaz).
            Plan plan = await PlanAsync(companyId, date, request.Rates, prefill: false, ct);
            List<RecordFieldError> errors = [.. plan.Rates.Where(r => r.Rate is null)
                .Select(r => new RecordFieldError("rates", AccountingMessages.FxRevaluation.RateRequired(r.Currency)))];
            if (plan.MissingAccounts.Count > 0)
            {
                errors.Add(new RecordFieldError(AutoJournal.ErrorField, AccountingMessages.FxRevaluation.AccountMissing(string.Join(", ", plan.MissingAccounts))));
            }

            if (errors.Count > 0)
            {
                return Invalid(errors);
            }

            IReadOnlyList<FxRevaluationChunk> chunks = FxRevaluationCalculator.Chunks(plan.Rows, plan.Used);
            if (chunks.Count == 0)
            {
                return Invalid([new RecordFieldError("date", AccountingMessages.FxRevaluation.NoDifference)]);
            }

            Guid runId = Guid.CreateVersion7();
            List<Guid> entries = [];
            List<Guid> reversals = [];
            foreach (FxRevaluationChunk chunk in chunks)
            {
                foreach (bool reversal in new[] { false, true })
                {
                    RecordResult<RecordData> created = await CreateEntryAsync(companyId, date, runId, chunk, plan, reversal, ct);
                    if (!created.IsSuccess)
                    {
                        return RecordResult<FxRevaluationResultDto>.Fail(created.Error!.Code, created.Error.Message, created.Error.FieldErrors);
                    }

                    (reversal ? reversals : entries).Add(created.Value!.Id);
                }
            }

            return RecordResult<FxRevaluationResultDto>.Ok(new FxRevaluationResultDto(runId, entries, reversals));
        }, cancellationToken);
    }

    public async Task<RecordResult<FxRevaluationResultDto>> CancelAsync(Guid runId, string? reason, CancellationToken cancellationToken)
    {
        if (!await features.IsEntityOpenAsync(EntityKey, cancellationToken))
        {
            return RecordResult<FxRevaluationResultDto>.Fail(RecordErrorCode.FeatureNotLicensed, ServerMessages.Record.FeatureNotLicensed);
        }

        IQueryable<JournalEntry> run = context.Data.Set<JournalEntry>().AsNoTracking()
            .Where(e => e.SourceId == runId
                && (e.Source == JournalEntry.Sources.FxRevaluation || e.Source == JournalEntry.Sources.FxRevaluationReversal));
        JournalEntry? any = await run.FirstOrDefaultAsync(cancellationToken);
        if (any is null)
        {
            return RecordResult<FxRevaluationResultDto>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        if (companies.Current is not { } current || !current.CanAccess(any.CompanyId))
        {
            return RecordResult<FxRevaluationResultDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.CompanyDenied);
        }

        string? text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (JournalRules.CanReverse(JournalEntry.Statuses.Posted, null, text) is { } denied)
        {
            return Invalid([new RecordFieldError(denied.Field, denied.Message)]);
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            await LockAsync(any.CompanyId, ct);
            List<JournalEntry> entries = await run
                .Where(e => e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null)
                .OrderBy(e => e.EntryDate).ThenBy(e => e.Number)
                .ToListAsync(ct);
            if (entries.Count == 0)
            {
                return RecordResult<FxRevaluationResultDto>.Fail(RecordErrorCode.Conflict, AccountingMessages.FxRevaluation.AlreadyCancelled);
            }

            // Her fişin tersi kendi tarihine yazılır (bugüne değil): yeniden değerlemede D tarihindeki bakiye iki kez sayılmaz.
            async Task EffectAsync(AccountingStoreContext store, JournalEntry entry, CancellationToken token) =>
                await JournalPoster.ReverseAsync(store, entry, text!, token, entry.EntryDate);

            foreach (JournalEntry entry in entries)
            {
                using (gate.Open<JournalEntry>([AccountingModule.Permissions.JournalReverse], EffectAsync))
                {
                    RecordResult<RecordData> updated = await pipeline.UpdateAsync(
                        new RecordCommand(EntityKey, entry.Id, new JsonObject { ["status"] = JournalEntry.Statuses.Reversed, ["reverseReason"] = text }, entry.Version)
                        {
                            Reason = "accounting.journal.fx-revaluation.cancel",
                        },
                        ct);
                    if (!updated.IsSuccess)
                    {
                        return RecordResult<FxRevaluationResultDto>.Fail(updated.Error!.Code, updated.Error.Message, updated.Error.FieldErrors);
                    }
                }
            }

            return RecordResult<FxRevaluationResultDto>.Ok(new FxRevaluationResultDto(
                runId,
                [.. entries.Where(e => e.Source == JournalEntry.Sources.FxRevaluation).Select(e => e.Id)],
                [.. entries.Where(e => e.Source == JournalEntry.Sources.FxRevaluationReversal).Select(e => e.Id)]));
        }, cancellationToken);
    }

    private static RecordResult<FxRevaluationResultDto> Invalid(IReadOnlyList<RecordFieldError> errors) =>
        RecordResult<FxRevaluationResultDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);

    /// <summary>Bölüm (ADR-0062), şirket erişimi ve değerleme tarihi (mizandaki gibi; fiş izni uçta denetlenir).</summary>
    private async Task<RecordResult<(Guid Company, DateOnly Date)>> CheckAsync(FxRevaluationRequest request, CancellationToken cancellationToken)
    {
        if (!await features.IsEntityOpenAsync(EntityKey, cancellationToken))
        {
            return RecordResult<(Guid, DateOnly)>.Fail(RecordErrorCode.FeatureNotLicensed, ServerMessages.Record.FeatureNotLicensed);
        }

        CompanyContext? current = companies.Current;
        if ((request.CompanyId ?? current?.ActiveCompanyId) is not { } companyId)
        {
            return RecordResult<(Guid, DateOnly)>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("companyId", ServerMessages.Record.CompanyRequired)]);
        }

        if (current is null || !current.CanAccess(companyId))
        {
            return RecordResult<(Guid, DateOnly)>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.CompanyDenied);
        }

        DateOnly today = (await context.Clock.GetAsync(cancellationToken)).Today;
        return request.Date is { } date && date != default && date < today
            ? RecordResult<(Guid, DateOnly)>.Ok((companyId, date))
            : RecordResult<(Guid, DateOnly)>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("date", AccountingMessages.FxRevaluation.DateNotPast)]);
    }

    private Task LockAsync(Guid companyId, CancellationToken cancellationToken) =>
        locks.AcquireAsync($"accounting.fx-revaluation:{tenant.Current?.TenantId:N}:{companyId:N}", cancellationToken);

    /// <summary>Tarihin etkin değerleme fişleri: kesinleşmiş ve ters kaydı alınmamış.</summary>
    private IQueryable<JournalEntry> ActiveEntries(Guid companyId, DateOnly date) =>
        context.Data.Set<JournalEntry>().AsNoTracking()
            .Where(e => e.CompanyId == companyId && e.Source == JournalEntry.Sources.FxRevaluation && e.EntryDate == date
                && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null);

    private async Task<RecordResult<RecordData>> CreateEntryAsync(
        Guid companyId, DateOnly date, Guid runId, FxRevaluationChunk chunk, Plan plan, bool reversal, CancellationToken cancellationToken)
    {
        JsonObject Line(string code, decimal debit, decimal credit, Guid? accountId, string? description) => new()
        {
            ["ledgerAccountId"] = plan.Accounts[code].ToString(),
            ["debit"] = reversal ? credit : debit,
            ["credit"] = reversal ? debit : credit,
            ["accountId"] = accountId?.ToString(),
            ["description"] = description,
        };

        JsonArray lines = [.. chunk.Lines.Select(l => (JsonNode)Line(l.Payable ? plan.Codes.Payable : plan.Codes.Receivable, l.Debit, l.Credit, l.AccountId, l.Description))];
        if (chunk.Gain != 0m)
        {
            lines.Add((JsonNode)Line(plan.Codes.Gain, 0m, chunk.Gain, null, null));
        }

        if (chunk.Loss != 0m)
        {
            lines.Add((JsonNode)Line(plan.Codes.Loss, chunk.Loss, 0m, null, null));
        }

        string day = date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        JsonObject values = new()
        {
            ["companyId"] = companyId.ToString(),
            ["entryDate"] = (reversal ? date.AddDays(1) : date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["description"] = reversal ? $"Kur değerlemesi ters kaydı · {day}" : $"Kur değerlemesi · {day}",
            ["lines"] = lines,
        };
        using (gate.OpenJournalCreation(
            reversal ? JournalEntry.Sources.FxRevaluationReversal : JournalEntry.Sources.FxRevaluation,
            runId, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
        {
            return await pipeline.CreateAsync(new RecordCommand(EntityKey, null, values) { Reason = "accounting.journal.fx-revaluation" }, cancellationToken);
        }
    }

    /// <summary>Açık kalemler, kurlar, sonuç satırları, kapsam dışı kalanlar ve eşlenen hesaplar (yazmaz; sorgular küme bazındadır).</summary>
    private async Task<Plan> PlanAsync(
        Guid companyId, DateOnly date, IReadOnlyList<FxRateInput>? inputs, bool prefill, CancellationToken cancellationToken)
    {
        IQueryable<Payment> payments = context.Data.Set<Payment>().AsNoTracking()
            .Where(p => p.CompanyId == companyId && p.Status == Payment.Statuses.Recorded && p.PaymentDate <= date);
        IQueryable<Payment> settlements = payments.Where(p => p.Kind == Payment.Kinds.Receipt || p.Kind == Payment.Kinds.Disbursement);
        IQueryable<Payment> refunds = payments.Where(p => p.Kind == Payment.Kinds.SalesRefund || p.Kind == Payment.Kinds.PurchaseRefund);
        IQueryable<PaymentAllocation> allocations = context.Data.Set<PaymentAllocation>().AsNoTracking().Where(a => a.CompanyId == companyId);
        IQueryable<Invoice> invoices = context.Data.Set<Invoice>().AsNoTracking()
            .Where(i => i.CompanyId == companyId && i.Status == Invoice.Statuses.Issued && i.InvoiceDate <= date);
        IQueryable<Invoice> returns = invoices.Where(i => i.Kind == Invoice.Kinds.SalesReturn || i.Kind == Invoice.Kinds.PurchaseReturn);
        IQueryable<JournalEntry> booked = context.Data.Set<JournalEntry>().AsNoTracking()
            .Where(e => e.CompanyId == companyId && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null
                && (e.Source == JournalEntry.Sources.SalesInvoice || e.Source == JournalEntry.Sources.PurchaseInvoice));

        var documents = await invoices
            .Where(i => (i.Kind == Invoice.Kinds.Sales || i.Kind == Invoice.Kinds.Purchase) && i.Currency != InvoiceRules.LocalCurrency)
            .Select(i => new
            {
                i.Kind,
                i.AccountId,
                i.AccountName,
                i.Number,
                i.SupplierDocumentNo,
                i.Currency,
                i.ExchangeRate,
                i.GrossTotal,
                Paid = allocations.Where(a => a.InvoiceId == i.Id && settlements.Any(p => p.Id == a.PaymentId)).Sum(a => (decimal?)a.Amount) ?? 0m,
                Returned = returns.Where(r => r.OriginalInvoiceId == i.Id).Sum(r => (decimal?)r.GrossTotal) ?? 0m,
                Refunded = allocations
                    .Where(a => returns.Any(r => r.Id == a.InvoiceId && r.OriginalInvoiceId == i.Id) && refunds.Any(p => p.Id == a.PaymentId))
                    .Sum(a => (decimal?)a.Amount) ?? 0m,
                Booked = booked.Any(e => e.SourceId == i.Id),
            })
            .Where(x => x.GrossTotal - x.Paid - x.Returned != 0m)
            .ToListAsync(cancellationToken);

        List<FxOpenItem> items = [];
        List<FxExcludedDto> excluded = [];
        foreach (var x in documents)
        {
            bool purchase = x.Kind == Invoice.Kinds.Purchase;
            string? number = purchase ? x.SupplierDocumentNo ?? x.Number : x.Number;
            decimal open = x.GrossTotal - x.Paid - x.Returned;
            if (open < 0m)
            {
                // İadeden doğan ve henüz ödenmeyen fazla: değerlenmez.
                if (-open - x.Refunded > 0m)
                {
                    excluded.Add(new FxExcludedDto(ReturnSurplus, number, x.AccountName, x.Currency, -open - x.Refunded));
                }
            }
            else if (!x.Booked)
            {
                excluded.Add(new FxExcludedDto(NoJournal, number, x.AccountName, x.Currency, open));
            }
            else if (x.ExchangeRate is not { } invoiceRate)
            {
                excluded.Add(new FxExcludedDto(NoRate, number, x.AccountName, x.Currency, open));
            }
            else
            {
                items.Add(new FxOpenItem(purchase, x.AccountId, x.AccountName, x.Currency, open, invoiceRate));
            }
        }

        var advances = await settlements
            .Where(p => p.Currency != InvoiceRules.LocalCurrency && p.Amount > p.AllocatedAmount)
            .Select(p => new { p.Number, p.AccountName, p.Currency, Amount = p.Amount - p.AllocatedAmount })
            .ToListAsync(cancellationToken);
        excluded.AddRange(advances.Select(a => new FxExcludedDto(Advance, a.Number, a.AccountName, a.Currency, a.Amount)));

        List<FxRateDto> rates = [];
        Dictionary<string, decimal> used = new(StringComparer.Ordinal);
        foreach (string currency in items.Select(i => i.Currency).Distinct().Order(StringComparer.Ordinal))
        {
            ExchangeRateQuote? quote = prefill ? await context.Rates.FindAsync(currency, InvoiceRules.LocalCurrency, date, cancellationToken) : null;
            List<FxRateInput> given = [.. (inputs ?? []).Where(r => string.Equals(r?.Currency, currency, StringComparison.Ordinal))];
            decimal? rate = given.Count == 0 ? quote?.Rate : given.Count == 1 ? given[0].Rate : null;
            if (rate is { } value && value > 0m && value <= MaxRate && decimal.Round(value, 8) == value)
            {
                used[currency] = value;
            }
            else
            {
                rate = null;
            }

            rates.Add(new FxRateDto(currency, rate, quote?.Rate, quote?.RateDate));
        }

        JournalMapping defaults = JournalMapping.Default;
        Codes codes = new(
            await CodeAsync(AccountingModule.SettingKeys.MapReceivable, defaults.Receivable, cancellationToken),
            await CodeAsync(AccountingModule.SettingKeys.MapPayable, defaults.Payable, cancellationToken),
            await CodeAsync(AccountingModule.SettingKeys.MapFxGain, AutoJournal.DefaultFxGainAccount, cancellationToken),
            await CodeAsync(AccountingModule.SettingKeys.MapFxLoss, AutoJournal.DefaultFxLossAccount, cancellationToken));
        List<string> wanted = [codes.Receivable, codes.Payable, codes.Gain, codes.Loss];
        Dictionary<string, Guid> accounts = await context.Data.Set<LedgerAccount>().AsNoTracking()
            .Where(a => a.CompanyId == companyId && wanted.Contains(a.Code) && a.AllowsPosting && a.Status == LedgerAccount.Statuses.Active)
            .ToDictionaryAsync(a => a.Code, a => a.Id, cancellationToken);

        return new Plan(
            rates, used, FxRevaluationCalculator.Rows(items, used),
            [.. excluded.OrderBy(e => e.Reason, StringComparer.Ordinal).ThenBy(e => e.DocumentNumber, StringComparer.Ordinal)],
            codes, accounts);
    }

    private async Task<string> CodeAsync(string key, string fallback, CancellationToken cancellationToken) =>
        (await settings.GetValueAsync(key, cancellationToken)).Trim() is { Length: > 0 } code ? code : fallback;
}

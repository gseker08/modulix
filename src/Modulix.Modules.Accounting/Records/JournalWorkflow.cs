using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Yevmiye fişi iş akışı (dilim 3): kesinleştirme ve ters kayıt. Tek yazma yolu kayıt boru hattıdır: kapı eylemin izniyle açılır; şirket, bölüm,
/// audit, olay ve sürüm denetimi (409) boru hattında uygulanır. Ters kayıt fişi asıl fişin güncellemesiyle aynı işlemde yazılır.
/// </summary>
public interface IJournalWorkflow
{
    Task<RecordResult<RecordData>> PostAsync(Guid id, long version, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> ReverseAsync(Guid id, long version, string? reason, CancellationToken cancellationToken);
}

internal sealed class JournalWorkflow(IRecordPipeline pipeline, ICurrentAccess access, InvoiceWorkflowGate gate) : IJournalWorkflow
{
    private const string EntityKey = AccountingModule.Entities.JournalEntry;

    public async Task<RecordResult<RecordData>> PostAsync(Guid id, long version, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, AccountingModule.Permissions.JournalPost, cancellationToken) is { } failed)
        {
            return failed;
        }

        static async Task PostEffectAsync(AccountingStoreContext store, JournalEntry entry, CancellationToken ct)
        {
            DateOnly today = (await store.Clock.GetAsync(ct)).Today;
            if (JournalRules.CanPost(entry.Status, [.. entry.Lines.Select(l => (l.Debit, l.Credit))], entry.EntryDate, today) is { } denied)
            {
                throw denied.Field == "status"
                    ? new RecordConflictException(denied.Message)
                    : new RecordValidationException([new RecordFieldError(denied.Field, denied.Message)]);
            }

            await JournalPoster.EnsurePostableAsync(store, entry, ct);
            await JournalPoster.PostAsync(store, entry, ct);
        }

        using (gate.Open<JournalEntry>([AccountingModule.Permissions.JournalPost], PostEffectAsync))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(EntityKey, id, new JsonObject { ["status"] = JournalEntry.Statuses.Posted }, version) { Reason = "accounting.journal.post" },
                cancellationToken);
        }
    }

    public async Task<RecordResult<RecordData>> ReverseAsync(Guid id, long version, string? reason, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, AccountingModule.Permissions.JournalReverse, cancellationToken) is { } failed)
        {
            return failed;
        }

        string? text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        async Task ReverseEffectAsync(AccountingStoreContext store, JournalEntry entry, CancellationToken ct)
        {
            // Kur değerlemesi fişleri birlikte yaşar (değerleme ve ertesi gün tersi); yalnız değerleme iptaliyle geri alınır.
            if (JournalEntry.Sources.IsFxRevaluation(entry.Source))
            {
                throw new RecordConflictException(AccountingMessages.FxRevaluation.ManualReverse);
            }

            if (JournalRules.CanReverse(entry.Status, entry.ReversalOfId, text) is { } denied)
            {
                throw denied.Field == "status"
                    ? new RecordConflictException(denied.Message)
                    : new RecordValidationException([new RecordFieldError(denied.Field, denied.Message)]);
            }

            await JournalPoster.ReverseAsync(store, entry, text!, ct);
        }

        using (gate.Open<JournalEntry>([AccountingModule.Permissions.JournalReverse], ReverseEffectAsync))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(EntityKey, id, new JsonObject { ["status"] = JournalEntry.Statuses.Reversed, ["reverseReason"] = text }, version)
                {
                    Reason = "accounting.journal.reverse",
                },
                cancellationToken);
        }
    }

    /// <summary>Fiş okunabiliyor mu (şirket, bölüm, okuma izni) ve eylem izni var mı? Sorun yoksa null.</summary>
    private async Task<RecordResult<RecordData>?> LoadAsync(Guid id, string permission, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(EntityKey, id), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded;
        }

        return await access.HasPermissionAsync(permission, cancellationToken)
            ? null
            : RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(permission));
    }
}

/// <summary>Mizan (dilim 3): bir şirketin hesap bazında dönem başı, dönem hareketleri ve dönem sonu bakiyeleri.</summary>
public interface ITrialBalance
{
    Task<RecordResult<TrialBalanceDto>> GetAsync(Guid? companyId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken);
}

/// <summary>
/// Mizan kesinleşmiş fişlerden (ters kaydı alınan asıl fiş ve ters kaydı birlikte sayılır, birbirini sıfırlar) veritabanında toplanır. Fiş okuma izni
/// uçta, bölüm (ADR-0062) ve şirket erişimi burada denetlenir; fişlerde sorumlu olmadığından kapsam (kendi/takım) uygulanmaz.
/// </summary>
internal sealed class TrialBalance(
    AccountingStoreContext context, IFeatureAccess features, ICompanyContextAccessor companies) : ITrialBalance
{
    public async Task<RecordResult<TrialBalanceDto>> GetAsync(Guid? companyId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        if (!await features.IsEntityOpenAsync(AccountingModule.Entities.JournalEntry, cancellationToken))
        {
            return RecordResult<TrialBalanceDto>.Fail(RecordErrorCode.FeatureNotLicensed, ServerMessages.Record.FeatureNotLicensed);
        }

        CompanyContext? current = companies.Current;
        Guid? company = companyId ?? current?.ActiveCompanyId;
        if (company is not { } id)
        {
            return RecordResult<TrialBalanceDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("companyId", ServerMessages.Record.CompanyRequired)]);
        }

        if (current is null || !current.CanAccess(id))
        {
            return RecordResult<TrialBalanceDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.CompanyDenied);
        }

        IQueryable<JournalLine> lines = context.Data.Set<JournalLine>().AsNoTracking().Where(l => l.CompanyId == id);
        IQueryable<JournalEntry> posted = context.Data.Set<JournalEntry>().AsNoTracking()
            .Where(e => e.CompanyId == id && (e.Status == JournalEntry.Statuses.Posted || e.Status == JournalEntry.Statuses.Reversed));
        if (to is { } end)
        {
            posted = posted.Where(e => e.EntryDate <= end);
        }

        DateOnly start = from ?? DateOnly.MinValue;
        var sums = await lines
            .Join(posted, l => l.JournalEntryId, e => e.Id, (l, e) => new { l.LedgerAccountId, l.Debit, l.Credit, Before = e.EntryDate < start })
            .GroupBy(x => x.LedgerAccountId)
            .Select(g => new
            {
                LedgerAccountId = g.Key,
                Opening = g.Sum(x => x.Before ? x.Debit - x.Credit : 0m),
                Debit = g.Sum(x => x.Before ? 0m : x.Debit),
                Credit = g.Sum(x => x.Before ? 0m : x.Credit),
            })
            .ToListAsync(cancellationToken);

        List<Guid> ids = [.. sums.Select(s => s.LedgerAccountId)];
        Dictionary<Guid, (string Code, string Name)> accounts = await context.Data.Set<LedgerAccount>().AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => (a.Code, a.Name), cancellationToken);
        List<TrialBalanceRowDto> rows = [.. sums
            .Where(s => s.Opening != 0m || s.Debit != 0m || s.Credit != 0m)
            .Select(s => accounts.TryGetValue(s.LedgerAccountId, out (string Code, string Name) a)
                ? new TrialBalanceRowDto(s.LedgerAccountId, a.Code, a.Name, s.Opening, s.Debit, s.Credit, s.Opening + s.Debit - s.Credit)
                : null)
            .OfType<TrialBalanceRowDto>()
            .OrderBy(r => r.Code, StringComparer.Ordinal)];
        return RecordResult<TrialBalanceDto>.Ok(new TrialBalanceDto(id, from, to, rows, rows.Sum(r => r.PeriodDebit), rows.Sum(r => r.PeriodCredit)));
    }
}

/// <summary>Tekdüzen şablonunu yükler: şirkette olmayan kodlar kayıt boru hattından (izin, şirket, audit) tek işlemde eklenir.</summary>
public interface ILedgerTemplateLoader
{
    Task<RecordResult<LoadLedgerTemplateResponse>> LoadAsync(Guid? companyId, CancellationToken cancellationToken);
}

internal sealed class LedgerTemplateLoader(IRecordPipeline pipeline, AccountingStoreContext context, ICompanyContextAccessor companies) : ILedgerTemplateLoader
{
    public async Task<RecordResult<LoadLedgerTemplateResponse>> LoadAsync(Guid? companyId, CancellationToken cancellationToken)
    {
        CompanyContext? current = companies.Current;
        if ((companyId ?? current?.ActiveCompanyId) is not { } id)
        {
            return RecordResult<LoadLedgerTemplateResponse>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("companyId", ServerMessages.Record.CompanyRequired)]);
        }

        if (current is null || !current.CanAccess(id))
        {
            return RecordResult<LoadLedgerTemplateResponse>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.CompanyDenied);
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            HashSet<string> existing = [.. await context.Data.Set<LedgerAccount>().AsNoTracking()
                .Where(a => a.CompanyId == id).Select(a => a.Code).ToListAsync(ct)];
            int added = 0;
            foreach ((string code, string name) in LedgerTemplate.Tdhp.Where(t => !existing.Contains(t.Code)))
            {
                RecordResult<RecordData> created = await pipeline.CreateAsync(
                    new RecordCommand(AccountingModule.Entities.LedgerAccount, null, new JsonObject
                    {
                        ["companyId"] = id.ToString(),
                        ["code"] = code,
                        ["name"] = name,
                    })
                    {
                        Reason = "accounting.ledger.template",
                    },
                    ct);
                if (!created.IsSuccess)
                {
                    return RecordResult<LoadLedgerTemplateResponse>.Fail(created.Error!.Code, created.Error.Message, created.Error.FieldErrors);
                }

                added++;
            }

            return RecordResult<LoadLedgerTemplateResponse>.Ok(new LoadLedgerTemplateResponse(added, LedgerTemplate.Tdhp.Count - added));
        }, cancellationToken);
    }
}

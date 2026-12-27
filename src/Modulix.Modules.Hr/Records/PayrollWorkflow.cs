using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Hr.Domain;
using Modulix.Modules.Hr.Payroll;

namespace Modulix.Modules.Hr.Records;

/// <summary>
/// Bordro komutları (ADR-0063): çalışanları getir, izinden öner, hesap önizlemesi, kilit, dönem iptali, ücret kartı iptali ve CSV dışa aktarımı.
/// Durum değişiklikleri kayıt boru hattından geçer (izin, şirket kapsamı, sürüm 409, audit, outbox); olay yükünde tutar taşıyan alanlar yalnızca
/// satır dondurmada (kilit) ve ücret kartında vardır. Kilit tek işlemdedir: ya bütün satırlar dondurulup dönem kilitlenir ya da hiçbiri.
/// Bu servis ücret ya da hesap sonucunu günlüğe yazmaz ve hata iletisine tutar koymaz.
/// </summary>
internal partial interface IPayrollWorkflow
{
    /// <summary>Ayda çalışmış ve henüz satırı olmayan çalışanlar için taslak satır açar (kendi satırınız açılmaz).</summary>
    Task<RecordResult<PayrollFetchResult>> FetchEmployeesAsync(Guid periodId, CancellationToken cancellationToken);

    /// <summary>Onaylı izinlerden ücretli/ücretsiz izin gününü ve çalışılan günü satırlara yazar; yalnızca gün sayıları döner.</summary>
    Task<RecordResult<PayrollSuggestResult>> SuggestLeavesAsync(Guid periodId, CancellationToken cancellationToken);

    /// <summary>Taslakta canlı hesap, kilitli dönemde dondurulmuş sonuç. Yazmaz.</summary>
    Task<RecordResult<PayrollCalculationView>> CalculationAsync(Guid periodId, CancellationToken cancellationToken);

    Task<PayrollLockResult> LockAsync(Guid periodId, long version, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CancelPeriodAsync(Guid periodId, long version, string? reason, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CancelSalaryCardAsync(Guid cardId, long version, string? reason, CancellationToken cancellationToken);

    /// <summary>Kilitli dönemin CSV'si (UTF-8 BOM, ';', virgüllü ondalık). T.C. kimlik no yalnızca oturumda özlük izni varsa dolu. Denetime yazılır.</summary>
    Task<RecordResult<PayrollCsvFile>> ExportAsync(Guid periodId, CancellationToken cancellationToken);
}

internal sealed record PayrollFetchResult(int Added, int Existing, int SkippedOwn);

internal sealed record PayrollSuggestedLine(Guid LineId, Guid EmployeeId, string EmployeeName, decimal WorkedDays, decimal PaidLeaveDays, decimal UnpaidLeaveDays);

internal sealed record PayrollSuggestResult(int Updated, IReadOnlyList<PayrollSuggestedLine> Lines);

internal sealed record PayrollCalculationLine(
    Guid LineId,
    Guid EmployeeId,
    string EmployeeName,
    bool CardMissing,
    Guid? SalaryCardId,
    string? CardKind,
    decimal MonthlyGross,
    PayrollResult? Result,
    IReadOnlyList<string> Warnings);

internal sealed record PayrollCalculationTotals(decimal TotalGross, decimal IncomeTaxPayable, decimal StampTax, decimal NetPay, decimal EmployerCost);

internal sealed record PayrollCalculationView(
    Guid PeriodId,
    int Year,
    int Month,
    string Status,
    bool Frozen,
    Guid? ParameterSetId,
    IReadOnlyList<PayrollCalculationLine> Lines,
    PayrollCalculationTotals Totals,
    IReadOnlyList<string> Warnings);

internal sealed record PayrollMissingCard(Guid EmployeeId, string EmployeeName);

/// <summary>Kilit sonucu: başarısızlık ücret kartı eksiğindense eksik çalışanlar da döner (409).</summary>
internal sealed record PayrollLockResult(RecordResult<RecordData> Result, IReadOnlyList<PayrollMissingCard>? Missing = null);

internal sealed record PayrollCsvFile(string FileName, byte[] Content);

/// <summary>Bordro iş akışı sunucu iletileri (düz metin).</summary>
internal static class PayrollWorkflowMessages
{
    public static ServerMessage NoLines => ServerMessage.Of("hr.server.payroll.no-lines", "Kilitlemek için dönemde en az bir bordro satırı olmalıdır.");

    public static ServerMessage NoParameters => ServerMessage.Of("hr.server.payroll.no-parameters", "Bu dönem için geçerli bir mevzuat tablosu kaydı yok; önce mevzuat tablosunu açın.");

    public static ServerMessage LaterLocked => ServerMessage.Of("hr.server.payroll.later-locked", "Aynı yıl ve şirkette sonraki bir ay zaten kilitli; bordro dönemleri artan ay sırasıyla kilitlenir.");

    public static ServerMessage MissingCards(IReadOnlyList<PayrollMissingCard> missing) =>
        ServerMessage.Of("hr.server.payroll.missing-cards", "Geçerli ücret kartı olmayan çalışanlar var: {0}",
            $"{string.Join(", ", missing.Take(10).Select(m => m.EmployeeName))}{(missing.Count > 10 ? $" (+{missing.Count - 10})" : string.Empty)}");

    public static ServerMessage ExportOnlyLocked => ServerMessage.Of("hr.server.payroll.export-only-locked", "Yalnızca kilitli bordro dönemi dışa aktarılır.");

    public static ServerMessage ReasonTooLong(int max) => ServerMessage.Of("hr.server.payroll.reason-too-long", "Gerekçe en çok {0} karakter olabilir.", max);

    public static string PreviousNotLocked => "Önceki ay bu şirket için kilitli değil; kümülatif gelir vergisi matrahı eksik olabilir.";

    public static string MidMonthRaise => "Ay içinde ücret değişikliği var; dönemin son gününe göre geçerli kart kullanıldı.";

    public static string CardMissing => "Geçerli ücret kartı yok.";
}

internal sealed partial class PayrollWorkflow(
    IRecordPipeline pipeline, HrStoreContext context, PayrollFreeze freeze, IRecordExportAudit exportAudit, ITransactionLock locks, ITenantClock clock,
    IServiceProvider services) : IPayrollWorkflow
{
    private static readonly NumberFormatInfo CsvNumbers = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = string.Empty };

    private IQueryable<T> Set<T>() where T : class, Modulix.Core.Contracts.Tenancy.ITenantEntity => context.Data.Set<T>().AsNoTracking();

    public async Task<RecordResult<PayrollFetchResult>> FetchEmployeesAsync(Guid periodId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayrollFetchResult>.Fail(error!);
        }

        if (period.Status != PayrollPeriod.Statuses.Draft)
        {
            return RecordResult<PayrollFetchResult>.Fail(RecordErrorCode.Conflict, PayrollMessages.PeriodDraftOnly);
        }

        (DateOnly start, DateOnly end) = Month(period);
        var employees = await Set<Employee>().Where(e => e.HireDate <= end && (e.TerminationDate == null || e.TerminationDate >= start))
            .Select(e => new { e.Id, e.UserId, e.HireDate, e.TerminationDate }).ToListAsync(cancellationToken);
        HashSet<Guid> existing = [.. await Set<PayrollLine>().Where(l => l.PeriodId == periodId).Select(l => l.EmployeeId).ToListAsync(cancellationToken)];
        Guid? me = context.CurrentUserId;

        return await pipeline.RunAtomicAsync(async ct =>
        {
            int added = 0;
            int skippedOwn = 0;
            foreach (var employee in employees)
            {
                if (existing.Contains(employee.Id))
                {
                    continue;
                }

                // Görev ayrımı: kendi bordro satırınızı açamazsınız.
                if (me is not null && employee.UserId == me)
                {
                    skippedOwn++;
                    continue;
                }

                RecordResult<RecordData> created = await pipeline.CreateAsync(new RecordCommand(HrModule.Entities.PayrollLine, null, new JsonObject
                {
                    ["periodId"] = periodId.ToString(),
                    ["employeeId"] = employee.Id.ToString(),
                    ["workedDays"] = EmploymentDays(employee.HireDate, employee.TerminationDate, start, end),
                    ["paidLeaveDays"] = 0m,
                    ["unpaidLeaveDays"] = 0m,
                    ["overtimeHours"] = 0m,
                }), ct);
                if (!created.IsSuccess)
                {
                    return RecordResult<PayrollFetchResult>.Fail(created.Error!);
                }

                added++;
            }

            return RecordResult<PayrollFetchResult>.Ok(new PayrollFetchResult(added, existing.Count, skippedOwn));
        }, cancellationToken);
    }

    public async Task<RecordResult<PayrollSuggestResult>> SuggestLeavesAsync(Guid periodId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayrollSuggestResult>.Fail(error!);
        }

        if (period.Status != PayrollPeriod.Statuses.Draft)
        {
            return RecordResult<PayrollSuggestResult>.Fail(RecordErrorCode.Conflict, PayrollMessages.PeriodDraftOnly);
        }

        (DateOnly start, DateOnly end) = Month(period);
        List<PayrollLine> lines = await Set<PayrollLine>().Where(l => l.PeriodId == periodId).ToListAsync(cancellationToken);
        Dictionary<Guid, string> names = [];
        await EmployeeNames.LoadAsync(context, lines.Select(l => l.EmployeeId), names, cancellationToken);
        var employees = (await Set<Employee>().Where(e => Set<PayrollLine>().Any(l => l.PeriodId == periodId && l.EmployeeId == e.Id))
            .Select(e => new { e.Id, e.HireDate, e.TerminationDate }).ToListAsync(cancellationToken)).ToDictionary(e => e.Id);
        List<LeaveRequest> leaves = await Set<LeaveRequest>().Where(r => r.Status == LeaveRequest.Statuses.Approved && r.StartDate <= end && r.EndDate >= start
            && Set<PayrollLine>().Any(l => l.PeriodId == periodId && l.EmployeeId == r.EmployeeId)).ToListAsync(cancellationToken);

        // Onaylı izinler ay sınırına bölünür ve ayın TAKVİM günü olarak sayılır (çalışılan gün de takvim günüdür; iş günü sayılsaydı
        // hafta sonu çalışılan günden düşülmezdi). Yarım gün izin 0,5; ücretsiz izin ayrı, diğer bütün kategoriler ücretli sayılır.
        Dictionary<Guid, (decimal Paid, decimal Unpaid)> days = [];
        foreach (LeaveRequest leave in leaves)
        {
            var window = employees[leave.EmployeeId];
            DateOnly from = new[] { leave.StartDate, start, window.HireDate }.Max();
            DateOnly to = new[] { leave.EndDate, end, window.TerminationDate ?? DateOnly.MaxValue }.Min();
            decimal count = to < from ? 0m : leave.HalfDay && leave.StartDate == leave.EndDate ? 0.5m : to.DayNumber - from.DayNumber + 1;
            (decimal paid, decimal unpaid) = days.GetValueOrDefault(leave.EmployeeId);
            days[leave.EmployeeId] = leave.LeaveCategory == HrModule.LeaveCategories.Unpaid ? (paid, unpaid + count) : (paid + count, unpaid);
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            List<PayrollSuggestedLine> result = [];
            int updated = 0;
            foreach (PayrollLine line in lines)
            {
                (decimal paid, decimal unpaid) = days.GetValueOrDefault(line.EmployeeId);
                paid = HalfStep(paid);
                unpaid = HalfStep(unpaid);
                var employee = employees[line.EmployeeId];
                decimal worked = Math.Max(0m, EmploymentDays(employee.HireDate, employee.TerminationDate, start, end) - paid - unpaid);
                result.Add(new PayrollSuggestedLine(line.Id, line.EmployeeId, names.GetValueOrDefault(line.EmployeeId) ?? string.Empty, worked, paid, unpaid));
                if (worked == line.WorkedDays && paid == line.PaidLeaveDays && unpaid == line.UnpaidLeaveDays)
                {
                    continue;
                }

                RecordResult<RecordData> saved = await pipeline.UpdateAsync(new RecordCommand(HrModule.Entities.PayrollLine, line.Id, new JsonObject
                {
                    ["workedDays"] = worked,
                    ["paidLeaveDays"] = paid,
                    ["unpaidLeaveDays"] = unpaid,
                }, line.Version), ct);
                if (!saved.IsSuccess)
                {
                    return RecordResult<PayrollSuggestResult>.Fail(saved.Error!);
                }

                updated++;
            }

            return RecordResult<PayrollSuggestResult>.Ok(new PayrollSuggestResult(updated, result));
        }, cancellationToken);
    }

    public async Task<RecordResult<PayrollCalculationView>> CalculationAsync(Guid periodId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayrollCalculationView>.Fail(error!);
        }

        List<PayrollLine> lines = await Set<PayrollLine>().Where(l => l.PeriodId == periodId).OrderBy(l => l.CreatedAt).ToListAsync(cancellationToken);
        Dictionary<Guid, string> names = [];
        await EmployeeNames.LoadAsync(context, lines.Select(l => l.EmployeeId), names, cancellationToken);
        string Name(Guid id) => names.GetValueOrDefault(id) ?? string.Empty;
        List<string> warnings = [];

        // Kilitli dönem (ve kilitlendikten sonra iptal edilen dönem): dondurulmuş sonuçlar; mevzuat ve kartlar yeniden okunmaz.
        // Satırında ücret kartı dolu olan iptal dönem önceden kilitlenmiştir; taslakken iptal edilenin hesabı canlı kalır.
        if (period.Status == PayrollPeriod.Statuses.Locked
            || (period.Status == PayrollPeriod.Statuses.Cancelled && lines.Any(l => l.SalaryCardId is not null)))
        {
            List<PayrollCalculationLine> frozen = [.. lines.Select(l => new PayrollCalculationLine(
                l.Id, l.EmployeeId, Name(l.EmployeeId), false, l.SalaryCardId, null, l.MonthlyGross, FromLine(l), []))];
            return RecordResult<PayrollCalculationView>.Ok(View(period, true, frozen, warnings));
        }

        if (await PreviousNotLockedAsync(period, cancellationToken))
        {
            warnings.Add(PayrollWorkflowMessages.PreviousNotLocked);
        }

        PayrollParameterSet? set = await ParameterSetAsync(period, cancellationToken);
        if (set is null)
        {
            warnings.Add(PayrollWorkflowMessages.NoParameters.Text);
            return RecordResult<PayrollCalculationView>.Ok(View(period, false,
                [.. lines.Select(l => new PayrollCalculationLine(l.Id, l.EmployeeId, Name(l.EmployeeId), false, null, null, 0m, null, []))], warnings));
        }

        List<PayrollCalculationLine> calculated = [.. (await ComputeAsync(period, lines, set, cancellationToken)).Select(c =>
            new PayrollCalculationLine(c.Line.Id, c.Line.EmployeeId, Name(c.Line.EmployeeId), c.Card is null, c.Card?.Id, c.Card?.Kind, c.MonthlyGross, c.Result, c.Warnings))];
        return RecordResult<PayrollCalculationView>.Ok(View(period, false, calculated, warnings));
    }

    public async Task<PayrollLockResult> LockAsync(Guid periodId, long version, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return new PayrollLockResult(RecordResult<RecordData>.Fail(error!));
        }

        if (period.Status != PayrollPeriod.Statuses.Draft)
        {
            return new PayrollLockResult(RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollMessages.PeriodDraftOnly));
        }

        if (version != period.Version)
        {
            return new PayrollLockResult(RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(version, period.Version)));
        }

        if (!await Set<PayrollLine>().AnyAsync(l => l.PeriodId == periodId, cancellationToken))
        {
            return new PayrollLockResult(RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollWorkflowMessages.NoLines));
        }

        // Görev ayrımı: kendi satırı olan dönemi kilitleyemez.
        if (context.CurrentUserId is { } me && await Set<Employee>().AnyAsync(
                e => e.UserId == me && Set<PayrollLine>().Any(l => l.PeriodId == periodId && l.EmployeeId == e.Id), cancellationToken))
        {
            return new PayrollLockResult(RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, PayrollMessages.OwnRecord));
        }

        if (await Set<PayrollPeriod>().AnyAsync(p => p.CompanyId == period.CompanyId && p.Year == period.Year && p.Month > period.Month
                && p.Status == PayrollPeriod.Statuses.Locked, cancellationToken))
        {
            return new PayrollLockResult(RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollWorkflowMessages.LaterLocked));
        }

        PayrollParameterSet? set = await ParameterSetAsync(period, cancellationToken);
        if (set is null)
        {
            return new PayrollLockResult(RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollWorkflowMessages.NoParameters));
        }

        // Satırlar, kalemler ve hesap kilitle aynı işlemde okunur: eşzamanlı kalem eklemesi dondurulan sonuçla uyuşmazlık yaratmaz.
        List<PayrollMissingCard>? missing = null;
        PayrollJournalResult? journal = null;
        RecordResult<RecordData> locked = await pipeline.RunAtomicAsync(async ct =>
        {
            List<PayrollLine> lines = await Set<PayrollLine>().Where(l => l.PeriodId == periodId).OrderBy(l => l.CreatedAt).ToListAsync(ct);
            if (lines.Count == 0)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollWorkflowMessages.NoLines);
            }

            List<Computed> computed = await ComputeAsync(period, lines, set, ct);
            if (computed.Where(c => c.Card is null).ToList() is { Count: > 0 } withoutCard)
            {
                Dictionary<Guid, string> names = [];
                await EmployeeNames.LoadAsync(context, withoutCard.Select(c => c.Line.EmployeeId), names, ct);
                missing = [.. withoutCard.Select(c => new PayrollMissingCard(c.Line.EmployeeId, names.GetValueOrDefault(c.Line.EmployeeId) ?? string.Empty))
                    .OrderBy(m => m.EmployeeName, StringComparer.CurrentCulture)];
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollWorkflowMessages.MissingCards(missing));
            }

            foreach (Computed c in computed)
            {
                freeze.Lines[c.Line.Id] = new FrozenPayrollLine(c.Card!.Id, c.MonthlyGross, c.Result!);
            }

            freeze.ParameterSetId = set.Id;
            foreach (Computed c in computed)
            {
                // Sonuç alanları hesaplayıcıdan depoya PayrollFreeze ile gider; değerler yalnızca kayıtlı satıra yazılır.
                RecordResult<RecordData> frozen = await pipeline.UpdateAsync(new RecordCommand(
                    HrModule.Entities.PayrollLine, c.Line.Id, new JsonObject { ["salaryCardId"] = c.Card!.Id.ToString() }, c.Line.Version), ct);
                if (!frozen.IsSuccess)
                {
                    return frozen;
                }
            }

            // Muhasebe tahakkuk fişi (isteğe bağlı bağımlılık): aynı işlemde yazılır; Failed ise bütün kilit geri alınır (409).
            if (services.GetService<IPayrollJournalPoster>() is { } poster)
            {
                journal = await poster.PostPayrollAsync(JournalRequest(period, computed.Select(c => c.Result!)), ct);
                if (journal.Outcome == PayrollJournalOutcome.Failed)
                {
                    return JournalFailure(journal);
                }
            }

            using (context.Gate.Open(HrModule.Permissions.PayrollManage, PayrollPeriod.Statuses.Locked, reason: null))
            {
                return await pipeline.UpdateAsync(new RecordCommand(
                    HrModule.Entities.PayrollPeriod, periodId, new JsonObject { ["status"] = PayrollPeriod.Statuses.Locked }, version), ct);
            }
        }, cancellationToken);
        if (locked.IsSuccess && journal is not null)
        {
            locked = RecordResult<RecordData>.Ok(WithJournal(locked.Value!, journal));
        }

        return missing is null ? new PayrollLockResult(locked) : new PayrollLockResult(locked, missing);
    }

    public async Task<RecordResult<RecordData>> CancelPeriodAsync(Guid periodId, long version, string? reason, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > PayrollPeriod.CancelReasonMaxLength)
        {
            // Gerekçe geçersizse CancelAsync doğrulama hatasını verir.
            return await CancelAsync(HrModule.Entities.PayrollPeriod, periodId, version, reason, PayrollPeriod.CancelReasonMaxLength, PayrollPeriod.Statuses.Cancelled, cancellationToken);
        }

        // Kilitli dönemin tahakkuk fişi aynı işlemde ters kayıtla sıfırlanır; iptal başarısız olursa ters kayıt da geri alınır.
        PayrollJournalResult? journal = null;
        RecordResult<RecordData> cancelled = await pipeline.RunAtomicAsync(async ct =>
        {
            // Ödeme ve fiş üretme ile aynı kilit: ödenirken iptal edilemez.
            await LockPeriodAsync(periodId, ct);
            (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, ct);
            if (period is null)
            {
                return RecordResult<RecordData>.Fail(error!);
            }

            if (period.Status == PayrollPeriod.Statuses.Locked && services.GetService<IPayrollJournalPoster>() is { } poster)
            {
                journal = await poster.ReversePayrollAsync(periodId, reason.Trim(), ct);
                if (journal.Outcome == PayrollJournalOutcome.Failed)
                {
                    return JournalFailure(journal);
                }
            }

            return await CancelAsync(HrModule.Entities.PayrollPeriod, periodId, version, reason, PayrollPeriod.CancelReasonMaxLength, PayrollPeriod.Statuses.Cancelled, ct);
        }, cancellationToken);
        return cancelled.IsSuccess && journal is not null ? RecordResult<RecordData>.Ok(WithJournal(cancelled.Value!, journal)) : cancelled;
    }

    private static RecordResult<RecordData> JournalFailure(PayrollJournalResult journal)
    {
        ServerMessage message = new(journal.Message ?? string.Empty, journal.MessageKey, [.. journal.MessageArgs]);
        return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, message, [new RecordFieldError(journal.Field ?? "journal", message)]);
    }

    /// <summary>Dönem toplamları (dondurulan satır sonuçlarının toplamı) ve şirket; fiş tarihi ayın son günüdür.</summary>
    private static PayrollJournalRequest JournalRequest(PayrollPeriod period, IEnumerable<PayrollResult> results)
    {
        List<PayrollResult> all = [.. results];
        return new PayrollJournalRequest(
            period.CompanyId,
            period.Id,
            string.Create(CultureInfo.InvariantCulture, $"{period.Year}/{period.Month:00}"),
            Month(period).End,
            all.Sum(r => r.TotalGross),
            all.Sum(r => r.SgkEmployee),
            all.Sum(r => r.UnemploymentEmployee),
            all.Sum(r => r.IncomeTaxPayable),
            all.Sum(r => r.StampTax),
            all.Sum(r => r.DeductionsTotal),
            all.Sum(r => r.NetPay),
            all.Sum(r => r.SgkEmployer),
            all.Sum(r => r.UnemploymentEmployer));
    }

    /// <summary>
    /// Yanıta "journal" bilgisi eklenir (tablo alanı değildir; yalnızca bu yanıtta): status = posted/skipped, number (yazıldıysa), reason ve reasonKey
    /// (atlandıysa). Arayüz bunu toast'ta gösterir. Tutar taşımaz.
    /// </summary>
    private static RecordData WithJournal(RecordData data, PayrollJournalResult journal)
    {
        JsonObject values = (JsonObject)data.Values.DeepClone();
        JsonObject info = new() { ["status"] = journal.Outcome == PayrollJournalOutcome.Posted ? "posted" : "skipped" };
        if (journal.Outcome == PayrollJournalOutcome.Posted)
        {
            info["number"] = journal.Number;
        }
        else
        {
            info["reason"] = journal.Message;
            info["reasonKey"] = journal.MessageKey;
        }

        values["journal"] = info;
        return data with { Values = values };
    }

    public Task<RecordResult<RecordData>> CancelSalaryCardAsync(Guid cardId, long version, string? reason, CancellationToken cancellationToken) =>
        CancelAsync(HrModule.Entities.SalaryCard, cardId, version, reason, SalaryCard.CancelReasonMaxLength, SalaryCard.Statuses.Cancelled, cancellationToken);

    public async Task<RecordResult<PayrollCsvFile>> ExportAsync(Guid periodId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayrollCsvFile>.Fail(error!);
        }

        if (period.Status != PayrollPeriod.Statuses.Locked)
        {
            return RecordResult<PayrollCsvFile>.Fail(RecordErrorCode.Conflict, PayrollWorkflowMessages.ExportOnlyLocked);
        }

        bool includeNationalId = await context.Access.HasPermissionAsync(HrModule.Permissions.EmployeesPersonal, cancellationToken);
        List<PayrollLine> lines = await Set<PayrollLine>().Where(l => l.PeriodId == periodId).ToListAsync(cancellationToken);
        var people = (await Set<Employee>().Where(e => Set<PayrollLine>().Any(l => l.PeriodId == periodId && l.EmployeeId == e.Id))
            .Join(Set<Person>(), e => e.PersonId, p => p.Id, (e, p) => new { e.Id, e.EmployeeNumber, e.NationalId, Name = (p.FirstName + " " + p.LastName).Trim() })
            .ToListAsync(cancellationToken)).ToDictionary(p => p.Id);

        string[] headers =
        [
            "Çalışan", "Sicil no", "T.C. kimlik no", "Çalışılan gün", "Ücretli izin günü", "Ücretsiz izin günü", "Fazla mesai (saat)", "Ödenecek gün",
            "Aylık brüt", "Brüt ücret", "Ek ödemeler", "Toplam brüt", "SGK matrahı", "SGK işçi payı", "İşsizlik işçi payı", "Gelir vergisi matrahı",
            "Kümülatif GV matrahı", "Gelir vergisi", "Gelir vergisi istisnası", "Damga vergisi", "Damga vergisi istisnası", "Kesintiler", "Net ücret",
            "SGK işveren payı", "İşsizlik işveren payı", "İşveren maliyeti",
        ];
        StringBuilder csv = new();
        csv.Append(string.Join(';', headers.Select(Cell))).Append("\r\n");
        foreach (PayrollLine l in lines.OrderBy(l => people.GetValueOrDefault(l.EmployeeId)?.Name, StringComparer.CurrentCulture))
        {
            var person = people.GetValueOrDefault(l.EmployeeId);
            string[] cells =
            [
                Cell(person?.Name), Cell(person?.EmployeeNumber), Cell(includeNationalId ? person?.NationalId : null),
                Num(l.WorkedDays), Num(l.PaidLeaveDays), Num(l.UnpaidLeaveDays), Num(l.OvertimeHours), Num(l.PayableDays),
                Num(l.MonthlyGross), Num(l.GrossPay), Num(l.AdditionsTotal), Num(l.TotalGross), Num(l.SgkBase), Num(l.SgkEmployee), Num(l.UnemploymentEmployee),
                Num(l.GvBase), Num(l.CumulativeGvBase), Num(l.IncomeTax), Num(l.IncomeTaxExemption), Num(l.StampTax), Num(l.StampTaxExemption),
                Num(l.DeductionsTotal), Num(l.NetPay), Num(l.SgkEmployer), Num(l.UnemploymentEmployer), Num(l.EmployerCost),
            ];
            csv.Append(string.Join(';', cells)).Append("\r\n");
        }

        // Denetim kaydı kişi sayısını ve T.C. no sütununun dolu olup olmadığını yazar; tutar yazmaz.
        await exportAudit.RecordAsync(
            HrModule.Entities.PayrollLine, lines.Count, new Dictionary<string, string> { ["periodId"] = periodId.ToString() },
            new JsonObject { ["nationalId"] = includeNationalId }, cancellationToken);

        byte[] content = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
        return RecordResult<PayrollCsvFile>.Ok(new PayrollCsvFile(string.Create(CultureInfo.InvariantCulture, $"bordro-{period.Year}-{period.Month:00}.csv"), content));
    }

    private static string Cell(string? value)
    {
        string text = CsvText.Escape(value);
        return text.Contains(';') && !text.StartsWith('"') ? "\"" + text + "\"" : text;
    }

    private static string Num(decimal value) => value.ToString("0.##", CsvNumbers);

    private async Task<RecordResult<RecordData>> CancelAsync(
        string entityKey, Guid id, long version, string? reason, int maxLength, string status, CancellationToken cancellationToken)
    {
        string? trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, PayrollMessages.ReasonRequired, [new RecordFieldError("reason", PayrollMessages.ReasonRequired)]);
        }

        if (trimmed.Length > maxLength)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, PayrollWorkflowMessages.ReasonTooLong(maxLength),
                [new RecordFieldError("reason", PayrollWorkflowMessages.ReasonTooLong(maxLength))]);
        }

        // Önce kayıt boru hattından okunur: göremeyen için kayıt yoktur (404).
        RecordResult<RecordData> record = await pipeline.GetAsync(new RecordRef(entityKey, id), cancellationToken);
        if (!record.IsSuccess)
        {
            return record;
        }

        using (context.Gate.Open(HrModule.Permissions.PayrollManage, status, trimmed))
        {
            return await pipeline.UpdateAsync(new RecordCommand(entityKey, id, new JsonObject { ["status"] = status }, version), cancellationToken);
        }
    }

    /// <summary>Dönemi boru hattından (izin ve şirket kapsamı) doğrular, ardından varlığı okur; göremeyen için 404.</summary>
    private async Task<(PayrollPeriod? Period, RecordError? Error)> LoadPeriodAsync(Guid periodId, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> record = await pipeline.GetAsync(new RecordRef(HrModule.Entities.PayrollPeriod, periodId), cancellationToken);
        if (!record.IsSuccess)
        {
            return (null, record.Error);
        }

        PayrollPeriod? period = await Set<PayrollPeriod>().SingleOrDefaultAsync(p => p.Id == periodId, cancellationToken);
        return period is null
            ? (null, new RecordError(RecordErrorCode.NotFound, PayrollMessages.PeriodNotFound))
            : (period, null);
    }

    private static (DateOnly Start, DateOnly End) Month(PayrollPeriod period) =>
        (new DateOnly(period.Year, period.Month, 1), new DateOnly(period.Year, period.Month, DateTime.DaysInMonth(period.Year, period.Month)));

    /// <summary>İşe giriş ve ayrılışa göre ayda çalışılan takvim günü (ay tam çalışıldıysa ayın gün sayısı).</summary>
    private static decimal EmploymentDays(DateOnly hireDate, DateOnly? terminationDate, DateOnly start, DateOnly end)
    {
        DateOnly from = hireDate > start ? hireDate : start;
        DateOnly to = terminationDate is { } t && t < end ? t : end;
        return to < from ? 0m : to.DayNumber - from.DayNumber + 1;
    }

    private static decimal HalfStep(decimal value) => Math.Round(value * 2m, MidpointRounding.AwayFromZero) / 2m;

    /// <summary>Dönem tarihinde geçerli mevzuat kaydı: dönem başına kadar başlayan en yeni kayıt.</summary>
    private Task<PayrollParameterSet?> ParameterSetAsync(PayrollPeriod period, CancellationToken cancellationToken)
    {
        DateOnly start = Month(period).Start;
        return Set<PayrollParameterSet>().Where(p => p.EffectiveFrom <= start).OrderByDescending(p => p.EffectiveFrom).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Aynı yıl ve şirkette önceki ay kilitli değil mi (ocak için uyarı yok).</summary>
    private async Task<bool> PreviousNotLockedAsync(PayrollPeriod period, CancellationToken cancellationToken) =>
        period.Month > 1 && !await Set<PayrollPeriod>().AnyAsync(
            p => p.CompanyId == period.CompanyId && p.Year == period.Year && p.Month == period.Month - 1 && p.Status == PayrollPeriod.Statuses.Locked, cancellationToken);

    private sealed record Computed(PayrollLine Line, SalaryCard? Card, decimal MonthlyGross, PayrollResult? Result, IReadOnlyList<string> Warnings);

    /// <summary>
    /// Satırların hesabı: dönemin son gününe göre geçerli etkin kart, kümülatif matrah yalnızca aynı yıl ve şirketin önceki kilitli dönemlerinden.
    /// Kartı olmayan satırın sonucu yoktur.
    /// </summary>
    private async Task<List<Computed>> ComputeAsync(PayrollPeriod period, List<PayrollLine> lines, PayrollParameterSet set, CancellationToken cancellationToken)
    {
        (DateOnly start, DateOnly end) = Month(period);
        PayrollParameters parameters = new(
            set.MinWageGross, set.SgkEmployeeRate, set.UnemploymentEmployeeRate, set.SgkEmployerRate, set.EmployerDiscountRate, set.UnemploymentEmployerRate,
            set.SgkCeilingMultiplier, set.StampTaxRate, IncomeTaxBrackets.Parse(set.IncomeTaxBrackets) ?? []);
        int daysInMonth = DateTime.DaysInMonth(period.Year, period.Month);

        List<SalaryCard> cards = await Set<SalaryCard>().Where(c => c.Status == SalaryCard.Statuses.Active && c.EffectiveFrom <= end
            && Set<PayrollLine>().Any(l => l.PeriodId == period.Id && l.EmployeeId == c.EmployeeId)).ToListAsync(cancellationToken);
        var previous = (await Set<PayrollLine>().Where(l => l.CompanyId == period.CompanyId)
            .Join(Set<PayrollPeriod>().Where(p => p.CompanyId == period.CompanyId && p.Year == period.Year && p.Month < period.Month && p.Status == PayrollPeriod.Statuses.Locked),
                l => l.PeriodId, p => p.Id, (l, p) => new { l.EmployeeId, l.GvBase, l.MinWageGvBase })
            .GroupBy(x => x.EmployeeId).Select(g => new { EmployeeId = g.Key, Gv = g.Sum(x => x.GvBase), Min = g.Sum(x => x.MinWageGvBase) })
            .ToListAsync(cancellationToken)).ToDictionary(x => x.EmployeeId);
        var items = (await Set<PayrollLineItem>().Where(i => Set<PayrollLine>().Any(l => l.Id == i.LineId && l.PeriodId == period.Id))
            .Select(i => new { i.LineId, i.Kind, i.Amount }).ToListAsync(cancellationToken)).ToLookup(i => i.LineId);

        List<Computed> result = [];
        foreach (PayrollLine line in lines)
        {
            List<SalaryCard> own = [.. cards.Where(c => c.EmployeeId == line.EmployeeId).OrderByDescending(c => c.EffectiveFrom)];
            if (own.Count == 0)
            {
                result.Add(new Computed(line, null, 0m, null, [PayrollWorkflowMessages.CardMissing]));
                continue;
            }

            SalaryCard card = own[0];
            List<string> warnings = [];
            if (card.EffectiveFrom > start && own.Count > 1)
            {
                warnings.Add(PayrollWorkflowMessages.MidMonthRaise);
            }

            var prior = previous.GetValueOrDefault(line.EmployeeId);
            decimal previousGv = prior?.Gv ?? 0m;
            decimal previousMin = prior?.Min ?? 0m;
            decimal monthlyGross = card.Kind == SalaryCard.Kinds.Net
                ? PayrollCalculator.SolveMonthlyGross(card.Amount, parameters, previousGv, previousMin)
                : card.Amount;
            decimal additions = items[line.Id].Where(i => i.Kind == PayrollLineItem.Kinds.Addition).Sum(i => i.Amount);
            decimal deductions = items[line.Id].Where(i => i.Kind == PayrollLineItem.Kinds.Deduction).Sum(i => i.Amount);
            PayrollResult calculated = PayrollCalculator.Calculate(new PayrollInput(
                monthlyGross, line.WorkedDays, line.PaidLeaveDays, daysInMonth, additions, deductions, previousGv, previousMin, parameters));
            result.Add(new Computed(line, card, monthlyGross, calculated, warnings));
        }

        return result;
    }

    private static PayrollResult FromLine(PayrollLine l) => new(
        l.PayableDays, l.GrossPay, l.AdditionsTotal, l.TotalGross, l.SgkBase, l.SgkEmployee, l.UnemploymentEmployee, l.GvBase, l.CumulativeGvBase,
        l.MinWageGvBase, l.CumulativeMinWageBase, l.IncomeTax, l.IncomeTaxExemption, l.StampTax, l.StampTaxExemption, l.DeductionsTotal, l.NetPay,
        l.SgkEmployer, l.UnemploymentEmployer, l.EmployerCost);

    private static PayrollCalculationView View(PayrollPeriod period, bool frozen, List<PayrollCalculationLine> lines, List<string> warnings)
    {
        List<PayrollResult> results = [.. lines.Where(l => l.Result is not null).Select(l => l.Result!)];
        PayrollCalculationTotals totals = new(
            results.Sum(r => r.TotalGross), results.Sum(r => r.IncomeTaxPayable), results.Sum(r => r.StampTax), results.Sum(r => r.NetPay), results.Sum(r => r.EmployerCost));
        return new PayrollCalculationView(period.Id, period.Year, period.Month, period.Status, frozen, period.ParameterSetId, lines, totals, warnings);
    }
}

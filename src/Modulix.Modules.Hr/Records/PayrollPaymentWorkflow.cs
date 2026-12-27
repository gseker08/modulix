using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Hr.Domain;
using Modulix.Shared.Hr;

namespace Modulix.Modules.Hr.Records;

/// <summary>
/// Dönem maaş ödemesi komutları (ADR-0063): ödeme durumu, toplu ya da seçili/kısmi ödeme, ödemeyi geri alma, eksik fişleri üretme ve banka ödeme
/// listesi. Yazan komutlar dönem başına kilit alır (iptal ile ortak) ve dönemi, ödemeleri, kalanı kilitten sonra okur; ödeme kaydı, satırları,
/// muhasebe fişi ve dönem güncellemesi aynı işlemdedir. Denetime IBAN ve tutar yazılmaz.
/// </summary>
internal partial interface IPayrollWorkflow
{
    Task<RecordResult<PayrollPaymentDto>> PaymentStatusAsync(Guid periodId, CancellationToken cancellationToken);

    /// <summary>Kilitli dönemin eksik tahakkuk fişini, sonra fişi eksik her geçerli ödemenin fişini üretir.</summary>
    Task<RecordResult<PayrollJournalGenerationDto>> GenerateJournalsAsync(Guid periodId, CancellationToken cancellationToken);

    /// <summary><paramref name="lines"/> null ise bütün kalanlar ödenir.</summary>
    Task<RecordResult<RecordData>> PayAsync(
        Guid periodId, long version, DateOnly? paidOn, string? method, IReadOnlyList<PayrollPaymentLineAmount>? lines, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CancelPaymentAsync(Guid periodId, Guid paymentId, long version, string? reason, CancellationToken cancellationToken);

    /// <summary>Banka ödeme listesi: ödeme kimliği verilmezse kalanlar, verilirse o ödemenin satır ve tutarları.</summary>
    Task<RecordResult<PayrollCsvFile>> BankListAsync(Guid periodId, Guid? paymentId, CancellationToken cancellationToken);
}

/// <summary>Ödeme komutlarının sunucu iletileri.</summary>
internal static class PayrollPaymentWorkflowMessages
{
    public static ServerMessage DateRequired => ServerMessage.Of("hr.server.payroll.payment-date-required", "Ödeme tarihi zorunludur.");

    public static ServerMessage DateRange => ServerMessage.Of("hr.server.payroll.payment-date-range", "Ödeme tarihi dönemin ilk gününden önce ve bugünden ileri olamaz.");

    public static ServerMessage Method => ServerMessage.Of("hr.server.payroll.payment-method", "Ödeme yöntemi banka ya da kasa olmalıdır.");

    public static ServerMessage NoAccrual => ServerMessage.Of("hr.server.payroll.payment-no-accrual", "Dönemin tahakkuk fişi olmadığı için ödeme fişi yazılmadı.");

    public static ServerMessage LinesRequired => ServerMessage.Of("hr.server.payroll.payment-lines-required", "Ödenecek en az bir çalışan seçin.");

    public static ServerMessage LineInvalid => ServerMessage.Of("hr.server.payroll.payment-line-invalid", "Seçilen satır bu döneme ait değil.");

    public static ServerMessage LineDuplicate => ServerMessage.Of("hr.server.payroll.payment-line-duplicate", "Aynı çalışan ödemede bir kez yer alabilir.");

    public static ServerMessage Amount => ServerMessage.Of("hr.server.payroll.payment-amount", "Tutar sıfırdan büyük ve en çok 2 ondalıklı olmalıdır.");

    public static ServerMessage AmountOver => ServerMessage.Of("hr.server.payroll.payment-amount-over", "Tutar kalan tutarı aşamaz.");

    public static ServerMessage NothingDue => ServerMessage.Of("hr.server.payroll.payment-nothing-due", "Dönemde ödenecek tutar yok.");

    public static ServerMessage OwnLine => ServerMessage.Of(
        "hr.server.payroll.payment-own-line", "Ödemede kendi bordro satırınız var; kendi satırınızı seçmeden diğer çalışanları ödeyin.");

    public static ServerMessage NotFound => ServerMessage.Of("hr.server.payroll.payment-not-found", "Bordro ödemesi bulunamadı.");

    public static ServerMessage AlreadyCancelled => ServerMessage.Of("hr.server.payroll.payment-already-cancelled", "Bu ödeme zaten geri alınmış.");

    public static ServerMessage LegacyFirst => ServerMessage.Of("hr.server.payroll.payment-legacy-first", "Önce eski ödemeyi geri alın.");

    public static ServerMessage WorkflowOnly => ServerMessage.Of("hr.server.payroll.payment-workflow-only", "Bordro ödemesi yalnızca ödeme ve geri alma işlemleriyle değişir.");

    public static ServerMessage BankListCash => ServerMessage.Of("hr.server.payroll.bank-list-cash", "Kasa ödemesinin banka listesi alınamaz.");

    public static ServerMessage BankListCancelled => ServerMessage.Of("hr.server.payroll.bank-list-cancelled", "Geri alınmış ödemenin banka listesi alınamaz.");

    public static ServerMessage BankListPermission =>
        ServerMessage.Of("hr.server.payroll.bank-list-permission", "Banka ödeme listesi için bordro görüntüleme ve özlük bilgisi izni gerekir.");
}

internal sealed partial class PayrollWorkflow
{
    /// <summary>
    /// Dönemin ödeme görünümü: bordro satırları, bütün ödemeler ve satırları. Ödenmiş işaretli (PaidOn dolu) dönemde kalan yoktur; geçerli ödeme
    /// kayıtlarının karşılamadığı tutar "eski ödeme"dir (kayıt öncesi ya da eski sürümün toplu işaretlemesi).
    /// </summary>
    private sealed record PaymentState(PayrollPeriod Period, List<PayrollLine> Lines, List<PayrollPayment> Payments, List<PayrollPaymentLine> PaymentLines)
    {
        /// <summary>Geçerli ödeme kayıtlarının satır başına toplamı (bir kez hesaplanır).</summary>
        private Dictionary<Guid, decimal> Recorded { get; } = PaymentLines
            .Where(l => Payments.Any(p => p.Id == l.PaymentId && p.Status == PayrollPayment.Statuses.Active))
            .GroupBy(l => l.PayrollLineId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));

        private bool MarkedPaid => Period.PaidOn is not null;

        private bool HasActive => Payments.Any(p => p.Status == PayrollPayment.Statuses.Active);

        public bool Legacy => MarkedPaid && (!HasActive || Lines.Any(l => Due(l) > Recorded.GetValueOrDefault(l.Id)));

        /// <summary>Eski ödemenin satır tutarları: ödenebilirden kayıtlı ödemeler düşülür.</summary>
        public Dictionary<Guid, decimal> LegacyAmounts() => Lines
            .Select(l => (l.Id, Amount: Due(l) - Recorded.GetValueOrDefault(l.Id)))
            .Where(l => l.Amount > 0m)
            .ToDictionary(l => l.Id, l => l.Amount);

        public static decimal Due(PayrollLine line) => Math.Max(line.NetPay, 0m);

        public decimal PaidOf(PayrollLine line) => MarkedPaid ? Due(line) : Recorded.GetValueOrDefault(line.Id);

        public decimal Remaining(PayrollLine line) => Math.Max(Due(line) - PaidOf(line), 0m);

        /// <summary>Ödeme durumu: <c>none</c>, <c>partial</c> ya da <c>paid</c>.</summary>
        public string State => MarkedPaid ? "paid"
            : !HasActive ? "none"
            : Lines.All(l => Remaining(l) == 0m) ? "paid" : "partial";
    }

    private async Task<PaymentState> LoadStateAsync(PayrollPeriod period, CancellationToken cancellationToken) => new(
        period,
        await Set<PayrollLine>().Where(l => l.PeriodId == period.Id).ToListAsync(cancellationToken),
        await Set<PayrollPayment>().Where(p => p.PeriodId == period.Id).OrderBy(p => p.CreatedAt).ToListAsync(cancellationToken),
        await Set<PayrollPaymentLine>().Where(l => l.PeriodId == period.Id).ToListAsync(cancellationToken));

    public async Task<RecordResult<PayrollPaymentDto>> PaymentStatusAsync(Guid periodId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayrollPaymentDto>.Fail(error!);
        }

        bool locked = period.Status == PayrollPeriod.Statuses.Locked;
        PaymentState state = await LoadStateAsync(period, cancellationToken);
        PayrollPeriodJournals journals = new(false, null, null);
        IReadOnlyDictionary<Guid, PayrollJournalRef> numbers = new Dictionary<Guid, PayrollJournalRef>();
        if (services.GetService<IPayrollPaymentJournalPoster>() is { } poster)
        {
            journals = await poster.FindAsync(periodId, cancellationToken);
            numbers = await poster.FindPaymentsAsync([.. state.Payments.Select(p => p.Id)], cancellationToken);
        }

        Dictionary<Guid, string> names = [];
        await EmployeeNames.LoadAsync(context, state.Lines.Select(l => l.EmployeeId), names, cancellationToken);
        HashSet<Guid> own = await OwnLineIdsAsync(periodId, cancellationToken);
        List<PayrollPaymentLineDto> lines = locked
            ? [.. state.Lines.Select(l => new PayrollPaymentLineDto(
                    l.Id, names.GetValueOrDefault(l.EmployeeId) ?? string.Empty, PaymentState.Due(l), state.PaidOf(l), state.Remaining(l), own.Contains(l.Id)))
                .OrderBy(l => l.EmployeeName, StringComparer.CurrentCulture)]
            : [];

        List<PayrollPaymentEntryDto> payments = [.. state.Payments.OrderBy(p => p.PaidOn).ThenBy(p => p.CreatedAt).Select(p => new PayrollPaymentEntryDto(
            p.Id, p.PaidOn, p.Method, p.PeopleCount, state.PaymentLines.Where(l => l.PaymentId == p.Id).Sum(l => l.Amount),
            p.Status == PayrollPayment.Statuses.Cancelled, p.CancelReason, numbers.GetValueOrDefault(p.Id)?.Number, false))];
        if (state.Legacy)
        {
            Dictionary<Guid, decimal> legacyAmounts = state.LegacyAmounts();
            payments.Add(new PayrollPaymentEntryDto(
                period.Id, period.PaidOn!.Value, period.PaymentMethod!, legacyAmounts.Count, legacyAmounts.Values.Sum(),
                false, null, journals.Payment?.Number, true));
        }

        string? paymentNumber = payments.LastOrDefault(p => !p.Cancelled)?.JournalNumber;
        bool missingEntry = state.Payments.Any(p => p.Status == PayrollPayment.Statuses.Active && !numbers.ContainsKey(p.Id))
            || (state.Legacy && journals.Payment is null && state.LegacyAmounts().Count > 0);
        bool canGenerate = locked && journals.Available && (journals.Accrual is null || missingEntry)
            && await context.Access.HasPermissionAsync(HrModule.Permissions.PayrollManage, cancellationToken);

        List<string>? missingIban = null;
        if (locked && await CanListBankAsync(cancellationToken)
            && await context.Access.HasPermissionAsync(HrModule.Permissions.PayrollExport, cancellationToken))
        {
            missingIban = [.. (await BankRowsAsync(periodId, RemainingAmounts(state), cancellationToken))
                .Where(r => string.IsNullOrWhiteSpace(r.Iban)).Select(r => r.Name)];
        }

        return RecordResult<PayrollPaymentDto>.Ok(new PayrollPaymentDto(
            period.Status,
            period.PaidOn,
            period.PaymentMethod,
            journals.Available,
            journals.Accrual is { } accrual ? new PayrollJournalRefDto(accrual.Number) : null,
            paymentNumber is null ? null : new PayrollJournalRefDto(paymentNumber),
            canGenerate,
            missingIban,
            (await clock.GetAsync(cancellationToken)).Today,
            state.State,
            period.Version,
            period.PaymentRevision,
            lines.Sum(l => l.Payable),
            lines.Sum(l => l.Paid),
            lines.Sum(l => l.Remaining),
            lines,
            payments));
    }

    public async Task<RecordResult<PayrollJournalGenerationDto>> GenerateJournalsAsync(Guid periodId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? found, RecordError? missing) = await LoadPeriodAsync(periodId, cancellationToken);
        if (found is null)
        {
            return RecordResult<PayrollJournalGenerationDto>.Fail(missing!);
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            await LockPeriodAsync(periodId, ct);
            (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, ct);
            if (period is null)
            {
                return RecordResult<PayrollJournalGenerationDto>.Fail(error!);
            }

            if (period.Status != PayrollPeriod.Statuses.Locked)
            {
                return RecordResult<PayrollJournalGenerationDto>.Fail(RecordErrorCode.Conflict, PayrollMessages.PeriodLockedOnly);
            }

            IPayrollJournalPoster accrualPoster = services.GetRequiredService<IPayrollJournalPoster>();
            IPayrollPaymentJournalPoster paymentPoster = services.GetRequiredService<IPayrollPaymentJournalPoster>();
            PaymentState state = await LoadStateAsync(period, ct);
            PayrollPeriodJournals journals = await paymentPoster.FindAsync(periodId, ct);

            PayrollJournalResult accrual = journals.Accrual is { } existing
                ? PayrollJournalResult.Posted(existing.EntryId, existing.Number)
                : await accrualPoster.PostPayrollAsync(JournalRequest(period, state.Lines.Select(FromLine)), ct);
            if (accrual.Outcome == PayrollJournalOutcome.Failed)
            {
                return GenerationFailure(accrual);
            }

            // Fişi beklenen ödemeler: geçerli ödeme kayıtları (kendi kimlikleriyle) ya da eski tam ödeme (dönem kimliğiyle).
            List<(Guid? PaymentId, DateOnly PaidOn, string Method, decimal Amount, PayrollJournalRef? Written)> targets = [];
            List<PayrollPayment> active = [.. state.Payments.Where(p => p.Status == PayrollPayment.Statuses.Active).OrderBy(p => p.PaidOn).ThenBy(p => p.CreatedAt)];
            IReadOnlyDictionary<Guid, PayrollJournalRef> written = await paymentPoster.FindPaymentsAsync([.. active.Select(p => p.Id)], ct);
            targets.AddRange(active.Select(p => (
                (Guid?)p.Id, p.PaidOn, p.Method, state.PaymentLines.Where(l => l.PaymentId == p.Id).Sum(l => l.Amount), written.GetValueOrDefault(p.Id))));
            if (state.Legacy)
            {
                targets.Add((null, period.PaidOn!.Value, period.PaymentMethod!, state.LegacyAmounts().Values.Sum(), journals.Payment));
            }

            bool anyNewEntry = journals.Accrual is null && accrual.Outcome == PayrollJournalOutcome.Posted;
            List<PayrollJournalOutcomeDto> outcomes = [];
            foreach ((Guid? paymentId, DateOnly paidOn, string method, decimal amount, PayrollJournalRef? entry) in targets)
            {
                PayrollJournalResult result = entry is not null
                    ? PayrollJournalResult.Posted(entry.EntryId, entry.Number)
                    : await PostPaymentAsync(
                        paymentPoster, period, paymentId, amount, paidOn, method, journals.Available, accrual.Outcome == PayrollJournalOutcome.Posted, ct);
                if (result.Outcome == PayrollJournalOutcome.Failed)
                {
                    return GenerationFailure(result);
                }

                anyNewEntry |= entry is null && result.Outcome == PayrollJournalOutcome.Posted;
                outcomes.Add(Outcome(result));
            }

            // Yeni fiş yazılmadıysa döneme dokunulmaz (sürüm artmaz). Yazıldıysa fişler değişiklik izleyicidedir; dönem güncellemesi
            // onları aynı işlemde kaydeder.
            if (anyNewEntry)
            {
                RecordResult<RecordData> saved = await ApplyStepAsync(period, PayrollGateSteps.Journal, period.Version, ct);
                if (!saved.IsSuccess)
                {
                    return RecordResult<PayrollJournalGenerationDto>.Fail(saved.Error!);
                }
            }

            return RecordResult<PayrollJournalGenerationDto>.Ok(new PayrollJournalGenerationDto(Outcome(accrual), outcomes));
        }, cancellationToken);
    }

    public async Task<RecordResult<RecordData>> PayAsync(
        Guid periodId, long version, DateOnly? paidOn, string? method, IReadOnlyList<PayrollPaymentLineAmount>? lines, CancellationToken cancellationToken)
    {
        (PayrollPeriod? found, RecordError? missing) = await LoadPeriodAsync(periodId, cancellationToken);
        if (found is null)
        {
            return RecordResult<RecordData>.Fail(missing!);
        }

        PayrollJournalResult? journal = null;
        Guid paymentId = Guid.Empty;
        RecordResult<RecordData> paid = await pipeline.RunAtomicAsync(async ct =>
        {
            await LockPeriodAsync(periodId, ct);
            (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, ct);
            if (period is null)
            {
                return RecordResult<RecordData>.Fail(error!);
            }

            if (period.Status != PayrollPeriod.Statuses.Locked)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollMessages.PeriodLockedOnly);
            }

            if (version != period.Version)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(version, period.Version));
            }

            PaymentState state = await LoadStateAsync(period, ct);
            Dictionary<Guid, decimal> remaining = RemainingAmounts(state);
            if (state.State == "paid")
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollMessages.AlreadyPaid);
            }

            if (remaining.Count == 0)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollPaymentWorkflowMessages.NothingDue);
            }

            if (paidOn is not { } date)
            {
                return Invalid("paidOn", PayrollPaymentWorkflowMessages.DateRequired);
            }

            if (date < Month(period).Start || date > (await clock.GetAsync(ct)).Today)
            {
                return Invalid("paidOn", PayrollPaymentWorkflowMessages.DateRange);
            }

            if (method is null || !PayrollPeriod.PaymentMethods.All.Contains(method))
            {
                return Invalid("method", PayrollPaymentWorkflowMessages.Method);
            }

            // Bir geçersiz satır bütün ödemeyi reddeder.
            Dictionary<Guid, decimal> selected = remaining;
            if (lines is not null)
            {
                if (lines.Count == 0)
                {
                    return Invalid("lines", PayrollPaymentWorkflowMessages.LinesRequired);
                }

                selected = [];
                foreach (PayrollPaymentLineAmount line in lines)
                {
                    if (line is null || !state.Lines.Any(l => l.Id == line.LineId))
                    {
                        return Invalid("lines", PayrollPaymentWorkflowMessages.LineInvalid);
                    }

                    if (line.Amount <= 0m || decimal.Round(line.Amount, 2) != line.Amount)
                    {
                        return Invalid("lines", PayrollPaymentWorkflowMessages.Amount);
                    }

                    if (line.Amount > remaining.GetValueOrDefault(line.LineId))
                    {
                        return Invalid("lines", PayrollPaymentWorkflowMessages.AmountOver);
                    }

                    if (!selected.TryAdd(line.LineId, line.Amount))
                    {
                        return Invalid("lines", PayrollPaymentWorkflowMessages.LineDuplicate);
                    }
                }
            }

            // Görev ayrımı: kendi satırı sessizce atlanmaz, ödeme açık iletiyle reddedilir.
            if ((await OwnLineIdsAsync(periodId, ct)).Overlaps(selected.Keys))
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, PayrollPaymentWorkflowMessages.OwnLine);
            }

            RecordResult<RecordData> created = await CreatePaymentAsync(
                period, date, method, selected, PayrollGateSteps.PaymentCreate, null, ct);
            if (!created.IsSuccess)
            {
                return created;
            }

            paymentId = created.Value!.Id;
            if (services.GetService<IPayrollPaymentJournalPoster>() is { } poster)
            {
                PayrollPeriodJournals journals = await poster.FindAsync(periodId, ct);
                journal = await PostPaymentAsync(
                    poster, period, paymentId, selected.Values.Sum(), date, method, journals.Available, journals.Accrual is not null, ct);
                if (journal.Outcome == PayrollJournalOutcome.Failed)
                {
                    return JournalFailure(journal);
                }
            }

            // Özet alanlar yalnız bütün kalanlar sıfırlanınca dolar (en geç tarih, son ödemenin yöntemi).
            bool full = remaining.All(r => selected.GetValueOrDefault(r.Key) == r.Value);
            DateOnly latest = state.Payments.Where(p => p.Status == PayrollPayment.Statuses.Active).Select(p => p.PaidOn).Append(date).Max();
            freeze.Payment = full ? new PayrollPaymentDecision(latest, method) : new PayrollPaymentDecision(null, null);
            return await ApplyStepAsync(period, PayrollGateSteps.Paid, version, ct);
        }, cancellationToken);
        if (paid.IsSuccess)
        {
            paid = RecordResult<RecordData>.Ok(WithPayment(paid.Value!, paymentId));
        }

        return paid.IsSuccess && journal is not null ? RecordResult<RecordData>.Ok(WithJournal(paid.Value!, journal)) : paid;
    }

    public async Task<RecordResult<RecordData>> CancelPaymentAsync(
        Guid periodId, Guid paymentId, long version, string? reason, CancellationToken cancellationToken)
    {
        (PayrollPeriod? found, RecordError? missing) = await LoadPeriodAsync(periodId, cancellationToken);
        if (found is null)
        {
            return RecordResult<RecordData>.Fail(missing!);
        }

        string? trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null)
        {
            return Invalid("reason", PayrollMessages.ReasonRequired);
        }

        if (trimmed.Length > PayrollPeriod.CancelReasonMaxLength)
        {
            return Invalid("reason", PayrollWorkflowMessages.ReasonTooLong(PayrollPeriod.CancelReasonMaxLength));
        }

        PayrollJournalResult? journal = null;
        RecordResult<RecordData> cancelled = await pipeline.RunAtomicAsync(async ct =>
        {
            await LockPeriodAsync(periodId, ct);
            (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, ct);
            if (period is null)
            {
                return RecordResult<RecordData>.Fail(error!);
            }

            PaymentState state = await LoadStateAsync(period, ct);
            bool legacy = paymentId == periodId && state.Legacy;
            PayrollPayment? payment = state.Payments.SingleOrDefault(p => p.Id == paymentId);
            if (!legacy && payment is null)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.NotFound, PayrollPaymentWorkflowMessages.NotFound);
            }

            if (payment?.Status == PayrollPayment.Statuses.Cancelled)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollPaymentWorkflowMessages.AlreadyCancelled);
            }

            if (version != period.Version)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(version, period.Version));
            }

            // Eski ödeme dururken kayıtlı ödeme geri alınamaz: dönemin "ödendi" işareti silinir ve eski ödemenin tutarı yeniden ödenebilir olurdu.
            if (!legacy && state.Legacy)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollPaymentWorkflowMessages.LegacyFirst);
            }

            Dictionary<Guid, decimal> amounts = legacy
                ? state.LegacyAmounts()
                : state.PaymentLines.Where(l => l.PaymentId == paymentId).ToDictionary(l => l.PayrollLineId, l => l.Amount);
            if ((await OwnLineIdsAsync(periodId, ct)).Overlaps(amounts.Keys))
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, PayrollMessages.OwnRecord);
            }

            if (services.GetService<IPayrollPaymentJournalPoster>() is { } poster)
            {
                // Eski tam ödemenin fişi dönem kimliğiyle yazılmıştır (paymentId == periodId).
                journal = await poster.ReversePaymentAsync(paymentId, trimmed, ct);
                if (journal.Outcome == PayrollJournalOutcome.Failed)
                {
                    return JournalFailure(journal);
                }
            }

            RecordResult<RecordData> reverted = legacy
                ? await CreatePaymentAsync(period, period.PaidOn!.Value, period.PaymentMethod!, amounts, PayrollGateSteps.PaymentLegacy, trimmed, ct)
                : await CancelPaymentRecordAsync(payment!, trimmed, ct);
            return reverted.IsSuccess ? await ApplyStepAsync(period, PayrollGateSteps.Unpaid, version, ct, trimmed) : reverted;
        }, cancellationToken);
        return cancelled.IsSuccess && journal is not null ? RecordResult<RecordData>.Ok(WithJournal(cancelled.Value!, journal)) : cancelled;
    }

    public async Task<RecordResult<PayrollCsvFile>> BankListAsync(Guid periodId, Guid? paymentId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayrollCsvFile>.Fail(error!);
        }

        if (!await CanListBankAsync(cancellationToken))
        {
            return RecordResult<PayrollCsvFile>.Fail(RecordErrorCode.PermissionDenied, PayrollPaymentWorkflowMessages.BankListPermission);
        }

        if (period.Status != PayrollPeriod.Statuses.Locked)
        {
            return RecordResult<PayrollCsvFile>.Fail(RecordErrorCode.Conflict, PayrollWorkflowMessages.ExportOnlyLocked);
        }

        PaymentState state = await LoadStateAsync(period, cancellationToken);
        Dictionary<Guid, decimal> amounts;
        if (paymentId is not { } id)
        {
            amounts = RemainingAmounts(state);
        }
        else
        {
            bool legacy = id == periodId && state.Legacy;
            PayrollPayment? payment = state.Payments.SingleOrDefault(p => p.Id == id);
            if (!legacy && payment is null)
            {
                return RecordResult<PayrollCsvFile>.Fail(RecordErrorCode.NotFound, PayrollPaymentWorkflowMessages.NotFound);
            }

            if (payment?.Status == PayrollPayment.Statuses.Cancelled)
            {
                return RecordResult<PayrollCsvFile>.Fail(RecordErrorCode.Conflict, PayrollPaymentWorkflowMessages.BankListCancelled);
            }

            if ((payment?.Method ?? period.PaymentMethod) != PayrollPeriod.PaymentMethods.Bank)
            {
                return RecordResult<PayrollCsvFile>.Fail(RecordErrorCode.Conflict, PayrollPaymentWorkflowMessages.BankListCash);
            }

            amounts = legacy
                ? state.LegacyAmounts()
                : state.PaymentLines.Where(l => l.PaymentId == id).ToDictionary(l => l.PayrollLineId, l => l.Amount);
        }

        List<BankRow> rows = await BankRowsAsync(periodId, amounts, cancellationToken);
        StringBuilder csv = new();
        csv.Append(string.Join(';', new[] { "Çalışan", "IBAN", "Net tutar" }.Select(Cell))).Append("\r\n");
        foreach (BankRow row in rows)
        {
            csv.Append(string.Join(';', Cell(row.Name), Cell(row.Iban), Num(row.Amount))).Append("\r\n");
        }

        // Denetim kaydı yalnızca kişi sayısını ve liste türünü yazar.
        Dictionary<string, string> filters = new() { ["periodId"] = periodId.ToString() };
        if (paymentId is { } listed)
        {
            filters["paymentId"] = listed.ToString();
        }

        await exportAudit.RecordAsync(
            HrModule.Entities.PayrollLine, rows.Count, filters, new JsonObject { ["format"] = "bank-list" }, cancellationToken);

        byte[] content = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
        return RecordResult<PayrollCsvFile>.Ok(new PayrollCsvFile(
            string.Create(CultureInfo.InvariantCulture, $"banka-odeme-{period.Year}-{period.Month:00}.csv"), content));
    }

    private sealed record BankRow(string Name, string? Iban, decimal Amount);

    /// <summary>Kalanı olan satırlar ve kalan tutarları.</summary>
    private static Dictionary<Guid, decimal> RemainingAmounts(PaymentState state) =>
        state.Lines.Select(l => (l.Id, Amount: state.Remaining(l))).Where(l => l.Amount > 0m).ToDictionary(l => l.Id, l => l.Amount);

    private async Task<List<BankRow>> BankRowsAsync(Guid periodId, Dictionary<Guid, decimal> amounts, CancellationToken cancellationToken)
    {
        List<PayrollLine> lines = [.. (await Set<PayrollLine>().Where(l => l.PeriodId == periodId).ToListAsync(cancellationToken))
            .Where(l => amounts.ContainsKey(l.Id))];
        var people = (await Set<Employee>().Where(e => Set<PayrollLine>().Any(l => l.PeriodId == periodId && l.EmployeeId == e.Id))
            .Join(Set<Person>(), e => e.PersonId, p => p.Id, (e, p) => new { e.Id, e.Iban, Name = (p.FirstName + " " + p.LastName).Trim() })
            .ToListAsync(cancellationToken)).ToDictionary(p => p.Id);
        return [.. lines.Select(l => new BankRow(people.GetValueOrDefault(l.EmployeeId)?.Name ?? string.Empty, people.GetValueOrDefault(l.EmployeeId)?.Iban, amounts[l.Id]))
            .OrderBy(r => r.Name, StringComparer.CurrentCulture)];
    }

    /// <summary>IBAN özlük verisidir: bordro okuma ve özlük izni birlikte aranır (dışa aktarma izni uç noktadadır).</summary>
    private async Task<bool> CanListBankAsync(CancellationToken cancellationToken) =>
        await context.Access.HasPermissionAsync(HrModule.Permissions.PayrollView, cancellationToken)
        && await context.Access.HasPermissionAsync(HrModule.Permissions.EmployeesPersonal, cancellationToken);

    private Task LockPeriodAsync(Guid periodId, CancellationToken cancellationToken) =>
        locks.AcquireAsync(string.Create(CultureInfo.InvariantCulture, $"hr.payroll-period:{periodId:N}"), cancellationToken);

    /// <summary>Oturum kullanıcısının kendi bordro satırları (görev ayrımı: kendine ödeme yapamaz, geri alamaz).</summary>
    private async Task<HashSet<Guid>> OwnLineIdsAsync(Guid periodId, CancellationToken cancellationToken)
    {
        if (context.CurrentUserId is not { } me)
        {
            return [];
        }

        return [.. await Set<PayrollLine>().Where(l => l.PeriodId == periodId && Set<Employee>().Any(e => e.Id == l.EmployeeId && e.UserId == me))
            .Select(l => l.Id).ToListAsync(cancellationToken)];
    }

    /// <summary>Ödeme kaydı boru hattından, satırları aynı işlemde doğrudan eklenir (satırlar sonraki boru hattı yazımıyla kalıcı olur).</summary>
    private async Task<RecordResult<RecordData>> CreatePaymentAsync(
        PayrollPeriod period, DateOnly paidOn, string method, Dictionary<Guid, decimal> amounts, string step, string? reason,
        CancellationToken cancellationToken)
    {
        RecordResult<RecordData> created;
        using (context.Gate.Open(HrModule.Permissions.PayrollManage, step, reason))
        {
            created = await pipeline.CreateAsync(new RecordCommand(HrModule.Entities.PayrollPayment, null, new JsonObject
            {
                [PayrollFields.CompanyField] = period.CompanyId.ToString(),
                ["periodId"] = period.Id.ToString(),
                ["paidOn"] = paidOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["method"] = method,
                ["peopleCount"] = amounts.Count,
            }), cancellationToken);
        }

        if (created.IsSuccess)
        {
            foreach ((Guid lineId, decimal amount) in amounts)
            {
                context.Data.Set<PayrollPaymentLine>().Add(new PayrollPaymentLine
                {
                    CompanyId = period.CompanyId,
                    CreatedBy = context.CurrentUserId,
                    UpdatedBy = context.CurrentUserId,
                    PaymentId = created.Value!.Id,
                    PeriodId = period.Id,
                    PayrollLineId = lineId,
                    Amount = amount,
                });
            }
        }

        return created;
    }

    private async Task<RecordResult<RecordData>> CancelPaymentRecordAsync(PayrollPayment payment, string reason, CancellationToken cancellationToken)
    {
        using (context.Gate.Open(HrModule.Permissions.PayrollManage, PayrollGateSteps.PaymentCancel, reason))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(HrModule.Entities.PayrollPayment, payment.Id, new JsonObject(), payment.Version), cancellationToken);
        }
    }

    /// <summary>Tahakkuk fişi yoksa ödeme fişi yazılmaz; muhasebe bağlı değilse atlama nedenini muhasebe verir.</summary>
    private static async Task<PayrollJournalResult> PostPaymentAsync(
        IPayrollPaymentJournalPoster poster, PayrollPeriod period, Guid? paymentId, decimal amount, DateOnly paidOn, string method, bool available,
        bool accrued, CancellationToken cancellationToken)
    {
        if (available && !accrued)
        {
            return PayrollJournalResult.Skipped(PayrollPaymentWorkflowMessages.NoAccrual.Text, PayrollPaymentWorkflowMessages.NoAccrual.Key);
        }

        return await poster.PostPaymentAsync(new PayrollPaymentJournalRequest(
            period.CompanyId, period.Id, string.Create(CultureInfo.InvariantCulture, $"{period.Year}/{period.Month:00}"), paidOn, method, amount)
        {
            PaymentId = paymentId,
        }, cancellationToken);
    }

    /// <summary>Yanıta oluşturulan ödemenin kimliği eklenir (dönem alanı değildir; yalnızca bu yanıtta).</summary>
    private static RecordData WithPayment(RecordData data, Guid paymentId)
    {
        JsonObject values = (JsonObject)data.Values.DeepClone();
        values["paymentId"] = paymentId.ToString();
        return data with { Values = values };
    }

    private async Task<RecordResult<RecordData>> ApplyStepAsync(
        PayrollPeriod period, string step, long version, CancellationToken cancellationToken, string? reason = null)
    {
        using (context.Gate.Open(HrModule.Permissions.PayrollManage, step, reason))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(HrModule.Entities.PayrollPeriod, period.Id, new JsonObject(), version), cancellationToken);
        }
    }

    private static PayrollJournalOutcomeDto Outcome(PayrollJournalResult result) =>
        result.Outcome == PayrollJournalOutcome.Posted
            ? new PayrollJournalOutcomeDto("posted", result.Number, null, null)
            : new PayrollJournalOutcomeDto("skipped", null, result.Message, result.MessageKey);

    private static RecordResult<PayrollJournalGenerationDto> GenerationFailure(PayrollJournalResult journal) =>
        RecordResult<PayrollJournalGenerationDto>.Fail(JournalFailure(journal).Error!);

    private static RecordResult<RecordData> Invalid(string field, ServerMessage message) =>
        RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}

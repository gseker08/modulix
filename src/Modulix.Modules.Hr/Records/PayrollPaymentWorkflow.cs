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
/// Dönem maaş ödemesi komutları (ADR-0063 dilim 4): fiş durumu, eksik fişleri üretme, ödendi işaretleme, ödemeyi geri alma ve banka ödeme listesi.
/// Yazan komutlar dönem başına kilit alır (iptal ile ortak) ve dönemi kilitten sonra yeniden okur; dönem güncellemesi boru hattından geçer, muhasebe
/// fişi aynı işlemde onunla birlikte yazılır. Denetime IBAN ve tutar yazılmaz.
/// </summary>
internal partial interface IPayrollWorkflow
{
    Task<RecordResult<PayrollPaymentDto>> PaymentStatusAsync(Guid periodId, CancellationToken cancellationToken);

    /// <summary>Kilitli dönemin eksik tahakkuk fişini, ödenmişse eksik ödeme fişini bu sırayla üretir.</summary>
    Task<RecordResult<PayrollJournalGenerationDto>> GenerateJournalsAsync(Guid periodId, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> PayAsync(Guid periodId, long version, DateOnly? paidOn, string? method, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CancelPaymentAsync(Guid periodId, long version, string? reason, CancellationToken cancellationToken);

    /// <summary>Kilitli dönemin banka ödeme listesi (net ücreti sıfırdan büyük satırlar: çalışan, IBAN, net tutar).</summary>
    Task<RecordResult<PayrollCsvFile>> BankListAsync(Guid periodId, CancellationToken cancellationToken);
}

/// <summary>Ödeme komutlarının sunucu iletileri.</summary>
internal static class PayrollPaymentWorkflowMessages
{
    public static ServerMessage DateRequired => ServerMessage.Of("hr.server.payroll.payment-date-required", "Ödeme tarihi zorunludur.");

    public static ServerMessage DateRange => ServerMessage.Of("hr.server.payroll.payment-date-range", "Ödeme tarihi dönemin ilk gününden önce ve bugünden ileri olamaz.");

    public static ServerMessage Method => ServerMessage.Of("hr.server.payroll.payment-method", "Ödeme yöntemi banka ya da kasa olmalıdır.");

    public static ServerMessage NoAccrual => ServerMessage.Of("hr.server.payroll.payment-no-accrual", "Dönemin tahakkuk fişi olmadığı için ödeme fişi yazılmadı.");

    public static ServerMessage BankListPermission =>
        ServerMessage.Of("hr.server.payroll.bank-list-permission", "Banka ödeme listesi için bordro görüntüleme ve özlük bilgisi izni gerekir.");
}

internal sealed partial class PayrollWorkflow
{
    public async Task<RecordResult<PayrollPaymentDto>> PaymentStatusAsync(Guid periodId, CancellationToken cancellationToken)
    {
        (PayrollPeriod? period, RecordError? error) = await LoadPeriodAsync(periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayrollPaymentDto>.Fail(error!);
        }

        bool locked = period.Status == PayrollPeriod.Statuses.Locked;
        PayrollPeriodJournals journals = services.GetService<IPayrollPaymentJournalPoster>() is { } poster
            ? await poster.FindAsync(periodId, cancellationToken)
            : new PayrollPeriodJournals(false, null, null);
        bool canGenerate = locked && journals.Available && (journals.Accrual is null || (period.PaidOn is not null && journals.Payment is null
                && await Payable(Set<PayrollLine>().Where(l => l.PeriodId == periodId)).AnyAsync(cancellationToken)))
            && await context.Access.HasPermissionAsync(HrModule.Permissions.PayrollManage, cancellationToken);

        List<string>? missingIban = null;
        if (locked && await CanListBankAsync(cancellationToken)
            && await context.Access.HasPermissionAsync(HrModule.Permissions.PayrollExport, cancellationToken))
        {
            missingIban = [.. (await BankRowsAsync(periodId, cancellationToken)).Where(r => string.IsNullOrWhiteSpace(r.Iban)).Select(r => r.Name)];
        }

        return RecordResult<PayrollPaymentDto>.Ok(new PayrollPaymentDto(
            period.Status,
            period.PaidOn,
            period.PaymentMethod,
            journals.Available,
            journals.Accrual is { } accrual ? new PayrollJournalRefDto(accrual.Number) : null,
            journals.Payment is { } payment ? new PayrollJournalRefDto(payment.Number) : null,
            canGenerate,
            missingIban,
            (await clock.GetAsync(cancellationToken)).Today));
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
            PayrollPeriodJournals journals = await paymentPoster.FindAsync(periodId, ct);
            List<PayrollLine> lines = await Set<PayrollLine>().Where(l => l.PeriodId == periodId).ToListAsync(ct);

            PayrollJournalResult accrual = journals.Accrual is { } existing
                ? PayrollJournalResult.Posted(existing.EntryId, existing.Number)
                : await accrualPoster.PostPayrollAsync(JournalRequest(period, lines.Select(FromLine)), ct);
            if (accrual.Outcome == PayrollJournalOutcome.Failed)
            {
                return GenerationFailure(accrual);
            }

            PayrollJournalResult? payment = null;
            if (period.PaidOn is { } paidOn)
            {
                payment = journals.Payment is { } written
                    ? PayrollJournalResult.Posted(written.EntryId, written.Number)
                    : await PostPaymentAsync(
                        paymentPoster, period, lines, paidOn, period.PaymentMethod!, journals.Available, accrual.Outcome == PayrollJournalOutcome.Posted, ct);
                if (payment.Outcome == PayrollJournalOutcome.Failed)
                {
                    return GenerationFailure(payment);
                }
            }

            // Yeni fiş yazılmadıysa döneme dokunulmaz (sürüm artmaz). Yazıldıysa fişler değişiklik izleyicidedir; dönem güncellemesi
            // onları aynı işlemde kaydeder.
            bool anyNewEntry = (journals.Accrual is null && accrual.Outcome == PayrollJournalOutcome.Posted)
                || (journals.Payment is null && payment?.Outcome == PayrollJournalOutcome.Posted);
            if (anyNewEntry)
            {
                RecordResult<RecordData> saved = await ApplyStepAsync(period, PayrollGateSteps.Journal, period.Version, ct);
                if (!saved.IsSuccess)
                {
                    return RecordResult<PayrollJournalGenerationDto>.Fail(saved.Error!);
                }
            }

            return RecordResult<PayrollJournalGenerationDto>.Ok(new PayrollJournalGenerationDto(Outcome(accrual), payment is null ? null : Outcome(payment)));
        }, cancellationToken);
    }

    public async Task<RecordResult<RecordData>> PayAsync(Guid periodId, long version, DateOnly? paidOn, string? method, CancellationToken cancellationToken)
    {
        (PayrollPeriod? found, RecordError? missing) = await LoadPeriodAsync(periodId, cancellationToken);
        if (found is null)
        {
            return RecordResult<RecordData>.Fail(missing!);
        }

        PayrollJournalResult? journal = null;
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

            if (period.PaidOn is not null)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollMessages.AlreadyPaid);
            }

            if (version != period.Version)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(version, period.Version));
            }

            if (await HasOwnLineAsync(periodId, ct))
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, PayrollMessages.OwnRecord);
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

            if (services.GetService<IPayrollPaymentJournalPoster>() is { } poster)
            {
                PayrollPeriodJournals journals = await poster.FindAsync(periodId, ct);
                List<PayrollLine> lines = await Set<PayrollLine>().Where(l => l.PeriodId == periodId).ToListAsync(ct);
                journal = await PostPaymentAsync(poster, period, lines, date, method, journals.Available, journals.Accrual is not null, ct);
                if (journal.Outcome == PayrollJournalOutcome.Failed)
                {
                    return JournalFailure(journal);
                }
            }

            freeze.Payment = new PayrollPaymentDecision(date, method);
            return await ApplyStepAsync(period, PayrollGateSteps.Paid, version, ct);
        }, cancellationToken);
        return paid.IsSuccess && journal is not null ? RecordResult<RecordData>.Ok(WithJournal(paid.Value!, journal)) : paid;
    }

    public async Task<RecordResult<RecordData>> CancelPaymentAsync(Guid periodId, long version, string? reason, CancellationToken cancellationToken)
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

            if (period.PaidOn is null)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, PayrollMessages.NotPaid);
            }

            if (version != period.Version)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(version, period.Version));
            }

            if (await HasOwnLineAsync(periodId, ct))
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, PayrollMessages.OwnRecord);
            }

            if (services.GetService<IPayrollPaymentJournalPoster>() is { } poster)
            {
                journal = await poster.ReversePaymentAsync(periodId, trimmed, ct);
                if (journal.Outcome == PayrollJournalOutcome.Failed)
                {
                    return JournalFailure(journal);
                }
            }

            return await ApplyStepAsync(period, PayrollGateSteps.Unpaid, version, ct, trimmed);
        }, cancellationToken);
        return cancelled.IsSuccess && journal is not null ? RecordResult<RecordData>.Ok(WithJournal(cancelled.Value!, journal)) : cancelled;
    }

    public async Task<RecordResult<PayrollCsvFile>> BankListAsync(Guid periodId, CancellationToken cancellationToken)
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

        List<BankRow> rows = await BankRowsAsync(periodId, cancellationToken);
        StringBuilder csv = new();
        csv.Append(string.Join(';', new[] { "Çalışan", "IBAN", "Net tutar" }.Select(Cell))).Append("\r\n");
        foreach (BankRow row in rows)
        {
            csv.Append(string.Join(';', Cell(row.Name), Cell(row.Iban), Num(row.NetPay))).Append("\r\n");
        }

        // Denetim kaydı yalnızca kişi sayısını ve liste türünü yazar.
        await exportAudit.RecordAsync(
            HrModule.Entities.PayrollLine, rows.Count, new Dictionary<string, string> { ["periodId"] = periodId.ToString() },
            new JsonObject { ["format"] = "bank-list" }, cancellationToken);

        byte[] content = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
        return RecordResult<PayrollCsvFile>.Ok(new PayrollCsvFile(
            string.Create(CultureInfo.InvariantCulture, $"banka-odeme-{period.Year}-{period.Month:00}.csv"), content));
    }

    private sealed record BankRow(string Name, string? Iban, decimal NetPay);

    /// <summary>Ödenecek satırlar (net ücreti sıfırdan büyük): banka listesi ve ödeme fişi tutarı aynı kümeyi kullanır.</summary>
    private static IQueryable<PayrollLine> Payable(IQueryable<PayrollLine> lines) => lines.Where(l => l.NetPay > 0m);

    private async Task<List<BankRow>> BankRowsAsync(Guid periodId, CancellationToken cancellationToken)
    {
        List<PayrollLine> lines = await Payable(Set<PayrollLine>().Where(l => l.PeriodId == periodId)).ToListAsync(cancellationToken);
        var people = (await Set<Employee>().Where(e => Set<PayrollLine>().Any(l => l.PeriodId == periodId && l.EmployeeId == e.Id))
            .Join(Set<Person>(), e => e.PersonId, p => p.Id, (e, p) => new { e.Id, e.Iban, Name = (p.FirstName + " " + p.LastName).Trim() })
            .ToListAsync(cancellationToken)).ToDictionary(p => p.Id);
        return [.. lines.Select(l => new BankRow(people.GetValueOrDefault(l.EmployeeId)?.Name ?? string.Empty, people.GetValueOrDefault(l.EmployeeId)?.Iban, l.NetPay))
            .OrderBy(r => r.Name, StringComparer.CurrentCulture)];
    }

    /// <summary>IBAN özlük verisidir: bordro okuma ve özlük izni birlikte aranır (dışa aktarma izni uç noktadadır).</summary>
    private async Task<bool> CanListBankAsync(CancellationToken cancellationToken) =>
        await context.Access.HasPermissionAsync(HrModule.Permissions.PayrollView, cancellationToken)
        && await context.Access.HasPermissionAsync(HrModule.Permissions.EmployeesPersonal, cancellationToken);

    private Task LockPeriodAsync(Guid periodId, CancellationToken cancellationToken) =>
        locks.AcquireAsync(string.Create(CultureInfo.InvariantCulture, $"hr.payroll-period:{periodId:N}"), cancellationToken);

    /// <summary>Görev ayrımı: kendi satırı olan dönemde ödeme işaretlenemez ve geri alınamaz.</summary>
    private async Task<bool> HasOwnLineAsync(Guid periodId, CancellationToken cancellationToken) =>
        context.CurrentUserId is { } me && await Set<Employee>().AnyAsync(
            e => e.UserId == me && Set<PayrollLine>().Any(l => l.PeriodId == periodId && l.EmployeeId == e.Id), cancellationToken);

    /// <summary>Tahakkuk fişi yoksa ödeme fişi yazılmaz; muhasebe bağlı değilse atlama nedenini muhasebe verir.</summary>
    private static async Task<PayrollJournalResult> PostPaymentAsync(
        IPayrollPaymentJournalPoster poster, PayrollPeriod period, List<PayrollLine> lines, DateOnly paidOn, string method, bool available, bool accrued,
        CancellationToken cancellationToken)
    {
        if (available && !accrued)
        {
            return PayrollJournalResult.Skipped(PayrollPaymentWorkflowMessages.NoAccrual.Text, PayrollPaymentWorkflowMessages.NoAccrual.Key);
        }

        return await poster.PostPaymentAsync(new PayrollPaymentJournalRequest(
            period.CompanyId, period.Id, string.Create(CultureInfo.InvariantCulture, $"{period.Year}/{period.Month:00}"), paidOn, method,
            Payable(lines.AsQueryable()).Sum(l => l.NetPay)), cancellationToken);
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

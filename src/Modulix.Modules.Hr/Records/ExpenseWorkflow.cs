using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Hr.Domain;

namespace Modulix.Modules.Hr.Records;

/// <summary>
/// Masraf beyanı iş akışı (ADR-0042 dilim 3). Durum yalnızca bu komutlarla değişir; her geçiş kayıt boru hattından geçer (izin, kapsam, sürüm 409,
/// audit, outbox). Kurallar:
/// <list type="bullet">
///   <item>Gönder: taslak, en az bir satırlı beyanı sahibi ya da İK gönderir; onaylayan o anki yöneticinin kullanıcısıdır ve değişmez.</item>
///   <item>Onayla, iade et (düzeltmeye, gerekçeli), reddet (gerekçeli): gönderilmiş beyanda, "masraf onayı" izniyle; beyanın onaylayanı ya da
///   "masraf yönetimi" izni olan kişi. Kimse kendi beyanına karar veremez.</item>
///   <item>Ödendi: onaylanmış beyanda "masraf ödeme" izniyle; ödeme referansı isteğe bağlıdır; kimse kendi beyanının ödemesini işaretleyemez.</item>
///   <item>İptal: taslak ya da gönderilmiş beyanı sahibi ya da İK iptal eder.</item>
/// </list>
/// </summary>
public interface IExpenseWorkflow
{
    Task<RecordResult<IReadOnlyList<LeaveActionState>>> ActionsAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Bilinmeyen eylem 422; yetkisi yoksa 403; durum ya da kural uygun değilse 409; gerekçe isteyen eylemde gerekçe zorunlu (422). Ödeme yöntemi
    /// yalnızca ödemede okunur (boşsa banka; geçersizse 422).
    /// </summary>
    Task<RecordResult<RecordData>> RunAsync(Guid id, string action, long version, string? reason, string? paymentMethod, CancellationToken cancellationToken);
}

/// <summary>Masraf eylem anahtarları (API ve arayüz bunları kullanır).</summary>
public static class ExpenseActions
{
    public const string Submit = "submit";
    public const string Approve = "approve";
    public const string Return = "return";
    public const string Reject = "reject";
    public const string Pay = "pay";
    public const string Cancel = "cancel";
}

internal sealed class ExpenseWorkflow(IRecordPipeline pipeline, HrStoreContext context, IServiceProvider services) : IExpenseWorkflow
{
    private static readonly (string Action, string Label, bool RequiresReason, bool Destructive, string To)[] Definitions =
    [
        (ExpenseActions.Submit, "Onaya gönder", false, false, ExpenseClaim.Statuses.Submitted),
        (ExpenseActions.Approve, "Onayla", false, false, ExpenseClaim.Statuses.Approved),
        (ExpenseActions.Return, "Düzeltmeye iade et", true, false, ExpenseClaim.Statuses.Draft),
        (ExpenseActions.Reject, "Reddet", true, true, ExpenseClaim.Statuses.Rejected),
        (ExpenseActions.Pay, "Ödendi olarak işaretle", false, false, ExpenseClaim.Statuses.Paid),
        (ExpenseActions.Cancel, "İptal et", false, true, ExpenseClaim.Statuses.Cancelled),
    ];

    public async Task<RecordResult<IReadOnlyList<LeaveActionState>>> ActionsAsync(Guid id, CancellationToken cancellationToken)
    {
        var record = await pipeline.GetAsync(new RecordRef(HrModule.Entities.ExpenseClaim, id), cancellationToken);
        if (!record.IsSuccess)
        {
            return RecordResult<IReadOnlyList<LeaveActionState>>.Fail(record.Error!.Code, record.Error.Message, record.Error.FieldErrors);
        }

        var actions = new List<LeaveActionState>();
        foreach (var d in Definitions)
        {
            var decision = await DecideAsync(record.Value!, d.Action, cancellationToken);
            if (decision.Permission is not null || decision.Denied is not null)
            {
                actions.Add(new LeaveActionState(d.Action, d.Label, decision.Permission is not null, decision.Denied?.Text, d.RequiresReason, d.Destructive));
            }
        }

        return RecordResult<IReadOnlyList<LeaveActionState>>.Ok([.. actions]);
    }

    public async Task<RecordResult<RecordData>> RunAsync(Guid id, string action, long version, string? reason, string? paymentMethod, CancellationToken cancellationToken)
    {
        if (Definitions.FirstOrDefault(d => d.Action == action) is not { Action: not null } definition)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, HrMessages.Workflow.UnknownAction, [new RecordFieldError("action", HrMessages.Workflow.UnknownAction)]);
        }

        // Önce kayıt okunur: göremeyen için kayıt yoktur (404); yetki denetimi varlığı sızdırmaz.
        var record = await pipeline.GetAsync(new RecordRef(HrModule.Entities.ExpenseClaim, id), cancellationToken);
        if (!record.IsSuccess)
        {
            return record;
        }

        var decision = await DecideAsync(record.Value!, action, cancellationToken);
        if (decision.Permission is not { } permission)
        {
            return decision.Forbidden
                ? RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, decision.Denied ?? HrMessages.Workflow.NotAllowed)
                : RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, decision.Denied ?? HrMessages.Workflow.NotNow);
        }

        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (definition.RequiresReason && trimmed is null)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, HrMessages.Workflow.ReasonRequired, [new RecordFieldError("reason", HrMessages.Workflow.ReasonRequired)]);
        }

        if (trimmed is { Length: > ExpenseClaim.ReasonMaxLength })
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, HrMessages.Workflow.TextTooLong,
                [new RecordFieldError("reason", ServerMessages.Validation.MaxLength(ExpenseClaim.ReasonMaxLength))]);
        }

        var approver = action == ExpenseActions.Submit ? await ApproverAsync(record.Value!, cancellationToken) : null;
        // Onayda muhasebe masraf fişi (isteğe bağlı bağımlılık) aynı işlemde yazılır.
        if (action == ExpenseActions.Approve && services.GetService<IExpenseJournalPoster>() is { } poster)
        {
            return await ApproveWithJournalAsync(poster, id, permission, definition.To, version, cancellationToken);
        }

        if (action == ExpenseActions.Pay)
        {
            string method = string.IsNullOrWhiteSpace(paymentMethod) ? ExpenseClaim.PaymentMethods.Bank : paymentMethod.Trim();
            if (!ExpenseClaim.PaymentMethods.All.Contains(method))
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, HrMessages.Expense.PaymentMethodInvalid,
                    [new RecordFieldError("paymentMethod", HrMessages.Expense.PaymentMethodInvalid)]);
            }

            return await PayAsync(id, permission, definition.To, version, trimmed, method, cancellationToken);
        }

        using (context.Gate.Open(permission, definition.To, trimmed, approver))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(HrModule.Entities.ExpenseClaim, id, new JsonObject { ["status"] = definition.To }, version), cancellationToken);
        }
    }

    /// <summary>Fiş ve onay tek işlemdedir: fiş yazılamazsa (Failed) 409 döner ve beyan onaylanmaz. Fişe başlık ve çalışan adı gitmez.</summary>
    private async Task<RecordResult<RecordData>> ApproveWithJournalAsync(
        IExpenseJournalPoster poster, Guid id, string permission, string to, long version, CancellationToken cancellationToken)
    {
        ExpenseJournalResult? journal = null;
        RecordResult<RecordData> approved = await pipeline.RunAtomicAsync(async ct =>
        {
            var claim = await context.Data.Set<ExpenseClaim>().AsNoTracking().Where(c => c.Id == id)
                .Select(c => new { c.CompanyId, c.Currency, c.TotalAmount }).SingleAsync(ct);
            decimal vat = await context.Data.Set<ExpenseLine>().AsNoTracking().Where(l => l.ClaimId == id).SumAsync(l => l.VatAmount ?? 0m, ct);
            // Fiş tarihi firma saatiyle bugündür.
            DateOnly today = (await services.GetRequiredService<ITenantClock>().GetAsync(ct)).Today;
            journal = await poster.PostAsync(
                new ExpenseJournalRequest(
                    ExpenseJournalSources.HrExpense, id, SourceNumber: null, claim.CompanyId, today,
                    claim.Currency, claim.TotalAmount, vat),
                ct);
            if (journal.Outcome == ExpenseJournalOutcome.Failed)
            {
                ServerMessage message = new(journal.Message ?? string.Empty, journal.MessageKey, [.. journal.MessageArgs]);
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, message, [new RecordFieldError(journal.Field ?? "journal", message)]);
            }

            using (context.Gate.Open(permission, to, reason: null))
            {
                return await pipeline.UpdateAsync(new RecordCommand(HrModule.Entities.ExpenseClaim, id, new JsonObject { ["status"] = to }, version), ct);
            }
        }, cancellationToken);
        return approved.IsSuccess && journal is not null ? RecordResult<RecordData>.Ok(WithJournal(approved.Value!, journal)) : approved;
    }

    /// <summary>
    /// Muhasebe kuruluysa ödeme fişi ve "ödendi" işareti tek işlemdedir: fiş yazılamazsa (Failed) 409 döner ve beyan onaylı kalır. Yöntem muhasebe
    /// olmasa da saklanır.
    /// </summary>
    private async Task<RecordResult<RecordData>> PayAsync(
        Guid id, string permission, string to, long version, string? reference, string method, CancellationToken cancellationToken)
    {
        IExpenseJournalPoster? poster = services.GetService<IExpenseJournalPoster>();
        ExpenseJournalResult? journal = null;

        async Task<RecordResult<RecordData>> UpdateAsync(CancellationToken ct)
        {
            using (context.Gate.Open(permission, to, reference, paymentMethod: method))
            {
                return await pipeline.UpdateAsync(new RecordCommand(HrModule.Entities.ExpenseClaim, id, new JsonObject { ["status"] = to }, version), ct);
            }
        }

        if (poster is null)
        {
            return await UpdateAsync(cancellationToken);
        }

        RecordResult<RecordData> paid = await pipeline.RunAtomicAsync(async ct =>
        {
            // Fiş tarihi firma saatiyle bugündür.
            DateOnly today = (await services.GetRequiredService<ITenantClock>().GetAsync(ct)).Today;
            journal = await poster.PostPaymentAsync(new ExpensePaymentJournalRequest(ExpenseJournalSources.HrExpense, id, today, method), ct);
            if (journal.Outcome == ExpenseJournalOutcome.Failed)
            {
                ServerMessage message = new(journal.Message ?? string.Empty, journal.MessageKey, [.. journal.MessageArgs]);
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, message, [new RecordFieldError(journal.Field ?? "journal", message)]);
            }

            return await UpdateAsync(ct);
        }, cancellationToken);
        return paid.IsSuccess && journal is not null ? RecordResult<RecordData>.Ok(WithJournal(paid.Value!, journal)) : paid;
    }

    /// <summary>
    /// Yanıta "journal" bilgisi eklenir (tablo alanı değildir; yalnızca bu yanıtta): status = posted/skipped, number (yazıldıysa), reason ve reasonKey
    /// (atlandıysa). Arayüz bunu toast'ta gösterir. Tutar taşımaz.
    /// </summary>
    private static RecordData WithJournal(RecordData data, ExpenseJournalResult journal)
    {
        JsonObject values = (JsonObject)data.Values.DeepClone();
        JsonObject info = new() { ["status"] = journal.Outcome == ExpenseJournalOutcome.Posted ? "posted" : "skipped" };
        if (journal.Outcome == ExpenseJournalOutcome.Posted)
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

    /// <summary>Gönderim anındaki onaylayan: çalışanın ayrılmamış yöneticisinin kullanıcısı (çalışanın kendisi değilse).</summary>
    private async Task<Guid?> ApproverAsync(RecordData claim, CancellationToken cancellationToken)
    {
        var employeeId = Guid.Parse(claim.Values["employeeId"]!.GetValue<string>());
        var employees = context.Data.Set<Employee>().AsNoTracking();
        var employee = await employees.Where(e => e.Id == employeeId).Select(e => new { e.UserId, e.ManagerEmployeeId }).SingleAsync(cancellationToken);
        if (employee.ManagerEmployeeId is not { } manager)
        {
            return null;
        }

        var approver = await employees.Where(e => e.Id == manager && e.Status != Employee.Statuses.Terminated).Select(e => e.UserId).SingleOrDefaultAsync(cancellationToken);
        return approver == employee.UserId ? null : approver;
    }

    /// <summary>Eylemin kullanıcı için kararı: yapılabiliyorsa boru hattının isteyeceği izin; değilse neden ve bunun yetki mi durum mu olduğu.</summary>
    private async Task<Decision> DecideAsync(RecordData claim, string action, CancellationToken cancellationToken)
    {
        var status = claim.Values["status"]?.GetValue<string>();
        var me = context.CurrentUserId;
        var owner = Guid.TryParse(claim.Values["employeeUserId"]?.GetValue<string>(), out var o) ? o : (Guid?)null;
        var approver = Guid.TryParse(claim.Values["approverUserId"]?.GetValue<string>(), out var a) ? a : (Guid?)null;
        var mine = me is not null && owner == me;
        var manages = await context.Access.HasPermissionAsync(HrModule.Permissions.ExpensesManage, cancellationToken);

        switch (action)
        {
            case ExpenseActions.Approve or ExpenseActions.Return or ExpenseActions.Reject:
                if (!await context.Access.HasPermissionAsync(HrModule.Permissions.ExpensesApprove, cancellationToken) || !(manages || (me is not null && approver == me)))
                {
                    return Decision.Hidden();
                }

                if (mine)
                {
                    return Decision.Refused(HrMessages.Expense.OwnDecision, forbidden: true);
                }

                return status == ExpenseClaim.Statuses.Submitted
                    ? Decision.Allowed(HrModule.Permissions.ExpensesApprove)
                    : Decision.Refused(HrMessages.Expense.DecideOnlySubmitted);

            case ExpenseActions.Pay:
                if (!await context.Access.HasPermissionAsync(HrModule.Permissions.ExpensesPay, cancellationToken))
                {
                    return Decision.Hidden();
                }

                if (mine)
                {
                    return Decision.Refused(HrMessages.Expense.OwnPay, forbidden: true);
                }

                return status == ExpenseClaim.Statuses.Approved
                    ? Decision.Allowed(HrModule.Permissions.ExpensesPay)
                    : Decision.Refused(HrMessages.Expense.PayOnlyApproved);

            default:
                var ownClaim = mine && await context.Access.HasPermissionAsync(HrModule.Permissions.ExpensesRequest, cancellationToken);
                if (!manages && !ownClaim)
                {
                    return Decision.Hidden();
                }

                var permission = manages ? HrModule.Permissions.ExpensesManage : HrModule.Permissions.ExpensesRequest;
                if (action == ExpenseActions.Submit)
                {
                    if (status != ExpenseClaim.Statuses.Draft)
                    {
                        return Decision.Refused(HrMessages.Expense.SubmitOnlyDraft);
                    }

                    return claim.Values["lineCount"]?.GetValue<int>() > 0
                        ? Decision.Allowed(permission)
                        : Decision.Refused(HrMessages.Expense.SubmitNeedsLine);
                }

                return status is ExpenseClaim.Statuses.Draft or ExpenseClaim.Statuses.Submitted
                    ? Decision.Allowed(permission)
                    : Decision.Refused(HrMessages.Expense.CancelOnlyDraftOrPending);
        }
    }

    private sealed record Decision(string? Permission, ServerMessage? Denied, bool Forbidden)
    {
        public static Decision Allowed(string permission) => new(permission, null, false);

        public static Decision Refused(ServerMessage message, bool forbidden = false) => new(null, message, forbidden);

        /// <summary>Kullanıcının bu eylemle hiç ilgisi yok: listede gösterilmez, denenirse 403.</summary>
        public static Decision Hidden() => new(null, null, true);
    }
}

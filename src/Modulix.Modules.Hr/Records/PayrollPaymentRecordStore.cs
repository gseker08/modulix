using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Hr.Domain;

namespace Modulix.Modules.Hr.Records;

/// <summary>
/// Bordro ödeme kayıtları (ADR-0063): okuma <c>hr.payroll.view</c>, yazma <c>hr.payroll.manage</c>. Kayıt yalnızca ödeme iş akışı kapıyı açtığında
/// oluşur ve geri alınır (genel kayıt ucundan oluşturulamaz, değiştirilemez); silinmez. Tutar taşımaz: denetim ve olay yüküne tutar gitmez.
/// </summary>
internal sealed class PayrollPaymentRecordStore(HrStoreContext context) : PayrollCompanyRecordStore<PayrollPayment>(context)
{
    public override string EntityKey => HrModule.Entities.PayrollPayment;

    protected override IReadOnlyList<RecordField<PayrollPayment>> Fields => fields ??=
    [
        PayrollFields.Company<PayrollPayment>(p => p.CompanyId, (p, v) => p.CompanyId = v),
        PayrollFields.Parent<PayrollPayment>("periodId", p => p.PeriodId, (p, v) => p.PeriodId = v),
        Field.Date<PayrollPayment>("paidOn", p => p.PaidOn, (p, v) => p.PaidOn = v!.Value, required: true),
        Field.Choice<PayrollPayment>("method", PayrollPeriod.PaymentMethods.All, p => p.Method, (p, v) => p.Method = v),
        Field.Integer<PayrollPayment>("peopleCount", p => p.PeopleCount, (p, v) => p.PeopleCount = v ?? 0, 0, int.MaxValue, required: true, createOnly: true),
        Field.Computed<PayrollPayment>("status", p => p.Status),
        Field.Computed<PayrollPayment>("cancelReason", p => p.CancelReason),
    ];

    private IReadOnlyList<RecordField<PayrollPayment>>? fields;

    protected override IReadOnlyDictionary<string, RecordFilter<PayrollPayment>> Filters { get; } = new Dictionary<string, RecordFilter<PayrollPayment>>
    {
        ["periodId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(p => p.PeriodId == id) : null,
        ["status"] = (q, v) => PayrollPayment.Statuses.All.Contains(v) ? q.Where(p => p.Status == v) : null,
    };

    protected override IOrderedQueryable<PayrollPayment> Order(IQueryable<PayrollPayment> source) =>
        source.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.CreatedAt);

    protected override IQueryable<PayrollPayment> Search(IQueryable<PayrollPayment> source, string term) =>
        source.Where(p => p.CancelReason != null && p.CancelReason.Contains(term));

    protected override Task BeforeDeleteAsync(PayrollPayment entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(PayrollPaymentWorkflowMessages.WorkflowOnly);

    protected override Task AppliedAsync(PayrollPayment entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        switch (Context.Gate.Status)
        {
            case PayrollGateSteps.PaymentCreate when isNew:
                break;
            case PayrollGateSteps.PaymentLegacy when isNew:
                entity.Status = PayrollPayment.Statuses.Cancelled;
                entity.CancelReason = Context.Gate.Reason;
                break;
            case PayrollGateSteps.PaymentCancel when !isNew:
                if (entity.Status != PayrollPayment.Statuses.Active)
                {
                    throw new RecordConflictException(PayrollPaymentWorkflowMessages.AlreadyCancelled);
                }

                entity.Status = PayrollPayment.Statuses.Cancelled;
                entity.CancelReason = Context.Gate.Reason;
                break;
            default:
                throw new RecordConflictException(PayrollPaymentWorkflowMessages.WorkflowOnly);
        }

        return Task.CompletedTask;
    }
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Hr.Records;
using Modulix.Shared.Hr;

namespace Modulix.Modules.Hr.Endpoints;

/// <summary>
/// Bordro ödeme uçları (ADR-0063 dilim 4, <c>/api/hr/payroll/periods/{id}/...</c>). Fiş durumu okuma izniyle, ödeme, geri alma ve fiş üretme yönetim
/// izniyle, banka listesi dışa aktarma izniyle (ayrıca serviste okuma ve özlük izni) açılır.
/// </summary>
internal static class PayrollPaymentEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/periods/{id:guid}/payment", async (Guid id, IPayrollWorkflow workflow, CancellationToken ct) =>
            PayrollEndpoints.Respond(await workflow.PaymentStatusAsync(id, ct)))
            .RequirePermission(HrModule.Permissions.PayrollView);

        group.MapPost("/periods/{id:guid}/journal", async (Guid id, IPayrollWorkflow workflow, CancellationToken ct) =>
            PayrollEndpoints.Respond(await workflow.GenerateJournalsAsync(id, ct)))
            .RequirePermission(HrModule.Permissions.PayrollManage);

        group.MapPost("/periods/{id:guid}/payments", async (Guid id, PayrollPaymentCreateRequest request, IPayrollWorkflow workflow, CancellationToken ct) =>
            PayrollEndpoints.Respond(await workflow.PayAsync(id, request.Version, request.PaidOn, request.Method, request.Lines, ct)))
            .RequirePermission(HrModule.Permissions.PayrollManage);

        group.MapPost("/periods/{id:guid}/payments/{paymentId:guid}/cancel", async (
                Guid id, Guid paymentId, PayrollCancelRequest request, IPayrollWorkflow workflow, CancellationToken ct) =>
            PayrollEndpoints.Respond(await workflow.CancelPaymentAsync(id, paymentId, request.Version, request.Reason, ct)))
            .RequirePermission(HrModule.Permissions.PayrollManage);

        group.MapGet("/periods/{id:guid}/bank-list.csv", async (Guid id, Guid? paymentId, IPayrollWorkflow workflow, CancellationToken ct) =>
        {
            RecordResult<PayrollCsvFile> result = await workflow.BankListAsync(id, paymentId, ct);
            return result.IsSuccess
                ? Results.File(result.Value!.Content, "text/csv; charset=utf-8", result.Value.FileName)
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(HrModule.Permissions.PayrollExport);
    }
}

using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Hr.Payroll;
using Modulix.Modules.Hr.Records;
using Modulix.Shared.Records;

namespace Modulix.Modules.Hr.Endpoints;

/// <summary>
/// Bordro komut uçları (ADR-0063, <c>/api/hr/payroll/...</c>). Ücret kartı, mevzuat tablosu, dönem, satır ve kalem CRUD'u genel kayıt uçlarındadır
/// (<c>/api/records/hr.salary-card</c> vb.); burada yalnızca komutlar, hesap önizlemesi ve CSV vardır. İzinler uç noktada denetlenir
/// (<c>hr.payroll.view|manage|export</c>); şirket kapsamı ve sürüm denetimi kayıt boru hattındadır. Şablon önizlemesi yazmaz (yolu <c>/preview</c> ile biter).
/// </summary>
internal static class PayrollEndpoints
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup("/payroll").WithTags("Bordro");

        group.MapPost("/periods/{id:guid}/fetch-employees", async (Guid id, IPayrollWorkflow workflow, CancellationToken ct) =>
            Respond(await workflow.FetchEmployeesAsync(id, ct)))
            .RequirePermission(HrModule.Permissions.PayrollManage);

        group.MapPost("/periods/{id:guid}/suggest-leaves", async (Guid id, IPayrollWorkflow workflow, CancellationToken ct) =>
            Respond(await workflow.SuggestLeavesAsync(id, ct)))
            .RequirePermission(HrModule.Permissions.PayrollManage);

        group.MapGet("/periods/{id:guid}/calculation", async (Guid id, IPayrollWorkflow workflow, CancellationToken ct) =>
            Respond(await workflow.CalculationAsync(id, ct)))
            .RequirePermission(HrModule.Permissions.PayrollView);

        // Kilit: ücret kartı eksikse 409 ve eksik çalışanların listesi (kimlik ve ad; tutar yok).
        group.MapPost("/periods/{id:guid}/lock", async (Guid id, PayrollVersionRequest request, IPayrollWorkflow workflow, CancellationToken ct) =>
        {
            PayrollLockResult outcome = await workflow.LockAsync(id, request.Version, ct);
            if (outcome.Missing is { Count: > 0 } missing)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: outcome.Result.Error!.Message,
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = RecordErrorCode.Conflict.ToString(),
                        ["missingEmployees"] = missing.Select(m => new { employeeId = m.EmployeeId, name = m.EmployeeName }).ToList(),
                    });
            }

            return Respond(outcome.Result);
        }).RequirePermission(HrModule.Permissions.PayrollManage);

        group.MapPost("/periods/{id:guid}/cancel", async (Guid id, PayrollCancelRequest request, IPayrollWorkflow workflow, CancellationToken ct) =>
            Respond(await workflow.CancelPeriodAsync(id, request.Version, request.Reason, ct)))
            .RequirePermission(HrModule.Permissions.PayrollManage);

        group.MapPost("/salary-cards/{id:guid}/cancel", async (Guid id, PayrollCancelRequest request, IPayrollWorkflow workflow, CancellationToken ct) =>
            Respond(await workflow.CancelSalaryCardAsync(id, request.Version, request.Reason, ct)))
            .RequirePermission(HrModule.Permissions.PayrollManage);

        PayrollPaymentEndpoints.Map(group);

        // Mevzuat şablonu: değerleri döner, kayıt açmaz; kullanıcı düzenleyip genel kayıt ucuyla kaydeder.
        group.MapPost("/parameter-sets/template/preview", (PayrollTemplateRequest request) =>
        {
            PayrollParameterTemplate? template = PayrollParameterTemplates.ForYear(request.Year);
            if (template is null)
            {
                return LocalizedProblems.Problem(StatusCodes.Status404NotFound, PayrollMessages.TemplateNotFound,
                    extensions: new Dictionary<string, object?> { ["code"] = RecordErrorCode.NotFound.ToString() });
            }

            PayrollParameters p = template.Parameters;
            return Results.Ok(new JsonObject
            {
                ["year"] = template.Year,
                ["values"] = new JsonObject
                {
                    ["effectiveFrom"] = template.EffectiveFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    ["minWageGross"] = p.MinWageGross,
                    ["sgkEmployeeRate"] = p.SgkEmployeeRate,
                    ["unemploymentEmployeeRate"] = p.UnemploymentEmployeeRate,
                    ["sgkEmployerRate"] = p.SgkEmployerRate,
                    ["employerDiscountRate"] = p.EmployerDiscountRate,
                    ["unemploymentEmployerRate"] = p.UnemploymentEmployerRate,
                    ["sgkCeilingMultiplier"] = p.SgkCeilingMultiplier,
                    ["stampTaxRate"] = p.StampTaxRate,
                    ["incomeTaxBrackets"] = JsonNode.Parse(IncomeTaxBrackets.Serialize(p.Brackets)),
                    ["notes"] = template.Source,
                },
            });
        }).RequirePermission(HrModule.Permissions.PayrollManage);

        // CSV: yalnızca kilitli dönem; T.C. kimlik no sütunu özlük izni yoksa boş. Salt okunur lisansta da açıktır (GET).
        group.MapGet("/periods/{id:guid}/export.csv", async (Guid id, IPayrollWorkflow workflow, CancellationToken ct) =>
        {
            RecordResult<PayrollCsvFile> result = await workflow.ExportAsync(id, ct);
            return result.IsSuccess
                ? Results.File(result.Value!.Content, "text/csv; charset=utf-8", result.Value.FileName)
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(HrModule.Permissions.PayrollExport);

        // Pusula PDF (dilim 2): bordro yetkilisi için tek satır ve dönemin tümü (işveren maliyeti dahil); çalışan için yalnızca kendi satırı.
        // Yetkili uçlarında şirket kapsamı kayıt boru hattında; toplu PDF'de ayrıca bordro okuma izni serviste denetlenir. Hepsi denetime yazılır.
        group.MapGet("/lines/{lineId:guid}/payslip.pdf", async (Guid lineId, IPayslipService payslips, CancellationToken ct) =>
            File(await payslips.LinePdfAsync(lineId, ct)))
            .RequirePermission(HrModule.Permissions.PayrollView);

        group.MapGet("/periods/{id:guid}/payslips.pdf", async (Guid id, IPayslipService payslips, CancellationToken ct) =>
            File(await payslips.PeriodPdfAsync(id, ct)))
            .RequirePermission(HrModule.Permissions.PayrollExport);

        group.MapGet("/my-payslips", async (IPayslipService payslips, CancellationToken ct) =>
            Results.Ok(await payslips.MineAsync(ct)))
            .RequirePermission(HrModule.Permissions.PayrollOwnPayslips);

        group.MapGet("/my-payslips/{lineId:guid}.pdf", async (Guid lineId, IPayslipService payslips, CancellationToken ct) =>
            File(await payslips.MyPdfAsync(lineId, ct)))
            .RequirePermission(HrModule.Permissions.PayrollOwnPayslips);
    }

    private static IResult File(RecordResult<PayslipFile> result) =>
        result.IsSuccess
            ? Results.File(result.Value!.Content, "application/pdf", result.Value.FileName)
            : RecordProblems.ToProblem(result.Error!);

    internal static IResult Respond<T>(RecordResult<T> result) =>
        result.IsSuccess
            ? result.Value is RecordData data
                ? Results.Ok(new RecordResponse(data.EntityKey, data.Id, data.Version, data.Values))
                : Results.Ok(result.Value)
            : RecordProblems.ToProblem(result.Error!);
}

/// <summary>Kilit gövdesi: dönemin okunan sürümü (eşzamanlılık denetimi).</summary>
internal sealed record PayrollVersionRequest(long Version);

/// <summary>İptal gövdesi: kaydın sürümü ve zorunlu gerekçe.</summary>
internal sealed record PayrollCancelRequest(long Version, string? Reason);

internal sealed record PayrollTemplateRequest(int Year);

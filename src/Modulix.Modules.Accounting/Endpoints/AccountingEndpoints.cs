using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Accounting.Records;
using Modulix.Shared.Accounting;
using Modulix.Shared.Records;

namespace Modulix.Modules.Accounting.Endpoints;

/// <summary>
/// Muhasebe uç noktaları (/api/accounting/...). Cari ve fatura kayıtları genel kayıt uçlarındadır (<c>/api/records/accounting.*</c>); burada
/// yalnızca iş akışı (kes, iptal) ve yazmayan toplam önizlemesi vardır. Kes ve iptal izni serviste denetlenir (kayıt türüne göre). Uç noktalar
/// modüldedir (ADR-0046); grup host tarafından oturum ve modül lisansı kontrolüyle açılır.
/// </summary>
internal static class AccountingEndpoints
{
    /// <summary><paramref name="routes"/> host tarafından <c>/api/accounting</c> grubu olarak, oturum ve modül kontrolüyle sarılmış gelir (ADR-0046).</summary>
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        // Kes ve iptal: izin kayıt türüne göre serviste denetlenir (kesme ve iptal yazma izninden ayrıdır).
        routes.MapPost("/sales-invoices/{id:guid}/issue", (Guid id, IssueInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            IssueAsync(AccountingModule.Entities.SalesInvoice, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/sales-invoices/{id:guid}/cancel", (Guid id, CancelInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            CancelAsync(AccountingModule.Entities.SalesInvoice, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/purchase-invoices/{id:guid}/issue", (Guid id, IssueInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            IssueAsync(AccountingModule.Entities.PurchaseInvoice, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/purchase-invoices/{id:guid}/cancel", (Guid id, CancelInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            CancelAsync(AccountingModule.Entities.PurchaseInvoice, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();

        // Toplam önizlemesi: kalem tutarlarını sunucunun hesabıyla verir, hiçbir şey yazmaz (salt okunur lisansta da çalışır).
        routes.MapPost("/invoices/preview", (InvoicePreviewRequest request) =>
        {
            InvoiceTotals totals = InvoiceCalculator.Calculate((request.Lines ?? []).Take(Invoice.MaxLines)
                .Select(l => new InvoiceLineInput(l.Quantity, l.UnitPrice, Math.Clamp(l.DiscountPercent, 0m, 100m), Math.Max(0m, l.TaxRatePercent))));
            return Results.Ok(new InvoicePreviewDto([.. totals.Lines.Select(l => new InvoicePreviewLineDto(l.Net, l.Tax, l.Gross))], totals.Net, totals.Tax, totals.Gross));
        }).WithTags("Muhasebe").RequireAnyPermission(AccountingModule.Permissions.SalesInvoicesRead, AccountingModule.Permissions.PurchaseInvoicesRead);
    }

    private static async Task<IResult> IssueAsync(string entityKey, Guid id, IssueInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct)
    {
        RecordResult<InvoiceIssueResult> result = await service.IssueAsync(entityKey, id, request.Version, ct);
        return result.IsSuccess
            ? Results.Ok(new IssueInvoiceResponse(ToResponse(result.Value!.Invoice), result.Value.Warning))
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> CancelAsync(string entityKey, Guid id, CancelInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct)
    {
        RecordResult<RecordData> result = await service.CancelAsync(entityKey, id, request.Version, request.Reason, ct);
        return result.IsSuccess ? Results.Ok(ToResponse(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }

    private static RecordResponse ToResponse(RecordData data) => new(data.EntityKey, data.Id, data.Version, data.Values);
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Localization;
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

        // Siparişten satış faturası (dilim 5): taslak oluşturur; önizleme yazmaz (yolu /preview ile biter). Sipariş görünürlüğü ve tutar izni serviste denetlenir.
        routes.MapPost("/sales-invoices/from-order", async (FromOrderRequest request, IOrderInvoicing service, CancellationToken ct) =>
        {
            RecordResult<RecordData> result = await service.CreateAsync(request, ct);
            return result.IsSuccess ? Results.Created($"/api/records/{AccountingModule.Entities.SalesInvoice}/{result.Value!.Id}", ToResponse(result.Value)) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.SalesInvoicesWrite);
        routes.MapPost("/sales-invoices/from-order/preview", async (FromOrderRequest request, IOrderInvoicing service, CancellationToken ct) =>
        {
            RecordResult<FromOrderPreviewDto> result = await service.PreviewAsync(request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.SalesInvoicesWrite);

        // İade (dilim 4): kesim ve iptal izni kayıt türüne göre serviste denetlenir (satış izni alıştan iadeye yetmez).
        routes.MapPost("/sales-returns/{id:guid}/issue", (Guid id, IssueInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            IssueAsync(AccountingModule.Entities.SalesReturn, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/sales-returns/{id:guid}/cancel", (Guid id, CancelInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            CancelAsync(AccountingModule.Entities.SalesReturn, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/purchase-returns/{id:guid}/issue", (Guid id, IssueInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            IssueAsync(AccountingModule.Entities.PurchaseReturn, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/purchase-returns/{id:guid}/cancel", (Guid id, CancelInvoiceRequest request, IInvoiceWorkflow service, CancellationToken ct) =>
            CancelAsync(AccountingModule.Entities.PurchaseReturn, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();

        // İade edilebilir kalemler (yazmaz): asıl fatura boru hattıyla okunur, iade yazma izni serviste denetlenir.
        routes.MapGet("/sales-invoices/{id:guid}/returnable-lines", (Guid id, IReturnableLines service, CancellationToken ct) =>
            ReturnableAsync(AccountingModule.Entities.SalesInvoice, id, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapGet("/purchase-invoices/{id:guid}/returnable-lines", (Guid id, IReturnableLines service, CancellationToken ct) =>
            ReturnableAsync(AccountingModule.Entities.PurchaseInvoice, id, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();

        // Tahsilat/ödeme ve para iadesi iptali (dilim 2): izin kayıt türüne göre serviste denetlenir.
        routes.MapPost("/receipts/{id:guid}/cancel", (Guid id, CancelPaymentRequest request, IPaymentWorkflow service, CancellationToken ct) =>
            CancelPaymentAsync(AccountingModule.Entities.Receipt, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/disbursements/{id:guid}/cancel", (Guid id, CancelPaymentRequest request, IPaymentWorkflow service, CancellationToken ct) =>
            CancelPaymentAsync(AccountingModule.Entities.Disbursement, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/sales-refunds/{id:guid}/cancel", (Guid id, CancelPaymentRequest request, IPaymentWorkflow service, CancellationToken ct) =>
            CancelPaymentAsync(AccountingModule.Entities.SalesRefund, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/purchase-refunds/{id:guid}/cancel", (Guid id, CancelPaymentRequest request, IPaymentWorkflow service, CancellationToken ct) =>
            CancelPaymentAsync(AccountingModule.Entities.PurchaseRefund, id, request, service, ct)).WithTags("Muhasebe").PermissionCheckedInService();

        // Cari ekstresi: cari okuma izniyle; cari kayıt boru hattından okunur (şirket ve kapsam orada denetlenir).
        routes.MapGet("/accounts/{id:guid}/statement", async (Guid id, string? from, string? to, IAccountStatement statement, CancellationToken ct) =>
        {
            if (ParsePeriod(from, to) is { } error)
            {
                return RecordProblems.ToProblem(error);
            }

            RecordResult<AccountStatementDto> result = await statement.GetAsync(id, FilterValue.Day(from ?? string.Empty), FilterValue.Day(to ?? string.Empty), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.AccountsRead);

        // Yevmiye (dilim 3): kesinleştirme ve ters kayıt izni serviste denetlenir; şablon yükleme hesap planı yazma, mizan fiş okuma izniyle.
        routes.MapPost("/journal-entries/{id:guid}/post", async (Guid id, PostJournalRequest request, IJournalWorkflow service, CancellationToken ct) =>
            ToResult(await service.PostAsync(id, request.Version, ct))).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/journal-entries/{id:guid}/reverse", async (Guid id, ReverseJournalRequest request, IJournalWorkflow service, CancellationToken ct) =>
            ToResult(await service.ReverseAsync(id, request.Version, request.Reason, ct))).WithTags("Muhasebe").PermissionCheckedInService();
        routes.MapPost("/ledger-accounts/load-template", async (LoadLedgerTemplateRequest request, ILedgerTemplateLoader loader, CancellationToken ct) =>
        {
            RecordResult<LoadLedgerTemplateResponse> result = await loader.LoadAsync(request.CompanyId, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.LedgerWrite);
        routes.MapGet("/trial-balance", async (Guid? companyId, string? from, string? to, ITrialBalance trialBalance, CancellationToken ct) =>
        {
            if (ParsePeriod(from, to) is { } error)
            {
                return RecordProblems.ToProblem(error);
            }

            RecordResult<TrialBalanceDto> result = await trialBalance.GetAsync(companyId, FilterValue.Day(from ?? string.Empty), FilterValue.Day(to ?? string.Empty), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.JournalRead);

        // Dönem sonu kur değerlemesi: önizleme yazmaz (yolu /preview ile biter); onay değerleme fişini ve ertesi günkü tersini birlikte yazar.
        routes.MapPost("/fx-revaluations/preview", async (FxRevaluationRequest request, IFxRevaluation service, CancellationToken ct) =>
        {
            RecordResult<FxRevaluationPreviewDto> result = await service.PreviewAsync(request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.JournalPost);
        routes.MapPost("/fx-revaluations", async (FxRevaluationRequest request, IFxRevaluation service, CancellationToken ct) =>
        {
            RecordResult<FxRevaluationResultDto> result = await service.ConfirmAsync(request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.JournalPost);
        routes.MapPost("/fx-revaluations/{id:guid}/cancel", async (Guid id, CancelFxRevaluationRequest request, IFxRevaluation service, CancellationToken ct) =>
        {
            RecordResult<FxRevaluationResultDto> result = await service.CancelAsync(id, request.Reason, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Muhasebe").RequirePermission(AccountingModule.Permissions.JournalReverse);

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

    private static async Task<IResult> ReturnableAsync(string originalEntityKey, Guid id, IReturnableLines service, CancellationToken ct)
    {
        RecordResult<ReturnableLinesDto> result = await service.GetAsync(originalEntityKey, id, ct);
        return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> CancelPaymentAsync(string entityKey, Guid id, CancelPaymentRequest request, IPaymentWorkflow service, CancellationToken ct)
    {
        RecordResult<RecordData> result = await service.CancelAsync(entityKey, id, request.Version, request.Reason, ct);
        return result.IsSuccess ? Results.Ok(ToResponse(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }

    private static IResult ToResult(RecordResult<RecordData> result) =>
        result.IsSuccess ? Results.Ok(ToResponse(result.Value!)) : RecordProblems.ToProblem(result.Error!);

    /// <summary>Dönem süzgeci (yyyy-AA-gg, ikisi de isteğe bağlı); biçim hatası varsa doğrulama hatası.</summary>
    private static RecordError? ParsePeriod(string? from, string? to)
    {
        List<RecordFieldError> errors = [];
        if (!string.IsNullOrEmpty(from) && FilterValue.Day(from) is null)
        {
            errors.Add(new RecordFieldError("from", ServerMessages.Validation.DateFormat));
        }

        if (!string.IsNullOrEmpty(to) && FilterValue.Day(to) is null)
        {
            errors.Add(new RecordFieldError("to", ServerMessages.Validation.DateFormat));
        }

        return errors.Count > 0 ? new RecordError(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors) : null;
    }

    private static RecordResponse ToResponse(RecordData data) => new(data.EntityKey, data.Id, data.Version, data.Values);
}

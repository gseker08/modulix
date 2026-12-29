using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Crm.Quotes;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Teklif uç noktaları (/api/crm/quotes, /api/crm/quote-lines; ADR-0019). Başlık ve kalem CRUD'u kayıt boru hattından geçer; durum,
/// onay ve toplam alanları genel uçlardan yazılamaz. Durum geçişleri ayrı eylem uç noktalarıdır ve tek kural kümesini
/// (<see cref="IQuoteWorkflow"/>) kullanır. Eylem izinleri serviste, kayıt bulunduktan SONRA denetlenir: kapsam dışı kayıt 404,
/// izinsiz eylem 403 alır. Eylemler kayıt sürümünü ister (eşzamanlı kabul/iptal/revizyonda yalnızca biri kazanır, diğeri 409 alır).
/// </summary>
internal static class QuoteEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        ResourceEndpoints.MapResource<QuoteDto, SaveQuoteRequest>(crm, "/api/crm", "quotes", CrmModule.Entities.Quote,
            CrmModule.Permissions.QuotesRead, CrmModule.Permissions.QuotesWrite);
        ResourceEndpoints.MapResource<QuoteLineDto, SaveQuoteLineRequest>(crm, "/api/crm", "quote-lines", CrmModule.Entities.QuoteLine,
            CrmModule.Permissions.QuotesRead, CrmModule.Permissions.QuotesWrite);

        ResourceEndpoints.MapResource<QuoteApprovalRuleDto, SaveQuoteApprovalRuleRequest>(crm, "/api/crm", "quote-approval-rules", CrmModule.Entities.QuoteApprovalRule,
            CrmModule.Permissions.QuoteRulesManage, CrmModule.Permissions.QuoteRulesManage);
        ResourceEndpoints.MapResource<QuoteApprovalDelegationDto, SaveQuoteApprovalDelegationRequest>(crm, "/api/crm", "quote-approval-delegations", CrmModule.Entities.QuoteApprovalDelegation,
            CrmModule.Permissions.QuoteRulesManage, CrmModule.Permissions.QuoteRulesManage);

        var quotes = crm.MapGroup("/quotes");
        quotes.MapGet("/{id:guid}/history", HistoryAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/{id:guid}/actions", ActionsAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/settings", SettingsAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/discount-policy-options", DiscountPolicyOptionsAsync).RequirePermission(CrmModule.Permissions.QuotesWrite);
        QuoteSharingEndpoints.MapInternal(quotes);
        quotes.MapGet("/{id:guid}/approval-requirements", ApprovalRequirementsAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/{id:guid}/compare", CompareAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/{id:guid}/surcharges", SurchargesAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/{id:guid}/line-properties", LinePropertiesAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/line-property-definitions", LinePropertyDefinitionsAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/{id:guid}/handover", HandoverAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        crm.MapPost("/opportunities/{id:guid}/primary-quote", async (Guid id, SetPrimaryQuoteRequest r, IQuoteOpportunitySync sync, CancellationToken ct) =>
        {
            var result = await sync.SetPrimaryAsync(id, r.Version, r.QuoteId, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<OpportunityDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.OpportunitiesRead);

        quotes.MapGet("/report", ReportAsync).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapGet("/margin-report", MarginReportAsync).RequirePermission(CrmModule.Permissions.QuoteCostsRead);
        quotes.MapGet("/export", ExportAsync).RequirePermission(CrmModule.Permissions.QuotesExport);

        // Eylem izinleri serviste denetlenir; uç nokta yalnızca okuma iznini ister ki kayıt yoksa 404 dönsün.
        quotes.MapPost("/{id:guid}/submit-for-approval", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.SubmitForApprovalAsync(id, r.Version, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/withdraw-approval", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.WithdrawApprovalAsync(id, r.Version, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/approve", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.ApproveAsync(id, r.Version, r.Reason, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/reject-approval", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.RejectApprovalAsync(id, r.Version, r.Reason ?? string.Empty, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/request-changes", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.RequestChangesAsync(id, r.Version, r.Reason ?? string.Empty, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/present", async (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, QuoteDocumentService documents, ILogger<QuoteDocumentService> log, CancellationToken ct) =>
        {
            var result = await w.PresentAsync(id, r.Version, ct);
            if (result.IsSuccess)
            {
                // Müşteri belgesi sunum anında sabitlenir (o günkü ünvan/adres/fiyat). Üretilemezse sunum geri alınmaz; belge sonradan
                // POST /documents ile ya da ilk bağlantı oluşturulurken üretilir.
                try
                {
                    var document = await documents.EnsureAsync(id, ct);
                    if (!document.IsSuccess)
                    {
                        log.LogWarning("Teklif {QuoteId} sunuldu ancak müşteri belgesi üretilemedi: {Error}", id, document.Error!.Message);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    log.LogError(exception, "Teklif {QuoteId} sunuldu ancak müşteri belgesi üretilirken hata oluştu.", id);
                }
            }

            return Ok(result);
        }).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/record-accepted", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.RecordAcceptedAsync(id, r.Version, r.Reason, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/record-rejected", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.RecordRejectedAsync(id, r.Version, r.Reason ?? string.Empty, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);
        quotes.MapPost("/{id:guid}/cancel", (Guid id, QuoteTransitionRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Run(w.CancelAsync(id, r.Version, r.Reason ?? string.Empty, ct))).RequirePermission(CrmModule.Permissions.QuotesRead);

        // Revizyon aynı ailede yeni sürüm; çoğaltma yeni aile. İkisi de yeni teklif oluşturma izni (yazma) ister.
        quotes.MapPost("/{id:guid}/revise", async (Guid id, ReviseQuoteRequest r, IQuoteWorkflow w, CancellationToken ct) =>
            Created(await w.ReviseAsync(id, r.Reason, ct))).RequirePermission(CrmModule.Permissions.QuotesWrite);
        quotes.MapPost("/{id:guid}/duplicate", async (Guid id, IQuoteWorkflow w, CancellationToken ct) =>
            Created(await w.DuplicateAsync(id, ct))).RequirePermission(CrmModule.Permissions.QuotesWrite);

        // Fırsatın ürün satırlarını taslak teklife kalem olarak ekler. Fırsatı okuma kapsamı ve tutar izni serviste, kayıt bulunduktan sonra denetlenir.
        quotes.MapPost("/{id:guid}/import-opportunity-lines", async (Guid id, IQuoteOpportunityLineImporter importer, CancellationToken ct) =>
        {
            var result = await importer.ImportAsync(id, ct);
            return result.IsSuccess ? Results.Ok(new ImportOpportunityLinesResponse(result.Value)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuotesWrite).PermissionCheckedInService();
    }

    private static async Task<IResult> Run(Task<RecordResult<RecordData>> action) => Ok(await action);

    private static IResult Ok(RecordResult<RecordData> result) =>
        result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<QuoteDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);

    private static IResult Created(RecordResult<RecordData> result) =>
        result.IsSuccess
            ? Results.Created($"/api/crm/quotes/{result.Value!.Id}", ResourceEndpoints.ToDto<QuoteDto>(result.Value))
            : RecordProblems.ToProblem(result.Error!);

    private static async Task<IResult> HistoryAsync(Guid id, IQuoteWorkflow workflow, CancellationToken ct)
    {
        var result = await workflow.HistoryAsync(id, ct);
        return result.IsSuccess
            ? Results.Ok(result.Value!.Select(h => new QuoteHistoryDto(h.Id, h.Kind, h.At, h.ActorId, h.FromStatus, h.ToStatus, h.Reason)).ToList())
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> ActionsAsync(Guid id, IQuoteWorkflow workflow, CancellationToken ct)
    {
        var result = await workflow.ActionsAsync(id, ct);
        return result.IsSuccess
            ? Results.Ok(result.Value!.Select(a => new QuoteActionStateDto(a.Action, a.Allowed, a.Code, a.Message)).ToList())
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> ApprovalRequirementsAsync(Guid id, IQuoteWorkflow workflow, CancellationToken ct)
    {
        var result = await workflow.ApprovalRequirementsAsync(id, ct);
        return result.IsSuccess
            ? Results.Ok(new QuoteApprovalRequirementDto(
                result.Value!.Required, [.. result.Value.Matches.Select(m => new QuoteApprovalMatchDto(m.RuleId, m.RuleVersion, m.Name, m.Reason, m.ApproverId, m.Step))],
                result.Value.ThresholdReason, result.Value.Restricted, result.Value.CanDecide, result.Value.Note,
                [.. result.Value.Steps.Select(s => new QuoteApprovalStepDto(s.Step, s.Approvers, s.Completed, s.ApprovedBy))], result.Value.CurrentStep, result.Value.ActingAsDelegate))
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> SurchargesAsync(Guid id, IQuoteSurcharges surcharges, ILocalizer localizer, CancellationToken ct)
    {
        var result = await surcharges.PreviewAsync(id, ct);
        if (!result.IsSuccess)
        {
            return RecordProblems.ToProblem(result.Error!);
        }

        // Hesap cümleleri isteğin dilinde yazılır (ADR-0034 §6); anahtarı olmayan ya da sözlükte bulunmayan ileti Türkçe kaynak metne düşer.
        var r = result.Value!.Result;
        var applied = new List<QuoteSurchargeLineDto>();
        foreach (var a in r.Applied)
        {
            applied.Add(new QuoteSurchargeLineDto(a.RuleId, a.Name, a.Kind.ToString(), a.Group, a.Presentation.ToString(), a.Amount, await localizer.TextAsync(a.Explanation, ct)));
        }

        var skipped = new List<QuoteSurchargeSkipDto>();
        foreach (var s in r.Skipped)
        {
            skipped.Add(new QuoteSurchargeSkipDto(s.RuleId, s.Name, await localizer.TextAsync(s.Reason, ct)));
        }

        return Results.Ok(new QuoteSurchargeBreakdownDto(result.Value.Currency, r.Total, applied, skipped, r.GroupTotals));
    }

    // Satırlardaki ürün ailesi özellik değerleri; teklif kapsam denetimi kayıt boru hattının Get'iyle yapılır (kapsam dışı teklif 404).
    private static async Task<IResult> LinePropertiesAsync(Guid id, IRecordPipeline pipeline, QuoteLinePropertyService properties, CancellationToken ct)
    {
        var record = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Quote, id), ct);
        return record.IsSuccess
            ? Results.Ok(await properties.ListForQuoteAsync(id, ct))
            : RecordProblems.ToProblem(record.Error!);
    }

    private static async Task<IResult> LinePropertyDefinitionsAsync(Guid productId, QuoteLinePropertyService properties, CancellationToken ct) =>
        Results.Ok(await properties.DefinitionsAsync(productId, ct));

    private static async Task<IResult> CompareAsync(Guid id, Guid with, IQuoteComparison comparison, CancellationToken ct)
    {
        var result = await comparison.CompareAsync(with, id, ct);
        if (!result.IsSuccess)
        {
            return RecordProblems.ToProblem(result.Error!);
        }

        static QuoteFieldChangeDto Map(QuoteFieldChange c) => new(c.Field, c.Label, c.Before, c.After);
        var c = result.Value!;
        return Results.Ok(new QuoteComparisonDto(
            c.LeftRevision, c.RightRevision, c.LeftStatus, c.RightStatus, c.Currency, c.RightCurrency, [.. c.Header.Select(Map)], [.. c.Totals.Select(Map)],
            [.. c.Lines.Select(l => new QuoteLineChangeDto(l.Change, l.StableKey, l.Name, [.. l.Fields.Select(Map)]))]));
    }

    /// <summary>Kabul edilmiş teklifin sonraki modüllere devir görünümü (<see cref="IAcceptedQuoteSource"/>); kabul edilmemişse ya da kapsam dışıysa 404.</summary>
    private static async Task<IResult> HandoverAsync(Guid id, IAcceptedQuoteSource source, CancellationToken ct) =>
        await source.GetAsync(id, ct) is { } accepted
            ? Results.Ok(JsonSerializer.Deserialize<AcceptedQuoteDto>(JsonSerializer.Serialize(accepted, JsonSerializerOptions.Web), JsonSerializerOptions.Web))
            : LocalizedProblems.Problem(StatusCodes.Status404NotFound, CrmMessages.Quote.AcceptedNotFound);

    private static async Task<IResult> ReportAsync(DateOnly? from, DateOnly? to, Guid? ownerId, IQuoteReport report, TimeProvider time, CancellationToken ct)
    {
        // Varsayılan dönem: içinde bulunulan ayın başından bugüne.
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var result = await report.BuildAsync(new QuoteReportQuery(from ?? new DateOnly(today.Year, today.Month, 1), to ?? today, ownerId), ct);
        return result.IsSuccess
            ? Results.Ok(JsonSerializer.Deserialize<QuoteReportDto>(JsonSerializer.Serialize(result.Value, JsonSerializerOptions.Web), JsonSerializerOptions.Web))
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> MarginReportAsync(DateOnly? from, DateOnly? to, Guid? ownerId, IQuoteReport report, TimeProvider time, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var result = await report.BuildMarginAsync(new QuoteReportQuery(from ?? new DateOnly(today.Year, today.Month, 1), to ?? today, ownerId), ct);
        return result.IsSuccess
            ? Results.Ok(JsonSerializer.Deserialize<QuoteMarginReportDto>(JsonSerializer.Serialize(result.Value, JsonSerializerOptions.Web), JsonSerializerOptions.Web))
            : RecordProblems.ToProblem(result.Error!);
    }

    private const int ExportMaxRows = 5000;

    /// <summary>
    /// CSV dışa aktarma. Kayıt boru hattından okunur (izin ve veri kapsamı liste ekranıyla aynı); kalem maliyeti ve iç not sütunu yoktur.
    /// Çıkış denetim kaydına yazılır (kim, kaç kayıt, hangi süzgeç). Hücre başındaki formül karakterleri etkisizleştirilir.
    /// </summary>
    private static async Task<IResult> ExportAsync(
        HttpRequest http, string? search, IRecordPipeline pipeline, IRecordExportAudit exportAudit, CancellationToken ct)
    {
        var filters = RecordRequests.FiltersFrom(http) ?? new Dictionary<string, string>();
        var items = new List<RecordData>();
        for (var page = 1; items.Count < ExportMaxRows; page++)
        {
            var result = await pipeline.QueryAsync(new RecordQuery(CrmModule.Entities.Quote, page, RecordQuery.MaxPageSize, search, filters), ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            items.AddRange(result.Value!.Items);
            if (result.Value.Items.Count == 0 || items.Count >= result.Value.TotalCount)
            {
                break;
            }
        }

        await exportAudit.RecordAsync(CrmModule.Entities.Quote, items.Count, filters, null, ct);

        string[] columns =
        [
            "quoteNumber", "revisionNo", "title", "customerNameSnapshot", "status", "approvalStatus", "deliveryStatus", "currency", "listTotal", "discountTotal",
            "netTotal", "taxTotal", "grossTotal", "issueDate", "validUntil", "presentedAt", "decidedAt", "ownerId", "companyId",
        ];
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', columns));
        foreach (var item in items)
        {
            csv.AppendLine(string.Join(',', columns.Select(c => CsvText.Escape(item.Values[c]?.ToString()))));
        }

        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv; charset=utf-8", "teklifler.csv");
    }

    // Teklifte seçilebilecek politikaların dar listesi: onay eşiği ve azami yüzde verilmez (tam tanım crm.prices.read iznindedir).
    // Firma kimliği istemciden alınmaz: teklif okuma izni ve veri kapsamıyla doğrulanır, müşteri grubunu sunucu okur.
    private static async Task<IResult> DiscountPolicyOptionsAsync(
        string? currency, Guid? quoteId, IRecordPipeline pipeline, QuoteReader reader, TimeProvider time, CancellationToken ct)
    {
        if (quoteId is { } id)
        {
            var quote = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Quote, id), ct);
            if (!quote.IsSuccess)
            {
                return RecordProblems.ToProblem(quote.Error!);
            }
        }

        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var policies = await reader.SelectableDiscountPoliciesAsync(currency?.Trim().ToUpperInvariant(), quoteId, today, ct);
        return Results.Ok(policies
            .Select(p => new QuoteDiscountPolicyOptionDto(p.Id, p.Name, p.Percent, p.Amount, p.Currency, p.Priority, p.Stackable, p.CustomerGroup))
            .ToList());
    }

    private static async Task<IResult> SettingsAsync(IQuotePolicyProvider provider, CancellationToken ct)
    {
        var s = await provider.GetAsync(ct);
        return Results.Ok(new { s.ApprovalDiscountPercent, s.ApprovalGrossAbove, s.DefaultValidityDays, s.AllowSelfApproval });
    }
}

/// <summary>"Fırsattan ürünleri al" yanıtı: eklenen teklif kalemi sayısı.</summary>
internal sealed record ImportOpportunityLinesResponse(int Imported);

/// <summary>Teklif politikasını tenant ayarlarından okur (<see cref="ITenantSettingReader"/>); modülün kendi <c>ConfigureServices</c>'inde kaydolur (ADR-0046).</summary>
internal sealed class QuotePolicyProvider(IServiceProvider services) : IQuotePolicyProvider
{
    public async Task<QuotePolicySettings> GetAsync(CancellationToken cancellationToken)
    {
        var settings = services.GetRequiredService<ITenantSettingReader>();
        decimal? Decimal(string? text) =>
            decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

        static int Days(string? text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, 0, 999) : 0;

        var validity = int.TryParse(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteDefaultValidityDays, cancellationToken),
            NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days > 0 ? days : 30;
        return new QuotePolicySettings(
            Decimal(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteApprovalDiscountPercent, cancellationToken)),
            Decimal(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteApprovalGrossAbove, cancellationToken)),
            validity,
            string.Equals(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteAllowSelfApproval, cancellationToken), "true", StringComparison.OrdinalIgnoreCase),
            string.Equals(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteOnAcceptWinOpportunity, cancellationToken), "true", StringComparison.OrdinalIgnoreCase),
            Days(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteFollowUpDays, cancellationToken)),
            Days(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteExpiryReminderDays, cancellationToken)),
            string.Equals(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteSyncOpportunityAmount, cancellationToken), "true", StringComparison.OrdinalIgnoreCase),
            Days(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteApprovalReminderHours, cancellationToken)),
            Days(await settings.GetValueAsync(CrmModule.SettingKeys.QuoteReplyReminderDays, cancellationToken)));
    }
}

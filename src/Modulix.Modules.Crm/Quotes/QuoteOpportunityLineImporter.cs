using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>"Fırsattan ürünleri al": fırsatın ürün satırlarını taslak teklife teklif kalemi olarak ekler.</summary>
public interface IQuoteOpportunityLineImporter
{
    /// <summary>Eklenen kalem sayısını döner; kuralları ihlal eden isteği hata olarak bildirir.</summary>
    Task<RecordResult<int>> ImportAsync(Guid quoteId, CancellationToken cancellationToken);
}

/// <summary>
/// Kurallar: teklif taslak ve fırsata bağlı olmalı; çağıranın teklif yazma izni (uç noktada), fırsatı okuma kapsamı ve
/// <c>crm.opportunity-amounts.read</c> izni olmalı; para birimleri aynı olmalı. Kalemler kayıt boru hattıyla eklenir, böylece teklif
/// kalemi kuralları (fiyat listesi, indirim izni, toplamlar, audit) aynen işler. Teklifin fiyat listesi boşsa fırsatınki yazılır.
/// Bir kalem reddedilirse o ana dek eklenenler geri alınır.
/// </summary>
internal sealed class QuoteOpportunityLineImporter(IRecordPipeline pipeline, ICurrentAccess access) : IQuoteOpportunityLineImporter
{
    private const int MaxLines = OpportunityLine.MaxLinesPerOpportunity;

    public async Task<RecordResult<int>> ImportAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var quote = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Quote, quoteId), cancellationToken);
        if (!quote.IsSuccess)
        {
            return RecordResult<int>.Fail(quote.Error!);
        }

        if (Text(quote.Value!, "status") != QuoteStatus.Draft)
        {
            return Invalid(CrmMessages.Quote.ImportNotDraft, "quoteId");
        }

        if (!Guid.TryParse(Text(quote.Value!, "opportunityId"), out Guid opportunityId))
        {
            return Invalid(CrmMessages.Quote.ImportNoOpportunity, "quoteId");
        }

        var opportunity = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Opportunity, opportunityId), cancellationToken);
        if (!opportunity.IsSuccess)
        {
            return RecordResult<int>.Fail(opportunity.Error!);
        }

        IReadOnlySet<string> permissions = await access.GetPermissionsAsync(cancellationToken);
        if (!permissions.Contains(CrmModule.Permissions.OpportunityAmountsRead))
        {
            return RecordResult<int>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(CrmModule.Permissions.OpportunityAmountsRead));
        }

        string quoteCurrency = Text(quote.Value!, "currency") ?? string.Empty;
        string opportunityCurrency = Text(opportunity.Value!, "currency") ?? string.Empty;
        if (!string.Equals(quoteCurrency, opportunityCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return Invalid(CrmMessages.Quote.ImportCurrencyMismatch(quoteCurrency, opportunityCurrency), "quoteId");
        }

        var lines = new List<RecordData>();
        for (int page = 1; lines.Count < MaxLines; page++)
        {
            var result = await pipeline.QueryAsync(
                new RecordQuery(CrmModule.Entities.OpportunityLine, page, RecordQuery.MaxPageSize, null,
                    new Dictionary<string, string> { ["opportunityId"] = opportunityId.ToString() }), cancellationToken);
            if (!result.IsSuccess)
            {
                return RecordResult<int>.Fail(result.Error!);
            }

            lines.AddRange(result.Value!.Items);
            if (result.Value.Items.Count == 0 || lines.Count >= result.Value.TotalCount)
            {
                break;
            }
        }

        if (lines.Count == 0)
        {
            return Invalid(CrmMessages.Quote.ImportNoLines, "quoteId");
        }

        // Teklifin fiyat listesi boşsa fırsatınki yazılır: katalog ürünleri aynı listeden fiyatlanır.
        if (Text(quote.Value!, "priceListId") is null && Text(opportunity.Value!, "priceListId") is { } priceListId)
        {
            var update = await pipeline.UpdateAsync(
                new RecordCommand(CrmModule.Entities.Quote, quoteId, new JsonObject { ["priceListId"] = priceListId }, quote.Value!.Version)
                { Reason = "quote.opportunity-lines-imported" }, cancellationToken);
            if (!update.IsSuccess)
            {
                return RecordResult<int>.Fail(update.Error!);
            }
        }

        // Katalog ürünü kendi liste fiyatıyla gelir; fırsattaki fiyatı teklife taşımak elle fiyat izni ister. Fırsatta sistem fiyatlı
        // (priceOverridden = false) satırın fiyatı taşınmaz: teklif kendi listesinden hesaplar ve hacim indirimini uygular.
        bool manualPrice = permissions.Contains(CrmModule.Permissions.QuotesManualPrice);
        var created = new List<Guid>();
        foreach (RecordData line in lines.Take(MaxLines))
        {
            var values = new JsonObject
            {
                ["quoteId"] = quoteId.ToString(),
                ["name"] = line.Values["name"]?.DeepClone(),
                ["quantity"] = line.Values["quantity"]?.DeepClone(),
                ["unitId"] = line.Values["unitId"]?.DeepClone(),
                ["unitName"] = line.Values["unitName"]?.DeepClone(),
                ["description"] = line.Values["description"]?.DeepClone(),
                ["discountKind"] = line.Values["discountKind"]?.DeepClone() ?? "None",
                ["discountValue"] = line.Values["discountValue"]?.DeepClone(),
            };

            bool catalog = Text(line, "productId") is not null;
            if (catalog)
            {
                values["productId"] = line.Values["productId"]!.DeepClone();
            }

            if (!catalog || (manualPrice && Flag(line, "priceOverridden") != false))
            {
                values["unitPrice"] = line.Values["unitPrice"]?.DeepClone();
            }

            var add = await pipeline.CreateAsync(
                new RecordCommand(CrmModule.Entities.QuoteLine, null, values) { Reason = "quote.opportunity-lines-imported" }, cancellationToken);
            if (!add.IsSuccess)
            {
                foreach (Guid id in created)
                {
                    await pipeline.DeleteAsync(new RecordRef(CrmModule.Entities.QuoteLine, id), null, cancellationToken);
                }

                return RecordResult<int>.Fail(add.Error!);
            }

            created.Add(add.Value!.Id);
        }

        return RecordResult<int>.Ok(created.Count);
    }

    private static string? Text(RecordData record, string name) =>
        record.Values[name] is JsonValue value && value.TryGetValue<string>(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static bool? Flag(RecordData record, string name) =>
        record.Values[name] is JsonValue value && value.TryGetValue<bool>(out bool flag) ? flag : null;

    private static RecordResult<int> Invalid(ServerMessage message, string field) =>
        RecordResult<int>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}

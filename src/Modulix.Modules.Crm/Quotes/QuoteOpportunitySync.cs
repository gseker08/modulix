using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Opportunities;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>
/// Teklif–fırsat bağı (ADR-0019, dilim 9). Fırsatın <b>esas teklifi</b> tek bir tekliftir: tutar eşitleme ve raporlama ona bakar. Esas teklif
/// kullanıcı tarafından seçilir ya da fırsatın ilk sunulan teklifi otomatik esas olur (yeni revizyon aynı ailedense esas yeni revizyona geçer).
/// Ayar açıksa (<c>crm.quote.sync-opportunity-amount</c>) açık fırsatın tutarı ve para birimi esas teklifin net toplamıyla eşitlenir; kapalı
/// fırsata dokunulmaz. Fırsat yazımı iş akışı kapısıyla kayıt boru hattından geçer (audit, olay, sürüm denetimi).
/// </summary>
public interface IQuoteOpportunitySync
{
    /// <summary>Esas teklifi seçer (<paramref name="quoteId"/> boşsa kaldırır); teklif aynı fırsata bağlı ve sunulmuş/kabul edilmiş olmalıdır.</summary>
    Task<RecordResult<RecordData>> SetPrimaryAsync(Guid opportunityId, long version, Guid? quoteId, CancellationToken cancellationToken);

    /// <summary>Teklif sunulduğunda çağrılır: esas teklif yoksa bu teklif esas olur; ayar açıksa tutar eşitlenir. Yapılanı özetleyen not döner (yoksa null).</summary>
    Task<string?> OnPresentedAsync(RecordData quote, bool syncAmount, CancellationToken cancellationToken);
}

internal sealed class QuoteOpportunitySync(
    IRecordPipeline pipeline, OpportunityWorkflowGate gate, QuoteReader reader, ICurrentAccess access, IQuotePolicyProvider? policyProvider = null)
    : IQuoteOpportunitySync
{
    private static readonly string[] WritePermissions = [CrmModule.Permissions.OpportunitiesWrite];

    public async Task<RecordResult<RecordData>> SetPrimaryAsync(Guid opportunityId, long version, Guid? quoteId, CancellationToken cancellationToken)
    {
        var opportunity = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Opportunity, opportunityId), cancellationToken);
        if (!opportunity.IsSuccess)
        {
            return opportunity;
        }

        if (!(await access.GetPermissionsAsync(cancellationToken)).Contains(CrmModule.Permissions.OpportunitiesWrite))
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(CrmModule.Permissions.OpportunitiesWrite));
        }

        Quote? quote = null;
        if (quoteId is { } id)
        {
            // Teklif de çağıranın kapsamında olmalı (boru hattı denetler) ve bu fırsata bağlı, müşteriye sunulmuş ya da kabul edilmiş olmalı.
            if (!(await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Quote, id), cancellationToken)).IsSuccess || await reader.QuoteAsync(id, cancellationToken) is not { } found)
            {
                return Invalid(CrmMessages.Quote.NotFound, "quoteId");
            }

            if (found.OpportunityId != opportunityId)
            {
                return Invalid(CrmMessages.Quote.NotLinkedToOpportunity, "quoteId");
            }

            if (found.Status is not (QuoteStatus.Presented or QuoteStatus.Accepted))
            {
                return Invalid(CrmMessages.Quote.PrimaryNeedsPresented, "quoteId");
            }

            quote = found;
        }

        var policy = policyProvider is null ? new QuotePolicySettings() : await policyProvider.GetAsync(cancellationToken);
        var values = new JsonObject { ["primaryQuoteId"] = quoteId?.ToString() };
        if (quote is not null && policy.SyncOpportunityAmount && Text(opportunity.Value!, "status") == OpportunityStatus.Open)
        {
            await ApplyAmountAsync(values, opportunity.Value!, quote, cancellationToken);
        }

        using (gate.Open(WritePermissions, quote is null ? "quote.primary-cleared" : "quote.primary-set"))
        {
            return await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.Opportunity, opportunityId, values, version) { Reason = "opportunity.primary-quote" }, cancellationToken);
        }
    }

    public async Task<string?> OnPresentedAsync(RecordData quoteRecord, bool syncAmount, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(Text(quoteRecord, "opportunityId"), out var opportunityId) || await reader.QuoteAsync(quoteRecord.Id, cancellationToken) is not { } quote)
        {
            return null;
        }

        var opportunity = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Opportunity, opportunityId), cancellationToken);
        if (!opportunity.IsSuccess)
        {
            return "Fırsat bulunamadı ya da erişilemedi; esas teklif ve tutar eşitlenmedi.";
        }

        var currentPrimary = Guid.TryParse(Text(opportunity.Value!, "primaryQuoteId"), out var p) ? p : (Guid?)null;
        var becomesPrimary = currentPrimary is null || currentPrimary == quote.Id || await SameFamilyAsync(currentPrimary.Value, quote, cancellationToken);
        if (!becomesPrimary)
        {
            return "Fırsatın esas teklifi başka bir teklif; bu teklif esas yapılmadı, tutar eşitlenmedi.";
        }

        var open = Text(opportunity.Value!, "status") == OpportunityStatus.Open;
        var values = new JsonObject { ["primaryQuoteId"] = quote.Id.ToString() };
        string? amountNote = null;
        bool amountSynced = false;
        if (syncAmount && open)
        {
            amountSynced = await ApplyAmountAsync(values, opportunity.Value!, quote, cancellationToken);
            amountNote = amountSynced
                ? (values["amountSource"] is not null ? " Fırsat tutarı artık ürün satırlarından değil tekliften geldiği için tutar kaynağı Elle olarak değiştirildi." : null)
                : " Fırsattaki ürün satırlarının para birimi teklifinkinden farklı olduğu için tutar eşitlenmedi.";
        }

        RecordResult<RecordData> result;
        using (gate.Open(WritePermissions, "quote.presented"))
        {
            result = await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.Opportunity, opportunityId, values, opportunity.Value!.Version) { Reason = "opportunity.primary-quote" }, cancellationToken);
        }

        if (!result.IsSuccess)
        {
            return $"Fırsat güncellenemedi: {result.Error!.Message}";
        }

        if (syncAmount && open && !amountSynced)
        {
            return $"Esas teklif olarak bağlandı.{amountNote}";
        }

        return syncAmount
            ? open
                ? $"Esas teklif olarak bağlandı; fırsat tutarı {quote.NetTotal.ToString("N2", CultureInfo.InvariantCulture)} {quote.Currency} olarak eşitlendi.{amountNote}"
                : "Esas teklif olarak bağlandı; fırsat açık olmadığı için tutar eşitlenmedi."
            : "Esas teklif olarak bağlandı (tutar eşitleme kapalı).";
    }

    /// <summary>
    /// Tutar eşitleme değerlerini yazar. Fırsatın tutarı ürün satırlarından geliyorsa (Lines) kaynak Elle'ye çevrilir; fırsatta ürün satırı varken
    /// para birimleri farklıysa eşitleme atlanır (false döner), satırların para birimi bozulmaz.
    /// </summary>
    private async Task<bool> ApplyAmountAsync(JsonObject values, RecordData opportunity, Quote quote, CancellationToken cancellationToken)
    {
        bool lines = Text(opportunity, "amountSource") == OpportunityAmountSource.Lines;
        if (!string.Equals(Text(opportunity, "currency"), quote.Currency, StringComparison.OrdinalIgnoreCase) && await HasLinesAsync(opportunity.Id, cancellationToken))
        {
            return false;
        }

        values["amount"] = quote.NetTotal;
        values["currency"] = quote.Currency;
        if (lines)
        {
            values["amountSource"] = OpportunityAmountSource.Manual;
        }

        return true;
    }

    private async Task<bool> HasLinesAsync(Guid opportunityId, CancellationToken cancellationToken)
    {
        var page = await pipeline.QueryAsync(
            new RecordQuery(CrmModule.Entities.OpportunityLine, 1, 1, null, new Dictionary<string, string> { ["opportunityId"] = opportunityId.ToString() }), cancellationToken);
        return page.IsSuccess && page.Value!.TotalCount > 0;
    }

    /// <summary>Yeni revizyon aynı ailedense esas teklif yeni revizyona geçer.</summary>
    private async Task<bool> SameFamilyAsync(Guid currentPrimaryId, Quote quote, CancellationToken cancellationToken) =>
        await reader.QuoteAsync(currentPrimaryId, cancellationToken) is { } current && current.FamilyId == quote.FamilyId;

    private static string? Text(RecordData record, string name) =>
        record.Values[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static RecordResult<RecordData> Invalid(ServerMessage message, string field) =>
        RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}

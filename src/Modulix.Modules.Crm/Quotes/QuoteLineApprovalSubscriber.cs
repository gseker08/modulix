using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Approvals;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Records;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>
/// Teklif kalemi değişince teklifin genel onayını geçersiz kılar (<c>crm.quote-line-approval</c>, ADR-0061). Kalem kendi kaydıdır; teklifin genel
/// toplamını kalem deposu yeniden hesaplar ve bu değişiklik teklif kaydının olayına girmez. Bu yüzden kalemin oluşturma, güncelleme ve silme olayı
/// teklifin "grossTotal" alanı değişmiş gibi bildirilir. Firma teklifi bir genel onay sürecine bağlamamışsa ya da talep yoksa hiçbir şey olmaz.
/// Teslim en az bir kezdir; geçersizleşmiş talep yeniden geçersizleşmez (yalnızca bekleyen ve onaylanmış talepler işlenir).
/// </summary>
internal sealed class QuoteLineApprovalSubscriber(IRecordPipeline pipeline, IRecordApprovalInvalidation approvals) : IEventSubscriber
{
    private static readonly string[] ChangedFields = ["grossTotal"];

    public async Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        if (await QuoteIdAsync(envelope, cancellationToken) is { } quoteId)
        {
            await approvals.InvalidateForRecordAsync(new RecordRef(CrmModule.Entities.Quote, quoteId), ChangedFields, cancellationToken);
        }
    }

    // Oluşturma ve silme farkı kalemin bütün alanlarını taşır (silmede eski değer); güncellemede teklif değişmediği için kalemin kendisinden okunur.
    private async Task<Guid?> QuoteIdAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        if (envelope.Payload["quoteId"] is JsonObject change
            && Guid.TryParse((change["new"] ?? change["old"])?.ToString(), out var fromPayload))
        {
            return fromPayload;
        }

        var line = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.QuoteLine, envelope.RecordId), cancellationToken);
        return line.IsSuccess && Guid.TryParse(line.Value!.Values["quoteId"]?.ToString(), out var quoteId) ? quoteId : null;
    }
}

using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Approvals;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>
/// Teklif toplamı değişince teklifin genel onayını geçersiz kılar ve "teklif toplamı değişti" iş olayını yayınlar (ADR-0061).
/// <list type="bullet">
///   <item><b>Kalem olayı</b> (<c>crm.quote-line-approval</c>): teklifin genel toplamını kalem deposu yeniden hesaplar ve bu değişiklik teklif
///   kaydının olayına girmez. Bu yüzden kalemin oluşturma, güncelleme ve silme olayı teklifin "grossTotal" alanı değişmiş gibi bildirilir.</item>
///   <item><b>Teklif güncellemesi</b> (<c>crm.quote-totals</c>): belge indirimi gibi başlık değişikliği toplamı değiştirdiyse (fark
///   <c>grossTotal</c> ya da <c>discountPercent</c> içeriyorsa). Onayı genel abone de geçersiz kılar; burada da çağrılması olay sırası
///   garanti olmadığı için gereklidir: kural "bekleyen talep varsa açma" der, eski talep önce geçersizleşmelidir.</item>
/// </list>
/// İş olayı (<see cref="CrmModule.Events.QuoteTotalsChanged"/>) geçersiz kılmadan sonra yayınlanır; böylece "indirim % &gt; X ise onaya gönder"
/// kuralı yeni talebi eski talep kapandıktan sonra açar (dilim 2). Firma teklifi bir genel onay sürecine bağlamamışsa geçersiz kılma bir şey
/// yapmaz. Teslim en az bir kezdir; geçersizleşmiş talep yeniden geçersizleşmez, kural adımı aynı kayıt için bekleyen talep varsa ikincisini açmaz.
/// </summary>
internal sealed class QuoteLineApprovalSubscriber(IRecordPipeline pipeline, IRecordApprovalInvalidation approvals, IBusinessEventPublisher events, IFeatureAccess? features = null) : IEventSubscriber
{
    private static readonly string[] ChangedFields = ["grossTotal"];

    /// <summary>Teklif toplamını değiştirmeyen kalem alanları: yalnızca bunlar değiştiyse (ad, sıra, açıklama...) olay yayınlanmaz.</summary>
    private static readonly HashSet<string> CosmeticLineFields = new(StringComparer.Ordinal)
    {
        "position", "groupName", "name", "description", "productCode", "unitName", "unitId", "taxCode", "surchargePresentation", "unitCost",
        "updatedAt", "updatedBy",
    };

    public async Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        if (features is not null && !await features.IsFeatureOpenAsync(CrmModule.Features.Quotes, cancellationToken))
        {
            return;
        }

        Guid? quoteId = envelope.EntityKey == CrmModule.Entities.Quote
            ? TotalsChanged(envelope) ? envelope.RecordId : null
            : LineMayChangeTotals(envelope) ? await QuoteIdAsync(envelope, cancellationToken) : null;
        if (quoteId is not { } id)
        {
            return;
        }

        var quote = new RecordRef(CrmModule.Entities.Quote, id);
        await approvals.InvalidateForRecordAsync(quote, ChangedFields, cancellationToken);

        // Teklif silinmiş ya da abonelik kimliği göremiyorsa olay yayınlanmaz.
        var current = await pipeline.GetAsync(quote, cancellationToken);
        if (!current.IsSuccess)
        {
            return;
        }

        var payload = new JsonObject();
        foreach (var field in CrmModule.Events.QuoteTotalsChangedFields)
        {
            if (current.Value!.Values[field] is { } value)
            {
                payload[field] = value.DeepClone();
            }
        }

        await events.PublishAsync(new BusinessEvent(CrmModule.Events.QuoteTotalsChanged, id, payload), cancellationToken);
    }

    // Abonelik kimliğinin göremediği alan farkta değil HiddenFields'tadır.
    private static bool TotalsChanged(EventEnvelope envelope) =>
        envelope.Payload.ContainsKey("grossTotal") || envelope.Payload.ContainsKey("discountPercent")
        || envelope.HiddenFields.Contains("grossTotal") || envelope.HiddenFields.Contains("discountPercent");

    private static bool LineMayChangeTotals(EventEnvelope envelope) =>
        envelope.EventType != DomainEventTypes.RecordUpdated
        || envelope.HiddenFields.Count > 0
        || envelope.Payload.Select(p => p.Key).Any(k => !CosmeticLineFields.Contains(k));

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

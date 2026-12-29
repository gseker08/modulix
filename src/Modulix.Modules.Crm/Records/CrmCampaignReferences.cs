using System.Globalization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Kampanya bağlarının CRM çözümü. Her kayıt boru hattından tek tek okunur (izin, lisans, veri kapsamı, paylaşım); tür başına bağ sayısı sınırlı
/// olduğundan yeterlidir. Okunamayan kaydın adı ve kodu dönmez.
/// </summary>
internal sealed class CrmCampaignReferences(IRecordPipeline pipeline, TimeProvider time) : ICampaignReferences
{
    public async Task<IReadOnlyList<CampaignReference>> ResolveAsync(CampaignReferenceKind kind, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        string entity = kind switch
        {
            CampaignReferenceKind.Product => CrmModule.Entities.Product,
            CampaignReferenceKind.SalesDocument => CrmModule.Entities.SalesDocument,
            CampaignReferenceKind.PriceList => CrmModule.Entities.PriceList,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var references = new List<CampaignReference>(ids.Count);
        bool denied = false;
        foreach (Guid id in ids.Distinct())
        {
            if (denied)
            {
                references.Add(Unavailable(id));
                continue;
            }

            var result = await pipeline.GetAsync(new RecordRef(entity, id), cancellationToken);
            if (!result.IsSuccess)
            {
                // İzin ya da lisans yoksa kalan kayıtlar da okunamaz; yeniden denenmez.
                denied = result.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed or RecordErrorCode.UnknownEntity;
                references.Add(Unavailable(id));
                continue;
            }

            var values = result.Value!.Values;
            references.Add(new CampaignReference(
                id,
                values["name"]?.GetValue<string>(),
                kind == CampaignReferenceKind.Product ? values["code"]?.GetValue<string>() : null,
                IsSelectable(kind, result.Value) ? CampaignReferenceState.Selectable : CampaignReferenceState.Inactive));
        }

        return references;
    }

    private static CampaignReference Unavailable(Guid id) => new(id, null, null, CampaignReferenceState.Unavailable);

    private bool IsSelectable(CampaignReferenceKind kind, RecordData record)
    {
        string? status = record.Values["status"]?.GetValue<string>();
        return kind switch
        {
            CampaignReferenceKind.Product => status == CatalogRules.StatusActive,
            CampaignReferenceKind.SalesDocument => status == SalesDocumentStatus.Active,
            _ => status == PricingRules.ListPublished && !IsExpired(record.Values["validTo"]?.ToString()),
        };
    }

    private bool IsExpired(string? validTo) =>
        DateTimeOffset.TryParse(validTo, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until) && until < time.GetUtcNow();
}

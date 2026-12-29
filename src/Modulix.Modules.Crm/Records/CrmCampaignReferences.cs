using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Kampanya bağlarının CRM çözümü. Kayıtlar boru hattından tek toplu sorguyla okunur (izin, lisans, veri kapsamı, paylaşım).
/// Okunamayan kaydın adı ve kodu dönmez.
/// </summary>
internal sealed class CrmCampaignReferences(IRecordPipeline pipeline, TimeProvider time, IModuleData data, ICurrentAccess access) : ICampaignReferences
{
    public async Task<bool> HasCampaignLinksAsync(Guid campaignId, CancellationToken cancellationToken) =>
        await access.IsModuleEnabledAsync(CrmModule.ModuleKey, cancellationToken)
        && (await data.Set<Lead>().AsNoTracking().AnyAsync(l => l.CampaignId == campaignId, cancellationToken)
            || await data.Set<Opportunity>().AsNoTracking().AnyAsync(o => o.CampaignId == campaignId, cancellationToken));

    public async Task<IReadOnlyList<CampaignReference>> ResolveAsync(CampaignReferenceKind kind, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        string entity = kind switch
        {
            CampaignReferenceKind.Product => CrmModule.Entities.Product,
            CampaignReferenceKind.SalesDocument => CrmModule.Entities.SalesDocument,
            CampaignReferenceKind.PriceList => CrmModule.Entities.PriceList,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        List<Guid> wanted = [.. ids.Distinct()];
        var found = new Dictionary<Guid, RecordData>(wanted.Count);
        foreach (Guid[] chunk in wanted.Where(id => id != Guid.Empty).Chunk(RecordQuery.MaxBulkPageSize))
        {
            var query = new RecordQuery(entity, 1, chunk.Length, null, new Dictionary<string, string> { ["ids"] = string.Join(',', chunk) }) { Bulk = true };
            var page = await pipeline.QueryAsync(query, cancellationToken);
            if (!page.IsSuccess)
            {
                // İzin, lisans ya da beklenmeyen hata: hiçbir ad dönmez.
                found.Clear();
                break;
            }

            foreach (var item in page.Value!.Items)
            {
                found[item.Id] = item;
            }
        }

        return [.. wanted.Select(id => found.TryGetValue(id, out var record) ? Reference(kind, record) : Unavailable(id))];
    }

    private CampaignReference Reference(CampaignReferenceKind kind, RecordData record) => new(
        record.Id,
        record.Values["name"]?.GetValue<string>(),
        kind == CampaignReferenceKind.Product ? record.Values["code"]?.GetValue<string>() : null,
        IsSelectable(kind, record) ? CampaignReferenceState.Selectable : CampaignReferenceState.Inactive);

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

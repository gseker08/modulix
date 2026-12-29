using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>Geçerli segmentasyon ayarı; satır yoksa varsayılan (müşteri grubu, sınıf yok).</summary>
internal sealed record SegmentationState(Guid? Id, long? Version, string PricingField, IReadOnlyList<CustomerClassDefinition> Classes)
{
    public CustomerClassDefinition? FindClass(string key) =>
        Classes.FirstOrDefault(c => string.Equals(c.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Segmentasyon ayarının ve etkisinin salt okunur sorguları (tenant süzgeci sorgularda geçerlidir).</summary>
internal sealed class SegmentationReader(IModuleData data, IChoiceLists choiceLists)
{
    public static async Task<SegmentationState> ReadAsync(IModuleData data, CancellationToken cancellationToken)
    {
        var row = await data.Set<SegmentationPolicy>().AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return row is null
            ? new SegmentationState(null, null, SegmentationRules.FieldCustomerGroup, [])
            : new SegmentationState(row.Id, row.Version, row.PricingField, Classes(row.ClassesJson));
    }

    public static IReadOnlyList<CustomerClassDefinition> Classes(string json) =>
        JsonSerializer.Deserialize<List<CustomerClassDefinition>>(json, JsonSerializerOptions.Web) ?? [];

    public Task<SegmentationState> ReadAsync(CancellationToken cancellationToken) => ReadAsync(data, cancellationToken);

    /// <summary>Her fiyat alanına bağlı yayımlı segment listesi sayısı.</summary>
    public async Task<IReadOnlyDictionary<string, int>> PublishedListCountsAsync(CancellationToken cancellationToken)
    {
        var lists = await PublishedSegmentListsAsync(cancellationToken);
        return SegmentationRules.PricingFields.ToDictionary(f => f, f => lists.Count(l => l.Field == f));
    }

    /// <summary>Fiyat alanı <paramref name="newField"/> olursa ne değişir: etkisiz kalacak listeler, hazır listeler, değeri boş firmalar.</summary>
    public async Task<SegmentationPreviewDto> PreviewAsync(string newField, CancellationToken cancellationToken)
    {
        var state = await ReadAsync(cancellationToken);
        var lists = await PublishedSegmentListsAsync(cancellationToken);
        var inactive = state.PricingField == newField ? [] : lists.Where(l => l.Field == state.PricingField).ToList();
        var companies = data.Set<Company>().AsNoTracking();
        var empty = newField switch
        {
            SegmentationRules.FieldCustomerClass => companies.Where(c => c.CustomerClass == null),
            SegmentationRules.FieldSalesChannel => companies.Where(c => c.SalesChannel == null),
            _ => companies.Where(c => c.CustomerGroup == null),
        };
        var labels = await LabelsAsync(state, cancellationToken);
        return new SegmentationPreviewDto(
            inactive.Count,
            [.. inactive.Select(l => labels(l.Segment)).Distinct().Order()],
            lists.Count(l => l.Field == newField),
            await empty.CountAsync(cancellationToken));
    }

    private async Task<Func<string, string>> LabelsAsync(SegmentationState state, CancellationToken cancellationToken)
    {
        if (state.PricingField == SegmentationRules.FieldCustomerClass)
        {
            return key => state.FindClass(key)?.Name ?? key;
        }

        var listKey = state.PricingField == SegmentationRules.FieldSalesChannel ? CrmModule.Lists.SalesChannel : CrmModule.Lists.CustomerGroup;
        var list = await choiceLists.GetAsync(listKey, cancellationToken);
        return key => list.Find(key)?.Label ?? key;
    }

    private async Task<List<(string Field, string Segment)>> PublishedSegmentListsAsync(CancellationToken cancellationToken)
    {
        var rows = await data.Set<PriceList>().AsNoTracking()
            .Where(l => l.Status == PricingRules.ListPublished && l.Scope == PricingRules.ScopeSegment && l.Segment != null)
            .Select(l => new { l.SegmentField, l.Segment })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => (r.SegmentField ?? SegmentationRules.FieldCustomerGroup, r.Segment!))];
    }
}

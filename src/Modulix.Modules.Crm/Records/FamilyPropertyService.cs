using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Ürün ailesinin etkin özellikleri (yalnız okur): tenant'ın aile ağacı, özellik, seçenek ve geçersiz kılma satırları yüklenir,
/// kalıtım <see cref="FamilyPropertyResolver.Effective"/> ile çözülür. Sorgu tenant süzgeçli modül verisindendir.
/// </summary>
internal sealed class FamilyPropertyService(IModuleData data)
{
    /// <summary>Ailelerin doğrudan ürün sayıları (alt aileler hariç, bütün durumlar); tek toplu sorgu.</summary>
    public Task<List<ProductCategoryProductCountDto>> ProductCountsAsync(CancellationToken cancellationToken) =>
        data.Set<Product>().AsNoTracking()
            .Where(p => p.CategoryId != null)
            .GroupBy(p => p.CategoryId)
            .Select(g => new ProductCategoryProductCountDto(g.Key!.Value, g.Count()))
            .ToListAsync(cancellationToken);

    /// <summary>Aile yoksa (ya da başka tenant'ınsa) null döner.</summary>
    public async Task<IReadOnlyList<EffectiveFamilyPropertyDto>?> GetEffectiveAsync(Guid familyId, CancellationToken cancellationToken)
    {
        List<FamilyNode> nodes = await FamilyLoader.LoadNodesAsync(data, cancellationToken);
        if (nodes.All(n => n.Id != familyId))
        {
            return null;
        }

        List<FamilyPropertyRow> properties = await FamilyLoader.LoadPropertiesAsync(data, cancellationToken);
        List<FamilyPropertyOverrideRow> overrides = await data.Set<ProductFamilyPropertyOverride>().AsNoTracking()
            .Select(o => new FamilyPropertyOverrideRow(o.Id, o.FamilyId, o.PropertyId, o.DefaultValue, o.IsRequired, o.IsHidden))
            .ToListAsync(cancellationToken);
        List<FamilyPropertyOptionRow> options = await data.Set<ProductFamilyPropertyOption>().AsNoTracking()
            .Select(o => new FamilyPropertyOptionRow(o.Id, o.PropertyId, o.Key, o.Label, o.SortOrder, o.IsActive))
            .ToListAsync(cancellationToken);

        return FamilyPropertyResolver.Effective(familyId, nodes, properties, overrides, options)
            .Select(e => new EffectiveFamilyPropertyDto(
                e.PropertyId, e.Key, e.Name, e.DataType, e.DefaultValue, e.IsRequired, e.IsHidden, e.MinValue, e.MaxValue, e.MaxLength,
                e.SortOrder, e.IsActive, e.SourceFamilyId, e.SourceFamilyName, e.IsInherited, e.IsOverridden, e.OverrideId,
                e.Options.Select(o => new EffectiveFamilyPropertyOptionDto(o.Id, o.Key, o.Label, o.SortOrder, o.IsActive)).ToList()))
            .ToList();
    }
}

/// <summary>Aile ağacı ve özellik satırlarını (izlemesiz) yükleyen ortak yardımcı; depolar ve servis kullanır.</summary>
internal static class FamilyLoader
{
    public static Task<List<FamilyNode>> LoadNodesAsync(IModuleData data, CancellationToken cancellationToken) =>
        data.Set<ProductCategory>().AsNoTracking().Select(c => new FamilyNode(c.Id, c.ParentId, c.Name)).ToListAsync(cancellationToken);

    public static Task<List<FamilyPropertyOverrideRow>> LoadOverridesAsync(IModuleData data, CancellationToken cancellationToken) =>
        data.Set<ProductFamilyPropertyOverride>().AsNoTracking()
            .Select(o => new FamilyPropertyOverrideRow(o.Id, o.FamilyId, o.PropertyId, o.DefaultValue, o.IsRequired, o.IsHidden))
            .ToListAsync(cancellationToken);

    public static Task<List<FamilyPropertyRow>> LoadPropertiesAsync(IModuleData data, CancellationToken cancellationToken) =>
        data.Set<ProductFamilyProperty>().AsNoTracking()
            .Select(p => new FamilyPropertyRow(
                p.Id, p.FamilyId, p.Key, p.Name, p.DataType, p.DefaultValue, p.IsRequired, p.IsHidden, p.MinValue, p.MaxValue, p.MaxLength,
                p.SortOrder, p.IsActive))
            .ToListAsync(cancellationToken);
}

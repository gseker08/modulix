using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Timeline;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Müşteri zaman çizelgesinin depo ve antrepo kaynakları (ADR-0053, dilim 2g). Kayıtlar ortak taraf kaydına (<c>importerPartyId / ownerPartyId</c>) bağlıdır; satırlar kayıt boru
/// hattından okunur, izin, veri kapsamı ve lisans orada uygulanır. Boru hattı oluşturulma anını vermediği için o an modülün kendi tablosundan
/// okunur. Tutar satıra taşınmaz. Açık iş bildirilmez (null). Kişi çizelgesi desteklenmez.
/// </summary>
internal abstract class WarehouseTimelineSource(IRecordPipeline pipeline, IModuleData data) : ICustomerTimelineSource
{
    public bool SupportsPerson => false;

    public abstract string Key { get; }

    protected abstract string EntityKey { get; }

    /// <summary>Kaynağın taraf süzgeci (kayıt boru hattı süzgeç adı).</summary>
    protected abstract string CustomerField { get; }

    /// <summary>Satırın başlığı, durumu ve türü.</summary>
    protected abstract Task<Dictionary<Guid, CustomerTimelineEntry>> MapAsync(IModuleData data, IReadOnlyList<RecordData> items, CancellationToken cancellationToken);

    public async Task<CustomerTimelineSlice?> ReadAsync(CustomerTimelineQuery query, CancellationToken cancellationToken)
    {
        if (query.SharedRecordScope is not { Field: "partyId" } scope)
        {
            // Ortak taraf kaydı olmayan firmanın kaydı olamaz: okunabilir, boş kaynak.
            return new CustomerTimelineSlice([], false);
        }

        Dictionary<string, string> filters = new() { [CustomerField] = scope.Id.ToString(), ["sort"] = "-createdAt" };
        if (query.Before is { } before)
        {
            filters["createdBefore"] = before.ToString("O", CultureInfo.InvariantCulture);
        }

        int take = Math.Clamp(query.Take, 1, RecordQuery.MaxPageSize);
        var page = await pipeline.QueryAsync(new RecordQuery(EntityKey, 1, take, Filters: filters), cancellationToken);
        if (!page.IsSuccess)
        {
            // Çağıran okuyamıyorsa (izin yok, bölüm kapalı ya da lisans) kaynak yoktur; başka hata sessizce boş çizelgeye çevrilmez.
            return page.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed
                ? null
                : throw new InvalidOperationException($"Zaman çizelgesi okunamadı ({Key}): {page.Error.Message}");
        }

        var items = page.Value!.Items;
        Dictionary<Guid, CustomerTimelineEntry> entries = await MapAsync(data, items, cancellationToken);
        // Boru hattı ile oluşturulma anı okuması arasında silinen kayıt atlanır.
        return new CustomerTimelineSlice([.. items.Where(i => entries.ContainsKey(i.Id)).Select(i => entries[i.Id])], page.Value.TotalCount > items.Count);
    }

    // Açık iş kavramı bu kaynakta yok (durum kodları tenant'ın seçim listesindendir): özet şeridinde sayılmaz.
    public Task<int?> CountOpenAsync(CustomerTimelineQuery query, CancellationToken cancellationToken) => Task.FromResult<int?>(null);

    protected static string? Text(JsonObject values, string name) => values[name]?.GetValue<string>();
}

/// <summary>Gümrük beyannameleri (ithalatçı firma). Başlık tescil numarası, durum ve tür seçim listesi kodlarıdır.</summary>
internal sealed class CustomsDeclarationTimelineSource(IRecordPipeline pipeline, IModuleData data) : WarehouseTimelineSource(pipeline, data)
{
    public override string Key => "warehouse.customs-declarations";

    protected override string EntityKey => WarehouseModule.Entities.CustomsDeclaration;

    protected override string CustomerField => "importerPartyId";

    protected override async Task<Dictionary<Guid, CustomerTimelineEntry>> MapAsync(IModuleData data, IReadOnlyList<RecordData> items, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. items.Select(i => i.Id)];
        Dictionary<Guid, DateTimeOffset> created = await data.Set<CustomsDeclaration>().AsNoTracking().Where(d => ids.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.CreatedAt, cancellationToken);
        return items.Where(i => created.ContainsKey(i.Id)).ToDictionary(
            i => i.Id,
            i => new CustomerTimelineEntry(EntityKey, i.Id, created[i.Id], Text(i.Values, "registrationNo") ?? string.Empty, Text(i.Values, "statusKey"), Text(i.Values, "regimeKey")));
    }
}

/// <summary>Partiler (malın sahibi firma). Başlık parti numarasıdır; etkin/pasif durum satıra girer.</summary>
internal sealed class LotTimelineSource(IRecordPipeline pipeline, IModuleData data) : WarehouseTimelineSource(pipeline, data)
{
    public override string Key => "warehouse.lots";

    protected override string EntityKey => WarehouseModule.Entities.Lot;

    protected override string CustomerField => "ownerPartyId";

    protected override async Task<Dictionary<Guid, CustomerTimelineEntry>> MapAsync(IModuleData data, IReadOnlyList<RecordData> items, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. items.Select(i => i.Id)];
        Dictionary<Guid, DateTimeOffset> created = await data.Set<Lot>().AsNoTracking().Where(l => ids.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.CreatedAt, cancellationToken);
        return items.Where(i => created.ContainsKey(i.Id)).ToDictionary(
            i => i.Id,
            i => new CustomerTimelineEntry(EntityKey, i.Id, created[i.Id], Text(i.Values, "lotNo") ?? string.Empty));
    }
}

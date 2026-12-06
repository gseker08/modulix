using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Timeline;
using Modulix.Modules.Fleet.Domain;

namespace Modulix.Modules.Fleet.Records;

/// <summary>
/// Müşteri zaman çizelgesinin filo kaynakları (ADR-0053, dilim 2h). Kayıtlar ortak taraf kaydına (<c>supplierPartyId</c>) bağlıdır; satırlar kayıt boru
/// hattından okunur, izin, veri kapsamı ve lisans orada uygulanır. Boru hattı oluşturulma anını vermediği için o an modülün kendi tablosundan
/// okunur. Tutar satıra taşınmaz. Açık iş bildirilmez (null). Kişi çizelgesi desteklenmez.
/// </summary>
internal abstract class FleetTimelineSource(IRecordPipeline pipeline, IModuleData data) : ICustomerTimelineSource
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

/// <summary>Bakım kayıtları (servis firması). Başlık aracın plakasıdır, tür bakım türü kodudur; maliyet satıra girmez.</summary>
internal sealed class MaintenanceTimelineSource(IRecordPipeline pipeline, IModuleData data) : FleetTimelineSource(pipeline, data)
{
    public override string Key => "fleet.maintenance";

    protected override string EntityKey => FleetModule.Entities.Maintenance;

    protected override string CustomerField => "supplierPartyId";

    protected override async Task<Dictionary<Guid, CustomerTimelineEntry>> MapAsync(IModuleData data, IReadOnlyList<RecordData> items, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. items.Select(i => i.Id)];
        Dictionary<Guid, DateTimeOffset> created = await data.Set<MaintenanceRecord>().AsNoTracking().Where(m => ids.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.CreatedAt, cancellationToken);
        // Plaka araç kaydından boru hattıyla okunur: araç okuma izni ya da araç veri kapsamı yoksa plaka gösterilmez (başlık boş kalır).
        // Plaka satırın süsüdür: araç okunamazsa (izin, kapsam, silinmiş araç ya da başka hata) satır yine gelir, yalnız başlık boş kalır.
        Dictionary<Guid, string> plates = [];
        foreach (Guid vehicle in items.Select(i => Guid.TryParse(Text(i.Values, "vehicleId"), out Guid v) ? v : Guid.Empty).Where(v => v != Guid.Empty).Distinct())
        {
            var record = await pipeline.GetAsync(new RecordRef(FleetModule.Entities.Vehicle, vehicle), cancellationToken);
            if (record.IsSuccess && Text(record.Value!.Values, "plate") is { Length: > 0 } plate)
            {
                plates[vehicle] = plate;
            }
        }
        return items.Where(i => created.ContainsKey(i.Id)).ToDictionary(
            i => i.Id,
            i => new CustomerTimelineEntry(
                EntityKey,
                i.Id,
                created[i.Id],
                Guid.TryParse(Text(i.Values, "vehicleId"), out Guid vehicleId) && plates.TryGetValue(vehicleId, out string? plate) ? plate : string.Empty,
                null,
                Text(i.Values, "kindKey")));
    }
}

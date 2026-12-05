using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Timeline;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Müşteri zaman çizelgesinin lojistik kaynakları (ADR-0053, dilim 2f): müşterinin taşıma talepleri ve sevkiyatları, oluşturulma anıyla. Kayıtlar
/// ortak taraf kaydına (<c>customerPartyId</c>) bağlıdır; satırlar kayıt boru hattından okunur, izin, veri kapsamı ve lisans orada uygulanır.
/// Boru hattı oluşturulma anını vermediği için o an modülün kendi tablosundan okunur. Navlun satıra taşınmaz. Kişi çizelgesi desteklenmez.
/// </summary>
internal abstract class LogisticsTimelineSource(IRecordPipeline pipeline, IModuleData data) : ICustomerTimelineSource
{
    private const string CustomerField = "customerPartyId";

    public bool SupportsPerson => false;

    public abstract string Key { get; }

    protected abstract string EntityKey { get; }

    /// <summary>Açık iş sayılan durumlar (virgülle ayrılmış süzgeç değeri).</summary>
    protected abstract string OpenStatuses { get; }

    /// <summary>Kaynağın kayıtlarının oluşturulma anları (kimliğe göre).</summary>
    protected abstract Task<Dictionary<Guid, DateTimeOffset>> CreatedAsync(IModuleData data, List<Guid> ids, CancellationToken cancellationToken);

    public async Task<CustomerTimelineSlice?> ReadAsync(CustomerTimelineQuery query, CancellationToken cancellationToken)
    {
        if (query.SharedRecordScope is not { Field: "partyId" } scope)
        {
            // Ortak taraf kaydı olmayan firmanın taşıması olamaz: okunabilir, boş kaynak.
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
        Dictionary<Guid, DateTimeOffset> created = await CreatedAsync(data, [.. items.Select(i => i.Id)], cancellationToken);
        return new CustomerTimelineSlice(
            [
                .. items.Select(i => new CustomerTimelineEntry(
                    EntityKey,
                    i.Id,
                    created[i.Id],
                    $"{Text(i.Values, "pickupCity")} → {Text(i.Values, "deliveryCity")}",
                    Text(i.Values, "status"),
                    Text(i.Values, "transportModeKey"))),
            ],
            page.Value.TotalCount > items.Count);
    }

    public async Task<int?> CountOpenAsync(CustomerTimelineQuery query, CancellationToken cancellationToken)
    {
        if (query.SharedRecordScope is not { Field: "partyId" } scope)
        {
            return 0;
        }

        Dictionary<string, string> filters = new() { [CustomerField] = scope.Id.ToString(), ["status"] = OpenStatuses };
        var page = await pipeline.QueryAsync(new RecordQuery(EntityKey, 1, 1, Filters: filters), cancellationToken);
        return page.IsSuccess
            ? page.Value!.TotalCount
            : page.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed
                ? null
                : throw new InvalidOperationException($"Açık iş sayılamadı ({Key}): {page.Error.Message}");
    }

    private static string? Text(JsonObject values, string name) => values[name]?.GetValue<string>();
}

/// <summary>Taşıma talepleri. Açık iş: karar bekleyen (yeni) talepler.</summary>
internal sealed class TransportRequestTimelineSource(IRecordPipeline pipeline, IModuleData data) : LogisticsTimelineSource(pipeline, data)
{
    public override string Key => "logistics.transport-requests";

    protected override string EntityKey => LogisticsModule.Entities.TransportRequest;

    protected override string OpenStatuses => TransportRequest.Statuses.New;

    protected override async Task<Dictionary<Guid, DateTimeOffset>> CreatedAsync(IModuleData data, List<Guid> ids, CancellationToken cancellationToken) =>
        await data.Set<TransportRequest>().AsNoTracking().Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.CreatedAt, cancellationToken);
}

/// <summary>Sevkiyatlar. Açık iş: teslime ulaşmamış, iptal edilmemiş sevkiyatlar.</summary>
internal sealed class ShipmentTimelineSource(IRecordPipeline pipeline, IModuleData data) : LogisticsTimelineSource(pipeline, data)
{
    public override string Key => "logistics.shipments";

    protected override string EntityKey => LogisticsModule.Entities.Shipment;

    protected override string OpenStatuses { get; } = string.Join(',', Shipment.Statuses.Pending, Shipment.Statuses.Planned, Shipment.Statuses.Loading, Shipment.Statuses.InTransit);

    protected override async Task<Dictionary<Guid, DateTimeOffset>> CreatedAsync(IModuleData data, List<Guid> ids, CancellationToken cancellationToken) =>
        await data.Set<Shipment>().AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.CreatedAt, cancellationToken);
}

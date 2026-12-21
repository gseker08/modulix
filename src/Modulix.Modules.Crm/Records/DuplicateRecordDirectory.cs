using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Toplu mükerrer taramasında kayıtların çağıranın kapsamıyla çözümü (istek ömürlü önbellek): kayıt görünür mü ve adı nedir? Her okuma kayıt boru hattından
/// geçer (izin, veri kapsamı, alan yetkisi); kapsam dışı ve silinmiş kayıt aynı sonucu verir (görünmez). Önce türün görünür kayıtları tek geçişte
/// (en çok <see cref="DuplicateScanTypes.MaxRecords"/>) okunur; sınırı aşan türde kayıt kayıt okunur.
/// </summary>
internal sealed class DuplicateRecordDirectory(IRecordPipeline pipeline)
{
    private readonly Dictionary<string, Dictionary<Guid, string>?> bulk = [];
    private readonly Dictionary<Guid, string?> single = [];

    /// <summary>Türün görünür kayıtları (kimlik → ad); tür sınırı aşıyorsa null (tek tek çözülür).</summary>
    public async Task<IReadOnlyDictionary<Guid, string>?> VisibleAsync(string type, CancellationToken cancellationToken)
    {
        if (bulk.TryGetValue(type, out Dictionary<Guid, string>? cached))
        {
            return cached;
        }

        Dictionary<Guid, string> names = [];
        string entity = DuplicateScanTypes.EntityKey(type);
        for (int page = 1; ; page++)
        {
            RecordResult<RecordPage> result = await pipeline.QueryAsync(
                new RecordQuery(entity, page, RecordQuery.MaxBulkPageSize) { Bulk = true }, cancellationToken);
            if (!result.IsSuccess)
            {
                // Okuma izni yok ya da kayıt türü kapalı: hiçbir kayıt görünmez.
                bulk[type] = [];
                return bulk[type];
            }

            foreach (RecordData item in result.Value!.Items)
            {
                names[item.Id] = DuplicateScanTypes.NameOf(type, item);
            }

            if (result.Value.Items.Count == 0 || names.Count >= result.Value.TotalCount)
            {
                bulk[type] = names;
                return names;
            }

            if (names.Count >= DuplicateScanTypes.MaxRecords)
            {
                bulk[type] = null;
                return null;
            }
        }
    }

    /// <summary>Kaydın adı; çağıran göremiyorsa (kapsam dışı, silinmiş, izinsiz) null.</summary>
    public async Task<string?> NameAsync(string type, Guid id, CancellationToken cancellationToken)
    {
        if (await VisibleAsync(type, cancellationToken) is { } names)
        {
            return names.GetValueOrDefault(id);
        }

        if (single.TryGetValue(id, out string? cached))
        {
            return cached;
        }

        RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(DuplicateScanTypes.EntityKey(type), id), cancellationToken);
        string? name = found.IsSuccess ? DuplicateScanTypes.NameOf(type, found.Value!) : null;
        single[id] = name;
        return name;
    }
}

/// <summary>Toplu mükerrer taramasının kayıt türü eşlemeleri.</summary>
internal static class DuplicateScanTypes
{
    /// <summary>Bir taramada okunan en çok kayıt sayısı; aşılırsa sonuç "kısmi" olur.</summary>
    public const int MaxRecords = 20_000;

    public static string EntityKey(string type) => type switch
    {
        DuplicateRuleTypes.Company => CrmModule.Entities.Company,
        DuplicateRuleTypes.Contact => CrmModule.Entities.Contact,
        _ => CrmModule.Entities.Lead,
    };

    /// <summary>Firma ve kişide e-posta/telefon aranan iletişim noktası deposu; müşteri adayında yoktur (değer kayıttadır).</summary>
    public static string? PointEntityKey(string type) => type switch
    {
        DuplicateRuleTypes.Company => CrmModule.Entities.ContactPoint,
        DuplicateRuleTypes.Contact => CrmModule.Entities.PersonContactPoint,
        _ => null,
    };

    /// <summary>İletişim noktasının sahibini gösteren alan.</summary>
    public static string PointOwnerField(string type) => type == DuplicateRuleTypes.Company ? "companyId" : "contactId";

    /// <summary>Kaydın görünen adı: firma unvanı, kişi ya da müşteri adayı için ad soyad (yoksa firma adı, konu); alanlar gizliyse kimlik.</summary>
    public static string NameOf(string type, RecordData record)
    {
        string? Text(string field) => record.Values[field] is JsonValue node && node.TryGetValue(out string? text) ? text : null;

        string name = type == DuplicateRuleTypes.Company
            ? Text("name") ?? string.Empty
            : string.Join(' ', new[] { Text("firstName"), Text("lastName") }.Where(n => !string.IsNullOrWhiteSpace(n)));
        if (name.Trim().Length == 0 && type == DuplicateRuleTypes.Lead)
        {
            name = Text("companyName") ?? Text("subject") ?? string.Empty;
        }

        name = name.Trim();
        return name.Length == 0 ? record.Id.ToString() : name;
    }
}

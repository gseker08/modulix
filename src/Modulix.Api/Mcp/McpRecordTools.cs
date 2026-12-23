using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;

namespace Modulix.Api.Mcp;

/// <summary>
/// MCP kayıt okuma araçları (ADR-0047 Ek A). Yalnızca modüllerin <see cref="IModule.AiReadableRecords"/> ile beyan ettiği türler açılır;
/// okuma kayıt boru hattından (lisans, izin, veri kapsamı, hassas alan) geçer. Durumsuzdur: her şey çağrı başına
/// <c>RequestServices</c>'ten çözülür. Her çağrı (hata dahil) denetim kaydına yazılır; arama metni, süzgeç ve kayıt kimliği yazılmaz.
/// </summary>
[McpServerToolType]
public sealed class McpRecordTools
{
    private const int MaxToolPageSize = 50;

    /// <summary>En büyük sayfa numarası; daha ilerisi geçersiz parametredir.</summary>
    private const int MaxToolPage = 10_000;

    private const string UnknownTypeMessage = "Bilinmeyen kayıt türü.";

    [McpServerTool(Name = "list_record_types", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Okuyabileceğin kayıt türlerini (tür anahtarı ve açıklama) listeler. Kayıt aramadan ya da getirmeden önce önce bunu çağır; "
        + "yalnızca burada görünen türler search_records ve get_record ile kullanılabilir. Kullanıcının yetkisi olmayan tür listede çıkmaz. "
        + "Arayüzdeki ve cevaplardaki terim 'Müşteri adayı'dır.")]
    public static async Task<IReadOnlyList<RecordTypeInfo>> ListRecordTypes(IHttpContextAccessor accessor, CancellationToken cancellationToken)
    {
        HttpContext http = Current(accessor);
        IServiceProvider services = http.RequestServices;
        var tenant = services.GetRequiredService<ITenantContextAccessor>().Current
            ?? throw new InvalidOperationException("Tenant bağlamı yok.");
        var catalog = services.GetRequiredService<ModuleCatalog>();
        var access = services.GetRequiredService<ICurrentAccess>();
        var stores = services.GetRequiredService<IRecordStoreRegistry>();
        var entitlements = services.GetRequiredService<IEntitlementService>();
        var permissions = services.GetRequiredService<IPermissionService>();

        var types = new List<RecordTypeInfo>();
        foreach (IModule module in catalog.Modules)
        {
            if (module.AiReadableRecords.Count == 0 || !await access.IsModuleEnabledAsync(module.Key, cancellationToken))
            {
                continue;
            }

            foreach (AiReadableRecord declared in module.AiReadableRecords)
            {
                // Boru hattının kendi kapısıyla aynı iki kontrol: lisans ve okuma izni. Depo yalnızca lisans anahtarı için bulunur.
                if (stores.Find(declared.EntityKey) is not { } store
                    || !await entitlements.CanUseAsync(tenant.TenantId, store.FeatureKey, cancellationToken)
                    || !await permissions.HasPermissionAsync(tenant, declared.EntityKey, RecordOperation.Read, cancellationToken))
                {
                    continue;
                }

                types.Add(new RecordTypeInfo(declared.EntityKey, declared.Description));
            }
        }

        types = [.. types.OrderBy(t => t.Type, StringComparer.Ordinal)];
        await McpAudit.WriteAsync(http, "list_record_types", null, McpAudit.Ok, types.Count, cancellationToken);
        return types;
    }

    [McpServerTool(Name = "search_records", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Bir türdeki kayıtları sayfalı listeler ve arar. Önce list_record_types ile türü öğren. type: tür anahtarı. "
        + "search: serbest metin (en çok 100 karakter). filters: türe özgü alan adı-değer süzgeçleri (en çok 10; geçerli alanlar türe göre değişir). "
        + "page 1'den başlar; pageSize en çok 50. Yetkin olmayan alanlar ve kayıtlar cevapta yer almaz. 'Müşteri adayı' terimini kullan.")]
    public static async Task<RecordSearchResult> SearchRecords(
        IHttpContextAccessor accessor,
        [Description("Kayıt türü anahtarı (list_record_types çıktısından).")] string type,
        [Description("İsteğe bağlı arama metni.")] string? search = null,
        [Description("Sayfa numarası (1'den başlar).")] int page = 1,
        [Description("Sayfa boyutu (1-50).")] int pageSize = 20,
        [Description("İsteğe bağlı türe özgü süzgeçler (alan adı → değer).")] Dictionary<string, string>? filters = null,
        CancellationToken cancellationToken = default)
    {
        HttpContext http = Current(accessor);
        AiReadableRecord declared = await ResolveAsync(http, "search_records", type, cancellationToken);

        if (page < 1 || page > MaxToolPage
            || (search is not null && search.Length > RecordQuery.MaxSearchLength)
            || (filters is not null && filters.Count > RecordQuery.MaxFilters))
        {
            await FailAsync(http, "search_records", declared.EntityKey, McpAudit.InvalidArgument, "Geçersiz arama parametresi.", cancellationToken);
        }

        int size = Math.Clamp(pageSize, 1, MaxToolPageSize);
        var pipeline = http.RequestServices.GetRequiredService<IRecordPipeline>();
        RecordResult<RecordPage> result = await pipeline.QueryAsync(
            new RecordQuery(declared.EntityKey, page, size, search, filters), cancellationToken);
        if (result.Error is not null || result.Value is null)
        {
            await FailAsync(http, "search_records", declared.EntityKey, McpAudit.ResultOf(result.Error!), result.Error!.Message, cancellationToken);
        }

        RecordPage found = result.Value!;
        await McpAudit.WriteAsync(http, "search_records", declared.EntityKey, McpAudit.Ok, found.Items.Count, cancellationToken);
        return new RecordSearchResult(
            declared.EntityKey,
            found.Page,
            found.PageSize,
            found.TotalCount,
            [.. found.Items.Select(i => new McpRecord(i.Id, i.Version, i.Values))]);
    }

    [McpServerTool(Name = "get_record", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Tek bir kaydı kimliğiyle getirir. Önce list_record_types ile türü öğren; kimliği search_records cevabından al. "
        + "Kayıt yoksa ya da yetkin dışındaysa aynı 'bulunamadı' hatası döner. 'Müşteri adayı' terimini kullan.")]
    public static async Task<McpRecordDetail> GetRecord(
        IHttpContextAccessor accessor,
        [Description("Kayıt türü anahtarı (list_record_types çıktısından).")] string type,
        [Description("Kaydın kimliği (GUID).")] string id,
        CancellationToken cancellationToken = default)
    {
        HttpContext http = Current(accessor);
        AiReadableRecord declared = await ResolveAsync(http, "get_record", type, cancellationToken);

        if (!Guid.TryParse(id, out Guid recordId))
        {
            await FailAsync(http, "get_record", declared.EntityKey, McpAudit.InvalidArgument, "Geçersiz kayıt kimliği.", cancellationToken);
        }

        var pipeline = http.RequestServices.GetRequiredService<IRecordPipeline>();
        RecordResult<RecordData> result = await pipeline.GetAsync(new RecordRef(declared.EntityKey, recordId), cancellationToken);
        if (result.Error is not null || result.Value is null)
        {
            await FailAsync(http, "get_record", declared.EntityKey, McpAudit.ResultOf(result.Error!), result.Error!.Message, cancellationToken);
        }

        RecordData data = result.Value!;
        await McpAudit.WriteAsync(http, "get_record", declared.EntityKey, McpAudit.Ok, 1, cancellationToken);
        await http.RequestServices.GetRequiredService<IRecordViewAudit>()
            .RecordAsync(declared.EntityKey, data.Id, ExecutionSource.AiTool, cancellationToken);
        return new McpRecordDetail(declared.EntityKey, data.Id, data.Version, data.Values);
    }

    private static HttpContext Current(IHttpContextAccessor accessor) =>
        accessor.HttpContext ?? throw new InvalidOperationException("MCP aracı HTTP isteği dışında çağrıldı.");

    // Türü önce beyan edilenler arasında çözer; beyan edilmemiş ve var olmayan tür aynı iletiyi alır.
    private static async Task<AiReadableRecord> ResolveAsync(HttpContext http, string tool, string type, CancellationToken cancellationToken)
    {
        var catalog = http.RequestServices.GetRequiredService<ModuleCatalog>();
        AiReadableRecord? declared = catalog.Modules
            .SelectMany(m => m.AiReadableRecords)
            .FirstOrDefault(r => string.Equals(r.EntityKey, type, StringComparison.Ordinal));
        if (declared is null)
        {
            // Denetime istemcinin gönderdiği tür metni yazılmaz (beyan dışı değer).
            await FailAsync(http, tool, null, McpAudit.UnknownType, UnknownTypeMessage, cancellationToken);
        }

        return declared!;
    }

    // Önce denetim yazılır, sonra araç hatası fırlatılır.
    private static async Task FailAsync(
        HttpContext http, string tool, string? entityKey, string result, string message, CancellationToken cancellationToken)
    {
        await McpAudit.WriteAsync(http, tool, entityKey, result, null, cancellationToken);
        throw new McpException(message);
    }
}

/// <summary><c>list_record_types</c> öğesi.</summary>
public sealed record RecordTypeInfo(string Type, string Description);

/// <summary>Arama sonucundaki kayıt: yalnızca boru hattının döndürdüğü alanlar.</summary>
public sealed record McpRecord(Guid Id, long Version, JsonObject Values);

/// <summary><c>search_records</c> yanıtı.</summary>
public sealed record RecordSearchResult(string Type, int Page, int PageSize, int Total, IReadOnlyList<McpRecord> Records);

/// <summary><c>get_record</c> yanıtı.</summary>
public sealed record McpRecordDetail(string Type, Guid Id, long Version, JsonObject Values);

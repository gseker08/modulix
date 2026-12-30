using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Records;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Campaigns;

/// <summary>
/// Kampanyayı (ya da şablonu) yeni bir normal kampanyaya kopyalar. Okuma ve yazma kayıt boru hattından, çağıranın izni ve veri kapsamıyla yapılır.
/// Aktarılamayacak kayıtlar yazmadan önce ayıklanıp sonuçta bildirilir; yazmalar tek işlemdedir, herhangi biri reddedilirse hiçbir şey kalmaz.
/// </summary>
internal interface ICampaignCopy
{
    Task<RecordResult<CampaignCopyResult>> CopyAsync(Guid sourceId, CopyCampaignRequest request, CancellationToken cancellationToken);
}

internal sealed class CampaignCopyService(IRecordPipeline pipeline, ICampaignReferences references, MarketingStoreContext context) : ICampaignCopy
{
    /// <summary>Görev, etkinlik ve hedef kitle girdisinin her biri için kopyalanabilecek en çok kayıt.</summary>
    public const int MaxChildren = 200;

    // Kopyaya geçen kart alanları. Tarihler, gerçekleşenler, çeşitli maliyet, promosyon kodu ve UTM kampanya bilerek yoktur.
    private static readonly string[] CampaignFields =
    [
        "description", "type", "offer", "message", "target", "channel", "recipientRule", "recipientRole", "maxPerTarget", "expectedResponsePercent",
        "budget", "expectedRevenue", "costCurrency", "utmSource", "utmMedium",
    ];

    private static readonly string[] TaskFields = ["subject", "description"];

    private static readonly string[] ActivityFields =
        ["subject", "type", "channel", "activityType", "priority", "excludeContactedWithinDays", "budget", "notes"];

    public async Task<RecordResult<CampaignCopyResult>> CopyAsync(Guid sourceId, CopyCampaignRequest request, CancellationToken cancellationToken)
    {
        // Kapsam dışı ve var olmayan kaynak aynı "bulunamadı" yanıtını alır.
        var loaded = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.Campaign, sourceId), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return RecordResult<CampaignCopyResult>.Fail(loaded.Error!);
        }

        var source = loaded.Value!.Values;
        var skips = new Skips();

        var campaign = Copy(source, CampaignFields);
        campaign["name"] = request.Name;
        campaign["code"] = request.Code;
        campaign["sourceCampaignId"] = sourceId.ToString();

        if (Text(source, "topic") is { } topic)
        {
            if (await context.Topics.IsActiveAsync(topic, cancellationToken))
            {
                campaign["topic"] = topic;
            }
            else
            {
                skips.Add("topic", "inactive");
            }
        }

        if (Id(source, "priceListId") is { } priceListId)
        {
            var state = (await references.ResolveAsync(CampaignReferenceKind.PriceList, [priceListId], cancellationToken)).Single().State;
            if (state == CampaignReferenceState.Selectable)
            {
                campaign["priceListId"] = priceListId.ToString();
            }
            else
            {
                skips.Add("price-list", Reason(state));
            }
        }

        // Alt kayıtlar yazmadan önce okunur ve ayıklanır: (kayıt türü, kampanya kimliği olmadan değerler).
        var children = new List<(string Entity, JsonObject Values)>();

        var error = await CollectPlanningAsync(sourceId, MarketingModule.Entities.CampaignTask, "tasks", "assigneeId", "task-assignee", TaskFields,
                MarketingModule.Permissions.CampaignTasksRead, MarketingModule.Permissions.CampaignTasksWrite, children, skips, cancellationToken)
            ?? await CollectPlanningAsync(sourceId, MarketingModule.Entities.CampaignActivity, "activities", "ownerId", "activity-owner", ActivityFields,
                MarketingModule.Permissions.CampaignActivitiesRead, MarketingModule.Permissions.CampaignActivitiesWrite, children, skips, cancellationToken)
            ?? await CollectAudienceAsync(sourceId, Text(source, "target"), children, skips, cancellationToken)
            ?? await CollectLinksAsync(sourceId, MarketingModule.Entities.CampaignProduct, "productId", "products", CampaignReferenceKind.Product,
                CampaignProduct.MaxPerCampaign, children, skips, cancellationToken)
            ?? await CollectLinksAsync(sourceId, MarketingModule.Entities.CampaignDocument, "salesDocumentId", "documents", CampaignReferenceKind.SalesDocument,
                CampaignDocument.MaxPerCampaign, children, skips, cancellationToken)
            ?? await CollectContentAsync(sourceId, children, cancellationToken);
        if (error is not null)
        {
            return RecordResult<CampaignCopyResult>.Fail(error);
        }

        // Bütçe ve gelir alanları yetkisiz okuyucuya hiç gelmez; kopyada boş kaldığı bildirilir.
        if (!await context.Permissions.HasPermissionAsync(MarketingModule.Permissions.FinancialsRead, cancellationToken))
        {
            skips.Add("financials", "no-permission", 1 + children.Count(c => c.Entity == MarketingModule.Entities.CampaignActivity));
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            RecordResult<RecordData> created;

            // Kaynak kampanya alanı sistem alanıdır; kapı yalnız kampanya oluşturulurken açıktır (alt kayıtlar kendi izinlerini ister).
            using (context.Gate.Open([MarketingModule.Permissions.CampaignsWrite]))
            {
                created = await pipeline.CreateAsync(new RecordCommand(MarketingModule.Entities.Campaign, null, campaign), ct);
            }

            if (!created.IsSuccess)
            {
                return RecordResult<CampaignCopyResult>.Fail(created.Error!);
            }

            var id = created.Value!.Id;
            foreach (var (entity, values) in children)
            {
                values["campaignId"] = id.ToString();
                var child = await pipeline.CreateAsync(new RecordCommand(entity, null, values), ct);
                if (!child.IsSuccess)
                {
                    return RecordResult<CampaignCopyResult>.Fail(child.Error!);
                }
            }

            return RecordResult<CampaignCopyResult>.Ok(new CampaignCopyResult(id, skips.ToList()));
        }, cancellationToken);
    }

    /// <summary>Görev ve etkinlikler: yazma (ve okuma) izni yoksa tür atlanır; etkin olmayan sorumlu boş bırakılır.</summary>
    private async Task<RecordError?> CollectPlanningAsync(
        Guid sourceId, string entity, string kind, string ownerField, string ownerKind, string[] fields, string readPermission, string writePermission,
        List<(string Entity, JsonObject Values)> children, Skips skips, CancellationToken cancellationToken)
    {
        bool canRead = await context.Permissions.HasPermissionAsync(readPermission, cancellationToken);
        bool canWrite = await context.Permissions.HasPermissionAsync(writePermission, cancellationToken);
        if (!canRead)
        {
            // Okunamayan kayıtların sayısı da bildirilmez.
            skips.Add(kind, "no-permission", 0);
            return null;
        }

        var page = await ChildrenAsync(entity, sourceId, canWrite ? MaxChildren : 1, cancellationToken);
        if (!page.IsSuccess)
        {
            return page.Error;
        }

        if (!canWrite)
        {
            if (page.Value!.TotalCount > 0)
            {
                skips.Add(kind, "no-permission", page.Value.TotalCount);
            }

            return null;
        }

        if (page.Value!.TotalCount > MaxChildren)
        {
            return TooMany();
        }

        foreach (var item in page.Value.Items)
        {
            var values = Copy(item.Values, fields);
            if (Id(item.Values, ownerField) is { } owner)
            {
                if (await context.Members.IsActiveMemberAsync(owner, cancellationToken))
                {
                    values[ownerField] = owner.ToString();
                }
                else
                {
                    skips.Add(ownerKind, "inactive-member");
                }
            }

            children.Add((entity, values));
        }

        return null;
    }

    /// <summary>Hedef kitle girdileri: arşivli ya da okunamayan segment ve okunamayan hedef aktarılmaz (dahil/hariç ayrı bildirilir).</summary>
    private async Task<RecordError?> CollectAudienceAsync(
        Guid sourceId, string? target, List<(string Entity, JsonObject Values)> children, Skips skips, CancellationToken cancellationToken)
    {
        var page = await ChildrenAsync(MarketingModule.Entities.CampaignAudience, sourceId, MaxChildren, cancellationToken);
        if (!page.IsSuccess)
        {
            return page.Error;
        }

        if (page.Value!.TotalCount > MaxChildren)
        {
            return TooMany();
        }

        string targetEntity = target switch
        {
            SegmentTargets.Person => Modulix.Core.Contracts.SharedRecords.SharedEntities.Person,
            SegmentTargets.Lead => MarketingModule.ExternalEntities.Lead,
            _ => Modulix.Core.Contracts.SharedRecords.SharedEntities.Party,
        };
        foreach (var item in page.Value.Items)
        {
            var segmentId = Id(item.Values, "segmentId");
            var targetId = Id(item.Values, "targetId");
            var record = segmentId is { } segment
                ? await context.ReadRecordAsync(MarketingModule.Entities.Segment, segment, cancellationToken)
                : await context.ReadRecordAsync(targetEntity, targetId!.Value, cancellationToken);
            bool archived = segmentId is not null && record is not null && Text(record.Values, "status") == SegmentStatuses.Archived;
            if (record is null || archived)
            {
                var kind = Text(item.Values, "mode") == "Exclude" ? "audience-exclude" : "audience-include";
                skips.Add(kind, archived ? "inactive" : "unavailable");
                continue;
            }

            var values = Copy(item.Values, ["mode", "reason"]);
            values[segmentId is null ? "targetId" : "segmentId"] = (segmentId ?? targetId!.Value).ToString();
            children.Add((MarketingModule.Entities.CampaignAudience, values));
        }

        return null;
    }

    /// <summary>Ürün ve belge bağları: yalnız seçilebilir kayıtlar; durumlar CRM'den toplu çözülür.</summary>
    private async Task<RecordError?> CollectLinksAsync(
        Guid sourceId, string entity, string field, string kind, CampaignReferenceKind referenceKind, int limit,
        List<(string Entity, JsonObject Values)> children, Skips skips, CancellationToken cancellationToken)
    {
        var page = await ChildrenAsync(entity, sourceId, limit, cancellationToken);
        if (!page.IsSuccess)
        {
            return page.Error;
        }

        var ids = page.Value!.Items.Select(i => Id(i.Values, field)!.Value).ToList();
        if (ids.Count == 0)
        {
            return null;
        }

        var states = (await references.ResolveAsync(referenceKind, ids, cancellationToken)).ToDictionary(r => r.Id, r => r.State);
        foreach (var item in page.Value.Items)
        {
            var targetId = Id(item.Values, field)!.Value;
            if (states[targetId] != CampaignReferenceState.Selectable)
            {
                skips.Add(kind, Reason(states[targetId]));
                continue;
            }

            var values = Copy(item.Values, []);
            values[field] = targetId.ToString();
            children.Add((entity, values));
        }

        return null;
    }

    /// <summary>Son içerik sürümü yeni kampanyanın ilk sürümü olur.</summary>
    private async Task<RecordError?> CollectContentAsync(Guid sourceId, List<(string Entity, JsonObject Values)> children, CancellationToken cancellationToken)
    {
        var page = await ChildrenAsync(MarketingModule.Entities.CampaignContent, sourceId, 1, cancellationToken);
        if (!page.IsSuccess)
        {
            return page.Error;
        }

        if (page.Value!.Items.Count > 0)
        {
            children.Add((MarketingModule.Entities.CampaignContent, Copy(page.Value.Items[0].Values, ["subject", "body"])));
        }

        return null;
    }

    private Task<RecordResult<RecordPage>> ChildrenAsync(string entity, Guid campaignId, int pageSize, CancellationToken cancellationToken) =>
        pipeline.QueryAsync(new RecordQuery(entity, 1, pageSize, null, new Dictionary<string, string> { ["campaignId"] = campaignId.ToString() }), cancellationToken);

    private static RecordError TooMany() => new(RecordErrorCode.Conflict, MarketingMessages.Campaign.CopyTooMany(MaxChildren.ToString()));

    /// <summary>Verilen alanların dolu değerlerini ve özel alanları kopyalar.</summary>
    private static JsonObject Copy(JsonObject source, IReadOnlyList<string> fields)
    {
        var values = new JsonObject();
        foreach (var field in fields)
        {
            if (source[field] is { } node)
            {
                values[field] = node.DeepClone();
            }
        }

        if (source[RecordFields.Custom] is JsonObject { Count: > 0 } custom)
        {
            values[RecordFields.Custom] = custom.DeepClone();
        }

        return values;
    }

    private static string? Text(JsonObject values, string field) => values[field]?.GetValue<string>();

    private static Guid? Id(JsonObject values, string field) => Guid.TryParse(Text(values, field), out var id) ? id : null;

    private static string Reason(CampaignReferenceState state) => state == CampaignReferenceState.Inactive ? "inactive" : "unavailable";

    private sealed class Skips
    {
        private readonly Dictionary<(string Kind, string Reason), int> counts = [];

        public void Add(string kind, string reason, int count = 1) => counts[(kind, reason)] = counts.GetValueOrDefault((kind, reason)) + count;

        public IReadOnlyList<CampaignCopySkip> ToList() => [.. counts.Select(c => new CampaignCopySkip(c.Key.Kind, c.Value, c.Key.Reason))];
    }
}

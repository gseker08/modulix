using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Localization;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Marketing.Contracts;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Marketing.Audiences;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Responses;

namespace Modulix.Modules.Marketing.Records;

/// <summary>
/// Kampanya kayıt deposu (ADR-0025, dilim 4). Kod, hedef türü ve kanal oluşturulduktan sonra değişmez; durum yalnızca eylemle değişir. Kişi seçme
/// kuralı firma hedefine özgüdür; "rol" kuralı rol ister. Arşivlenen kampanya düzenlenemez; hedef kitlesi ya da dondurulmuş kitlesi olan kampanya silinmez.
/// </summary>
internal sealed partial class CampaignRecordStore(MarketingStoreContext context, IServiceProvider services) : MarketingRecordStore<Campaign>(context)
{
    private static readonly string[] Channels = [nameof(CommunicationChannel.Email), nameof(CommunicationChannel.Phone), nameof(CommunicationChannel.Sms), nameof(CommunicationChannel.WhatsApp)];

    private static readonly string[] Rules = [.. Enum.GetNames<RecipientRule>()];

    private readonly Dictionary<Guid, (string Code, string Target, string Channel, string? Topic, Guid? PriceList, bool IsTemplate)> before = [];

    public override string EntityKey => MarketingModule.Entities.Campaign;

    protected override string ReadPermission => MarketingModule.Permissions.CampaignsRead;

    protected override string WritePermission => MarketingModule.Permissions.CampaignsWrite;

    protected override IReadOnlyList<RecordField<Campaign>> Fields { get; } =
    [
        Field.Text<Campaign>("code", Campaign.CodeMaxLength, c => c.Code, (c, v) => c.Code = v!.ToLowerInvariant(), required: true),
        Field.Text<Campaign>("name", Campaign.NameMaxLength, c => c.Name, (c, v) => c.Name = v!, required: true),
        Field.Text<Campaign>("description", Campaign.DescriptionMaxLength, c => c.Description, (c, v) => c.Description = v),
        Field.Choice<Campaign>("type", CampaignTypes.All, c => c.Type, (c, v) => c.Type = v),
        Field.Text<Campaign>("offer", Campaign.OfferMaxLength, c => c.Offer, (c, v) => c.Offer = v),
        Field.Text<Campaign>("message", Campaign.MessageMaxLength, c => c.Message, (c, v) => c.Message = v),
        Field.Text<Campaign>("promotionCode", Campaign.PromotionCodeMaxLength, c => c.PromotionCode, (c, v) => c.PromotionCode = v),
        Field.Choice<Campaign>("target", SegmentTargets.All, c => c.Target, (c, v) => c.Target = v),
        Field.Choice<Campaign>("channel", Channels, c => c.Channel, (c, v) => c.Channel = v),
        Field.Choice<Campaign>("recipientRule", Rules, c => c.RecipientRule, (c, v) => c.RecipientRule = v),
        Field.Text<Campaign>("recipientRole", Campaign.RoleMaxLength, c => c.RecipientRole, (c, v) => c.RecipientRole = v),
        Field.Integer<Campaign>("maxPerTarget", c => c.MaxPerTarget, (c, v) => c.MaxPerTarget = v, max: 1000),
        Field.Date<Campaign>("startsOn", c => c.StartsOn, (c, v) => c.StartsOn = v),
        Field.Date<Campaign>("endsOn", c => c.EndsOn, (c, v) => c.EndsOn = v),
        Field.Date<Campaign>("actualStartsOn", c => c.ActualStartsOn, (c, v) => c.ActualStartsOn = v),
        Field.Date<Campaign>("actualEndsOn", c => c.ActualEndsOn, (c, v) => c.ActualEndsOn = v),
        Field.Integer<Campaign>("expectedResponsePercent", c => c.ExpectedResponsePercent, (c, v) => c.ExpectedResponsePercent = v, max: 100),
        Field.Text<Campaign>("utmSource", Campaign.UtmMaxLength, c => c.UtmSource, (c, v) => c.UtmSource = v),
        Field.Text<Campaign>("utmMedium", Campaign.UtmMaxLength, c => c.UtmMedium, (c, v) => c.UtmMedium = v),
        Field.Text<Campaign>("utmCampaign", Campaign.UtmMaxLength, c => c.UtmCampaign, (c, v) => c.UtmCampaign = v),
        Field.Text<Campaign>("topic", Campaign.TopicMaxLength, c => c.Topic, (c, v) => c.Topic = v),
        Field.Money<Campaign>("budget", c => c.Budget, (c, v) => c.Budget = v),
        Field.Money<Campaign>("miscCost", c => c.MiscCost, (c, v) => c.MiscCost = v),
        Field.Money<Campaign>("expectedRevenue", c => c.ExpectedRevenue, (c, v) => c.ExpectedRevenue = v),
        Field.Text<Campaign>("costCurrency", 3, c => c.CostCurrency, (c, v) => c.CostCurrency = (v ?? "TRY").ToUpperInvariant()),
        Field.Owner<Campaign>("ownerId", c => c.OwnerId, (c, v) => c.OwnerId = v),
        Field.Id<Campaign>("priceListId", c => c.PriceListId, (c, v) => c.PriceListId = v),
        Field.Flag<Campaign>("isTemplate", c => c.IsTemplate, (c, v) => c.IsTemplate = v).AsSystem(),
        Field.Id<Campaign>("sourceCampaignId", c => c.SourceCampaignId, (c, v) => c.SourceCampaignId = v).AsSystem(),
        Field.Choice<Campaign>("status", CampaignStatuses.All, c => CampaignStatusRules.Normalize(c.Status), (c, v) => c.Status = v).AsSystem(),
        Field.Id<Campaign>("createdBy", c => c.CreatedBy, (c, v) => c.CreatedBy = v).AsSystem(),
        Field.Id<Campaign>("updatedBy", c => c.UpdatedBy, (c, v) => c.UpdatedBy = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Campaign>> Filters { get; } = new Dictionary<string, RecordFilter<Campaign>>
    {
        ["status"] = (q, v, _) => FilterStatus(q, CampaignStatusRules.Normalize(v)),
        ["type"] = (q, v, _) => CampaignTypes.All.Contains(v) ? q.Where(x => x.Type == v) : null,
        ["target"] = (q, v, _) => SegmentTargets.All.Contains(v) ? q.Where(x => x.Target == v) : null,
        ["channel"] = (q, v, _) => Channels.Contains(v) ? q.Where(x => x.Channel == v) : null,
        ["ownerId"] = (q, v, c) => FilterValue.User(v, c) is { } id ? q.Where(x => x.OwnerId == id) : null,
        ["template"] = (q, v, _) => bool.TryParse(v, out var template) ? q.Where(x => x.IsTemplate == template) : null,
    };

    protected override IQueryable<Campaign> DefaultList(IQueryable<Campaign> source, IReadOnlyDictionary<string, string>? filters) =>
        filters?.ContainsKey("template") == true ? source : source.Where(c => !c.IsTemplate);

    protected override IOrderedQueryable<Campaign> Order(IQueryable<Campaign> source) => source.OrderByDescending(c => c.CreatedAt);

    private static IQueryable<Campaign>? FilterStatus(IQueryable<Campaign> source, string status) =>
        !CampaignStatuses.All.Contains(status) ? null
        : status == CampaignStatuses.Proposed ? source.Where(c => c.Status == CampaignStatuses.Proposed || c.Status == CampaignStatuses.LegacyDraft)
        : source.Where(c => c.Status == status);

    // Liste başlıklarına göre sıralama (sort=name, sort=-startsOn ...); boş değerler her iki yönde de sonda.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
    [
        "name", "-name", "target", "-target", "channel", "-channel", "status", "-status",
        "startsOn", "-startsOn", "budget", "-budget", "createdAt", "-createdAt", "type", "-type",
    ];

    protected override IOrderedQueryable<Campaign> Order(IQueryable<Campaign> source, string? sort) => sort switch
    {
        "name" => source.OrderBy(c => c.Name),
        "-name" => source.OrderByDescending(c => c.Name),
        "target" => source.OrderBy(c => c.Target).ThenBy(c => c.Name),
        "-target" => source.OrderByDescending(c => c.Target).ThenBy(c => c.Name),
        "channel" => source.OrderBy(c => c.Channel).ThenBy(c => c.Name),
        "-channel" => source.OrderByDescending(c => c.Channel).ThenBy(c => c.Name),
        "type" => source.OrderBy(c => c.Type).ThenBy(c => c.Name),
        "-type" => source.OrderByDescending(c => c.Type).ThenBy(c => c.Name),
        "status" => source.OrderBy(c => c.Status == CampaignStatuses.LegacyDraft ? CampaignStatuses.Proposed : c.Status).ThenBy(c => c.Name),
        "-status" => source.OrderByDescending(c => c.Status == CampaignStatuses.LegacyDraft ? CampaignStatuses.Proposed : c.Status).ThenBy(c => c.Name),
        "startsOn" => source.OrderBy(c => c.StartsOn == null).ThenBy(c => c.StartsOn).ThenBy(c => c.Name),
        "-startsOn" => source.OrderBy(c => c.StartsOn == null).ThenByDescending(c => c.StartsOn).ThenBy(c => c.Name),
        "budget" => source.OrderBy(c => c.Budget == null).ThenBy(c => c.Budget).ThenBy(c => c.Name),
        "-budget" => source.OrderBy(c => c.Budget == null).ThenByDescending(c => c.Budget).ThenBy(c => c.Name),
        "createdAt" => source.OrderBy(c => c.CreatedAt),
        _ => Order(source),
    };

    protected override IQueryable<Campaign> Search(IQueryable<Campaign> source, string term) =>
        source.Where(c => c.Name.Contains(term) || c.Code.Contains(term));

    protected override void OnUpdating(Campaign entity) => before[entity.Id] = (entity.Code, entity.Target, entity.Channel, entity.Topic, entity.PriceListId, entity.IsTemplate);

    protected override async Task AppliedAsync(Campaign entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        if (!CodePattern().IsMatch(entity.Code))
        {
            errors.Add(new RecordFieldError("code", MarketingMessages.Campaign.CodeFormat));
        }

        if (!isNew && before.TryGetValue(entity.Id, out var old))
        {
            if (old.Code != entity.Code) { errors.Add(new RecordFieldError("code", MarketingMessages.Campaign.CodeLocked)); }
            if (old.Target != entity.Target) { errors.Add(new RecordFieldError("target", MarketingMessages.Campaign.TargetLocked)); }
            if (old.Channel != entity.Channel) { errors.Add(new RecordFieldError("channel", MarketingMessages.Campaign.ChannelLocked)); }
        }

        if (entity.RecipientRule == nameof(RecipientRule.Role))
        {
            if (string.IsNullOrWhiteSpace(entity.RecipientRole))
            {
                errors.Add(new RecordFieldError("recipientRole", MarketingMessages.Campaign.RoleRequired));
            }
        }
        else
        {
            entity.RecipientRole = null;
        }

        if (!CurrencyPattern().IsMatch(entity.CostCurrency))
        {
            errors.Add(new RecordFieldError("costCurrency", MarketingMessages.Campaign.CostCurrency));
        }

        if (entity.MaxPerTarget is < 1)
        {
            errors.Add(new RecordFieldError("maxPerTarget", MarketingMessages.Campaign.MaxPerTarget));
        }

        if (entity.StartsOn is { } start && entity.EndsOn is { } end && end < start)
        {
            errors.Add(new RecordFieldError("endsOn", MarketingMessages.Campaign.EndBeforeStart));
        }

        if (entity.ActualStartsOn is { } actualStart && entity.ActualEndsOn is { } actualEnd && actualEnd < actualStart)
        {
            errors.Add(new RecordFieldError("actualEndsOn", MarketingMessages.Campaign.EndBeforeStart));
        }

        // Kaynak/UTM değerleri küçük harfe çevrilir ve lead'e olduğu gibi geçtiği için güvenli karakterlerle sınırlıdır (bağlantı parametresi gibi kullanılabilir).
        entity.UtmSource = NormalizeUtm("utmSource", entity.UtmSource, errors);
        entity.UtmMedium = NormalizeUtm("utmMedium", entity.UtmMedium, errors);
        entity.UtmCampaign = NormalizeUtm("utmCampaign", entity.UtmCampaign, errors);

        // Konu (dilim 14): çekirdekte tanımlı ve açık olmalıdır. Konusu sonradan kapanan kampanya, konuyu değiştirmediği sürece düzenlenebilir.
        entity.Topic = string.IsNullOrWhiteSpace(entity.Topic) ? null : entity.Topic.Trim();
        var previousTopic = !isNew && before.TryGetValue(entity.Id, out var prior) ? prior.Topic : null;
        if (entity.Topic is not null && entity.Topic != previousTopic && !await Context.Topics.IsActiveAsync(entity.Topic, cancellationToken))
        {
            errors.Add(new RecordFieldError("topic", MarketingMessages.Campaign.TopicInvalid));
        }

        // Hedef türünün bölümü firmada kapalıysa (ör. Müşteri adayları) kampanya bu türe oluşturulamaz ya da bu türe çevrilemez (ADR-0062).
        var targetChanged = isNew || !before.TryGetValue(entity.Id, out var previous) || previous.Target != entity.Target;
        if (targetChanged && !await Context.IsTargetOpenAsync(entity.Target, cancellationToken))
        {
            errors.Add(new RecordFieldError("target", MarketingMessages.Audience.TargetSectionClosed));
        }

        // Fiyat listesi yalnızca değiştiğinde denetlenir: sonradan arşivlenen ya da süresi geçen liste, değiştirilmedikçe kaydı kilitlemez.
        var previousPriceList = !isNew && before.TryGetValue(entity.Id, out var last) ? last.PriceList : null;
        if (entity.PriceListId is { } priceListId && priceListId != previousPriceList)
        {
            var references = (ICampaignReferences)services.GetService(typeof(ICampaignReferences))!;
            var state = (await references.ResolveAsync(CampaignReferenceKind.PriceList, [priceListId], cancellationToken)).Single().State;
            if (state != CampaignReferenceState.Selectable)
            {
                errors.Add(new RecordFieldError("priceListId", state == CampaignReferenceState.Inactive ? MarketingMessages.Link.PriceListInactive : MarketingMessages.Link.Inaccessible));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // Şablon işareti yalnız geçmişi olmayan kampanyaya konur; kapsam denetimi boru hattında bu noktadan önce yapılmıştır.
        if (!isNew && entity.IsTemplate && before.TryGetValue(entity.Id, out var unmarked) && !unmarked.IsTemplate
            && await HasHistoryAsync(entity.Id, cancellationToken))
        {
            throw new RecordConflictException(MarketingMessages.Campaign.TemplateHasHistory);
        }

        if (!isNew && entity.Status == CampaignStatuses.Archived && !Context.Gate.IsOpen)
        {
            throw new RecordConflictException(MarketingMessages.Campaign.ArchivedLocked);
        }

        if (await Context.Data.Set<Campaign>().AsNoTracking().AnyAsync(c => c.Code == entity.Code && c.Id != entity.Id, cancellationToken))
        {
            throw new RecordConflictException(MarketingMessages.Campaign.CodeExists);
        }

        entity.UpdatedBy = Context.CurrentUserId;
        if (isNew)
        {
            entity.CreatedBy = Context.CurrentUserId;
        }
    }

    private async Task<bool> HasHistoryAsync(Guid campaignId, CancellationToken cancellationToken) =>
        await Context.Data.Set<AudienceSnapshot>().AnyAsync(s => s.CampaignId == campaignId, cancellationToken)
        || await Context.Data.Set<CampaignRun>().AnyAsync(r => r.CampaignId == campaignId, cancellationToken)
        || await Context.Data.Set<CampaignResponse>().AnyAsync(r => r.CampaignId == campaignId, cancellationToken)
        || await Context.Data.Set<CampaignActivity>().AnyAsync(a => a.CampaignId == campaignId && a.DistributedAt != null, cancellationToken)
        || await ((ICampaignReferences)services.GetService(typeof(ICampaignReferences))!).HasCampaignLinksAsync(campaignId, cancellationToken);

    /// <summary>
    /// Toplam maliyet (<c>actualCost</c>): etkinlik maliyetleri (iptal edilenler dahil) + diğer maliyet; hiçbiri yoksa boş. Saklanmaz. Hassas alandır;
    /// izinsiz okuyandan kayıt boru hattı çıkarır.
    /// </summary>
    protected override async Task ExtendAsync(IReadOnlyList<RecordData> records, CancellationToken cancellationToken)
    {
        var ids = records.Select(r => r.Id).ToList();
        var activities = await Context.Data.Set<CampaignActivity>().AsNoTracking()
            .Where(a => ids.Contains(a.CampaignId) && a.ActualCost != null)
            .GroupBy(a => a.CampaignId)
            .Select(g => new { CampaignId = g.Key, Total = g.Sum(a => a.ActualCost) })
            .ToDictionaryAsync(x => x.CampaignId, x => x.Total, cancellationToken);
        foreach (var record in records)
        {
            var misc = record.Values["miscCost"]?.GetValue<decimal>();
            var spent = activities.GetValueOrDefault(record.Id);
            record.Values["actualCost"] = misc is null && spent is null ? null : JsonValue.Create((misc ?? 0m) + (spent ?? 0m));
        }
    }

    protected override async Task BeforeDeleteAsync(Campaign entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<CampaignAudienceEntry>().AnyAsync(e => e.CampaignId == entity.Id, cancellationToken)
            || await Context.Data.Set<AudienceSnapshot>().AnyAsync(s => s.CampaignId == entity.Id, cancellationToken)
            || await Context.Data.Set<CampaignResponse>().AnyAsync(r => r.CampaignId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(MarketingMessages.Campaign.NoDelete);
        }

        if (await Context.Data.Set<CampaignTask>().AnyAsync(t => t.CampaignId == entity.Id, cancellationToken)
            || await Context.Data.Set<CampaignActivity>().AnyAsync(a => a.CampaignId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(MarketingMessages.Planning.NoDelete);
        }

        // Ürün ve belge bağları kampanyayla aynı işlemde silinir.
        Context.Data.Set<CampaignProduct>().RemoveRange(await Context.Data.Set<CampaignProduct>().Where(p => p.CampaignId == entity.Id).ToListAsync(cancellationToken));
        Context.Data.Set<CampaignDocument>().RemoveRange(await Context.Data.Set<CampaignDocument>().Where(d => d.CampaignId == entity.Id).ToListAsync(cancellationToken));
    }

    private static string? NormalizeUtm(string field, string? value, List<RecordFieldError> errors)
    {
        var text = UtmRules.Normalize(value, out var valid);
        if (!valid)
        {
            errors.Add(new RecordFieldError(field, MarketingMessages.Campaign.UtmFormat));
        }

        return text;
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,39}$")]
    private static partial Regex CodePattern();
}

/// <summary>
/// Hedef kitle girdisi (segment ya da elle seçilen hedef; dahil/hariç). Görünürlük kampanyanın sorumlusuna bağlıdır. Segment aynı hedef türünde ve
/// çağıranın görebildiği bir segment olmalı; elle hedef çağıranın boru hattı yetkisiyle okunabilmelidir (başka tenant'ın ya da erişemediği kayıt "bulunamadı").
/// </summary>
internal sealed class CampaignAudienceRecordStore(MarketingStoreContext context) : MarketingRecordStore<CampaignAudienceEntry>(context)
{
    private readonly Dictionary<Guid, (Guid? Segment, Guid? Target)> before = [];

    public override string EntityKey => MarketingModule.Entities.CampaignAudience;

    protected override string ReadPermission => MarketingModule.Permissions.CampaignsRead;

    protected override string WritePermission => MarketingModule.Permissions.CampaignsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override bool UsesScope => true;

    protected override string ScopeEntityKey => MarketingModule.Entities.Campaign;

    protected override IReadOnlyList<RecordField<CampaignAudienceEntry>> Fields { get; } =
    [
        Field.Reference<CampaignAudienceEntry, Campaign>("campaignId", MarketingMessages.NotFound.Campaign, e => e.CampaignId, (e, v) => e.CampaignId = v ?? Guid.Empty, required: true, createOnly: true),
        Field.Choice<CampaignAudienceEntry>("mode", AudienceModes.All, e => e.Mode, (e, v) => e.Mode = v),
        Field.Id<CampaignAudienceEntry>("segmentId", e => e.SegmentId, (e, v) => e.SegmentId = v),
        Field.Id<CampaignAudienceEntry>("targetId", e => e.TargetId, (e, v) => e.TargetId = v),
        Field.Text<CampaignAudienceEntry>("reason", CampaignAudienceEntry.ReasonMaxLength, e => e.Reason, (e, v) => e.Reason = v),
        Field.Id<CampaignAudienceEntry>("addedBy", e => e.AddedBy, (e, v) => e.AddedBy = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<CampaignAudienceEntry>> Filters { get; } = new Dictionary<string, RecordFilter<CampaignAudienceEntry>>
    {
        ["campaignId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.CampaignId == id) : null,
        ["mode"] = (q, v, _) => AudienceModes.All.Contains(v) ? q.Where(x => x.Mode == v) : null,
    };

    protected override IOrderedQueryable<CampaignAudienceEntry> Order(IQueryable<CampaignAudienceEntry> source) => source.OrderBy(e => e.Mode).ThenBy(e => e.CreatedAt);

    protected override IQueryable<CampaignAudienceEntry> Search(IQueryable<CampaignAudienceEntry> source, string term) =>
        source.Where(e => e.Reason != null && e.Reason.Contains(term));

    protected override IQueryable<CampaignAudienceEntry> ScopeToOwners(IQueryable<CampaignAudienceEntry> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(o => (Guid?)o).ToList();
        var campaigns = Context.Data.Set<Campaign>().AsNoTracking();
        return source.Where(e => campaigns.Any(c => c.Id == e.CampaignId && ids.Contains(c.OwnerId)));
    }

    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        if (!record.Values.TryGetPropertyValue("campaignId", out var node) || node is not JsonValue value
            || !value.TryGetValue<string>(out var text) || !Guid.TryParse(text, out var campaignId))
        {
            return false;
        }

        var ids = owners.Select(o => (Guid?)o).ToList();
        return await Context.Data.Set<Campaign>().AsNoTracking().AnyAsync(c => c.Id == campaignId && ids.Contains(c.OwnerId), cancellationToken);
    }

    protected override void OnUpdating(CampaignAudienceEntry entity) => before[entity.Id] = (entity.SegmentId, entity.TargetId);

    protected override async Task AppliedAsync(CampaignAudienceEntry entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if ((entity.SegmentId is null) == (entity.TargetId is null))
        {
            throw new RecordValidationException([new RecordFieldError("segmentId", MarketingMessages.Audience.ExactlyOne)]);
        }

        if (!isNew && before.TryGetValue(entity.Id, out var old) && (old.Segment != entity.SegmentId || old.Target != entity.TargetId))
        {
            throw new RecordValidationException([new RecordFieldError("segmentId", MarketingMessages.Audience.SourceLocked)]);
        }

        var campaign = await Context.Data.Set<Campaign>().AsNoTracking().SingleAsync(c => c.Id == entity.CampaignId, cancellationToken);
        if (campaign.Status == CampaignStatuses.Archived)
        {
            throw new RecordConflictException(MarketingMessages.Audience.ArchivedLocked);
        }

        if (isNew)
        {
            // Kampanyanın hedef türünün bölümü firmada kapalıysa (ör. Müşteri adayları) yeni hedef kitle girişi eklenemez (ADR-0062).
            string targetEntity = campaign.Target switch
            {
                SegmentTargets.Person => SharedEntities.Person,
                SegmentTargets.Lead => "crm.lead",
                _ => SharedEntities.Party,
            };
            if (!await Context.IsEntityOpenAsync(targetEntity, cancellationToken))
            {
                throw new RecordValidationException([new RecordFieldError(entity.SegmentId is null ? "targetId" : "segmentId", MarketingMessages.Audience.TargetSectionClosed)]);
            }

            if (entity.SegmentId is { } segmentId)
            {
                var segment = await Context.ReadRecordAsync(MarketingModule.Entities.Segment, segmentId, cancellationToken);
                if (segment is null)
                {
                    throw new RecordValidationException([new RecordFieldError("segmentId", MarketingMessages.Audience.SegmentInaccessible)]);
                }

                if (segment.Values["target"]?.GetValue<string>() != campaign.Target)
                {
                    throw new RecordValidationException([new RecordFieldError("segmentId", MarketingMessages.Audience.TargetMismatch)]);
                }

                if (segment.Values["status"]?.GetValue<string>() == SegmentStatuses.Archived)
                {
                    throw new RecordValidationException([new RecordFieldError("segmentId", MarketingMessages.Audience.SegmentArchived)]);
                }
            }
            else
            {
                var key = campaign.Target switch
                {
                    SegmentTargets.Person => SharedEntities.Person,
                    SegmentTargets.Lead => "crm.lead",
                    _ => SharedEntities.Party,
                };
                if (await Context.ReadRecordAsync(key, entity.TargetId!.Value, cancellationToken) is null)
                {
                    throw new RecordValidationException([new RecordFieldError("targetId", MarketingMessages.Audience.TargetInaccessible)]);
                }
            }

            var segmentKey = entity.SegmentId;
            var targetKey = entity.TargetId;
            if (await Context.Data.Set<CampaignAudienceEntry>().AsNoTracking().AnyAsync(
                    e => e.CampaignId == entity.CampaignId && e.Id != entity.Id && (segmentKey != null ? e.SegmentId == segmentKey : e.TargetId == targetKey), cancellationToken))
            {
                throw new RecordConflictException(MarketingMessages.Audience.AlreadyIn);
            }

            entity.AddedBy = Context.CurrentUserId;
        }
    }
}

/// <summary>
/// Dondurulmuş hedef kitle kayıt deposu: yalnızca hedef kitle servisi (kapı açıkken) ekler; değiştirilemez, silinemez. Alıcı listesi (kimlikler) denetim
/// kaydına ve genel okumaya girmesin diye alan listesinde değildir; <see cref="SnapshotPayload"/> ile eklenir ve <see cref="SnapshotRecipients"/> ile okunur.
/// </summary>
internal sealed class AudienceSnapshotRecordStore(MarketingStoreContext context, SnapshotPayload payload) : MarketingRecordStore<AudienceSnapshot>(context)
{
    public override string EntityKey => MarketingModule.Entities.AudienceSnapshot;

    protected override string ReadPermission => MarketingModule.Permissions.CampaignsRead;

    protected override string WritePermission => MarketingModule.Permissions.CampaignsAudience;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override bool UsesScope => true;

    protected override string ScopeEntityKey => MarketingModule.Entities.Campaign;

    protected override IReadOnlyList<RecordField<AudienceSnapshot>> Fields { get; } =
    [
        Field.Id<AudienceSnapshot>("campaignId", s => s.CampaignId, (s, v) => s.CampaignId = v ?? Guid.Empty).AsSystem(),
        Field.Text<AudienceSnapshot>("target", 20, s => s.Target, (s, v) => s.Target = v ?? string.Empty).AsSystem(),
        Field.Text<AudienceSnapshot>("channel", 20, s => s.Channel, (s, v) => s.Channel = v ?? string.Empty).AsSystem(),
        Field.Time<AudienceSnapshot>("takenAt", s => s.TakenAt, (s, v) => s.TakenAt = v ?? DateTimeOffset.UtcNow).AsSystem(),
        Field.Id<AudienceSnapshot>("takenBy", s => s.TakenBy, (s, v) => s.TakenBy = v).AsSystem(),
        Field.Integer<AudienceSnapshot>("targetCount", s => s.TargetCount, (s, v) => s.TargetCount = v ?? 0).AsSystem(),
        Field.Integer<AudienceSnapshot>("resolvedTargetCount", s => s.ResolvedTargetCount, (s, v) => s.ResolvedTargetCount = v ?? 0).AsSystem(),
        Field.Integer<AudienceSnapshot>("personCount", s => s.PersonCount, (s, v) => s.PersonCount = v ?? 0).AsSystem(),
        Field.Integer<AudienceSnapshot>("uniqueAddressCount", s => s.UniqueAddressCount, (s, v) => s.UniqueAddressCount = v ?? 0).AsSystem(),
        Field.Integer<AudienceSnapshot>("eligibleCount", s => s.EligibleCount, (s, v) => s.EligibleCount = v ?? 0).AsSystem(),
        Field.Integer<AudienceSnapshot>("excludedCount", s => s.ExcludedCount, (s, v) => s.ExcludedCount = v ?? 0).AsSystem(),
        Field.Text<AudienceSnapshot>("exclusions", 4000, s => s.Exclusions, (s, v) => s.Exclusions = v ?? "{}").AsSystem(),
        Field.Text<AudienceSnapshot>("unresolved", 4000, s => s.Unresolved, (s, v) => s.Unresolved = v ?? "{}").AsSystem(),
        Field.Text<AudienceSnapshot>("sources", 20000, s => s.Sources, (s, v) => s.Sources = v ?? "[]").AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<AudienceSnapshot>> Filters { get; } = new Dictionary<string, RecordFilter<AudienceSnapshot>>
    {
        ["campaignId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.CampaignId == id) : null,
    };

    protected override IOrderedQueryable<AudienceSnapshot> Order(IQueryable<AudienceSnapshot> source) => source.OrderByDescending(s => s.TakenAt);

    protected override IQueryable<AudienceSnapshot> Search(IQueryable<AudienceSnapshot> source, string term) => source;

    protected override IQueryable<AudienceSnapshot> ScopeToOwners(IQueryable<AudienceSnapshot> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(o => (Guid?)o).ToList();
        var campaigns = Context.Data.Set<Campaign>().AsNoTracking();
        return source.Where(s => campaigns.Any(c => c.Id == s.CampaignId && ids.Contains(c.OwnerId)));
    }

    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        if (!record.Values.TryGetPropertyValue("campaignId", out var node) || node is not JsonValue value
            || !value.TryGetValue<string>(out var text) || !Guid.TryParse(text, out var campaignId))
        {
            return false;
        }

        var ids = owners.Select(o => (Guid?)o).ToList();
        return await Context.Data.Set<Campaign>().AsNoTracking().AnyAsync(c => c.Id == campaignId && ids.Contains(c.OwnerId), cancellationToken);
    }

    protected override Task<JsonObject> PrepareNewAsync(AudienceSnapshot entity, JsonObject values, CancellationToken cancellationToken)
    {
        if (!Context.Gate.IsOpen || payload.Recipients is null)
        {
            throw new RecordValidationException([new RecordFieldError("campaignId", MarketingMessages.Audience.SnapshotViaAction)]);
        }

        entity.Recipients = payload.Recipients;
        return Task.FromResult(values);
    }

    protected override Task AppliedAsync(AudienceSnapshot entity, JsonObject values, bool isNew, CancellationToken cancellationToken) =>
        isNew ? Task.CompletedTask : throw new RecordConflictException(MarketingMessages.Audience.SnapshotLocked);

    protected override Task BeforeDeleteAsync(AudienceSnapshot entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(MarketingMessages.Audience.SnapshotNoDelete);
}

/// <summary>Hedef kitle servisinin, dondurulacak alıcı listesini (JSON) kayıt deposuna ilettiği istek ömürlü taşıyıcı (alıcı listesi denetim kaydına girmez).</summary>
internal sealed class SnapshotPayload
{
    public string? Recipients { get; set; }
}

/// <summary>Dondurulmuş alıcı listesini okur. Çağıran önce kampanyayı kayıt boru hattından okumuş (izin ve veri kapsamı) olmalıdır.</summary>
internal sealed class SnapshotRecipients(MarketingStoreContext context)
{
    public async Task<string?> ReadAsync(Guid snapshotId, CancellationToken cancellationToken) =>
        await context.Data.Set<AudienceSnapshot>().AsNoTracking().Where(s => s.Id == snapshotId).Select(s => s.Recipients).SingleOrDefaultAsync(cancellationToken);

    /// <summary>Hedef adları (firma: ünvan, kişi: ad soyad); lead için ad yoktur. Çağıranın ortak kaydı okuma yetkisi yoksa boş döner.</summary>
    public async Task<IReadOnlyDictionary<Guid, string?>> LabelsAsync(SegmentTarget target, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var key = target switch { SegmentTarget.Person => SharedEntities.Person, SegmentTarget.Lead => "crm.lead", _ => SharedEntities.Party };
        if (ids.Count == 0 || !await context.Access.CanAsync(key, RecordOperation.Read, cancellationToken))
        {
            return new Dictionary<Guid, string?>();
        }

        switch (target)
        {
            case SegmentTarget.Company:
                return (await context.Data.Set<Party>().AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Name }).ToListAsync(cancellationToken))
                    .ToDictionary(p => p.Id, p => (string?)p.Name);
            case SegmentTarget.Person:
                return (await context.Data.Set<Person>().AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.FirstName, p.LastName }).ToListAsync(cancellationToken))
                    .ToDictionary(p => p.Id, p => (string?)$"{p.FirstName} {p.LastName}".Trim());
            default:
                return new Dictionary<Guid, string?>();
        }
    }
}

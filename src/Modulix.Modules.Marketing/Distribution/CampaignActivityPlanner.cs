using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Modules.Marketing.Audiences;
using Modulix.Modules.Marketing.Contracts;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Records;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Distribution;

/// <summary>Bir hedefin değerlendirmesi. <c>Reason</c> boşsa yeni aktivite açılacaktır; <c>CrmActivityId</c> yalnızca "zaten açık" hedefte dolar.</summary>
internal sealed record PlannedTarget(Guid TargetId, Guid? PersonId, string? Reason, Guid? CrmActivityId = null);

/// <summary>Önizleme ve dağıtımın ortak girdisi.</summary>
internal sealed record CampaignActivityPlan(
    RecordData Activity,
    RecordData Campaign,
    string Target,
    DateTimeOffset SnapshotTakenAt,
    int SnapshotExcluded,
    IReadOnlyList<PlannedTarget> Targets,
    int EligibleCount,
    Guid? AssigneeId,
    bool AssignToLinkedRecordOwner,
    IReadOnlySet<Guid> OpenedTargetIds)
{
    public IEnumerable<PlannedTarget> New => Targets.Where(t => t.Reason is null);

    public int AlreadyOpen => Targets.Count(t => t.Reason == DistributeSkipReasons.AlreadyOpen);

    /// <summary>"Zaten açık" dışındaki atlananlar, neden bazında.</summary>
    public IReadOnlyDictionary<string, int> Skipped => Targets
        .Where(t => t.Reason is not null && t.Reason != DistributeSkipReasons.AlreadyOpen)
        .GroupBy(t => t.Reason!)
        .ToDictionary(g => g.Key, g => g.Count());

    public string? BlockCode =>
        EligibleCount == 0 ? DistributeBlockCodes.NoEligible
        : New.Count() > CampaignActivityDistributor.MaxTargets ? DistributeBlockCodes.TooMany
        : null;
}

/// <summary>
/// Etkinlik dağıtımının değerlendirmesi: izinler, durum, dondurulmuş kitle ve hedef başına tek karar. Öncelik: zaten açık, iletişim istemiyor,
/// iletişim bilgisi yok, son X günde ulaşıldı. Telefon ve e-posta kanalında alıcı yeniden çözülür ve pazarlama izni sorulur. Hiçbir şey yazmaz.
/// </summary>
internal sealed class CampaignActivityPlanner(
    IRecordPipeline pipeline,
    IRecordAccess access,
    ICurrentAccess permissions,
    IFollowUpActivityLookup lookup,
    DistributionSnapshots snapshots,
    CampaignActivityResultStore history,
    IEnumerable<IRecipientResolver> resolvers,
    ICommunicationPreferences preferences,
    Core.Contracts.Tenancy.ITenantMembers members,
    Core.Contracts.Tenancy.ITenantContextAccessor tenant,
    TimeProvider time)
{
    private const int ChunkSize = 500;

    public static string KeyPrefix(Guid activityId) => $"mkt-act:{activityId:N}:";

    public async Task<RecordResult<CampaignActivityPlan>> PlanAsync(Guid activityId, DistributeRequest? request, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(MarketingModule.Permissions.CampaignActivitiesWrite, cancellationToken)
            || !await access.CanAsync(MarketingModule.Entities.CampaignActivity, RecordOperation.Update, cancellationToken))
        {
            return Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.CampaignActivitiesWrite));
        }

        if (!await permissions.HasPermissionAsync(MarketingModule.Permissions.RecipientsRead, cancellationToken))
        {
            return Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.RecipientsRead));
        }

        var activity = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.CampaignActivity, activityId), cancellationToken);
        if (!activity.IsSuccess)
        {
            return Fail(activity.Error!);
        }

        var values = activity.Value!.Values;
        var status = values["status"]?.GetValue<string>();
        if (status is CampaignActivityStatuses.Done or CampaignActivityStatuses.Cancelled)
        {
            return Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.ActivityClosed);
        }

        var campaignId = Guid.Parse(values["campaignId"]!.GetValue<string>());
        var campaign = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.Campaign, campaignId), cancellationToken);
        if (!campaign.IsSuccess)
        {
            return Fail(campaign.Error!);
        }

        var campaignStatus = campaign.Value!.Values["status"]!.GetValue<string>();
        var isTemplate = campaign.Value.Values["isTemplate"]?.GetValue<bool>() == true;
        if (!CampaignStatusRules.CanDistribute(campaignStatus, isTemplate))
        {
            return Fail(RecordErrorCode.Conflict, isTemplate ? MarketingMessages.Campaign.TemplateBlocked
                : CampaignStatusRules.IsLocked(campaignStatus)
                ? MarketingMessages.Distribution.CampaignArchived
                : MarketingMessages.Distribution.CampaignClosed);
        }

        var mode = string.IsNullOrWhiteSpace(request?.OwnerMode) ? DistributeOwnerModes.LinkedRecordOwner : request.OwnerMode;
        Guid? assignee;
        switch (mode)
        {
            case DistributeOwnerModes.LinkedRecordOwner:
                assignee = values["ownerId"]?.GetValue<string>() is { } owner && Guid.TryParse(owner, out var ownerId) ? ownerId : null;
                break;
            case DistributeOwnerModes.Me:
                assignee = tenant.Current?.UserId;
                break;
            case DistributeOwnerModes.User:
                if (request!.OwnerUserId is not { } userId || !await members.IsActiveMemberAsync(userId, cancellationToken))
                {
                    return Invalid("ownerUserId", MarketingMessages.Distribution.OwnerUser);
                }

                assignee = userId;
                break;
            default:
                return Invalid("ownerMode", MarketingMessages.Distribution.OwnerMode);
        }

        var snapshot = await snapshots.LatestAsync(campaignId, cancellationToken);
        if (snapshot is null)
        {
            return Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.NoSnapshot);
        }

        var opened = await lookup.FindByKeyPrefixAsync(KeyPrefix(activityId), cancellationToken);
        if (opened is null)
        {
            return Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.CrmUnavailable);
        }

        // Daha önce açılmış hedefler: CRM anahtarları ve sonuç satırları birlikte (silinmiş aktivite yeniden açılmaz).
        var openedByTarget = await history.OpenedAsync(activityId, cancellationToken);
        foreach (var state in opened)
        {
            if (Guid.TryParseExact(state.Key.AsSpan(KeyPrefix(activityId).Length), "N", out var targetId))
            {
                openedByTarget[targetId] = state.ActivityId;
            }
        }

        var rows = CampaignAudienceService.Unpack(snapshot.RecipientsJson);
        var persons = rows.Where(r => r.Status == AudienceStatuses.Eligible)
            .GroupBy(r => r.TargetId)
            .ToDictionary(g => g.Key, g => g.Where(r => r.PersonId is not null).Select(r => r.PersonId!.Value).Distinct().ToList());
        var excluded = rows.Count(r => r.Status != AudienceStatuses.Eligible);
        var pending = persons.Keys.Where(id => !openedByTarget.ContainsKey(id)).Order().ToList();

        var reasons = new Dictionary<Guid, string>();
        var channel = values["channel"]?.GetValue<string>();
        if (pending.Count > 0 && channel is CampaignActivityChannels.Phone or CampaignActivityChannels.Email)
        {
            var target = Enum.Parse<SegmentTarget>(snapshot.Target);
            var resolver = resolvers.FirstOrDefault(r => r.Supports(target));
            if (resolver is null)
            {
                return Fail(RecordErrorCode.Conflict, MarketingMessages.AudienceService.NoResolver);
            }

            if (!await access.CanAsync(resolver.ReadEntityKey, RecordOperation.Read, cancellationToken))
            {
                return Fail(RecordErrorCode.PermissionDenied, MarketingMessages.AudienceService.ResolverPermission);
            }

            await CheckContactsAsync(
                resolver, target, channel == CampaignActivityChannels.Phone ? CommunicationChannel.Phone : CommunicationChannel.Email,
                campaign.Value.Values, pending, persons, reasons, cancellationToken);
        }

        if (values["excludeContactedWithinDays"]?.GetValue<int>() is > 0 and var days)
        {
            var remaining = pending.Where(id => !reasons.ContainsKey(id)).ToList();
            foreach (var id in await history.RecentlyContactedAsync(activityId, remaining, persons, time.GetUtcNow().AddDays(-days), cancellationToken))
            {
                reasons[id] = DistributeSkipReasons.RecentlyContacted;
            }
        }

        var targets = persons.Keys.Order().Select(id => new PlannedTarget(
                id,
                persons[id].Count > 0 ? persons[id][0] : null,
                openedByTarget.ContainsKey(id) ? DistributeSkipReasons.AlreadyOpen : reasons.GetValueOrDefault(id),
                openedByTarget.TryGetValue(id, out var crmId) ? crmId : null))
            .ToList();

        return RecordResult<CampaignActivityPlan>.Ok(new CampaignActivityPlan(
            activity.Value, campaign.Value, snapshot.Target, snapshot.TakenAt, excluded, targets, persons.Count, assignee,
            mode == DistributeOwnerModes.LinkedRecordOwner, openedByTarget.Keys.ToHashSet()));
    }

    /// <summary>İzinli adresi olmayan hedefe neden yazar; izinli adresin kişisi hedefin ilk kişisi olur.</summary>
    private async Task CheckContactsAsync(
        IRecipientResolver resolver, SegmentTarget target, CommunicationChannel channel, JsonObject campaign, List<Guid> ids,
        Dictionary<Guid, List<Guid>> persons, Dictionary<Guid, string> reasons, CancellationToken cancellationToken)
    {
        var rule = Enum.Parse<RecipientRule>(campaign["recipientRule"]!.GetValue<string>());
        var role = campaign["recipientRole"]?.GetValue<string>();
        var topic = campaign["topic"]?.GetValue<string>();
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            var resolution = await resolver.ResolveAsync(new RecipientRequest(target, chunk, channel, rule, role), cancellationToken);
            // Hedef kitle kuralıyla aynı: ortak adres ve geçersiz adres kullanılabilir iletişim bilgisi sayılmaz.
            var usable = resolution.Contacts
                .Where(c => !c.IsShared)
                .Select(c => (c.TargetId, c.PersonId, c.IsPrimary, Address: CommunicationAddress.Normalize(channel, c.Address)))
                .Where(c => c.Address is not null)
                .ToList();
            var allowed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var addresses in usable.Select(c => c.Address!).Distinct(StringComparer.Ordinal).Chunk(ChunkSize))
            {
                var decisions = await preferences.EvaluateManyAsync(channel, CommunicationPurpose.Marketing, addresses, topic, cancellationToken);
                allowed.UnionWith(decisions.Where(d => d.Value.IsAllowed).Select(d => d.Key));
            }

            var byTarget = usable.ToLookup(c => c.TargetId);
            foreach (var id in chunk)
            {
                var contacts = byTarget[id].ToList();
                var permitted = contacts.Where(c => allowed.Contains(c.Address!)).OrderByDescending(c => c.IsPrimary).ToList();
                if (permitted.Count == 0)
                {
                    reasons[id] = contacts.Count == 0 ? DistributeSkipReasons.NoContact : DistributeSkipReasons.OptedOut;
                }
                else
                {
                    persons[id] = [.. permitted.Where(c => c.PersonId is not null).Select(c => c.PersonId!.Value).Concat(persons[id]).Distinct()];
                }
            }
        }
    }

    private static RecordResult<CampaignActivityPlan> Fail(RecordError error) => RecordResult<CampaignActivityPlan>.Fail(error.Code, error.Message, error.FieldErrors);

    private static RecordResult<CampaignActivityPlan> Fail(RecordErrorCode code, ServerMessage message) => RecordResult<CampaignActivityPlan>.Fail(code, message);

    private static RecordResult<CampaignActivityPlan> Invalid(string field, ServerMessage message) =>
        RecordResult<CampaignActivityPlan>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}

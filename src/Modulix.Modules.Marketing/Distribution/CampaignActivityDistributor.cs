using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Modules.Marketing.Audiences;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Records;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Distribution;

/// <summary>
/// Kampanya etkinliğini, dondurulmuş hedef kitlenin her uygun hedefi için CRM aktivitesi olarak dağıtır (dilim 6b). Aktivite çağıranın kimliğiyle
/// <see cref="IFollowUpActivities"/> üzerinden açılır; her hedef için idempotency anahtarı vardır, bu yüzden tekrar çağrı ikinci aktivite açmaz.
/// </summary>
public interface ICampaignActivityDistributor
{
    /// <summary>Doğrulama hatasında hiçbir aktivite açılmaz; açıldıktan sonraki hatalar kısmi sonuçta sayılır.</summary>
    Task<RecordResult<DistributeResult>> DistributeAsync(Guid activityId, CancellationToken cancellationToken);
}

internal sealed class CampaignActivityDistributor(
    IRecordPipeline pipeline,
    IRecordAccess access,
    ICurrentAccess permissions,
    IFollowUpActivities followUps,
    DistributionSnapshots snapshots,
    SegmentWorkflowGate gate,
    TimeProvider time) : ICampaignActivityDistributor
{
    /// <summary>Tek dağıtımda en çok hedef (hızlı kampanya sınırıyla aynı).</summary>
    public const int MaxTargets = 200;

    private const int MaxErrors = 5;

    public async Task<RecordResult<DistributeResult>> DistributeAsync(Guid activityId, CancellationToken cancellationToken)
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
        if (!CampaignStatusRules.CanDistribute(campaignStatus))
        {
            return Fail(RecordErrorCode.Conflict, CampaignStatusRules.IsLocked(campaignStatus)
                ? MarketingMessages.Distribution.CampaignArchived
                : MarketingMessages.Distribution.CampaignClosed);
        }

        var snapshot = await snapshots.LatestAsync(campaignId, cancellationToken);
        if (snapshot is null)
        {
            return Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.NoSnapshot);
        }

        var rows = CampaignAudienceService.Unpack(snapshot.RecipientsJson);
        var eligible = rows.Where(r => r.Status == AudienceStatuses.Eligible).Select(r => r.TargetId).Distinct().ToList();
        var skipped = rows.Count(r => r.Status != AudienceStatuses.Eligible);
        if (eligible.Count == 0)
        {
            return Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.NoEligible);
        }

        if (eligible.Count > MaxTargets)
        {
            return Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.TooMany(MarketingMessages.N(eligible.Count), MarketingMessages.N(MaxTargets)));
        }

        var linkKey = snapshot.Target switch
        {
            SegmentTargets.Person => SharedEntities.Person,
            SegmentTargets.Lead => MarketingModule.ExternalEntities.Lead,
            _ => SharedEntities.Party,
        };
        var subject = $"Kampanya: {campaign.Value.Values["name"]?.GetValue<string>()} / {values["subject"]?.GetValue<string>()}";
        var activityType = ActivityTypeFor(values["type"]?.GetValue<string>());
        var assignee = values["ownerId"]?.GetValue<string>() is { } owner && Guid.TryParse(owner, out var ownerId) ? (Guid?)ownerId : null;
        var due = DueDate(values["plannedStart"]?.GetValue<string>());

        int created = 0, existed = 0, failed = 0;
        var errors = new List<string>();
        foreach (var targetId in eligible)
        {
            var request = new FollowUpRequest(
                subject.Length > CampaignActivity.SubjectMaxLength ? subject[..CampaignActivity.SubjectMaxLength] : subject,
                null, due, assignee, linkKey, targetId, $"mkt-act:{activityId:N}:{targetId:N}", activityType);
            var result = await followUps.CreateAsync(request, cancellationToken);
            if (result.Unavailable && created + existed + failed == 0)
            {
                return Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.CrmUnavailable);
            }

            if (result.AlreadyExisted)
            {
                existed++;
            }
            else if (result.IsCreated)
            {
                created++;
            }
            else
            {
                failed++;
                if (errors.Count < MaxErrors)
                {
                    errors.Add(result.Error ?? MarketingMessages.Distribution.TargetFailed.Text);
                }
            }
        }

        if (created + existed > 0)
        {
            using var open = gate.Open([MarketingModule.Permissions.CampaignActivitiesWrite]);
            var update = await pipeline.UpdateAsync(new RecordCommand(MarketingModule.Entities.CampaignActivity, activityId, new JsonObject
            {
                ["distributedAt"] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
                ["distributedCount"] = created + existed,
            }), cancellationToken);
            if (!update.IsSuccess)
            {
                errors.Add(update.Error!.Message);
            }
        }

        return RecordResult<DistributeResult>.Ok(new DistributeResult(created, existed, skipped, failed, errors, snapshot.TakenAt));
    }

    /// <summary>Pazarlama etkinlik türünden CRM aktivite türü anahtarı; eşlemesi olmayan tür null (CRM varsayılanı).</summary>
    internal static string? ActivityTypeFor(string? type) => type switch
    {
        CampaignActivityTypes.PhoneRound => "Call",
        CampaignActivityTypes.Mail => "Email",
        CampaignActivityTypes.Event => "Meeting",
        _ => null,
    };

    private DateOnly DueDate(string? plannedStart) =>
        DateTimeOffset.TryParse(plannedStart, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            ? DateOnly.FromDateTime(start.UtcDateTime)
            : DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(1);

    private static RecordResult<DistributeResult> Fail(RecordError error) => RecordResult<DistributeResult>.Fail(error.Code, error.Message, error.FieldErrors);

    private static RecordResult<DistributeResult> Fail(RecordErrorCode code, ServerMessage message) => RecordResult<DistributeResult>.Fail(code, message);
}

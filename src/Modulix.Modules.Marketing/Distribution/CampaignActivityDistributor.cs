using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Records;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Distribution;

/// <summary>
/// Kampanya etkinliğini, dondurulmuş hedef kitlenin her uygun hedefi için CRM aktivitesi olarak dağıtır (dilim 6b). Aktivite çağıranın kimliğiyle
/// <see cref="IFollowUpActivities"/> üzerinden açılır; her hedef için idempotency anahtarı vardır, bu yüzden tekrar çağrı ikinci aktivite açmaz.
/// Hedef başına sonuç <see cref="CampaignActivityResult"/> günlüğüne yazılır.
/// </summary>
public interface ICampaignActivityDistributor
{
    /// <summary>Hiçbir şey yazmaz; dağıtımla aynı değerlendirmenin sayılarını verir.</summary>
    Task<RecordResult<DistributePreviewDto>> PreviewAsync(Guid activityId, DistributeRequest? request, CancellationToken cancellationToken);

    /// <summary>Doğrulama hatasında hiçbir aktivite açılmaz; açıldıktan sonraki hatalar kısmi sonuçta sayılır.</summary>
    Task<RecordResult<DistributeResult>> DistributeAsync(Guid activityId, DistributeRequest? request, CancellationToken cancellationToken);
}

internal sealed class CampaignActivityDistributor(
    CampaignActivityPlanner planner,
    IRecordPipeline pipeline,
    IFollowUpActivities followUps,
    CampaignActivityResultStore history,
    IJournalWriter journal,
    ITenantContextAccessor tenant,
    SegmentWorkflowGate gate,
    TimeProvider time) : ICampaignActivityDistributor
{
    /// <summary>Tek dağıtımda en çok yeni hedef (hızlı kampanya sınırıyla aynı).</summary>
    public const int MaxTargets = 200;

    private const int MaxErrors = 5;

    public async Task<RecordResult<DistributePreviewDto>> PreviewAsync(Guid activityId, DistributeRequest? request, CancellationToken cancellationToken)
    {
        var planned = await planner.PlanAsync(activityId, request, cancellationToken);
        if (!planned.IsSuccess)
        {
            return RecordResult<DistributePreviewDto>.Fail(planned.Error!.Code, planned.Error.Message, planned.Error.FieldErrors);
        }

        var plan = planned.Value!;
        return RecordResult<DistributePreviewDto>.Ok(new DistributePreviewDto(
            plan.New.Count(), plan.AlreadyOpen, plan.Skipped, plan.SnapshotExcluded, plan.SnapshotTakenAt, plan.BlockCode));
    }

    public async Task<RecordResult<DistributeResult>> DistributeAsync(Guid activityId, DistributeRequest? request, CancellationToken cancellationToken)
    {
        var planned = await planner.PlanAsync(activityId, request, cancellationToken);
        if (!planned.IsSuccess)
        {
            return RecordResult<DistributeResult>.Fail(planned.Error!.Code, planned.Error.Message, planned.Error.FieldErrors);
        }

        var plan = planned.Value!;
        var newTargets = plan.New.ToList();
        if (plan.BlockCode == DistributeBlockCodes.NoEligible)
        {
            return Fail(MarketingMessages.Distribution.NoEligible);
        }

        if (plan.BlockCode == DistributeBlockCodes.TooMany)
        {
            return Fail(MarketingMessages.Distribution.TooMany(MarketingMessages.N(newTargets.Count), MarketingMessages.N(MaxTargets)));
        }

        var values = plan.Activity.Values;
        var linkKey = plan.Target switch
        {
            SegmentTargets.Person => SharedEntities.Person,
            SegmentTargets.Lead => MarketingModule.ExternalEntities.Lead,
            _ => SharedEntities.Party,
        };
        var subject = $"Kampanya: {plan.Campaign.Values["name"]?.GetValue<string>()} / {values["subject"]?.GetValue<string>()}";
        var activityType = ActivityTypeFor(values["channel"]?.GetValue<string>());
        var due = DueDate(values["plannedStart"]?.GetValue<string>());

        int created = 0, existed = plan.AlreadyOpen, failed = 0, attempted = 0;
        var errors = new List<string>();
        var outcomes = new Dictionary<Guid, (string Outcome, Guid? CrmActivityId)>();
        var opened = plan.OpenedTargetIds.ToHashSet();
        foreach (var target in newTargets)
        {
            var followUp = new FollowUpRequest(
                subject.Length > CampaignActivity.SubjectMaxLength ? subject[..CampaignActivity.SubjectMaxLength] : subject,
                null, due, plan.AssigneeId, linkKey, target.TargetId, $"{CampaignActivityPlanner.KeyPrefix(activityId)}{target.TargetId:N}", activityType,
                plan.AssignToLinkedRecordOwner);
            var result = await followUps.CreateAsync(followUp, cancellationToken);
            if (result.Unavailable && attempted == 0)
            {
                return Fail(MarketingMessages.Distribution.CrmUnavailable);
            }

            attempted++;

            // AlreadyExisted durumunda IsCreated de doğrudur; önce ona bakılır.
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
                outcomes[target.TargetId] = (CampaignActivityOutcomes.Failed, null);
                if (errors.Count < MaxErrors)
                {
                    errors.Add(result.Error ?? MarketingMessages.Distribution.TargetFailed.Text);
                }

                continue;
            }

            opened.Add(target.TargetId);
            outcomes[target.TargetId] = (result.LinkFailed ? CampaignActivityOutcomes.LinkFailed : CampaignActivityOutcomes.Created, result.ActivityId);
        }

        if (created + existed > 0)
        {
            using var open = gate.Open([MarketingModule.Permissions.CampaignActivitiesWrite]);
            var update = await pipeline.UpdateAsync(new RecordCommand(MarketingModule.Entities.CampaignActivity, activityId, new JsonObject
            {
                ["distributedAt"] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
                ["distributedCount"] = opened.Count,
            }), cancellationToken);
            if (!update.IsSuccess)
            {
                errors.Add(update.Error!.Message);
            }
        }

        try
        {
            await WriteResultsAsync(activityId, plan, outcomes, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Eşzamanlı ikinci dağıtım benzersiz indekse takıldı: aktiviteler CRM anahtarıyla zaten tekildir, sonuç sonraki çağrıda tamamlanır.
            errors.Add(MarketingMessages.Distribution.ResultsNotSaved.Text);
        }

        var skipped = plan.Skipped;
        return RecordResult<DistributeResult>.Ok(new DistributeResult(created, existed, skipped.Values.Sum(), failed, errors, plan.SnapshotTakenAt, skipped));
    }

    /// <summary>Etkinlik + hedef başına tek satır; aktivitesi açılmış satır sonradan atlandı ya da başarısız diye ezilmez.</summary>
    private async Task WriteResultsAsync(
        Guid activityId, CampaignActivityPlan plan, Dictionary<Guid, (string Outcome, Guid? CrmActivityId)> outcomes, CancellationToken cancellationToken)
    {
        var existing = await history.TrackedAsync(activityId, cancellationToken);
        var now = time.GetUtcNow();
        var userId = tenant.Current!.UserId;
        var distributedAt = plan.Activity.Values["distributedAt"]?.GetValue<string>() is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : (DateTimeOffset?)null;
        foreach (var target in plan.Targets)
        {
            var alreadyOpen = target.Reason == DistributeSkipReasons.AlreadyOpen;
            var row = existing.GetValueOrDefault(target.TargetId);
            if (row?.CrmActivityId is not null)
            {
                continue;
            }

            var (outcome, crmActivityId) = alreadyOpen
                ? (CampaignActivityOutcomes.Created, target.CrmActivityId)
                : outcomes.TryGetValue(target.TargetId, out var done) ? done : (CampaignActivityOutcomes.Skipped, null);
            var isNew = row is null;
            row ??= new CampaignActivityResult { ActivityId = activityId, Target = plan.Target, TargetId = target.TargetId };
            row.PersonId = target.PersonId;
            row.Outcome = outcome;
            row.ReasonCode = outcome == CampaignActivityOutcomes.Skipped ? target.Reason : null;
            row.CrmActivityId = crmActivityId;
            row.DistributedByUserId = userId;
            row.FirstOpenedAt = crmActivityId is null ? null : alreadyOpen ? distributedAt : now;
            row.UpdatedAt = now;
            if (isNew)
            {
                journal.Add(row);
            }
        }

        await journal.SaveAsync(cancellationToken);
    }

    /// <summary>Etkinlik kanalından CRM aktivite türü anahtarı; eşlemesi olmayan kanal null (CRM varsayılanı).</summary>
    internal static string? ActivityTypeFor(string? channel) => channel switch
    {
        CampaignActivityChannels.Phone => "Call",
        CampaignActivityChannels.Appointment => "Meeting",
        CampaignActivityChannels.Email => "Email",
        CampaignActivityChannels.Letter => "Task",
        _ => null,
    };

    private DateOnly DueDate(string? plannedStart) =>
        DateTimeOffset.TryParse(plannedStart, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            ? DateOnly.FromDateTime(start.UtcDateTime)
            : DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(1);

    private static RecordResult<DistributeResult> Fail(ServerMessage message) => RecordResult<DistributeResult>.Fail(RecordErrorCode.Conflict, message);
}

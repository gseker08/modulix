using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Marketing.Contracts;
using Modulix.Modules.Marketing.Records;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Distribution;

/// <summary>Etkinliğin hedef bazındaki dağıtım sonuçları (alıcı görüntüleme izni gerekir); etkinlik kapsamı kayıt boru hattından gelir.</summary>
public interface ICampaignActivityResults
{
    Task<RecordResult<CampaignActivityResultsPageDto>> ListAsync(Guid activityId, int page, int pageSize, CancellationToken cancellationToken);
}

internal sealed class CampaignActivityResults(
    IRecordPipeline pipeline,
    ICurrentAccess permissions,
    CampaignActivityResultStore history,
    SnapshotRecipients recipients) : ICampaignActivityResults
{
    public async Task<RecordResult<CampaignActivityResultsPageDto>> ListAsync(Guid activityId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var activity = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.CampaignActivity, activityId), cancellationToken);
        if (!activity.IsSuccess)
        {
            return RecordResult<CampaignActivityResultsPageDto>.Fail(activity.Error!.Code, activity.Error.Message, activity.Error.FieldErrors);
        }

        if (!await permissions.HasPermissionAsync(MarketingModule.Permissions.RecipientsRead, cancellationToken))
        {
            return RecordResult<CampaignActivityResultsPageDto>.Fail(
                RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.RecipientsRead));
        }

        var size = Math.Clamp(pageSize, 1, 200);
        var number = Math.Clamp(page, 1, 100_000);
        var (rows, total) = await history.PageAsync(activityId, number, size, cancellationToken);

        var labels = new Dictionary<Guid, string?>();
        foreach (var group in rows.GroupBy(r => r.Target))
        {
            foreach (var (id, label) in await recipients.LabelsAsync(Enum.Parse<SegmentTarget>(group.Key), [.. group.Select(r => r.TargetId)], cancellationToken))
            {
                labels[id] = label;
            }
        }

        return RecordResult<CampaignActivityResultsPageDto>.Ok(new CampaignActivityResultsPageDto(
            [.. rows.Select(r => new CampaignActivityResultDto(
                r.TargetId, r.Target, labels.GetValueOrDefault(r.TargetId), r.Outcome, r.ReasonCode, r.CrmActivityId, r.FirstOpenedAt, r.UpdatedAt))],
            number, size, total));
    }
}

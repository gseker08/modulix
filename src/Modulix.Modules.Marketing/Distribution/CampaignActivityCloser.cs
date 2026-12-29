using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Modules.Marketing.Domain;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Distribution;

/// <summary>Kampanya etkinliğini kapatır (durum Tamamlandı): açık aktivite varsa onay ister, engellemez.</summary>
public interface ICampaignActivityCloser
{
    Task<RecordResult<CloseCampaignActivityPreviewDto>> PreviewAsync(Guid activityId, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CloseAsync(Guid activityId, CloseCampaignActivityRequest request, CancellationToken cancellationToken);
}

internal sealed class CampaignActivityCloser(
    IRecordPipeline pipeline,
    IRecordAccess access,
    ICurrentAccess permissions,
    IFollowUpActivityLookup lookup,
    TimeProvider time) : ICampaignActivityCloser
{
    public async Task<RecordResult<CloseCampaignActivityPreviewDto>> PreviewAsync(Guid activityId, CancellationToken cancellationToken)
    {
        var loaded = await LoadOpenAsync(activityId, cancellationToken);
        return loaded.IsSuccess
            ? RecordResult<CloseCampaignActivityPreviewDto>.Ok(new CloseCampaignActivityPreviewDto(await OpenCountAsync(activityId, cancellationToken)))
            : RecordResult<CloseCampaignActivityPreviewDto>.Fail(loaded.Error!.Code, loaded.Error.Message, loaded.Error.FieldErrors);
    }

    public async Task<RecordResult<RecordData>> CloseAsync(Guid activityId, CloseCampaignActivityRequest request, CancellationToken cancellationToken)
    {
        var loaded = await LoadOpenAsync(activityId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded;
        }

        if (request.ActualCost is not null && !await permissions.HasPermissionAsync(MarketingModule.Permissions.FinancialsRead, cancellationToken))
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.FinancialsRead));
        }

        if (!request.ConfirmOpenActivities && await OpenCountAsync(activityId, cancellationToken) is > 0 and var open)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.OpenActivities(MarketingMessages.N(open)));
        }

        var values = new JsonObject { ["status"] = CampaignActivityStatuses.Done };
        if (request.ActualEnd is { } end)
        {
            values["actualEnd"] = end.ToString("O", CultureInfo.InvariantCulture);
        }
        else if (loaded.Value!.Values["actualEnd"] is null)
        {
            values["actualEnd"] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
        }

        if (request.ActualCost is { } cost)
        {
            values["actualCost"] = cost;
        }

        // Arşivli kampanya ve gerçekleşen tarih sırası kayıt deposunda denetlenir.
        return await pipeline.UpdateAsync(new RecordCommand(MarketingModule.Entities.CampaignActivity, activityId, values), cancellationToken);
    }

    private async Task<RecordResult<RecordData>> LoadOpenAsync(Guid activityId, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(MarketingModule.Permissions.CampaignActivitiesWrite, cancellationToken)
            || !await access.CanAsync(MarketingModule.Entities.CampaignActivity, RecordOperation.Update, cancellationToken))
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.CampaignActivitiesWrite));
        }

        var activity = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.CampaignActivity, activityId), cancellationToken);
        return activity.IsSuccess && activity.Value!.Values["status"]?.GetValue<string>() is CampaignActivityStatuses.Done or CampaignActivityStatuses.Cancelled
            ? RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, MarketingMessages.Distribution.CloseClosed)
            : activity;
    }

    private async Task<int?> OpenCountAsync(Guid activityId, CancellationToken cancellationToken) =>
        (await lookup.FindByKeyPrefixAsync(CampaignActivityPlanner.KeyPrefix(activityId), cancellationToken))?.Count(s => s.IsOpen);
}

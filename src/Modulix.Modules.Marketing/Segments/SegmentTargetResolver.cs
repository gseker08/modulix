using Modulix.Core.Contracts.Records;
using Modulix.Modules.Marketing.Audiences;
using Modulix.Modules.Marketing.Contracts;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Segments;

/// <summary>
/// Segmentin hedef kimliklerini hızlı kampanya için çözer (dilim 6b). Yalnızca kimlik döner; segment okuma izni ve kaynağın (CRM) okuma denetimi uygulanır.
/// Hedef sayısı <see cref="Limit"/>'i aşarsa liste dönmez, <c>TooMany</c> işaretlenir.
/// </summary>
public interface ISegmentTargetResolver
{
    /// <summary>Hızlı kampanyadaki hedef üst sınırı.</summary>
    const int Limit = 200;

    Task<RecordResult<ResolveTargetsResult>> ResolveAsync(Guid segmentId, CancellationToken cancellationToken);
}

internal sealed class SegmentTargetResolver(
    IRecordPipeline pipeline, ISegmentService segments, IEnumerable<IRecipientResolver> resolvers, IRecordAccess access) : ISegmentTargetResolver
{
    public async Task<RecordResult<ResolveTargetsResult>> ResolveAsync(Guid segmentId, CancellationToken cancellationToken)
    {
        var segment = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.Segment, segmentId), cancellationToken);
        if (!segment.IsSuccess)
        {
            return RecordResult<ResolveTargetsResult>.Fail(segment.Error!.Code, segment.Error.Message, segment.Error.FieldErrors);
        }

        var target = Enum.Parse<SegmentTarget>(segment.Value!.Values["target"]!.GetValue<string>());
        var readKey = resolvers.FirstOrDefault(r => r.Supports(target))?.ReadEntityKey;
        if (readKey is null || !await access.CanAsync(readKey, RecordOperation.Read, cancellationToken))
        {
            return RecordResult<ResolveTargetsResult>.Fail(RecordErrorCode.PermissionDenied, MarketingMessages.SegmentResolve.CrmReadDenied);
        }

        // Sınır aşımı ayrımı için servis, kampanya hedef kitlesi üst sınırıyla çağrılır; Limit'ten büyükse yalnızca bayrak döner.
        var ids = await segments.MemberIdsAsync(segmentId, target, CampaignAudienceService.MaxTargets, cancellationToken);
        if (!ids.IsSuccess)
        {
            return RecordResult<ResolveTargetsResult>.Fail(ids.Error!.Code, ids.Error.Message, ids.Error.FieldErrors);
        }

        var name = target switch { SegmentTarget.Person => "contact", SegmentTarget.Lead => "lead", _ => "company" };
        return RecordResult<ResolveTargetsResult>.Ok(ids.Value!.Count > ISegmentTargetResolver.Limit
            ? new ResolveTargetsResult(name, [], true, ISegmentTargetResolver.Limit)
            : new ResolveTargetsResult(name, ids.Value, false, ISegmentTargetResolver.Limit));
    }
}

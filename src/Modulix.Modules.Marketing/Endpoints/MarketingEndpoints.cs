using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Marketing.Contracts;
using Modulix.Modules.Marketing.Journeys;
using Modulix.Modules.Marketing.Segments;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Endpoints;

/// <summary>
/// Pazarlama uç noktaları (/api/marketing; ADR-0025). Liste, detay, oluşturma ve düzenleme kayıt boru hattından geçer. Durum, yayın sürümü ve hesaplama özeti
/// yalnızca eylem uç noktalarıyla (yayımla, yenile, arşivle, geri al) değişir; genel PUT bunları yok sayar. Sürüm yalnızca yayımla ile oluşur.
/// Alanı görme yetkisi olmayan kişi o alanla önizleme yapamaz, sayı alamaz. Tenant her istekte oturumdan çözülür. Uç noktalar modüldedir (ADR-0046);
/// grup host tarafından açılır.
/// </summary>
internal static class MarketingEndpoints
{
    private const string Prefix = "/api/marketing";

    /// <summary><paramref name="routes"/> host tarafından <c>/api/marketing</c> grubu olarak, oturum ve modül kontrolüyle sarılmış gelir (ADR-0046).</summary>
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup(string.Empty)
            .WithTags("Pazarlama");

        ResourceEndpoints.MapResource<SegmentDto, SaveSegmentRequest>(group, Prefix, "segments", MarketingModule.Entities.Segment,
            MarketingModule.Permissions.SegmentsRead, MarketingModule.Permissions.SegmentsWrite);
        ResourceEndpoints.MapResource<SegmentMemberDto, SaveSegmentMemberRequest>(group, Prefix, "segment-members", MarketingModule.Entities.SegmentMember,
            MarketingModule.Permissions.SegmentsRead, MarketingModule.Permissions.SegmentsWrite);
        ResourceEndpoints.MapResource<SegmentVersionDto, SaveSegmentVersionRequest>(group, Prefix, "segment-versions", MarketingModule.Entities.SegmentVersion,
            MarketingModule.Permissions.SegmentsRead, MarketingModule.Permissions.SegmentsPublish);

        ResourceEndpoints.MapResource<JourneyDto, SaveJourneyRequest>(group, Prefix, "journeys", MarketingModule.Entities.Journey,
            MarketingModule.Permissions.JourneysRead, MarketingModule.Permissions.JourneysWrite);
        ResourceEndpoints.MapResource<JourneyEnrollmentDto, SaveJourneyEnrollmentRequest>(group, Prefix, "journey-enrollments", MarketingModule.Entities.JourneyEnrollment,
            MarketingModule.Permissions.JourneysRead, MarketingModule.Permissions.JourneysWrite);

        // Segmentte kullanılabilir alanlar: çağıranın okuyabildikleri ve kullanamadıkları (nedeniyle).
        group.MapGet("/segment-fields", async (string target, ISegmentEngine engine, CancellationToken ct) =>
        {
            if (!TryTarget(target, out var parsed))
            {
                return InvalidTarget();
            }

            var catalog = await engine.CatalogAsync(parsed, ct);
            return Results.Ok(new SegmentFieldsResponse(
                [.. catalog.Fields.Select(f => new SegmentFieldDto(
                    f.Key, f.Label, f.Group, f.Target.ToString(), f.Type.ToString(),
                    [.. SegmentOperators.For(f.Type).Select(o => o.ToString().ToLowerInvariant())], f.Options, f.Hint))],
                [.. catalog.Unavailable.Select(u => new UnavailableSegmentFieldDto(u.Key, u.Label, u.Reason))]));
        }).RequirePermission(MarketingModule.Permissions.SegmentsRead);

        CampaignEndpoints.MapCampaignEndpoints(group);

        // Yolculuk durum geçişleri (ADR-0056): durum genel PUT ile yazılamaz; geçişler yayın iznine bağlıdır.
        var enrollments = group.MapGroup("/journey-enrollments");
        enrollments.MapPost("/{id:guid}/exit", async (Guid id, ExitJourneyEnrollmentRequest r, IJourneyEnrollments service, CancellationToken ct) =>
        {
            var result = await service.ExitAsync(id, r.Reason, r.Version, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<JourneyEnrollmentDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.JourneysWrite);

        enrollments.MapPost("/{id:guid}/response", async (Guid id, RegisterJourneyResponseRequest r, IJourneyEnrollments service, CancellationToken ct) =>
        {
            var result = await service.RegisterResponseAsync(id, r.Kind, r.Version, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<JourneyEnrollmentDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.ResponsesWrite);

        var journeys = group.MapGroup("/journeys");
        journeys.MapGet("/{id:guid}/report", async (Guid id, IJourneyReports reports, CancellationToken ct) =>
        {
            var result = await reports.ReportAsync(id, ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            var r = result.Value!;
            return Results.Ok(new JourneyReportDto(
                r.JourneyId, r.Enrolled, r.Active, r.Completed, r.Exited, [.. r.ExitReasons.Select(e => new JourneyExitReasonDto(e.Reason, e.Count))],
                new JourneyMessageTotalsDto(
                    r.Messages.Total, r.Messages.Accepted, r.Messages.Skipped, r.Messages.Failed, r.Messages.Unknown,
                    [.. r.Messages.SkipReasons.Select(s => new JourneySkipReasonDto(s.Code, s.Count))]),
                [.. r.Contents.Select(c => new JourneyContentRowDto(c.ContentId, c.Subject, c.Total, c.Accepted, c.Skipped, c.Failed, c.Unknown))],
                r.GeneratedAt,
                [.. (r.Steps ?? []).Select(s => new JourneyStepRowDto(s.StepId, s.ContentId, s.Subject, s.Total, s.Accepted, s.Skipped, s.Failed, s.Unknown))]));
        }).RequirePermission(MarketingModule.Permissions.ReportsRead);
        journeys.MapPost("/{id:guid}/publish", async (Guid id, JourneyActionRequest r, IJourneyService service, CancellationToken ct) =>
            JourneyRecord(await service.PublishAsync(id, r.Version, ct))).RequirePermission(MarketingModule.Permissions.JourneysPublish);
        journeys.MapPost("/{id:guid}/pause", async (Guid id, JourneyActionRequest r, IJourneyService service, CancellationToken ct) =>
            JourneyRecord(await service.PauseAsync(id, r.Version, ct))).RequirePermission(MarketingModule.Permissions.JourneysPublish);
        journeys.MapPost("/{id:guid}/resume", async (Guid id, JourneyActionRequest r, IJourneyService service, CancellationToken ct) =>
            JourneyRecord(await service.ResumeAsync(id, r.Version, ct))).RequirePermission(MarketingModule.Permissions.JourneysPublish);
        journeys.MapPost("/{id:guid}/archive", async (Guid id, JourneyActionRequest r, IJourneyService service, CancellationToken ct) =>
            JourneyRecord(await service.ArchiveAsync(id, r.Version, ct))).RequirePermission(MarketingModule.Permissions.JourneysPublish);

        var segments = group.MapGroup("/segments");

        // Önizleme hiçbir şey yazmaz; sayı alan yetkisi ve veri kapsamıyla hesaplanır, satırlar alıcı görüntüleme yetkisine bağlıdır.
        segments.MapPost("/preview", async (PreviewSegmentRequest r, ISegmentService service, CancellationToken ct) =>
        {
            var result = await service.PreviewAsync(r.Target ?? string.Empty, r.Condition?.ToJsonString(), r.Page, r.PageSize, ct);
            return Evaluation(result);
        }).RequirePermission(MarketingModule.Permissions.SegmentsRead);

        segments.MapPost("/{id:guid}/resolve-targets", async (Guid id, ISegmentTargetResolver resolver, CancellationToken ct) =>
        {
            var result = await resolver.ResolveAsync(id, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.SegmentsRead);

        segments.MapGet("/{id:guid}/members", async (Guid id, int? page, int? pageSize, ISegmentService service, CancellationToken ct) =>
            Evaluation(await service.MembersAsync(id, page ?? 1, pageSize ?? 25, ct))).RequirePermission(MarketingModule.Permissions.SegmentsRead);

        segments.MapPost("/{id:guid}/publish", async (Guid id, SegmentActionRequest r, ISegmentService service, CancellationToken ct) =>
            Record(await service.PublishAsync(id, r.Version, ct))).RequirePermission(MarketingModule.Permissions.SegmentsPublish);
        segments.MapPost("/{id:guid}/refresh", async (Guid id, ISegmentService service, CancellationToken ct) =>
            Record(await service.RefreshAsync(id, ct))).RequirePermission(MarketingModule.Permissions.SegmentsPublish);
        segments.MapPost("/{id:guid}/archive", async (Guid id, SegmentActionRequest r, ISegmentService service, CancellationToken ct) =>
            Record(await service.ArchiveAsync(id, r.Version, ct))).RequirePermission(MarketingModule.Permissions.SegmentsPublish);
        segments.MapPost("/{id:guid}/restore", async (Guid id, SegmentActionRequest r, ISegmentService service, CancellationToken ct) =>
            Record(await service.RestoreAsync(id, r.Version, ct))).RequirePermission(MarketingModule.Permissions.SegmentsPublish);
        segments.MapPost("/{id:guid}/copy", async (Guid id, CopySegmentRequest r, ISegmentService service, CancellationToken ct) =>
        {
            var result = await service.CopyAsync(id, r.Code ?? string.Empty, r.Name ?? string.Empty, ct);
            return result.IsSuccess
                ? Results.Created($"{Prefix}/segments/{result.Value!.Id}", ResourceEndpoints.ToDto<SegmentDto>(result.Value))
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.SegmentsWrite);
    }

    private static bool TryTarget(string? value, out SegmentTarget target)
    {
        target = default;
        return !string.IsNullOrWhiteSpace(value) && !char.IsDigit(value.Trim()[0])
            && Enum.TryParse(value.Trim(), ignoreCase: true, out target) && Enum.IsDefined(target);
    }

    private static IResult InvalidTarget() =>
        RecordProblems.ToProblem(new RecordError(
            RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, [new RecordFieldError("target", MarketingMessages.Endpoint.InvalidTarget)]));

    private static IResult Record(RecordResult<RecordData> result) =>
        result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<SegmentDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);

    private static IResult JourneyRecord(RecordResult<RecordData> result) =>
        result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<JourneyDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);

    private static IResult Evaluation(RecordResult<SegmentEvaluation> result) =>
        result.IsSuccess
            ? Results.Ok(new SegmentEvaluationDto(
                result.Value!.Count, [.. result.Value.Rows.Select(r => new SegmentRowDto(r.Id, r.Label))], result.Value.RowsHidden, result.Value.DurationMs))
            : RecordProblems.ToProblem(result.Error!);
}

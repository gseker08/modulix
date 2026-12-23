using System.Security.Claims;
using Modulix.Core.Announcements;
using Modulix.Core.Contracts.Localization;
using Modulix.Shared.Announcements;

namespace Modulix.Api.Platform;

/// <summary>Sistem duyurularının platform yönetimi (ADR-0073): /api/platform/system-announcements. Yazma Operasyon rolü ister.</summary>
public static class SystemAnnouncementEndpoints
{
    public static IEndpointRouteBuilder MapPlatformSystemAnnouncementEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/platform/system-announcements")
            .RequireAuthorization()
            .AddEndpointFilter<RequirePlatformAdministratorFilter>()
            .WithTags("Platform");

        group.MapGet("/", (SystemAnnouncementStatusDto? status, string? search, string? sort, int? page, int? pageSize, ISystemAnnouncementAdministration admin, CancellationToken ct) =>
            Run(async () =>
            {
                SystemAnnouncementAdminPage result = await admin.ListAsync((SystemAnnouncementStatus?)status, search, sort, page ?? 1, pageSize ?? 0, ct);
                return Results.Ok(new PlatformSystemAnnouncementPageResponse([.. result.Items.Select(ToDto)], result.Total, result.Page, result.PageSize));
            }));

        group.MapGet("/{id:guid}", (Guid id, ISystemAnnouncementAdministration admin, CancellationToken ct) =>
            Run(async () => Results.Ok(ToDto(await admin.GetAsync(id, ct)))));

        group.MapPost("/", (SaveSystemAnnouncementRequest request, ClaimsPrincipal user, ISystemAnnouncementAdministration admin, CancellationToken ct) =>
            Run(async () =>
            {
                SystemAnnouncementDetail created = await admin.CreateAsync(ToContent(request), PlatformEndpoints.UserId(user), ct);
                return Results.Created($"/api/platform/system-announcements/{created.Announcement.Id}", ToDto(created));
            }));

        group.MapPut("/{id:guid}", (Guid id, SaveSystemAnnouncementRequest request, ClaimsPrincipal user, ISystemAnnouncementAdministration admin, CancellationToken ct) =>
            Run(async () => Results.Ok(ToDto(await admin.UpdateAsync(id, ToContent(request), request.Version, PlatformEndpoints.UserId(user), ct)))));

        group.MapPost("/{id:guid}/publish", (Guid id, SystemAnnouncementVersionRequest request, ClaimsPrincipal user, ISystemAnnouncementAdministration admin, CancellationToken ct) =>
            Run(async () => Results.Ok(ToDto(await admin.PublishAsync(id, request.Version, PlatformEndpoints.UserId(user), ct)))));

        group.MapPost("/{id:guid}/withdraw", (Guid id, SystemAnnouncementVersionRequest request, ClaimsPrincipal user, ISystemAnnouncementAdministration admin, CancellationToken ct) =>
            Run(async () => Results.Ok(ToDto(await admin.WithdrawAsync(id, request.Version, PlatformEndpoints.UserId(user), ct)))));

        group.MapDelete("/{id:guid}", (Guid id, int? version, ClaimsPrincipal user, ISystemAnnouncementAdministration admin, CancellationToken ct) =>
            Run(async () =>
            {
                await admin.DeleteAsync(id, version, PlatformEndpoints.UserId(user), ct);
                return Results.NoContent();
            }));

        return app;
    }

    private static async Task<IResult> Run(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (SystemAnnouncementException ex)
        {
            return ex.Failure switch
            {
                SystemAnnouncementFailure.Invalid => LocalizedProblems.ValidationProblem(
                    ex.Errors.ToDictionary(e => e.Key, e => new[] { Message(e.Value) })),
                SystemAnnouncementFailure.NotFound =>
                    LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.SystemAnnouncements.NotFound),
                SystemAnnouncementFailure.VersionConflict => Conflict(HostMessages.SystemAnnouncements.VersionConflict),
                SystemAnnouncementFailure.NotDraft => Conflict(HostMessages.SystemAnnouncements.NotDraft),
                SystemAnnouncementFailure.NotPublished => Conflict(HostMessages.SystemAnnouncements.NotPublished),
                _ => Conflict(HostMessages.SystemAnnouncements.Withdrawn),
            };
        }
    }

    private static IResult Conflict(ServerMessage message) => LocalizedProblems.Problem(StatusCodes.Status409Conflict, message);

    private static ServerMessage Message(SystemAnnouncementError error) => error switch
    {
        SystemAnnouncementError.TitleRequired => HostMessages.SystemAnnouncements.TitleRequired,
        SystemAnnouncementError.TitleTooLong => HostMessages.SystemAnnouncements.TitleTooLong,
        SystemAnnouncementError.TitleInvalid => HostMessages.SystemAnnouncements.TitleInvalid,
        SystemAnnouncementError.BodyRequired => HostMessages.SystemAnnouncements.BodyRequired,
        SystemAnnouncementError.BodyTooLong => HostMessages.SystemAnnouncements.BodyTooLong,
        SystemAnnouncementError.KindInvalid => HostMessages.SystemAnnouncements.KindInvalid,
        SystemAnnouncementError.TargetKindInvalid => HostMessages.SystemAnnouncements.TargetKindInvalid,
        SystemAnnouncementError.AudienceInvalid => HostMessages.SystemAnnouncements.AudienceInvalid,
        SystemAnnouncementError.ModuleRequired => HostMessages.SystemAnnouncements.ModuleRequired,
        SystemAnnouncementError.ModuleUnknown => HostMessages.SystemAnnouncements.ModuleUnknown,
        SystemAnnouncementError.TargetsRequired => HostMessages.SystemAnnouncements.TargetsRequired,
        SystemAnnouncementError.TargetsUnknown => HostMessages.SystemAnnouncements.TargetsUnknown,
        SystemAnnouncementError.EndsBeforeStart => HostMessages.SystemAnnouncements.EndsBeforeStart,
        SystemAnnouncementError.EndsInPast => HostMessages.SystemAnnouncements.EndsInPast,
        SystemAnnouncementError.Locked => HostMessages.SystemAnnouncements.Locked,
        _ => HostMessages.SystemAnnouncements.VersionRequired,
    };

    private static SystemAnnouncementContent ToContent(SaveSystemAnnouncementRequest request) => new(
        request.Title,
        request.Body,
        (SystemAnnouncementKind)request.Kind,
        (SystemAnnouncementTargetKind)request.TargetKind,
        request.ModuleKey,
        request.TargetTenantIds ?? [],
        (SystemAnnouncementAudience)request.Audience,
        request.StartsAt,
        request.EndsAt,
        request.ShowBanner,
        request.IsDismissible,
        request.SendEmail);

    private static PlatformSystemAnnouncementDto ToDto(SystemAnnouncementDetail detail)
    {
        SystemAnnouncement a = detail.Announcement;
        return new PlatformSystemAnnouncementDto(
            a.Id, a.Title, a.Body, (SystemAnnouncementKindDto)a.Kind, (SystemAnnouncementTargetKindDto)a.TargetKind, a.ModuleKey,
            detail.TargetTenantIds, (SystemAnnouncementAudienceDto)a.Audience, a.StartsAt, a.EndsAt, a.ShowBanner, a.IsDismissible,
            a.SendEmail, (SystemAnnouncementStatusDto)a.Status, a.CreatedAt, a.PublishedAt, a.EmailQueuedAt, a.Version);
    }
}

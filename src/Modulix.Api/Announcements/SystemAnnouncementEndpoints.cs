using Modulix.Api.Tenancy;
using Modulix.Core.Announcements;
using Modulix.Core.Contracts.Authorization;
using Modulix.Shared.Access;
using Modulix.Shared.Announcements;

namespace Modulix.Api.Announcements;

/// <summary>
/// Firmaya görünen sistem duyuruları (ADR-0073): /api/system-announcements. Liste, ayrıntı ve "tümünü okundu say" yönetim izinlerinden
/// birini ister; bant, tek okundu ve kapatma her üyeye açıktır (yalnızca kendi satırı, görebildiği duyuru; yoksa 404).
/// </summary>
public static class SystemAnnouncementEndpoints
{
    public static IEndpointRouteBuilder MapSystemAnnouncementEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/system-announcements")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("SystemAnnouncements");
        string[] administration = [.. CoreAccess.AdministrationPermissions];

        // view=past: bitişi geçenler; aksi halde güncel.
        group.MapGet("/", async (string? view, string? sort, int? page, int? pageSize, ISystemAnnouncementInbox inbox, CancellationToken ct) =>
        {
            SystemAnnouncementInboxPage result = await inbox.ListAsync(
                string.Equals(view, "past", StringComparison.OrdinalIgnoreCase), sort, page ?? 1, pageSize ?? 0, ct);
            return Results.Ok(new SystemAnnouncementPageResponse(
                [.. result.Items.Select(i => new SystemAnnouncementListItemDto(
                    i.Announcement.Id, i.Announcement.Title, (SystemAnnouncementKindDto)i.Announcement.Kind,
                    i.Announcement.StartsAt!.Value, i.Announcement.EndsAt, i.IsRead))],
                result.Total, result.Page, result.PageSize, result.UnreadCount));
        }).RequireAnyPermission(administration);

        group.MapGet("/{id:guid}", async (Guid id, ISystemAnnouncementInbox inbox, CancellationToken ct) =>
            await inbox.GetAsync(id, ct) is { } item
                ? Results.Ok(new SystemAnnouncementDetailDto(
                    item.Announcement.Id, item.Announcement.Title, item.Announcement.Body, (SystemAnnouncementKindDto)item.Announcement.Kind,
                    item.Announcement.StartsAt!.Value, item.Announcement.EndsAt, item.IsRead))
                : NotFound())
            .RequireAnyPermission(administration);

        group.MapPost("/read-all", async (ISystemAnnouncementInbox inbox, CancellationToken ct) =>
        {
            await inbox.MarkAllReadAsync(ct);
            return Results.NoContent();
        }).RequireAnyPermission(administration);

        group.MapGet("/banner", async (ISystemAnnouncementInbox inbox, ICurrentAccess access, CancellationToken ct) =>
            Results.Ok((await inbox.BannerAsync(await IsAdministratorAsync(access, ct), ct))
                .Select(a => new SystemAnnouncementBannerDto(
                    a.Id, a.Title, a.Body, (SystemAnnouncementKindDto)a.Kind, a.StartsAt!.Value, a.EndsAt, a.IsDismissible))
                .ToList()));

        group.MapPost("/{id:guid}/read", async (Guid id, ISystemAnnouncementInbox inbox, ICurrentAccess access, CancellationToken ct) =>
            await inbox.MarkReadAsync(id, await IsAdministratorAsync(access, ct), ct) ? Results.NoContent() : NotFound());

        group.MapPost("/{id:guid}/dismiss", async (Guid id, ISystemAnnouncementInbox inbox, ICurrentAccess access, CancellationToken ct) =>
            await inbox.DismissAsync(id, await IsAdministratorAsync(access, ct), ct) switch
            {
                SystemAnnouncementDismissal.Done => Results.NoContent(),
                SystemAnnouncementDismissal.NotDismissible =>
                    LocalizedProblems.Problem(StatusCodes.Status400BadRequest, HostMessages.SystemAnnouncements.NotDismissible),
                _ => NotFound(),
            });

        return app;
    }

    private static async Task<bool> IsAdministratorAsync(ICurrentAccess access, CancellationToken cancellationToken)
    {
        IReadOnlySet<string> granted = await access.GetPermissionsAsync(cancellationToken);
        return CoreAccess.AdministrationPermissions.Any(granted.Contains);
    }

    private static IResult NotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.SystemAnnouncements.NotFound);
}

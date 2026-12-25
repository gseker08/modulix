using System.Text;
using Modulix.Api.Access;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Settings;
using Modulix.Core.Teams;
using Modulix.Shared.Users;

namespace Modulix.Api.Users;

/// <summary>Ekipler (Y8). Ekip ataması kullanıcı yönetiminin parçasıdır: <c>core.users.manage</c> ister.</summary>
public static class TeamEndpoints
{
    public static IEndpointRouteBuilder MapTeamEndpoints(this IEndpointRouteBuilder app)
    {
        var teams = app.MapGroup("/api/teams")
            .RequireAuthorization()
            .RequirePermission(CoreModule.Permissions.ManageUsers)
            .WithTags("Teams");
        teams.MapGet("/", async (ITeamService service, CancellationToken ct) => Results.Ok((await service.ListAsync(ct)).Select(ToDto).ToList()));
        teams.MapGet("/export", ExportAsync);
        teams.MapGet("/{teamId:guid}", async (Guid teamId, ITeamService service, CancellationToken ct) =>
            await service.GetAsync(teamId, ct) is { } team ? Results.Ok(ToDto(team)) : TeamNotFound());
        teams.MapPost("/", (SaveTeamRequest request, ITeamService service, CancellationToken ct) => RunAsync(async () =>
        {
            var team = await service.CreateAsync(request.Name, request.Description, ct);
            return Results.Created($"/api/teams/{team.Id}", ToDto(team));
        }));
        teams.MapPut("/{teamId:guid}", (Guid teamId, SaveTeamRequest request, ITeamService service, CancellationToken ct) => RunAsync(async () =>
            await service.UpdateAsync(teamId, request.Name, request.Description, ct) is { } team ? Results.Ok(ToDto(team)) : TeamNotFound()));
        teams.MapDelete("/{teamId:guid}", (Guid teamId, ITeamService service, CancellationToken ct) => RunAsync(async () =>
            await service.DeleteAsync(teamId, ct) ? Results.NoContent() : TeamNotFound()));
        teams.MapPut("/{teamId:guid}/members", (Guid teamId, SetTeamMembersRequest request, ITeamService service, IMembershipScope scope, CancellationToken ct) => RunAsync(async () =>
        {
            // Ekip üyeliği "ekibinin kayıtları" kapsamında kayıt görünürlüğünü etkiler (ADR-0026): yönetici olmayan işlemi yapan,
            // kapsamı dışındaki kullanıcıları ekibe ekleyemez ya da ekipten çıkaramaz.
            var wanted = (request.MembershipIds ?? []).ToHashSet();
            if (await service.GetAsync(teamId, ct) is { } current)
            {
                var changed = wanted.Except(current.Members.Select(m => m.MembershipId))
                    .Concat(current.Members.Select(m => m.MembershipId).Where(id => !wanted.Contains(id)));
                foreach (var id in changed)
                {
                    if (!await scope.CanManageAsync(id, ct))
                    {
                        throw new ArgumentException("Kapsamınız dışındaki kullanıcıların ekip üyeliğini değiştiremezsiniz.", "membershipIds");
                    }
                }
            }

            return await service.SetMembersAsync(teamId, wanted, ct) is { } team ? Results.Ok(ToDto(team)) : TeamNotFound();
        }));

        // Ekibe atanmış roller (ekip rolleri, ADR-0068): ekibin her üyesi rolün izinlerini ve kapsamını alır.
        // Ekip servisi yönetilemeyen ekibi "yok" sayar (ADR-0026); rol uçları da aynı denetimden geçer.
        teams.MapGet("/{teamId:guid}/roles", async (Guid teamId, ITeamService service, IRoleService roles, CancellationToken ct) =>
            await service.GetAsync(teamId, ct) is not null && await roles.GetTeamRolesAsync(teamId, ct) is { } list ? Results.Ok(list.Select(ToDto).ToList()) : TeamNotFound());
        teams.MapPut("/{teamId:guid}/roles", (Guid teamId, SetTeamRolesRequest request, ITeamService service, IRoleService roles, ITenantContextAccessor tenant, CancellationToken ct) => RunAsync(async () =>
            await service.GetAsync(teamId, ct) is not null && await roles.SetTeamRolesAsync(teamId, request.RoleIds ?? [], ct, tenant.Current!.MembershipId) is { } list
                ? Results.Ok(list.Select(ToDto).ToList())
                : TeamNotFound()));

        // Kullanıcı ayrıntısındaki "Ekipler".
        var membership = app.MapGroup("/api/users/{membershipId:guid}/teams")
            .RequireAuthorization()
            .RequirePermission(CoreModule.Permissions.ManageUsers)
            .WithTags("Teams");
        // Kapsam dışı üyelik (başka bayinin kullanıcısı) başka tenant'ınki gibi "bulunamadı" döner (ADR-0026).
        membership.MapGet("/", async (Guid membershipId, ITeamService service, IMembershipScope scope, CancellationToken ct) =>
            await scope.CanManageAsync(membershipId, ct) && await service.GetMembershipTeamsAsync(membershipId, ct) is { } list
                ? Results.Ok(list.Select(ToDto).ToList())
                : UserNotFound());
        membership.MapPut("/", (Guid membershipId, SetMembershipTeamsRequest request, ITeamService service, IMembershipScope scope, CancellationToken ct) => RunAsync(async () =>
            await scope.CanManageAsync(membershipId, ct) && await service.SetMembershipTeamsAsync(membershipId, request.TeamIds ?? [], ct)
                ? Results.NoContent()
                : UserNotFound()));

        membership.MapPut("/primary", (Guid membershipId, SetPrimaryTeamRequest request, ITeamService service, IMembershipScope scope, CancellationToken ct) => RunAsync(async () =>
            await scope.CanManageAsync(membershipId, ct) && await service.SetPrimaryTeamAsync(membershipId, request.TeamId, ct)
                ? Results.NoContent()
                : UserNotFound()));

        return app;
    }

    /// <summary>CSV: ad, açıklama, üye sayısı (ekip listesindeki sütunlar); dışa aktarma denetim kaydına yazılır.</summary>
    private static async Task<IResult> ExportAsync(ITeamService service, ITenantSettings settings, IRecordExportAudit exportAudit, ILocalizer localizer, CancellationToken ct)
    {
        IReadOnlyList<TeamSummary> teams = await service.ListAsync(ct);
        var csv = new StringBuilder();
        csv.Append(AdminCsv.Row(
        [
            await localizer.TextAsync("common.field.name", ct),
            await localizer.TextAsync("common.field.description", ct),
            await localizer.TextAsync("admin.teams.csv.memberCount", ct),
        ]));
        foreach (TeamSummary team in teams)
        {
            csv.Append(AdminCsv.Row([team.Name, team.Description, team.MemberCount.ToString(System.Globalization.CultureInfo.InvariantCulture)]));
        }

        TimeZoneInfo zone = RegionalTime.Find(await settings.GetValueAsync(CoreModule.SettingKeys.TimeZone, ct));
        await exportAudit.RecordAsync(CoreModule.AuditedEntityKeys.Team, teams.Count, null, null, ct);
        return AdminCsv.File(csv.ToString(), FormattableString.Invariant($"ekipler-{RegionalTime.ToLocal(DateTimeOffset.UtcNow, zone):yyyy-MM-dd}.csv"));
    }

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (UserEndpoints.ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static TeamDto ToDto(TeamSummary team) => new(team.Id, team.Name, team.Description, team.MemberCount, team.IsPrimary, ToRoleDtos(team.Roles), team.BusinessUnitId, team.IsDepartmentDefault);

    private static TeamDetailDto ToDto(TeamDetail team) => new(
        team.Id,
        team.Name,
        team.Description,
        team.Members.Select(m => new TeamMemberDto(m.MembershipId, m.UserId, m.DisplayName, m.Email)).ToList(),
        ToRoleDtos(team.Roles),
        team.BusinessUnitId,
        team.IsDepartmentDefault);

    private static IReadOnlyList<TeamRoleRefDto> ToRoleDtos(IReadOnlyList<TeamRoleRef>? roles) =>
        [.. (roles ?? []).Select(r => new TeamRoleRefDto(r.Id, r.Name))];

    private static TeamRoleDto ToDto(TeamRoleAssignment role) => new(role.RoleId, role.RoleName, (Shared.Access.RecordScope)role.Scope);

    private static IResult TeamNotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.User.TeamNotFound);

    // Başka tenant'ın üyeliği de "bulunamadı" döner; varlığı belli edilmez.
    private static IResult UserNotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.User.NotFound);
}

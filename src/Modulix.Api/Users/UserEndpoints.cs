using System.Globalization;
using System.Text;
using Modulix.Api.Access;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Settings;
using Modulix.Shared.Users;

namespace Modulix.Api.Users;

/// <summary>
/// Kullanıcı yönetimi (Y2): /api/users. Hepsi aktif tenant ve <c>core.users.manage</c> ister. Kimlik üyelik
/// kimliğidir; başka tenant'ın üyeliği 404 döner. Kurallar <see cref="IUserAdministration"/>'dadır.
/// </summary>
public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var users = app.MapGroup("/api/users")
            .RequireAuthorization()
            .RequirePermission(CoreModule.Permissions.ManageUsers)
            .WithTags("Users");

        users.MapGet("/", ListAsync);
        users.MapGet("/export", ExportAsync);
        users.MapGet("/{membershipId:guid}", GetAsync);
        users.MapPost("/invitations", InviteAsync);
        users.MapPost("/{membershipId:guid}/invitation/resend", (Guid membershipId, HttpContext http, IUserAdministration admin, CancellationToken ct) =>
            Run(() => admin.ResendInvitationAsync(membershipId, PublicUrl.Resolve(http), ct)));
        users.MapDelete("/{membershipId:guid}/invitation", (Guid membershipId, IUserAdministration admin, CancellationToken ct) =>
            Run(() => admin.CancelInvitationAsync(membershipId, ct)));
        users.MapPost("/{membershipId:guid}/disable", DisableAsync);
        users.MapPost("/{membershipId:guid}/make-administrator", MakeAdministratorAsync);
        users.MapGet("/{membershipId:guid}/owned-records", GetOwnedRecordsAsync);
        users.MapGet("/{membershipId:guid}/access", GetAccessAsync);
        users.MapPost("/{membershipId:guid}/transfer-records", TransferRecordsAsync);
        users.MapPost("/{membershipId:guid}/enable", (Guid membershipId, IUserAdministration admin, CancellationToken ct) =>
            Run(() => admin.EnableAsync(membershipId, ct)));
        users.MapPost("/{membershipId:guid}/password-reset", (Guid membershipId, HttpContext http, IUserAdministration admin, CancellationToken ct) =>
            Run(() => admin.SendPasswordResetAsync(membershipId, PublicUrl.Resolve(http), ct)));
        users.MapPost("/{membershipId:guid}/close-sessions", (Guid membershipId, IUserAdministration admin, CancellationToken ct) =>
            Run(() => admin.CloseSessionsAsync(membershipId, ct)));
        users.MapPut("/{membershipId:guid}/manager", SetManagerAsync);
        users.MapPut("/{membershipId:guid}/position", SetPositionAsync);
        users.MapGet("/{membershipId:guid}/reports", GetReportsAsync);
        users.MapPost("/{membershipId:guid}/unlock", (Guid membershipId, IUserAdministration admin, CancellationToken ct) =>
            Run(() => admin.UnlockAsync(membershipId, ct)));

        return app;
    }

    private static async Task<IResult> ListAsync(
        string? search, UserStatus? status, Guid? roleId, bool? twoFactor, Guid? businessUnitId, string? sort, int? page, int? pageSize, IUserAdministration admin, CancellationToken ct)
    {
        // Başlığa göre sıralama (ADR-0036): yalnızca bilinen anahtarlar kabul edilir.
        if (!string.IsNullOrEmpty(sort) && !UserSortKeys.All.Contains(sort))
        {
            return LocalizedProblems.ValidationProblem("sort", ServerMessages.Validation.InvalidSort, StatusCodes.Status422UnprocessableEntity);
        }

        var result = await admin.ListAsync(
            new UserQuery(search, (MembershipStatus?)status, roleId, page ?? 1, pageSize ?? 25)
            {
                TwoFactorEnabled = twoFactor,
                BusinessUnitId = businessUnitId,
                Sort = sort,
            }, ct);
        return Results.Ok(new UserPageResponse(result.Items.Select(ToDto).ToList(), result.Page, result.PageSize, result.TotalCount));
    }

    /// <summary>
    /// CSV: ad, e-posta, departman, doğrudan roller, durum, son giriş, devralınan roller. Liste ile aynı süzgeç, kapsam ve sıralama (<see cref="IUserAdministration.ExportAsync"/>);
    /// sayfalama yoktur. Dışa aktarma denetim kaydına yazılır.
    /// </summary>
    private static async Task<IResult> ExportAsync(
        string? search, UserStatus? status, Guid? roleId, bool? twoFactor, Guid? businessUnitId, string? sort,
        IUserAdministration admin, ITenantSettings settings, IRecordExportAudit exportAudit, ILocalizer localizer, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(sort) && !UserSortKeys.All.Contains(sort))
        {
            return LocalizedProblems.ValidationProblem("sort", ServerMessages.Validation.InvalidSort, StatusCodes.Status422UnprocessableEntity);
        }

        UserPage result = await admin.ExportAsync(
            new UserQuery(search, (MembershipStatus?)status, roleId, 1, AdminCsv.RowLimit)
            {
                TwoFactorEnabled = twoFactor,
                BusinessUnitId = businessUnitId,
                Sort = sort,
            }, AdminCsv.RowLimit, ct);
        if (result.TotalCount > AdminCsv.RowLimit)
        {
            return LocalizedProblems.Problem(StatusCodes.Status400BadRequest, HostMessages.User.ExportLimit(AdminCsv.RowLimit));
        }

        TimeZoneInfo zone = RegionalTime.Find(await settings.GetValueAsync(CoreModule.SettingKeys.TimeZone, ct));
        var csv = new StringBuilder();
        csv.Append(AdminCsv.Row(
        [
            await localizer.TextAsync("common.field.name", ct),
            await localizer.TextAsync("common.field.email", ct),
            await localizer.TextAsync("admin.unit", ct),
            await localizer.TextAsync("admin.teams.col.roles", ct),
            await localizer.TextAsync("common.field.status", ct),
            await localizer.TextAsync("admin.users.col.lastSignIn", ct),
            await localizer.TextAsync("admin.users.col.inheritedRoles", ct),
        ]));
        // Devralınan rolün kaynak etiketi: "Rol (Departman: X)"; görülemeyen departmanın adı yerine genel etiket.
        var sourceLabels = new Dictionary<RoleSourceKind, string>
        {
            [RoleSourceKind.Department] = await localizer.TextAsync("admin.access.viaUnit", ct),
            [RoleSourceKind.Team] = await localizer.TextAsync("admin.access.viaTeam", ct),
            [RoleSourceKind.DepartmentTeam] = await localizer.TextAsync("admin.access.viaDepartmentTeam", ct),
        };
        var hiddenUnit = await localizer.TextAsync("admin.access.viaParentUnit", ct);
        string SourceLabel(InheritedRole role) => role.SourceName is { } name
            ? string.Format(CultureInfo.InvariantCulture, sourceLabels[role.Source], name)
            : hiddenUnit;
        var statuses = new Dictionary<MembershipStatus, string>
        {
            [MembershipStatus.Active] = await localizer.TextAsync("admin.user-status.active", ct),
            [MembershipStatus.Disabled] = await localizer.TextAsync("admin.user-status.disabled", ct),
            [MembershipStatus.Invited] = await localizer.TextAsync("admin.user-status.invited", ct),
        };
        foreach (TenantUser user in result.Items)
        {
            csv.Append(AdminCsv.Row(
            [
                user.DisplayName,
                user.Email,
                user.BusinessUnitName,
                string.Join(", ", user.Roles.Select(r => r.Name)),
                statuses.GetValueOrDefault(user.Status) ?? user.Status.ToString(),
                user.LastSignInAt is { } last
                    ? RegionalTime.ToLocal(last, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    : null,
                string.Join(", ", user.InheritedRoles.Select(r => $"{r.Name} ({SourceLabel(r)})")),
            ]));
        }

        var filters = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(search))
        {
            filters["search"] = search;
        }

        if (status is { } statusFilter)
        {
            filters["status"] = statusFilter.ToString();
        }

        if (roleId is { } roleFilter)
        {
            filters["roleId"] = roleFilter.ToString();
        }

        if (twoFactor is { } twoFactorFilter)
        {
            filters["twoFactor"] = twoFactorFilter ? "true" : "false";
        }

        if (businessUnitId is { } unitFilter)
        {
            filters["businessUnitId"] = unitFilter.ToString();
        }

        await exportAudit.RecordAsync(CoreModule.AuditedEntityKeys.Membership, result.Items.Count, filters, null, ct);
        return AdminCsv.File(csv.ToString(), FormattableString.Invariant($"kullanicilar-{RegionalTime.ToLocal(DateTimeOffset.UtcNow, zone):yyyy-MM-dd}.csv"));
    }

    /// <summary>
    /// "Yönetici yap": gövde isteğe bağlıdır (gerekçe, en çok 500 karakter) ve <see cref="DisableAsync"/> gibi elle okunur.
    /// Kullanıcı zaten yöneticiyse hiçbir şey değişmez (<c>changed: false</c>).
    /// </summary>
    private static async Task<IResult> MakeAdministratorAsync(Guid membershipId, HttpRequest http, IUserAdministration admin, CancellationToken ct)
    {
        MakeAdministratorRequest? request = null;
        if (http.HasJsonContentType())
        {
            try
            {
                request = await http.ReadFromJsonAsync<MakeAdministratorRequest>(ct);
            }
            catch (System.Text.Json.JsonException)
            {
                return LocalizedProblems.Problem(StatusCodes.Status400BadRequest, HostMessages.User.BodyUnreadable);
            }
        }

        try
        {
            return Results.Ok(new MakeAdministratorResponse(await admin.MakeAdministratorAsync(membershipId, request?.Reason, ct)));
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>Doğrudan yöneticiyi atar ya da kaldırır (ADR-0070); doğrulama hataları 422, başka tenant'ın üyeliği 404 döner.</summary>
    private static async Task<IResult> SetManagerAsync(
        Guid membershipId, SetManagerRequest request, IManagerAssignmentService managers, CancellationToken ct)
    {
        try
        {
            ManagerAssignmentResult result = await managers.SetAsync(membershipId, request.ManagerMembershipId, ct);
            const string field = "managerMembershipId";
            return result switch
            {
                ManagerAssignmentResult.Ok => Results.NoContent(),
                ManagerAssignmentResult.MembershipNotFound => NotFound(),
                ManagerAssignmentResult.ManagerNotFound => Unprocessable(field, HostMessages.User.ManagerNotFound),
                ManagerAssignmentResult.Self => Unprocessable(field, HostMessages.User.ManagerSelf),
                ManagerAssignmentResult.Cycle => Unprocessable(field, HostMessages.User.ManagerCycle),
                ManagerAssignmentResult.ManagerInactive => Unprocessable(field, HostMessages.User.ManagerInactive),
                ManagerAssignmentResult.ElevationDenied => LocalizedProblems.Problem(StatusCodes.Status403Forbidden, HostMessages.User.ManagerElevation),
                ManagerAssignmentResult.Conflict => LocalizedProblems.Problem(StatusCodes.Status409Conflict, HostMessages.User.ManagerConflict),
                _ => Unprocessable(field, HostMessages.User.ManagerSubjectInactive),
            };
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>Pozisyonu atar ya da kaldırır (ADR-0071); eşleşme <see cref="PositionEndpoints.ToProblem"/>'dadır.</summary>
    private static async Task<IResult> SetPositionAsync(
        Guid membershipId, SetPositionRequest request, IPositionAssignmentService positions, CancellationToken ct)
    {
        try
        {
            PositionAssignmentResult result = await positions.SetAsync(membershipId, request.PositionId, ct);
            return result == PositionAssignmentResult.Ok ? Results.NoContent() : PositionEndpoints.ToProblem(result);
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> GetReportsAsync(Guid membershipId, IManagerAssignmentService managers, CancellationToken ct) =>
        await managers.GetReportsAsync(membershipId, ct) is { } reports
            ? Results.Ok(reports.Select(r => new ManagerReportDto(r.MembershipId, r.DisplayName, r.Email, (UserStatus)r.Status)).ToList())
            : NotFound();

    private static IResult Unprocessable(string field, ServerMessage message) =>
        LocalizedProblems.ValidationProblem(field, message, StatusCodes.Status422UnprocessableEntity);

    private static async Task<IResult> GetAsync(Guid membershipId, IUserAdministration admin, CancellationToken ct) =>
        await admin.GetAsync(membershipId, ct) is { } user ? Results.Ok(ToDto(user)) : NotFound();

    /// <summary>
    /// Gövde isteğe bağlıdır (kayıtları devralacak üye) ve elle okunur: gövde parametresi içerik türü olmayan isteği
    /// uç noktaya hiç ulaştırmaz (Accepts meta verisi de öyle).
    /// </summary>
    private static async Task<IResult> DisableAsync(Guid membershipId, HttpRequest http, IUserAdministration admin, CancellationToken ct)
    {
        DisableUserRequest? request = null;
        if (http.HasJsonContentType())
        {
            try
            {
                request = await http.ReadFromJsonAsync<DisableUserRequest>(ct);
            }
            catch (System.Text.Json.JsonException)
            {
                return LocalizedProblems.Problem(StatusCodes.Status400BadRequest, HostMessages.User.BodyUnreadable);
            }
        }

        return await Run(() => admin.DisableAsync(membershipId, request?.TransferToMembershipId, ct));
    }

    private static async Task<IResult> GetOwnedRecordsAsync(Guid membershipId, IUserAdministration admin, CancellationToken ct)
    {
        try
        {
            var owned = await admin.GetOwnedRecordsAsync(membershipId, ct);
            return Results.Ok(owned.Select(o => new OwnedRecordsDto(o.EntityKey, o.Label, o.Count)).ToList());
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>"Bu kullanıcı neye erişebilir": geçerli izinler, veren rollerle; matris için açık modüllerin izinleri.</summary>
    private static async Task<IResult> GetAccessAsync(
        Guid membershipId, IUserAdministration admin, ModuleCatalog catalog, ICurrentAccess access, IRequestLanguage language, ITextCatalog texts,
        CancellationToken ct)
    {
        try
        {
            var result = await admin.GetAccessAsync(membershipId, ct);
            return Results.Ok(new UserAccessDto(
                result.IsAdministrator,
                await AccessEndpoints.AssignablePermissionsAsync(catalog, access, language, texts, ct),
                result.Permissions.Select(p => new PermissionGrantDto(p.Key, p.GrantedBy.Select(r => new UserRoleDto(r.Id, r.Name, r.IsSystem, r.ViaBusinessUnit, (Shared.Users.UserRoleSourceKind)r.Source, r.SourceName)).ToList())).ToList(),
                (Shared.Access.RecordScope)result.Scope,
                result.Teams,
                result.BusinessUnit,
                result.Scopes.Select(s => (Shared.Access.RecordScope)s).ToList(),
                result.Roles.Select(r => new UserRoleSourceDto(
                    r.Id, r.Name, r.IsSystem, (Shared.Access.RecordScope)r.Scope, r.ViaBusinessUnit, (Shared.Users.UserRoleSourceKind)r.Source, r.SourceName)).ToList()));
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> TransferRecordsAsync(
        Guid membershipId, TransferRecordsRequest request, IUserAdministration admin, CancellationToken ct)
    {
        try
        {
            return Results.Ok(new TransferRecordsResponse(await admin.TransferRecordsAsync(membershipId, request.ToMembershipId, ct)));
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> InviteAsync(InviteUserRequest request, HttpContext http, IUserAdministration admin, CancellationToken ct)
    {
        try
        {
            var result = await admin.InviteAsync(
                new UserInvitation(request.Email, request.DisplayName, request.RoleIds ?? [], PublicUrl.Resolve(http))
                {
                    BusinessUnitId = request.BusinessUnitId,
                }, ct);
            return Results.Created($"/api/users/{result.User.MembershipId}", new InviteUserResponse(ToDto(result.User), result.ExistingAccount));
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>Durum değiştiren işlemler: başarıda 204, kural ihlalinde sorun ayrıntısı.</summary>
    internal static async Task<IResult> Run(Func<Task> action)
    {
        try
        {
            await action();
            return Results.NoContent();
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>Kullanıcı yönetimi hatalarının HTTP karşılığı; mesaj başlıktadır (arayüz başlığı gösterir).</summary>
    internal static IResult? ToProblem(Exception exception) => exception switch
    {
        UserAdministrationException { Error: UserAdministrationError.NotFound } => NotFound(),
        UserAdministrationException { Error: UserAdministrationError.AdministratorRequired } ex =>
            Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message, detail: ex.Message),
        UserAdministrationException { Error: UserAdministrationError.PermissionDenied } ex =>
            Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message, detail: ex.Message),
        UserAdministrationException { Error: UserAdministrationError.TooManyRequests } ex =>
            Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: ex.Message),
        UserAdministrationException ex => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message),
        RoleConflictException ex => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message),
        CompanyConflictException ex => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message),
        BusinessUnitConflictException ex => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message),
        ArgumentException ex => LocalizedProblems.ValidationProblem(
            new Dictionary<string, ServerMessage[]> { [ex.ParamName ?? string.Empty] = [FieldMessage(ex)] },
            StatusCodes.Status400BadRequest,
            HostMessages.User.FixFields),
        _ => null,
    };

    internal static UserDto ToDto(TenantUser user) => new(
        user.MembershipId,
        user.UserId,
        user.DisplayName,
        user.Email,
        (UserStatus)user.Status,
        user.Roles.Select(r => new UserRoleDto(r.Id, r.Name, r.IsSystem)).ToList(),
        user.CreatedAt,
        user.InvitedAt,
        user.LastSignInAt,
        user.IsLockedOut,
        user.IsCurrentUser,
        user.TwoFactorEnabled,
        user.BusinessUnitName,
        user.ManagerMembershipId,
        user.ManagerName,
        user.PositionId,
        user.PositionName,
        [.. user.InheritedRoles.Select(r => new InheritedRoleDto(r.Id, r.Name, (Shared.Users.UserRoleSourceKind)r.Source, r.SourceName))]);

    // ArgumentException.Message sonuna " (Parameter 'x')" ekler; kullanıcıya yalnızca asıl mesaj gösterilir.
    private static string FieldMessage(ArgumentException ex) =>
        ex.ParamName is { } name ? ex.Message.Replace($" (Parameter '{name}')", string.Empty) : ex.Message;

    // Başka tenant'ın üyeliği de "bulunamadı" döner; varlığı belli edilmez.
    private static IResult NotFound() =>
        LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.User.NotFound);
}

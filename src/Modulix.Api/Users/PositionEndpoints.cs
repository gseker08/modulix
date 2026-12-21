using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Shared.Users;

namespace Modulix.Api.Users;

/// <summary>
/// Pozisyon ağacı (ADR-0071): /api/positions. Hepsi <c>core.users.manage</c> ister (okuma dahil; kullanıcı ve ekip uçlarıyla aynı kalıp).
/// Kurallar <see cref="IPositionService"/> ve <see cref="IPositionAssignmentService"/>'dedir; burada yalnızca HTTP eşleşmesi vardır.
/// </summary>
public static class PositionEndpoints
{
    public static IEndpointRouteBuilder MapPositionEndpoints(this IEndpointRouteBuilder app)
    {
        var positions = app.MapGroup("/api/positions")
            .RequireAuthorization()
            .RequirePermission(CoreModule.Permissions.ManageUsers)
            .WithTags("Positions");

        positions.MapGet("/", ListAsync);
        positions.MapPost("/", CreateAsync);
        positions.MapPut("/{id:guid}", UpdateAsync);
        positions.MapDelete("/{id:guid}", DeleteAsync);
        positions.MapGet("/{id:guid}/members", GetMembersAsync);

        return app;
    }

    private static async Task<IResult> ListAsync(IPositionService service, CancellationToken ct) =>
        Results.Ok((await service.ListAsync(ct)).Select(ToDto).ToList());

    private static async Task<IResult> CreateAsync(Shared.Users.SavePositionRequest request, IPositionService service, CancellationToken ct)
    {
        PositionResult result = await service.CreateAsync(ToCore(request), ct);
        return result is { Status: PositionStatus.Ok, Position: { } created }
            ? Results.Created($"/api/positions/{created.Id}", ToDto(created))
            : ToProblem(result.Status);
    }

    private static async Task<IResult> UpdateAsync(Guid id, Shared.Users.SavePositionRequest request, IPositionService service, CancellationToken ct)
    {
        PositionResult result = await service.UpdateAsync(id, ToCore(request), ct);
        return result is { Status: PositionStatus.Ok, Position: { } updated } ? Results.Ok(ToDto(updated)) : ToProblem(result.Status);
    }

    private static async Task<IResult> DeleteAsync(Guid id, IPositionService service, CancellationToken ct)
    {
        PositionResult result = await service.DeleteAsync(id, ct);
        return result.Status == PositionStatus.Ok ? Results.NoContent() : ToProblem(result.Status);
    }

    private static async Task<IResult> GetMembersAsync(Guid id, IPositionService service, CancellationToken ct) =>
        await service.GetMembersAsync(id, ct) is { } members
            ? Results.Ok(members.Select(m => new Shared.Users.PositionMemberDto(m.MembershipId, m.DisplayName, m.Email, (UserStatus)m.Status)).ToList())
            : ToProblem(PositionStatus.NotFound);

    private static Core.Organization.SavePositionRequest ToCore(Shared.Users.SavePositionRequest request) =>
        new(request.Name, request.ParentPositionId, request.IsActive, request.Version);

    private static Shared.Users.PositionDto ToDto(Core.Organization.PositionDto position) =>
        new(position.Id, position.ParentPositionId, position.Name, position.IsActive, position.MemberCount, position.Version);

    /// <summary>Pozisyon işleminin HTTP karşılığı (başarı hariç).</summary>
    internal static IResult ToProblem(PositionStatus status) => status switch
    {
        PositionStatus.NotFound => Problem(StatusCodes.Status404NotFound, HostMessages.Position.NotFound),
        PositionStatus.ElevationDenied => Problem(StatusCodes.Status403Forbidden, HostMessages.Position.Elevation),
        PositionStatus.NameConflict => Problem(StatusCodes.Status409Conflict, HostMessages.Position.NameConflict),
        PositionStatus.VersionConflict => Problem(StatusCodes.Status409Conflict, HostMessages.Position.VersionConflict),
        PositionStatus.NonEmpty => Problem(StatusCodes.Status409Conflict, HostMessages.Position.NonEmpty),
        PositionStatus.SerializationConflict => Problem(StatusCodes.Status409Conflict, HostMessages.Position.Conflict),
        PositionStatus.ParentNotFound => Unprocessable("parentPositionId", HostMessages.Position.ParentNotFound),
        PositionStatus.SelfParent => Unprocessable("parentPositionId", HostMessages.Position.SelfParent),
        PositionStatus.Cycle => Unprocessable("parentPositionId", HostMessages.Position.Cycle),
        PositionStatus.InvalidName => Unprocessable("name", HostMessages.Position.InvalidName),
        PositionStatus.Limit => Unprocessable("name", HostMessages.Position.Limit),
        _ => Problem(StatusCodes.Status409Conflict, HostMessages.Position.Conflict),
    };

    /// <summary>Pozisyon atamasının HTTP karşılığı (başarı hariç).</summary>
    internal static IResult ToProblem(PositionAssignmentResult result) => result switch
    {
        PositionAssignmentResult.MembershipNotFound => Problem(StatusCodes.Status404NotFound, HostMessages.User.MembershipNotFound),
        PositionAssignmentResult.PositionNotFound => Problem(StatusCodes.Status404NotFound, HostMessages.Position.NotFound),
        PositionAssignmentResult.ElevationDenied => Problem(StatusCodes.Status403Forbidden, HostMessages.Position.Elevation),
        PositionAssignmentResult.SubjectInactive => Unprocessable("positionId", HostMessages.Position.SubjectInactive),
        PositionAssignmentResult.SupportMembership => Unprocessable("positionId", HostMessages.Position.SupportMembership),
        PositionAssignmentResult.PositionInactive => Unprocessable("positionId", HostMessages.Position.PositionInactive),
        _ => Problem(StatusCodes.Status409Conflict, HostMessages.Position.Conflict),
    };

    private static IResult Problem(int status, ServerMessage message) => LocalizedProblems.Problem(status, message);

    private static IResult Unprocessable(string field, ServerMessage message) =>
        LocalizedProblems.ValidationProblem(field, message, StatusCodes.Status422UnprocessableEntity);
}

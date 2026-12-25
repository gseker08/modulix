using System.Text.Json;
using Modulix.Api.Tenancy;
using Modulix.Core.Ai;
using Modulix.Core.Hosting;
using Modulix.Infrastructure.Ai;
using Modulix.Shared.Ai;

namespace Modulix.Api.Account;

/// <summary>
/// Yapay zekâ önerisi uçları (ADR-0047 dilim 4): /api/account/ai-proposals. Yalnızca çerezli oturum (erişim anahtarı <c>/api/mcp</c> dışında
/// geçmez) ve aktif firma; kişi yalnızca kendi önerisini görür, onaylar, reddeder (başkasınınki 404). Öneri oluşturan uç yoktur.
/// </summary>
public static class AiProposalEndpoints
{
    public static IEndpointRouteBuilder MapAiProposalEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder proposals = app.MapGroup("/api/account/ai-proposals")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Account");
        proposals.MapGet("/", ListAsync);
        proposals.MapGet("/{id:guid}", GetAsync);
        proposals.MapPost("/{id:guid}/approve", ApproveAsync);
        proposals.MapPost("/{id:guid}/reject", RejectAsync);
        return app;
    }

    private static async Task<IResult> ListAsync(HttpContext http, AiProposalService service, TimeProvider time, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        IReadOnlyList<AiProposal> list = await service.ListAsync(ct);
        return Results.Ok(list.Select(p => ToDto(p, time.GetUtcNow())).ToList());
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext http, AiProposalService service, TimeProvider time, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return ToResult(await service.GetAsync(id, ct), time.GetUtcNow());
    }

    private static async Task<IResult> ApproveAsync(
        Guid id, AiProposalDecisionRequest request, AiProposalService service, TimeProvider time, CancellationToken ct) =>
        ToResult(await service.ApproveAsync(id, Version(request), ct), time.GetUtcNow());

    private static async Task<IResult> RejectAsync(
        Guid id, AiProposalDecisionRequest request, AiProposalService service, TimeProvider time, CancellationToken ct) =>
        ToResult(await service.RejectAsync(id, Version(request), ct), time.GetUtcNow());

    // Bozuk sürüm hiçbir satırla eşleşmez: "öneri değişti" döner.
    private static byte[] Version(AiProposalDecisionRequest request)
    {
        var buffer = new byte[16];
        return Convert.TryFromBase64String(request.Version ?? string.Empty, buffer, out int written) ? buffer[..written] : [];
    }

    private static IResult ToResult(AiProposalResult result, DateTimeOffset now)
    {
        if (result.Error is not { } error)
        {
            return Results.Ok(ToDto(result.Proposal!, now));
        }

        var (status, message) = error switch
        {
            AiProposalError.NotFound => (StatusCodes.Status404NotFound, HostMessages.Account.ProposalNotFound),
            AiProposalError.Disabled => (StatusCodes.Status409Conflict, HostMessages.Account.ProposalDisabled),
            AiProposalError.Forbidden => (StatusCodes.Status403Forbidden, HostMessages.Account.ProposalForbidden),
            AiProposalError.Invalid => (StatusCodes.Status422UnprocessableEntity, HostMessages.Account.ProposalInvalid),
            AiProposalError.LimitReached => (StatusCodes.Status409Conflict, HostMessages.Account.ProposalLimit),
            AiProposalError.Expired => (StatusCodes.Status409Conflict, HostMessages.Account.ProposalExpired),
            AiProposalError.KeyRevoked => (StatusCodes.Status409Conflict, HostMessages.Account.ProposalKeyRevoked),
            AiProposalError.AlreadyDecided => (StatusCodes.Status409Conflict, HostMessages.Account.ProposalDecided),
            _ => (StatusCodes.Status409Conflict, HostMessages.Account.ProposalChanged),
        };
        var extensions = new Dictionary<string, object?> { ["code"] = error.ToString() };
        if (result.Reason is { } reason)
        {
            extensions["reason"] = reason;
        }

        return LocalizedProblems.Problem(status, message, extensions: extensions);
    }

    private static AiProposalDto ToDto(AiProposal p, DateTimeOffset now) => new(
        p.Id, p.ActionKey, p.TargetEntityKey, p.TargetRecordId,
        JsonSerializer.Deserialize<List<AiProposalChangeDto>>(p.PlanJson, JsonSerializerOptions.Web) ?? [],
        // Yarıda kalan öneri süresi dolsa da "süresi doldu" görünmez: iş yapılmış olabilir.
        p.IsOpen && p.ExpiresAt <= now
            ? p.Status == AiProposalStatus.Applying ? nameof(AiProposalStatus.Unknown) : "Expired"
            : p.Status.ToString(),
        p.CreatedAt, p.ExpiresAt, p.DecidedAt, p.ResultEntityKey, p.ResultRecordId, p.ResultNote, Convert.ToBase64String(p.RowVersion));
}

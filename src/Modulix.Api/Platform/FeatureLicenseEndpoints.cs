using System.Security.Claims;
using Modulix.Core.Platform;
using Modulix.Shared.Platform;

namespace Modulix.Api.Platform;

/// <summary>
/// Firma bölüm lisansı (ADR-0062 dilim 2): /api/platform/tenants/{id}/features. Okuma her platform rolüne, yazma
/// <see cref="PlatformAccessRules"/> tablosundaki role açıktır. Firma tarafında karşılığı yoktur: firma lisansı yalnızca etkin sonuç olarak görür.
/// </summary>
public static class FeatureLicenseEndpoints
{
    public static IEndpointRouteBuilder MapPlatformFeatureLicenseEndpoints(this IEndpointRouteBuilder app)
    {
        var platform = app.MapGroup("/api/platform")
            .RequireAuthorization()
            .AddEndpointFilter<RequirePlatformAdministratorFilter>()
            .WithTags("Platform");

        platform.MapGet("/tenants/{tenantId:guid}/features", (Guid tenantId, IFeatureLicenseAdministration licenses, CancellationToken ct) =>
            Run(async () => Results.Ok(ToDto(await licenses.GetAsync(tenantId, ct)))));

        platform.MapPut("/tenants/{tenantId:guid}/features/{featureKey}", (
            Guid tenantId, string featureKey, SetFeatureLicenseRequest request, ClaimsPrincipal user, IFeatureLicenseAdministration licenses, CancellationToken ct) =>
            Run(async () =>
            {
                await licenses.SetAsync(tenantId, featureKey, request.Allow, request.Reason, PlatformEndpoints.UserId(user), ct);
                return Results.NoContent();
            }));

        platform.MapPost("/tenants/{tenantId:guid}/features/{featureKey}/revoke", (
            Guid tenantId, string featureKey, RevokeFeatureLicenseRequest request, ClaimsPrincipal user, IFeatureLicenseAdministration licenses, CancellationToken ct) =>
            Run(async () =>
            {
                await licenses.RevokeAsync(tenantId, featureKey, request.Reason, PlatformEndpoints.UserId(user), ct);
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
        catch (Exception ex) when (PlatformEndpoints.ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static TenantFeatureLicenseResponse ToDto(TenantFeatureLicenseOverview overview) => new(
        overview.PlanKey,
        overview.PlanName,
        [.. overview.Features.Select(f => new TenantFeatureLicenseDto(
            f.FeatureKey, f.ModuleKey, f.Name, f.PlanAllows, f.OverrideAllow, f.OverrideReason, f.OverrideCreatedAt, f.Licensed))]);
}

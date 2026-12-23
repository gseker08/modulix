using Modulix.Api.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Shared.Jobs;

namespace Modulix.Api.Jobs;

/// <summary>
/// Sistem işleri uç noktaları: /api/system-jobs. Okuma <c>core.jobs.read</c> ya da <c>core.jobs.manage</c> (yönetim okumayı içerir), yazma
/// (duraklat, sürdür, şimdi çalıştır, geçmişi temizle) <c>core.jobs.manage</c> ister. Tenant yalnızca oturumdan gelir; yol, gövde ya da
/// başlıktaki tenant bilgisi dikkate alınmaz. Hata gövdesinde <c>code</c> istemcinin ayırt edeceği kısa koddur.
/// </summary>
public static class SystemJobsEndpoints
{
    private const string CsvContentType = "text/csv; charset=utf-8";

    public static IEndpointRouteBuilder MapSystemJobsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/system-jobs")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("SystemJobs");

        group.MapGet("", (
            string? q, string? module, string? status, string? sort, int? page, int? pageSize, SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(await service.ListAsync(q, module, status, sort, page, pageSize, ct))))
            .RequireAnyPermission(CoreModule.Permissions.ReadJobs, CoreModule.Permissions.ManageJobs);

        group.MapGet("/runs", (
            string? job, string? result, DateTimeOffset? from, DateTimeOffset? to, int? page, int? pageSize, SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(await service.ListRunsAsync(job, result, from, to, page, pageSize, ct))))
            .RequireAnyPermission(CoreModule.Permissions.ReadJobs, CoreModule.Permissions.ManageJobs);

        group.MapGet("/runs.csv", (
            string? job, string? result, DateTimeOffset? from, DateTimeOffset? to, SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () => Results.File(
                await service.ExportRunsCsvAsync(job, result, from, to, ct), CsvContentType, $"sistem-isleri-gecmisi-{DateTime.UtcNow:yyyy-MM-dd}.csv")))
            .RequireAnyPermission(CoreModule.Permissions.ReadJobs, CoreModule.Permissions.ManageJobs);

        group.MapGet("/pending", (SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(await service.ListPendingAsync(ct))))
            .RequireAnyPermission(CoreModule.Permissions.ReadJobs, CoreModule.Permissions.ManageJobs);

        group.MapPost("/{key}/pause", (string key, SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(await service.PauseAsync(key, ct))))
            .RequirePermission(CoreModule.Permissions.ManageJobs);

        group.MapPost("/{key}/resume", (string key, SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(await service.ResumeAsync(key, ct))))
            .RequirePermission(CoreModule.Permissions.ManageJobs);

        group.MapPost("/{key}/run", (string key, SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () =>
            {
                SystemJobRunResultDto result = await service.RunNowAsync(key, ct);
                return result.Accepted ? Results.Json(result, statusCode: StatusCodes.Status202Accepted) : Results.Ok(result);
            }))
            .RequirePermission(CoreModule.Permissions.ManageJobs);

        group.MapDelete("/runs", (SystemJobsService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(new ClearJobHistoryResultDto(await service.ClearHistoryAsync(ct)))))
            .RequirePermission(CoreModule.Permissions.ManageJobs);

        return app;
    }

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (SystemJobsProblemException ex)
        {
            return LocalizedProblems.Problem(ex.Status, ex.Localized, extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
        }
    }
}

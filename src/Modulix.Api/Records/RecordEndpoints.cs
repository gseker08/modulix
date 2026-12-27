using System.Text.Json.Nodes;
using Modulix.Api.Audit;
using Modulix.Api.Localization;
using Modulix.Api.Tenancy;
using Modulix.Core.Audit;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Core.Localization;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Shared.Records;

namespace Modulix.Api.Records;

/// <summary>
/// Genel kayıt uç noktaları. Her istek kayıt boru hattından geçer; uç nokta yalnızca HTTP'ye çevirir.
/// Metadata tabanlı form ve listeler (E6-E7) bu uç noktaları kullanır.
/// </summary>
public static class RecordEndpoints
{
    public const int HistoryPageSize = 20;

    public static IEndpointRouteBuilder MapRecordEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/records/{entityKey}")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Records");

        group.MapGet("", async (string entityKey, int? page, int? pageSize, string? search, HttpRequest http, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            var result = await pipeline.QueryAsync(new RecordQuery(entityKey, page ?? 1, pageSize ?? 50, search, FiltersFrom(http)), ct);
            return result.IsSuccess
                ? Results.Ok(new RecordPageResponse(
                    result.Value!.Items.Select(ToResponse).ToList(), result.Value.Page, result.Value.PageSize, result.Value.TotalCount))
                : ToProblem(result.Error!);
        });

        // İzin verilen yazma işlemleri (arayüz düğmeleri): yazmaz, salt okunur lisansta da çalışır. Okunamayan ve olmayan kayıt yanıtta yoktur.
        group.MapGet("/allowed", async (string entityKey, string[]? ids, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            var parsed = new List<Guid>();
            foreach (string text in (ids ?? []).SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            {
                if (!Guid.TryParse(text, out Guid id))
                {
                    return ToProblem(new RecordError(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                        [new RecordFieldError("ids", ServerMessages.Validation.InvalidFilterValue)]));
                }

                parsed.Add(id);
            }

            var result = await pipeline.GetAllowedAsync(entityKey, parsed, ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(a => new RecordAllowedDto(a.Id, a.CanUpdate, a.CanDelete)).ToList())
                : ToProblem(result.Error!);
        });

        group.MapGet("/{id:guid}", async (string entityKey, Guid id, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            var result = await pipeline.GetAsync(new RecordRef(entityKey, id), ct);
            return result.IsSuccess ? Results.Ok(ToResponse(result.Value!)) : ToProblem(result.Error!);
        }).AuditsRecordView();

        // Kayıt geçmişi (Y5b): kaydı görebilen herkes görür; core.audit.read gerekmez. Kayıt önce boru hattından
        // okunur, böylece izin, modül ve kaydın varlığı aynı kurallarla denetlenir.
        group.MapGet("/{id:guid}/history", async (string entityKey, Guid id, int? page, IRecordPipeline pipeline, IAuditLog log, CancellationToken ct) =>
        {
            var record = new RecordRef(entityKey, id);
            var readable = await pipeline.GetAsync(record, ct);
            if (!readable.IsSuccess)
            {
                return ToProblem(readable.Error!);
            }

            var history = await log.GetRecordHistoryAsync(record, page ?? 1, HistoryPageSize, ct);
            return Results.Ok(AuditEndpoints.ToResponse(history));
        });

        group.MapPost("", async (string entityKey, RecordWriteRequest request, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            var result = await pipeline.CreateAsync(new RecordCommand(entityKey, null, request.Values ?? new JsonObject()), ct);
            return result.IsSuccess
                ? Results.Created($"/api/records/{entityKey}/{result.Value!.Id}", ToResponse(result.Value))
                : ToProblem(result.Error!);
        }).AddEndpointFilter(RefuseReadOnlyModuleAsync);

        group.MapPut("/{id:guid}", async (string entityKey, Guid id, RecordWriteRequest request, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            if (request.Version is null)
            {
                return VersionRequired();
            }

            var result = await pipeline.UpdateAsync(
                new RecordCommand(entityKey, id, request.Values ?? new JsonObject(), request.Version), ct);
            return result.IsSuccess ? Results.Ok(ToResponse(result.Value!)) : ToProblem(result.Error!);
        }).AddEndpointFilter(RefuseReadOnlyModuleAsync);

        group.MapDelete("/{id:guid}", async (string entityKey, Guid id, long? version, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            if (version is null)
            {
                return VersionRequired();
            }

            var result = await pipeline.DeleteAsync(new RecordRef(entityKey, id), version, ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result.Error!);
        }).AddEndpointFilter(RefuseReadOnlyModuleAsync);

        return app;
    }

    /// <summary>
    /// Bu grup türden bağımsızdır, <c>RequireModule</c> süzgecinden geçmez; yazma uçları kayıt türünün modülünü burada sorar.
    /// Lisans süresi ve ek süresi biten modül salt okunurdur (ADR-0028): yazma 403 döner, okuma sürer. Kapalı modül ve bilinmeyen
    /// tür kayıt boru hattına bırakılır (aynı hata iletileri).
    /// </summary>
    private static async ValueTask<object?> RefuseReadOnlyModuleAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;
        IServiceProvider services = http.RequestServices;
        if (http.GetRouteValue("entityKey") is string entityKey
            && services.GetRequiredService<IRecordStoreRegistry>().Find(entityKey) is { } store
            && services.GetRequiredService<ITenantContextAccessor>().Current is { } tenant)
        {
            if (await RecordPipeline.IsModuleReadOnlyAsync(services.GetRequiredService<IModuleLicense>(), tenant.TenantId, store, http.RequestAborted))
            {
                return LocalizedProblems.Problem(
                    StatusCodes.Status403Forbidden, ServerMessages.Access.ForbiddenTitle,
                    ServerMessages.Access.ModuleReadOnly(AccessKeys.ModuleOf(store.FeatureKey)));
            }
        }

        return await next(context);
    }

    /// <summary>Sayfa ve arama dışındaki sorgu parametreleri filtredir (ör. ?companyId=...); boş değerler yok sayılır.</summary>
    /// <summary>Uygulama <see cref="RecordRequests"/>'tedir (modül uç noktalarıyla ortak, ADR-0046); host içi çağrılar için bırakıldı.</summary>
    internal static IReadOnlyDictionary<string, string>? FiltersFrom(HttpRequest http) => RecordRequests.FiltersFrom(http);

    /// <summary>Uygulama <see cref="RecordRequests"/>'tedir; host içi çağrılar için bırakıldı.</summary>
    internal static IResult VersionRequired() => RecordRequests.VersionRequired();

    private static RecordResponse ToResponse(RecordData data) => new(data.EntityKey, data.Id, data.Version, data.Values);

    /// <summary>Uygulama <see cref="RecordProblems"/>'tedir (modül uç noktalarıyla ortak, ADR-0046); host içi çağrılar için bırakıldı.</summary>
    internal static IResult ToProblem(RecordError error) => RecordProblems.ToProblem(error);
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Hosting;

/// <summary>Uç noktanın okuma denetimine girdiği; <see cref="EntityKey"/> boşsa tür rotadaki <c>entityKey</c>'dir.</summary>
public sealed record RecordViewAuditMetadata(string? EntityKey);

/// <summary>
/// Tek kayıt veren GET uçlarının okuma denetimi (ADR-0074). Yalnız 200 yanıtında yazılır (404 ve 403 yazmaz); kayıt kimliği rotadaki
/// <c>id</c>'dir. Modül uç noktası <c>/{id:guid}</c> ya da <c>/{id:guid}/detail</c> rotasıyla kayıt veriyorsa bunu eklemek zorundadır
/// (mimari testi denetler).
/// </summary>
public static class RecordViewAuditEndpoints
{
    public static TBuilder AuditsRecordView<TBuilder>(this TBuilder builder, string entityKey)
        where TBuilder : IEndpointConventionBuilder => builder.Add(entityKey, _ => entityKey);

    /// <summary>Genel kayıt ucu: tür rotadaki <c>entityKey</c> parametresinden alınır.</summary>
    public static TBuilder AuditsRecordView<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.Add(null, http => http.Request.RouteValues["entityKey"]?.ToString());

    private static TBuilder Add<TBuilder>(this TBuilder builder, string? declared, Func<HttpContext, string?> entityKeyOf)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new RecordViewAuditMetadata(declared));
        return builder.AddEndpointFilter(async (context, next) =>
        {
            object? result = await next(context);
            HttpContext http = context.HttpContext;
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK }
                && entityKeyOf(http) is { } entityKey
                && Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out Guid id))
            {
                await http.RequestServices.GetRequiredService<IRecordViewAudit>()
                    .RecordAsync(entityKey, id, ExecutionSource.Api, http.RequestAborted);
            }

            return result;
        });
    }
}

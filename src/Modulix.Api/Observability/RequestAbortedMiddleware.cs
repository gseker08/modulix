using Microsoft.Data.SqlClient;

namespace Modulix.Api.Observability;

/// <summary>
/// İstemci isteği iptal ettiğinde (sayfadan çıkma, sekme kapatma) süren veritabanı ya da G/Ç işlemi <see cref="OperationCanceledException"/>
/// ya da istemci taraflı SqlException (Number 0: "Operation cancelled by user", kopan bağlantı) fırlatır. Bu bir sunucu hatası değildir: yalnızca Debug düzeyinde günlüğe yazılır,
/// yanıt başlamadıysa 499 döner. İptal edilmemiş isteklerin istisnalarına, iptalle açıklanamayan türlere (ör. NullReferenceException) ve
/// sunucunun döndürdüğü veritabanı hatalarına (kısıt ihlali, kilitlenme, zaman aşımı) dokunulmaz: onlar gerçek hata olarak yükselmeye devam eder.
/// </summary>
public sealed class RequestAbortedMiddleware(RequestDelegate next, ILogger<RequestAbortedMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception) when (context.RequestAborted.IsCancellationRequested && IsCancellationSideEffect(exception))
        {
            logger.LogDebug(exception, "İstek istemci tarafından iptal edildi.");
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        }
    }

    /// <summary>İptalin doğal sonucu olan türler: iptal istisnası, yarıda kesilen veritabanı komutu/bağlantısı ve kopan G/Ç.</summary>
    private static bool IsCancellationSideEffect(Exception exception) =>
        IsAbortSignature(exception) || (exception.InnerException is { } inner && IsAbortSignature(inner));

    private static bool IsAbortSignature(Exception exception) =>
        exception is OperationCanceledException or IOException or SqlException { Number: 0 };
}

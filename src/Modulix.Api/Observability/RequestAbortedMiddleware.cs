namespace Modulix.Api.Observability;

/// <summary>
/// İstemci isteği iptal ettiğinde (sayfadan çıkma, sekme kapatma) süren veritabanı ya da G/Ç işlemi <see cref="OperationCanceledException"/>
/// ya da SqlException ("Operation cancelled by user") fırlatır. Bu bir sunucu hatası değildir: yalnızca Debug düzeyinde günlüğe yazılır,
/// yanıt başlamadıysa 499 döner. İptal edilmemiş isteklerin istisnalarına dokunulmaz.
/// </summary>
public sealed class RequestAbortedMiddleware(RequestDelegate next, ILogger<RequestAbortedMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception) when (context.RequestAborted.IsCancellationRequested)
        {
            logger.LogDebug(exception, "İstek istemci tarafından iptal edildi.");
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        }
    }
}

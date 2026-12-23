using Microsoft.Data.SqlClient;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;

namespace Modulix.Api.Observability;

/// <summary>
/// SQL Server bir isteği kilit çakışmasında kurban seçerse (hata 1205) işlem geri alınmıştır ve hiçbir şey yazılmamıştır; kullanıcı
/// ham sunucu hatası (500) yerine "tekrar deneyin" çakışması (409, <c>server.record.busy</c>) alır. Çeviri yalnızca istek sınırında
/// yapılır: arka plan işleri ve olay işleyicileri hatayı olduğu gibi görür ve kendi yeniden deneme kurallarını uygular (bir çakışma
/// sonucunu "zaten yapılmış" sayan çağıranlar kilit çakışmasını yutmasın diye kayıt boru hattında sonuca çevrilmez).
/// </summary>
public sealed class DeadlockConflictMiddleware(RequestDelegate next, ILogger<DeadlockConflictMiddleware> logger)
{
    private const int DeadlockVictim = 1205;

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception) when (IsDeadlockVictim(exception) && !context.Response.HasStarted && context.Request.Path.StartsWithSegments("/api"))
        {
            logger.LogWarning(exception, "İstek kilit çakışmasında kurban seçildi; 409 döndü.");
            await RecordProblems.ToProblem(new RecordError(RecordErrorCode.Conflict, ServerMessages.Record.Busy)).ExecuteAsync(context);
        }
    }

    // EF iç hatayı sarabildiği için (DbUpdateException, InvalidOperationException) iç hatalar da denetlenir.
    public static bool IsDeadlockVictim(Exception exception)
    {
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqlException { Number: DeadlockVictim })
            {
                return true;
            }
        }

        return false;
    }
}

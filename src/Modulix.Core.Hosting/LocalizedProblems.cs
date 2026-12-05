using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Hosting;

/// <summary>
/// Çevrilen problem ayrıntıları (ADR-0034 §6). Uç nokta süzgeçleri ve <c>ToProblem</c> gibi durumsuz yardımcılar sonucu
/// eşzamanlı döndürür; dil yalnızca yanıt yazılırken, isteğin <see cref="ILocalizer"/>'ıyla çözülür. Host ve modül uç noktaları
/// aynı yardımcıyı kullanır (ADR-0046).
/// </summary>
public static class LocalizedProblems
{
    /// <summary><see cref="Results.Problem(string?, string?, int?, string?, string?, IDictionary{string, object?}?)"/>, başlık ve ayrıntı isteğin dilinde.</summary>
    public static IResult Problem(int statusCode, ServerMessage title, ServerMessage? detail = null, IDictionary<string, object?>? extensions = null) =>
        new LocalizedProblem(statusCode, title, detail, extensions);

    /// <summary>
    /// <see cref="Results.ValidationProblem(IDictionary{string, string[]}, string?, string?, int?, string?, string?, IDictionary{string, object?}?)"/>;
    /// alan iletileri ve (verilirse) başlık isteğin dilinde. Alan adları ve yanıt biçimi dile göre değişmez.
    /// </summary>
    public static IResult ValidationProblem(
        IReadOnlyDictionary<string, ServerMessage[]> errors,
        int statusCode = StatusCodes.Status400BadRequest,
        ServerMessage? title = null,
        IDictionary<string, object?>? extensions = null) =>
        new LocalizedValidationProblem(errors, statusCode, title, extensions);

    /// <summary>Tek alanlı doğrulama hatası: <c>{ [field] = [message] }</c>.</summary>
    public static IResult ValidationProblem(string field, ServerMessage message, int statusCode = StatusCodes.Status400BadRequest) =>
        ValidationProblem(new Dictionary<string, ServerMessage[]> { [field] = [message] }, statusCode);

    private sealed class LocalizedValidationProblem(
        IReadOnlyDictionary<string, ServerMessage[]> errors,
        int statusCode,
        ServerMessage? title,
        IDictionary<string, object?>? extensions) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var localizer = httpContext.RequestServices.GetRequiredService<ILocalizer>();
            var cancellationToken = httpContext.RequestAborted;
            Dictionary<string, string[]> translated = new(errors.Count);
            foreach ((string field, ServerMessage[] messages) in errors)
            {
                string[] texts = new string[messages.Length];
                for (int i = 0; i < messages.Length; i++)
                {
                    texts[i] = await localizer.TextAsync(messages[i], cancellationToken);
                }

                translated[field] = texts;
            }

            await Results.ValidationProblem(
                    translated,
                    title: title is null ? null : await localizer.TextAsync(title, cancellationToken),
                    statusCode: statusCode,
                    extensions: extensions)
                .ExecuteAsync(httpContext);
        }
    }

    private sealed class LocalizedProblem(int statusCode, ServerMessage title, ServerMessage? detail, IDictionary<string, object?>? extensions) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var localizer = httpContext.RequestServices.GetRequiredService<ILocalizer>();
            var cancellationToken = httpContext.RequestAborted;
            await Results.Problem(
                    statusCode: statusCode,
                    title: await localizer.TextAsync(title, cancellationToken),
                    detail: detail is null ? null : await localizer.TextAsync(detail, cancellationToken),
                    extensions: extensions)
                .ExecuteAsync(httpContext);
        }
    }
}

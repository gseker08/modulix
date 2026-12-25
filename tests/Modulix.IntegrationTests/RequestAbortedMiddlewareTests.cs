using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Modulix.Api.Observability;

namespace Modulix.IntegrationTests;

/// <summary>
/// İstemcinin iptal ettiği isteğin iptal kaynaklı istisnası yutulur (499); iptal edilmemiş isteğinki ve iptalle açıklanamayan
/// istisna aynen yükselir. Veritabanı istemez.
/// </summary>
public sealed class RequestAbortedMiddlewareTests
{
    [Fact]
    public async Task A_cancellation_on_an_aborted_request_becomes_499()
    {
        DefaultHttpContext context = new() { RequestAborted = new CancellationToken(canceled: true) };

        await Middleware(new OperationCanceledException()).InvokeAsync(context);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task A_broken_connection_on_an_aborted_request_becomes_499()
    {
        DefaultHttpContext context = new() { RequestAborted = new CancellationToken(canceled: true) };

        await Middleware(new InvalidOperationException("Sarmalanmış", new IOException("Bağlantı koptu."))).InvokeAsync(context);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task An_unrelated_exception_on_an_aborted_request_is_rethrown()
    {
        DefaultHttpContext context = new() { RequestAborted = new CancellationToken(canceled: true) };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Middleware(new InvalidOperationException("Gerçek hata.")).InvokeAsync(context));
    }

    [Fact]
    public async Task An_exception_on_a_live_request_is_rethrown()
    {
        DefaultHttpContext context = new();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Middleware(new OperationCanceledException()).InvokeAsync(context));
    }

    private static RequestAbortedMiddleware Middleware(Exception exception) =>
        new(_ => throw exception, NullLogger<RequestAbortedMiddleware>.Instance);
}

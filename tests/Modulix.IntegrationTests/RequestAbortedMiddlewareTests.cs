using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Modulix.Api.Observability;

namespace Modulix.IntegrationTests;

/// <summary>İstemcinin iptal ettiği isteğin istisnası yutulur (499); iptal edilmemiş isteğinki aynen yükselir. Veritabanı istemez.</summary>
public sealed class RequestAbortedMiddlewareTests
{
    [Fact]
    public async Task An_exception_on_an_aborted_request_becomes_499()
    {
        var context = new DefaultHttpContext { RequestAborted = new CancellationToken(canceled: true) };

        await Middleware().InvokeAsync(context);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task An_exception_on_a_live_request_is_rethrown()
    {
        var context = new DefaultHttpContext();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Middleware().InvokeAsync(context));
    }

    private static RequestAbortedMiddleware Middleware() =>
        new(_ => throw new InvalidOperationException("Operation cancelled by user."), NullLogger<RequestAbortedMiddleware>.Instance);
}

using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modulix.Api.Observability;
using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// İstemcinin iptal ettiği isteğin iptal kaynaklı istisnası yutulur (499); iptal edilmemiş isteğinki ve iptalle açıklanamayan
/// istisna aynen yükselir. Gerçek SQL hatası gereken testler SQL Server ister.
/// </summary>
public sealed class RequestAbortedMiddlewareTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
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

    [Fact]
    public async Task A_database_error_without_an_abort_signature_on_an_aborted_request_is_rethrown()
    {
        DefaultHttpContext context = new() { RequestAborted = new CancellationToken(canceled: true) };

        await Assert.ThrowsAsync<ServerError>(() => Middleware(new ServerError()).InvokeAsync(context));
    }

    [Fact]
    public async Task A_cancelled_sql_command_on_an_aborted_request_becomes_499()
    {
        SqlException cancelled = await SqlErrorAsync("WAITFOR DELAY '00:00:30'", TimeSpan.FromMilliseconds(500));
        DefaultHttpContext context = new() { RequestAborted = new CancellationToken(canceled: true) };

        await Middleware(cancelled).InvokeAsync(context);

        Assert.Equal(0, cancelled.Number);
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task A_sql_server_error_on_an_aborted_request_is_rethrown()
    {
        SqlException failure = await SqlErrorAsync("RAISERROR('sunucu hatası', 16, 1)", null);
        DefaultHttpContext context = new() { RequestAborted = new CancellationToken(canceled: true) };

        await Assert.ThrowsAsync<SqlException>(() => Middleware(failure).InvokeAsync(context));
    }

    // Gerçek SqlException yalnız sürücüden alınır; tablo gerekmez.
    private async Task<SqlException> SqlErrorAsync(string sql, TimeSpan? cancelAfter)
    {
        await using SqlConnection connection = new(factory.Services.GetRequiredService<ModulixDatabaseOptions>().AppConnectionString);
        await connection.OpenAsync();
        await using SqlCommand command = new(sql, connection);
        using CancellationTokenSource source = new();
        if (cancelAfter is { } delay)
        {
            source.CancelAfter(delay);
        }

        return await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(source.Token));
    }

    private sealed class ServerError : DbException;

    private static RequestAbortedMiddleware Middleware(Exception exception) =>
        new(_ => throw exception, NullLogger<RequestAbortedMiddleware>.Instance);
}

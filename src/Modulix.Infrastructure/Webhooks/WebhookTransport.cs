using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Modulix.Core.Webhooks;

namespace Modulix.Infrastructure.Webhooks;

/// <summary>
/// Giden webhook HTTP taşıyıcısı (ADR-0064). İç ağ engeli bağlantı anında uygulanır: ad her bağlantıda yeniden çözülür, adreslerden biri bile
/// engelli aralıktaysa (<see cref="WebhookRules.IsBlocked"/>) bağlantı kurulmaz; bağlantı denetlenen adrese yapılır (DNS yeniden bağlama
/// saldırısına karşı). Yönlendirme izlenmez (3xx başarısızdır), vekil sunucu kullanılmaz, yanıt gövdesi okunmaz.
/// </summary>
internal sealed class HttpWebhookTransport : IWebhookTransport, IDisposable
{
    private readonly HttpClient client;

    public HttpWebhookTransport()
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = ConnectAsync,
        };
        client = new HttpClient(handler) { Timeout = WebhookRules.Timeout };
    }

    public async Task<(int? StatusCode, string? Error)> PostAsync(
        Uri url, IReadOnlyDictionary<string, string> headers, string body, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach ((string name, string value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            int code = (int)response.StatusCode;
            return (code, code is >= 300 and < 400 ? $"HTTP {code} (yönlendirme izlenmez)" : null);
        }
        catch (BlockedAddressException)
        {
            return (null, "Adres yerel ya da özel bir ağa çözülüyor; gönderilmedi.");
        }
        catch (HttpRequestException ex) when (ex.InnerException is BlockedAddressException)
        {
            return (null, "Adres yerel ya da özel bir ağa çözülüyor; gönderilmedi.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "Zaman aşımı.");
        }
        catch (HttpRequestException ex)
        {
            return (null, ex.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "Ad çözülemedi.",
                HttpRequestError.ConnectionError => "Bağlantı kurulamadı.",
                HttpRequestError.SecureConnectionError => "TLS bağlantısı kurulamadı.",
                _ => "İstek gönderilemedi.",
            });
        }
    }

    public void Dispose() => client.Dispose();

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        string host = context.DnsEndPoint.Host;
        IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(WebhookRules.IsBlocked))
        {
            throw new BlockedAddressException();
        }

        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class BlockedAddressException() : IOException("Engelli hedef adresi.");
}

/// <summary>Uç nokta sırrını Data Protection ile şifreler; anahtar halkası bütün örneklerde ortaktır (veritabanında).</summary>
internal sealed class WebhookSecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("Modulix.Webhooks.Secret.v1");

    public string Protect(string secret) => protector.Protect(secret);

    /// <returns>Çözülemezse (anahtar kaybı) null.</returns>
    public string? TryUnprotect(string protectedSecret)
    {
        try
        {
            return protector.Unprotect(protectedSecret);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}

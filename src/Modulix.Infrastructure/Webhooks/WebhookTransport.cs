using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Modulix.Core.Webhooks;

namespace Modulix.Infrastructure.Webhooks;

/// <summary>
/// Giden webhook HTTP taşıyıcısı (ADR-0064). İç ağ engeli bağlantı anında uygulanır: ad her bağlantıda yeniden çözülür, adreslerden biri bile
/// engelli aralıktaysa (<see cref="WebhookRules.IsBlocked"/>) bağlantı kurulmaz; bağlantı denetlenen adrese yapılır (DNS yeniden bağlama
/// saldırısına karşı). Yönlendirme izlenmez (3xx başarısızdır), yanıt gövdesi okunmaz.
/// <para>
/// Çıkış vekili (<c>Webhooks:ProxyUrl</c>, dilim 3): ayarlıysa istekler vekil üzerinden gider. Bağlantı vekile kurulduğu için hedef adres bağlantı
/// anında denetlenemez; gönderimden önce ad çözülüp engelli aralık denetlenir (ön denetim), asıl ağ sınırı vekilin kendi kuralıdır.
/// </para>
/// </summary>
internal sealed class HttpWebhookTransport : IWebhookTransport, IDisposable
{
    private readonly HttpClient client;

    private readonly bool viaProxy;

    public HttpWebhookTransport(IConfiguration configuration)
    {
        string? proxyUrl = configuration["Webhooks:ProxyUrl"];
        viaProxy = !string.IsNullOrWhiteSpace(proxyUrl);
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            UseProxy = viaProxy,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };
        if (viaProxy)
        {
            if (!Uri.TryCreate(proxyUrl, UriKind.Absolute, out Uri? proxy) || (proxy.Scheme != Uri.UriSchemeHttp && proxy.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException("Webhooks:ProxyUrl geçerli bir http/https adresi olmalı.");
            }

            handler.Proxy = new WebProxy(proxy);
        }
        else
        {
            handler.ConnectCallback = ConnectAsync;
        }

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
            if (viaProxy)
            {
                await ResolveAllowedAsync(url.Host, cancellationToken);
            }

            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            int code = (int)response.StatusCode;
            return (code, code is >= 300 and < 400 ? $"HTTP {code} (yönlendirme izlenmez)" : null);
        }
        catch (SocketException)
        {
            return (null, "Ad çözülemedi.");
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
        IPAddress[] addresses = await ResolveAllowedAsync(context.DnsEndPoint.Host, cancellationToken);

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

    private static async Task<IPAddress[]> ResolveAllowedAsync(string host, CancellationToken cancellationToken)
    {
        IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(WebhookRules.IsBlocked))
        {
            throw new BlockedAddressException();
        }

        return addresses;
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

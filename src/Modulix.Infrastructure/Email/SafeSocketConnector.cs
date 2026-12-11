using System.Net;
using System.Net.Sockets;
using Modulix.Core.Email;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// Firma SMTP sunucusuna güvenli soket bağlantısı (SSRF koruması): ad çözülür, çözülen adreslerin hepsi
/// <see cref="TenantSmtpRules.ValidateHost"/> kuralıyla (webhook engel listesi + her zaman engelli adresler) denetlenir; biri bile
/// engelliyse hiç bağlanılmaz. Bağlantı doğrudan denetlenmiş adrese kurulur, böylece ad çözümü ile bağlantı arasında adres değişemez.
/// </summary>
public static class SafeSocketConnector
{
    public static async Task<Socket> ConnectAsync(string host, int port, bool allowPrivateNetworks, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (TenantSmtpRules.ValidateHost(host, allowPrivateNetworks) is not null)
        {
            throw new IOException("Sunucu adı izin verilmeyen bir hedefe işaret ediyor.");
        }

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        string literal = host.Trim().TrimEnd('.').Trim('[', ']');
        IPAddress[] addresses = IPAddress.TryParse(literal, out IPAddress? parsed)
            ? [parsed]
            : await Dns.GetHostAddressesAsync(host.Trim(), limit.Token);

        if (addresses.Length == 0 || addresses.Any(a => TenantSmtpRules.ValidateHost(a.ToString(), allowPrivateNetworks) is not null))
        {
            throw new IOException("Sunucu adı izin verilmeyen bir ağ adresine çözülüyor.");
        }

        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, port, limit.Token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

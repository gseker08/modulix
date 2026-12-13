using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using Microsoft.Extensions.Options;
using Modulix.Core.Email;

namespace Modulix.Infrastructure.Email;

/// <summary>Bir IMAP sınaması için bağlantı bilgisi (çözülmüş parolayla). <see cref="ToString"/> parolayı asla yazmaz.</summary>
public sealed class ImapConnection(string host, int port, InboundMailboxSecurity security, string userName, string password)
{
    public string Host { get; } = host;

    public int Port { get; } = port;

    public InboundMailboxSecurity Security { get; } = security;

    public string UserName { get; } = userName;

    public string Password { get; } = password;

    public override string ToString() => $"{Host}:{Port} ({Security})";
}

/// <summary>IMAP sınama hatasının firmaya gösterilecek sınıfı.</summary>
public enum ImapFailureKind
{
    Resolve,
    Connect,
    Tls,
    Authentication,
    Other,
}

/// <summary>Sınıflandırılmış IMAP hatası; ham ileti yalnızca günlüğe yazılır, firmaya gitmez.</summary>
public sealed class ImapProbeException(string message, ImapFailureKind kind, Exception? innerException = null) : Exception(message, innerException)
{
    public ImapFailureKind Kind { get; } = kind;
}

/// <summary>IMAP sunucusuna bağlanıp giriş yapan ve INBOX'ı salt okunur açan sınama (hiçbir ileti okunmaz ya da işaretlenmez).</summary>
public interface IImapProbe
{
    /// <exception cref="ImapProbeException">Çözümleme, bağlantı, TLS, kimlik ya da başka sunucu hatası.</exception>
    Task ProbeAsync(ImapConnection connection, CancellationToken cancellationToken);
}

internal sealed class MailKitImapProbe(IOptions<EmailOptions> options) : IImapProbe
{
    public async Task ProbeAsync(ImapConnection connection, CancellationToken cancellationToken)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(InboundMailboxRules.TestTimeoutSeconds);
        using ImapClient client = new() { Timeout = (int)timeout.TotalMilliseconds };
        try
        {
            using Socket socket = await SafeSocketConnector.ConnectAsync(
                connection.Host, connection.Port, options.Value.TenantSmtp.AllowPrivateNetworks, timeout, cancellationToken);
            SecureSocketOptions security = connection.Security == InboundMailboxSecurity.Ssl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await client.ConnectAsync(socket, connection.Host, connection.Port, security, cancellationToken);
            await client.AuthenticateAsync(connection.UserName, connection.Password, cancellationToken);
            await client.Inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (MailKit.Security.AuthenticationException exception)
        {
            throw new ImapProbeException($"IMAP kimlik doğrulaması reddedildi: {exception.Message}", ImapFailureKind.Authentication, exception);
        }
        catch (Exception exception) when (exception is SslHandshakeException or System.Security.Authentication.AuthenticationException)
        {
            throw new ImapProbeException($"IMAP güvenli bağlantısı kurulamadı: {exception.Message}", ImapFailureKind.Tls, exception);
        }
        catch (Exception exception) when (exception is SocketException or IOException or TimeoutException or OperationCanceledException
            or ImapProtocolException or ImapCommandException or ServiceNotConnectedException or ServiceNotAuthenticatedException)
        {
            ImapFailureKind kind = exception switch
            {
                SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => ImapFailureKind.Resolve,
                ImapProtocolException or ImapCommandException => ImapFailureKind.Other,
                _ => ImapFailureKind.Connect,
            };
            throw new ImapProbeException($"IMAP sunucusuyla iletişim kurulamadı ({exception.GetType().Name}): {exception.Message}", kind, exception);
        }
        finally
        {
            if (client.IsConnected)
            {
                await client.DisconnectAsync(quit: true, CancellationToken.None);
            }
        }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Email;

namespace Modulix.Infrastructure.Email;

/// <summary>Okunan tek ileti: <see cref="Item"/> boşsa ileti atlandı (çok büyük ya da okunamadı) ve yalnızca kontrol noktası ilerler.</summary>
public sealed record ImapFetchedMessage(long Uid, InboundMailItem? Item);

/// <summary>
/// Bir okuma turunun sonucu. <see cref="Messages"/> boşsa ve kontrol noktası yoksa (ilk tur) ya da UIDVALIDITY değiştiyse hiçbir ileti okunmaz;
/// çağıran kontrol noktasını <see cref="UidNext"/> - 1'e kurar.
/// </summary>
public sealed record ImapFetchResult(long UidValidity, long UidNext, bool Rebased, IReadOnlyList<ImapFetchedMessage> Messages);

/// <summary>
/// IMAP INBOX okuyucusu (ADR-0067): salt okunur açar, sunucuda işaret/silme yapmaz. Hatalar <see cref="ImapProbeException"/> ile sınıflandırılır.
/// Testlerde sahtesi konur.
/// </summary>
public interface IImapReader
{
    /// <param name="knownUidValidity">Kayıtlı UIDVALIDITY; null ya da farklıysa ileti okunmaz (kontrol noktası yeniden kurulur).</param>
    /// <param name="lastUid">Kayıtlı son UID; yalnızca bundan büyükler okunur (en çok <paramref name="maxMessages"/>).</param>
    Task<ImapFetchResult> FetchAsync(
        ImapConnection connection, string mailboxAddress, long? knownUidValidity, long? lastUid, int maxMessages, CancellationToken cancellationToken);
}

/// <summary>HTML gövdesini düz metne indirir (script/style atılır).</summary>
public static partial class HtmlText
{
    public static string ToPlain(string html)
    {
        string text = ScriptStyle().Replace(html, " ");
        text = Breaks().Replace(text, "\n");
        text = Tags().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = Spaces().Replace(text, " ");
        text = Lines().Replace(text.Replace("\r", string.Empty), "\n\n");
        return text.Trim();
    }

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyle();

    [GeneratedRegex(@"<\s*(br|/p|/div|/tr|/li|/h[1-6])\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Breaks();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t\f\v]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n\s*\n\s*")]
    private static partial Regex Lines();
}

internal sealed class MailKitImapReader(IOptions<EmailOptions> options) : IImapReader
{
    /// <summary>Bundan büyük ileti okunmaz (atlandı sayılır).</summary>
    public const int MaxMessageBytes = 10 * 1024 * 1024;

    private const int BodyMaxChars = 100_000;
    private const int MaxAddresses = 50;
    private const int MaxHeaderChars = 1000;

    /// <summary>Başlık kaynaklı ipuçları için ayrılan yer; sahte başlık seli To/Cc adreslerini ya da kutu MTA'sının (en üstteki) başlıklarını dışarı itemez.</summary>
    private const int MaxHeaderHints = 10;

    public async Task<ImapFetchResult> FetchAsync(
        ImapConnection connection, string mailboxAddress, long? knownUidValidity, long? lastUid, int maxMessages, CancellationToken cancellationToken)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(InboundMailboxRules.ReadTimeoutSeconds);
        using ImapClient client = new() { Timeout = (int)timeout.TotalMilliseconds };
        try
        {
            using Socket socket = await SafeSocketConnector.ConnectAsync(
                connection.Host, connection.Port, options.Value.TenantSmtp.AllowPrivateNetworks, timeout, cancellationToken);
            SecureSocketOptions security = connection.Security == InboundMailboxSecurity.Ssl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await client.ConnectAsync(socket, connection.Host, connection.Port, security, cancellationToken);
            await client.AuthenticateAsync(connection.UserName, connection.Password, cancellationToken);
            IMailFolder inbox = client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);

            long validity = inbox.UidValidity;
            long next = inbox.UidNext?.Id ?? 1;
            if (lastUid is null || knownUidValidity != validity)
            {
                return new ImapFetchResult(validity, next, true, []);
            }

            IList<UniqueId> uids = await inbox.SearchAsync(new UniqueIdRange(new UniqueId((uint)lastUid.Value + 1), UniqueId.MaxValue), SearchQuery.All, cancellationToken);
            List<ImapFetchedMessage> messages = [];
            foreach (UniqueId uid in uids.Where(u => u.Id > lastUid.Value).OrderBy(u => u.Id).Take(maxMessages))
            {
                IList<IMessageSummary> summary = await inbox.FetchAsync([uid], MessageSummaryItems.Size, cancellationToken);
                // Boyutu bildirilmeyen ileti de atlanır: sınır indirmeden önce uygulanır, bilinmeyen boyut belleğe alınmaz.
                if (summary.Count != 1 || summary[0].Size is not { } size || size > MaxMessageBytes)
                {
                    messages.Add(new ImapFetchedMessage(uid.Id, null));
                    continue;
                }

                MimeMessage message = await inbox.GetMessageAsync(uid, cancellationToken);
                messages.Add(new ImapFetchedMessage(uid.Id, ToItem(message, mailboxAddress)));
            }

            return new ImapFetchResult(validity, next, false, messages);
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
                await client.DisconnectAsync(quit: false, CancellationToken.None);
            }
        }
    }

    private static InboundMailItem ToItem(MimeMessage message, string mailboxAddress)
    {
        MailboxAddress? from = message.From.Mailboxes.FirstOrDefault();
        string body = message.TextBody ?? (message.HtmlBody is { } html ? HtmlText.ToPlain(html) : string.Empty);
        int attachments = message.Attachments.Count();
        if (attachments > 0)
        {
            body += $"\n\n[{attachments} ek atlandı]";
        }

        if (body.Length > BodyMaxChars)
        {
            body = body[..BodyMaxChars];
        }

        string? returnPath = message.Headers[HeaderId.ReturnPath];
        return new InboundMailItem(
            message.MessageId ?? string.Empty,
            from?.Address ?? string.Empty,
            string.IsNullOrWhiteSpace(from?.Name) ? null : from.Name,
            message.To.Mailboxes.FirstOrDefault()?.Address ?? mailboxAddress,
            message.Subject,
            body,
            message.InReplyTo,
            [.. message.References],
            message.Date == DateTimeOffset.MinValue ? DateTimeOffset.UtcNow : message.Date,
            message.Headers["Auto-Submitted"],
            message.Headers["Precedence"],
            message.Headers["X-Auto-Response-Suppress"] is { Length: > 0 },
            returnPath is not null && returnPath.Replace(" ", string.Empty) == "<>",
            RecipientHints(message),
            Addresses(message.To),
            Addresses(message.Cc),
            AuthenticationResultsOf(message));
    }

    /// <summary>Başlıktaki adreslerin küçük harfli, tekrarsız listesi (en çok <see cref="MaxAddresses"/>).</summary>
    private static List<string> Addresses(InternetAddressList list)
    {
        List<string> result = [];
        foreach (MailboxAddress mailbox in list.Mailboxes)
        {
            string address = mailbox.Address.Trim().ToLowerInvariant();
            if (address.Length > 0 && !result.Contains(address))
            {
                result.Add(address);
                if (result.Count >= MaxAddresses)
                {
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>Delivered-To / X-Original-To / Envelope-To değerleri (küçük harf) ile To/Cc adresleri; BCC alıcısı yalnızca başlıklarda görünür.</summary>
    private static List<string> RecipientHints(MimeMessage message)
    {
        List<string> result = [];
        string[] names = ["Delivered-To", "X-Original-To", "Envelope-To"];
        foreach (Header header in message.Headers.Where(h => names.Contains(h.Field, StringComparer.OrdinalIgnoreCase)))
        {
            string value = header.Value.Trim().ToLowerInvariant();
            if (value.Length > MaxHeaderChars)
            {
                value = value[..MaxHeaderChars];
            }

            if (value.Length > 0 && !result.Contains(value) && result.Count < MaxHeaderHints)
            {
                result.Add(value);
            }
        }

        foreach (string address in Addresses(message.To).Concat(Addresses(message.Cc)))
        {
            if (!result.Contains(address) && result.Count < MaxAddresses)
            {
                result.Add(address);
            }
        }

        return result;
    }

    /// <summary>En üstteki Authentication-Results başlığı (kutunun MTA'sı en üste ekler); yoksa null.</summary>
    private static string? AuthenticationResultsOf(MimeMessage message)
    {
        Header? header = message.Headers.FirstOrDefault(h => h.Id == HeaderId.AuthenticationResults);
        string? value = header?.Value.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return value.Length > MaxHeaderChars ? value[..MaxHeaderChars] : value;
    }
}

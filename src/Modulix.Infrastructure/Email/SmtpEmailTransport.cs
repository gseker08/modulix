using System.Net.Sockets;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// SMTP ile gönderim (MailKit). Her e-posta için bağlanır; gönderim hacmi arttığında bağlantı havuzu eklenebilir.
/// Sunucu alıcıyı, göndereni veya içeriği 5xx koduyla reddederse hata kalıcıdır; diğer hatalar tekrar denenir.
/// </summary>
internal sealed class SmtpEmailTransport(IOptions<EmailOptions> options) : IEmailTransport
{
    /// <summary>Firma sunucusunda ekli iletinin zaman aşımı; kuyruk kirasından (<see cref="EmailDispatcher.Lease"/>) kısa olmalıdır.</summary>
    private const int AttachmentTimeoutSeconds = 120;

    public async Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.IsConfigured)
        {
            throw new InvalidOperationException("E-posta ayarları eksik: Email:FromAddress ve Email:Smtp:Host gerekli.");
        }

        if (email.Smtp is { } tenantSmtp)
        {
            await SendWithAsync(email, tenantSmtp, cancellationToken);
            return;
        }

        using var message = BuildMessage(email, settings);
        using var client = new SmtpClient { Timeout = (int)TimeSpan.FromSeconds(settings.Smtp.TimeoutSeconds).TotalMilliseconds };

        try
        {
            await client.ConnectAsync(settings.Smtp.Host!, settings.Smtp.Port, ToSocketOptions(settings.Smtp.Security), cancellationToken);
            if (!string.IsNullOrEmpty(settings.Smtp.UserName))
            {
                await client.AuthenticateAsync(settings.Smtp.UserName, settings.Smtp.Password ?? string.Empty, cancellationToken);
            }

            await client.SendAsync(message, cancellationToken);
        }
        catch (SmtpCommandException exception) when ((int)exception.StatusCode >= 500
            && exception.ErrorCode is SmtpErrorCode.RecipientNotAccepted
                or SmtpErrorCode.SenderNotAccepted
                or SmtpErrorCode.MessageNotAccepted)
        {
            throw new PermanentEmailFailureException(
                $"SMTP sunucusu e-postayı reddetti ({(int)exception.StatusCode}): {exception.Message}", exception);
        }
        finally
        {
            if (client.IsConnected)
            {
                await client.DisconnectAsync(quit: true, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Firmanın kendi SMTP sunucusuyla gönderir (gönderim ve sınama aynı yolu kullanır). Bağlantı <see cref="SafeSocketConnector"/> ile kurulur,
    /// TLS sertifikası doğrulanır. Sunucu/ağ/kimlik/gönderen hatası <see cref="TenantSmtpFailureException"/>, alıcı reddi
    /// <see cref="PermanentEmailFailureException"/> olarak fırlar. Parola hiçbir iletiye yazılmaz.
    /// </summary>
    private static TenantSmtpFailureKind KindOf(Exception exception) => exception switch
    {
        SslHandshakeException or System.Security.Authentication.AuthenticationException => TenantSmtpFailureKind.Tls,
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => TenantSmtpFailureKind.Resolve,
        SocketException or TimeoutException or OperationCanceledException or IOException => TenantSmtpFailureKind.Connect,
        SmtpCommandException => TenantSmtpFailureKind.Rejected,
        _ => TenantSmtpFailureKind.Other,
    };

    internal async Task SendWithAsync(OutgoingEmail email, TenantSmtpConnection smtp, CancellationToken cancellationToken)
    {
        EmailOptions settings = options.Value;
        // Ekli ileti sınama süresine sığmayabilir.
        TimeSpan timeout = TimeSpan.FromSeconds(email.Attachments is { Count: > 0 } ? AttachmentTimeoutSeconds : Core.Email.TenantSmtpRules.TestTimeoutSeconds);
        using MimeMessage message = BuildMessageFrom(email, settings, smtp.FromAddress);
        using SmtpClient client = new() { Timeout = (int)timeout.TotalMilliseconds };
        try
        {
            using Socket socket = await SafeSocketConnector.ConnectAsync(
                smtp.Host, smtp.Port, settings.TenantSmtp.AllowPrivateNetworks, timeout, cancellationToken);
            SecureSocketOptions security = smtp.Security == TenantSmtpSecurity.Ssl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await client.ConnectAsync(socket, smtp.Host, smtp.Port, security, cancellationToken);
            if (!string.IsNullOrEmpty(smtp.UserName))
            {
                await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, cancellationToken);
            }

            await client.SendAsync(message, cancellationToken);
        }
        catch (SmtpCommandException exception) when ((int)exception.StatusCode >= 500
            && exception.ErrorCode is SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.MessageNotAccepted)
        {
            throw new PermanentEmailFailureException(
                $"SMTP sunucusu e-postayı reddetti ({(int)exception.StatusCode}): {exception.Message}", exception);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AuthenticationException exception)
        {
            throw new TenantSmtpFailureException($"Kimlik doğrulama reddedildi: {exception.Message}", authentication: true, exception);
        }
        catch (Exception exception) when (exception is SmtpCommandException or SmtpProtocolException or SslHandshakeException
            or IOException or SocketException or TimeoutException or OperationCanceledException or AuthenticationException
            or System.Security.Authentication.AuthenticationException)
        {
            throw new TenantSmtpFailureException(
                $"Firma SMTP sunucusuna gönderilemedi ({exception.GetType().Name}): {exception.Message}", authentication: false, exception,
                KindOf(exception), exception is SmtpCommandException command ? (int)command.StatusCode : null);
        }
        finally
        {
            if (client.IsConnected)
            {
                await client.DisconnectAsync(quit: true, CancellationToken.None);
            }
        }
    }

    internal static MimeMessage BuildMessage(OutgoingEmail email, EmailOptions settings) => BuildMessageFrom(email, settings, null);

    private static MimeMessage BuildMessageFrom(OutgoingEmail email, EmailOptions settings, string? fromAddress)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(email.FromName ?? settings.FromName, fromAddress ?? settings.FromAddress!));
        if (!string.IsNullOrWhiteSpace(email.ReplyTo) && MailboxAddress.TryParse(email.ReplyTo, out MailboxAddress? replyTo))
        {
            message.ReplyTo.Add(replyTo);
        }

        message.To.Add(new MailboxAddress(email.ToName ?? string.Empty, email.ToAddress));
        message.Subject = email.Subject;

        // Tekrar denemede aynı kimlik: alıcı tarafı yinelenen e-postayı tanıyabilir.
        message.MessageId = $"{email.Id:N}@modulix";

        // RFC 3834: kendiliğinden üretilen iletiye otomatik yanıt verilmez (yanıt döngüsü olmaz). İkinci başlık Exchange/Outlook içindir.
        if (email.AutoGenerated)
        {
            message.Headers.Add("Auto-Submitted", "auto-generated");
            message.Headers.Add("X-Auto-Response-Suppress", "All");
        }

        BodyBuilder body = new() { HtmlBody = email.HtmlBody, TextBody = email.TextBody };
        foreach (OutgoingAttachment attachment in email.Attachments ?? [])
        {
            ContentType contentType = ContentType.TryParse(attachment.ContentType, out ContentType? parsed)
                ? parsed
                : new ContentType("application", "octet-stream");
            body.Attachments.Add(attachment.FileName, attachment.Content, contentType);
        }

        message.Body = body.ToMessageBody();
        return message;
    }

    private static SecureSocketOptions ToSocketOptions(SmtpSecurity security) => security switch
    {
        SmtpSecurity.None => SecureSocketOptions.None,
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        _ => SecureSocketOptions.Auto,
    };
}

using Microsoft.Extensions.Options;

namespace Modulix.Infrastructure.Email;

/// <summary>Firmanın kendi SMTP sunucusuyla tek e-posta gönderen katman (sınama için); testte sahtesi konabilsin diye arayüzdür.</summary>
public interface ITenantSmtpSender
{
    /// <exception cref="TenantSmtpFailureException">Sunucu, ağ ya da kimlik hatası.</exception>
    /// <exception cref="PermanentEmailFailureException">Alıcı ya da içerik reddedildi.</exception>
    Task SendAsync(OutgoingEmail email, TenantSmtpConnection smtp, CancellationToken cancellationToken);
}

internal sealed class SmtpTenantSender(IOptions<EmailOptions> options) : ITenantSmtpSender
{
    private readonly SmtpEmailTransport transport = new(options);

    public Task SendAsync(OutgoingEmail email, TenantSmtpConnection smtp, CancellationToken cancellationToken) =>
        transport.SendWithAsync(email, smtp, cancellationToken);
}

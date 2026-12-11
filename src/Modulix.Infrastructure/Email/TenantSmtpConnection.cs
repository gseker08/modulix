namespace Modulix.Infrastructure.Email;

/// <summary>
/// Firmanın kendi SMTP sunucusuna bağlantı bilgisi (gönderim anında çözülmüş parolayla). Bellekte kısa ömürlüdür;
/// <see cref="ToString"/> parolayı asla yazmaz, günlüğe ve istisna iletisine girmemelidir.
/// </summary>
public sealed class TenantSmtpConnection(
    string host, int port, TenantSmtpSecurity security, string fromAddress, string? userName, string? password)
{
    public string Host { get; } = host;

    public int Port { get; } = port;

    public TenantSmtpSecurity Security { get; } = security;

    public string FromAddress { get; } = fromAddress;

    public string? UserName { get; } = userName;

    public string? Password { get; } = password;

    public override string ToString() => $"{Host}:{Port} ({Security}), gönderen {FromAddress}";
}

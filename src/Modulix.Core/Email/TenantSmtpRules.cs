using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Webhooks;

namespace Modulix.Core.Email;

/// <summary>
/// Firmanın kendi SMTP sunucusu için saf doğrulama ve yardımcı kuralları. Doğrulama yöntemleri hata yoksa null, varsa kullanıcıya
/// gösterilecek (çevrilebilir) ileti döndürür; <see cref="EmailAdminValidationException"/> ile alan adıyla birlikte fırlatılır.
/// </summary>
public static class TenantSmtpRules
{
    public const int HostMaxLength = 255;
    public const int AddressMaxLength = 320;
    public const int UserNameMaxLength = 320;
    public const int PasswordMaxLength = 500;
    public const int ConsecutiveFailureThreshold = 3;
    public const int TestPerMinute = 3;
    public const int TestPerHour = 20;
    public const int TestTimeoutSeconds = 10;

    public static readonly IReadOnlyList<int> AllowedPorts = [25, 465, 587, 2525];

    private static readonly string[] BlockedHostSuffixes = [".localhost", ".local", ".internal", ".localdomain", ".home.arpa"];

    /// <summary>
    /// Sunucu adını doğrular. <paramref name="allowPrivateNetworks"/> açıksa (yalnızca on-prem yapılandırması) özel ağ adresleri ve
    /// tek etiketli ad kabul edilir; geri döngü, bağlantı yerel (bulut metadata) ve "localhost" yine reddedilir.
    /// </summary>
    public static ServerMessage? ValidateHost(string? host, bool allowPrivateNetworks = false)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return EmailAdminMessages.SmtpHostInvalid;
        }

        string value = host.Trim();
        if (value.Length > HostMaxLength || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
            || value.Contains("://", StringComparison.Ordinal) || value.IndexOfAny(['/', '\\', '?', '#', '@']) >= 0)
        {
            return EmailAdminMessages.SmtpHostInvalid;
        }

        string name = value.TrimEnd('.').ToLowerInvariant();
        if (name.Length == 0 || name == "localhost" || name.EndsWith(".localhost", StringComparison.Ordinal))
        {
            return EmailAdminMessages.SmtpHostInvalid;
        }

        string literal = name.Trim('[', ']');
        if (IPAddress.TryParse(literal, out IPAddress? address))
        {
            if (IsAlwaysBlocked(address) || (!allowPrivateNetworks && WebhookRules.IsBlocked(address)))
            {
                return EmailAdminMessages.SmtpHostInvalid;
            }

            return null;
        }

        if (name.Contains(':', StringComparison.Ordinal))
        {
            return EmailAdminMessages.SmtpHostInvalid;
        }

        if (!allowPrivateNetworks
            && (!name.Contains('.', StringComparison.Ordinal) || BlockedHostSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal))))
        {
            return EmailAdminMessages.SmtpHostInvalid;
        }

        return null;
    }

    public static ServerMessage? ValidatePort(int? port) =>
        port is { } p && AllowedPorts.Contains(p)
            ? null
            : EmailAdminMessages.SmtpPortInvalid(string.Join(", ", AllowedPorts));

    /// <summary>Gönderen adresi: çıplak tek adres; alan adı platform gönderen adresiyle aynı olamaz (sahtecilik).</summary>
    public static ServerMessage? ValidateFromAddress(string? address, string? platformFromAddress)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return EmailAdminMessages.SmtpFromInvalid(AddressMaxLength);
        }

        string trimmed = address.Trim();
        if (trimmed.Length > AddressMaxLength || trimmed.Any(char.IsControl)
            || !MailAddress.TryCreate(trimmed, out MailAddress? parsed) || parsed.Address != trimmed)
        {
            return EmailAdminMessages.SmtpFromInvalid(AddressMaxLength);
        }

        string? platformDomain = DomainOf(platformFromAddress);
        if (platformDomain is not null && string.Equals(parsed.Host, platformDomain, StringComparison.OrdinalIgnoreCase))
        {
            return EmailAdminMessages.SmtpFromPlatformDomain;
        }

        return null;
    }

    public static ServerMessage? ValidateUserName(string? userName) =>
        userName is null || (userName.Length <= UserNameMaxLength && !userName.Any(char.IsControl))
            ? null
            : EmailAdminMessages.SmtpUserNameInvalid(UserNameMaxLength);

    public static ServerMessage? ValidatePassword(string? password) =>
        password is null || (password.Length <= PasswordMaxLength && !password.Any(char.IsControl))
            ? null
            : EmailAdminMessages.SmtpPasswordInvalid(PasswordMaxLength);

    /// <summary>Test edilen ayarların parmak izi (SHA-256 onaltılık); parola dahil değildir.</summary>
    public static string Fingerprint(string? host, int? port, string? security, string? fromAddress, string? userName)
    {
        string text = string.Join(
            '\n',
            Normalize(host), (port ?? 0).ToString(CultureInfo.InvariantCulture), Normalize(security), Normalize(fromAddress), Normalize(userName));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();

    private static string? DomainOf(string? address) =>
        !string.IsNullOrWhiteSpace(address) && MailAddress.TryCreate(address.Trim(), out MailAddress? parsed) ? parsed.Host : null;

    private static bool IsAlwaysBlocked(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return b[0] == 169 && b[1] == 254;
        }

        return address.IsIPv6LinkLocal;
    }
}

using System.Net.Mail;
using System.Text.Json;
using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Email;

/// <summary>
/// Gelen posta kutusu (IMAP) için saf doğrulama ve sınırlar. Doğrulama yöntemleri hata yoksa null, varsa kullanıcıya gösterilecek
/// (çevrilebilir) ileti döndürür; <see cref="EmailAdminValidationException"/> ile alan adıyla birlikte fırlatılır.
/// Sunucu adı kuralı firma SMTP'siyle aynıdır (SSRF koruması).
/// </summary>
public static class InboundMailboxRules
{
    public const int MaxPerTenant = 5;
    public const int NameMaxLength = 100;
    public const int AddressMaxLength = 320;
    public const int HostMaxLength = TenantSmtpRules.HostMaxLength;
    public const int UserNameMaxLength = 320;
    public const int PasswordMaxLength = 500;
    public const int TargetKeyMaxLength = 100;
    public const int TargetOptionsMaxLength = 2000;
    public const int ConsecutiveFailureThreshold = 3;
    public const int TestPerMinute = 3;
    public const int TestPerHour = 20;
    public const int TestTimeoutSeconds = 10;

    /// <summary>Alıcı işinin bir kutu okuması için zaman aşımı.</summary>
    public const int ReadTimeoutSeconds = 30;

    /// <summary>Tur başına kutu başına en çok ileti.</summary>
    public const int MaxMessagesPerRun = 50;

    public static readonly IReadOnlyList<int> AllowedPorts = [143, 993];

    public static ServerMessage? ValidateHost(string? host, bool allowPrivateNetworks = false) =>
        TenantSmtpRules.ValidateHost(host, allowPrivateNetworks);

    public static ServerMessage? ValidatePort(int? port) =>
        port is { } p && AllowedPorts.Contains(p)
            ? null
            : EmailAdminMessages.SmtpPortInvalid(string.Join(", ", AllowedPorts));

    public static ServerMessage? ValidateName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= NameMaxLength && !name.Any(char.IsControl)
            ? null
            : EmailAdminMessages.MailboxNameInvalid(NameMaxLength);

    /// <summary>Kutunun e-posta adresi: çıplak, tek adres.</summary>
    public static ServerMessage? ValidateAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return EmailAdminMessages.MailboxAddressInvalid(AddressMaxLength);
        }

        string trimmed = address.Trim();
        return trimmed.Length <= AddressMaxLength && !trimmed.Any(char.IsControl)
            && MailAddress.TryCreate(trimmed, out MailAddress? parsed) && parsed.Address == trimmed
            ? null
            : EmailAdminMessages.MailboxAddressInvalid(AddressMaxLength);
    }

    /// <summary>IMAP girişi kullanıcı adı ister.</summary>
    public static ServerMessage? ValidateUserName(string? userName) =>
        !string.IsNullOrWhiteSpace(userName) && userName.Trim().Length <= UserNameMaxLength && !userName.Any(char.IsControl)
            ? null
            : EmailAdminMessages.SmtpUserNameInvalid(UserNameMaxLength);

    /// <summary>Parola boşsa (güncellemede) mevcut korunur; doluysa sınır ve kontrol karakteri denetlenir.</summary>
    public static ServerMessage? ValidatePassword(string? password) =>
        password is null || (password.Length <= PasswordMaxLength && !password.Any(char.IsControl))
            ? null
            : EmailAdminMessages.SmtpPasswordInvalid(PasswordMaxLength);

    /// <summary>Hedef anahtarı (ör. "support.ticket"): boş olamaz, en çok <see cref="TargetKeyMaxLength"/>; hedefin varlığı alıcı işinde denetlenir.</summary>
    public static ServerMessage? ValidateTargetKey(string? targetKey) =>
        !string.IsNullOrWhiteSpace(targetKey) && targetKey.Trim().Length <= TargetKeyMaxLength && !targetKey.Any(char.IsControl)
            ? null
            : EmailAdminMessages.MailboxTargetInvalid(TargetKeyMaxLength);

    /// <summary>Hedef seçenekleri boş ya da en çok <see cref="TargetOptionsMaxLength"/> karakterlik geçerli JSON olmalıdır.</summary>
    public static ServerMessage? ValidateTargetOptions(string? options)
    {
        if (string.IsNullOrWhiteSpace(options))
        {
            return null;
        }

        if (options.Length > TargetOptionsMaxLength)
        {
            return EmailAdminMessages.MailboxTargetOptionsInvalid(TargetOptionsMaxLength);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(options);
            return null;
        }
        catch (JsonException)
        {
            return EmailAdminMessages.MailboxTargetOptionsInvalid(TargetOptionsMaxLength);
        }
    }

    /// <summary>Sınanan bağlantı bilgilerinin parmak izi (SHA-256 onaltılık); parola dahil değildir.</summary>
    public static string Fingerprint(string? host, int? port, string? security, string? userName, string? address) =>
        TenantSmtpRules.Fingerprint(host, port, security, address, userName);
}

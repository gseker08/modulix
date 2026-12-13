using Microsoft.AspNetCore.DataProtection;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// Firma SMTP ve IMAP parolalarını Data Protection ile şifreler; anahtar halkası bütün örneklerde ortaktır (veritabanında).
/// IMAP parolası AYRI amaç dizesiyle korunur: bir alanın şifreli değeri öbür alana kopyalanıp çözülemez.
/// </summary>
public sealed class SmtpPasswordProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("Modulix.Email.SmtpPassword.v1");
    private readonly IDataProtector imapProtector = provider.CreateProtector("Modulix.Email.ImapPassword.v1");

    public string Protect(string password) => protector.Protect(password);

    /// <returns>Çözülemezse (anahtar kaybı) null.</returns>
    public string? TryUnprotect(string protectedPassword)
    {
        try
        {
            return protector.Unprotect(protectedPassword);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public string ProtectImap(string password) => imapProtector.Protect(password);

    /// <returns>Çözülemezse (anahtar kaybı) null.</returns>
    public string? TryUnprotectImap(string protectedPassword)
    {
        try
        {
            return imapProtector.Unprotect(protectedPassword);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}

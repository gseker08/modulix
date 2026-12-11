using Microsoft.AspNetCore.DataProtection;

namespace Modulix.Infrastructure.Email;

/// <summary>Firma SMTP parolasını Data Protection ile şifreler; anahtar halkası bütün örneklerde ortaktır (veritabanında).</summary>
public sealed class SmtpPasswordProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("Modulix.Email.SmtpPassword.v1");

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
}

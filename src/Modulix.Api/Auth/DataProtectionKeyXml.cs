using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace Modulix.Api.Auth;

/// <summary>
/// <c>platform.DataProtectionKeys.Xml</c> satırının yapısı üzerinde saf işlemler (veritabanı ve yapılandırma yok). Biçim ASP.NET Core
/// anahtar yöneticisininkidir: açık gizli bölüm <c>requiresEncryption="true"</c> taşır, şifreli bölüm <c>encryptedSecret</c> elemanıdır.
/// İptal kayıtlarında ikisi de yoktur.
/// </summary>
public static class DataProtectionKeyXml
{
    private static readonly XNamespace DataProtectionNamespace = "http://schemas.asp.net/2015/03/dataProtection";

    private static readonly XNamespace SignatureNamespace = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>Veritabanında şifresiz duran gizli bölümler.</summary>
    public static IReadOnlyList<XElement> PlainSecrets(XElement row) =>
        [.. row.DescendantsAndSelf().Where(element => string.Equals(
            (string?)element.Attribute(DataProtectionNamespace + "requiresEncryption"), "true", StringComparison.OrdinalIgnoreCase))];

    /// <summary>Şifrelenmiş gizli bölümler.</summary>
    public static IReadOnlyList<XElement> EncryptedSecrets(XElement row) =>
        [.. row.DescendantsAndSelf(DataProtectionNamespace + "encryptedSecret")];

    /// <summary>Şifreli bölüme gömülü sertifikanın parmak izi; sertifika bilgisi yoksa (başka bir yöntemle şifrelenmiş) null.</summary>
    public static string? CertificateThumbprint(XElement encryptedSecret)
    {
        var embedded = encryptedSecret.Descendants(SignatureNamespace + "X509Certificate").FirstOrDefault();
        if (embedded is null)
        {
            return null;
        }

        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(embedded.Value));
        return certificate.Thumbprint;
    }

    /// <summary>
    /// Açık gizli bölümleri şifreler ve yerine <c>encryptedSecret</c> koyar (çerçevenin yeni anahtar yazarken ürettiği biçim).
    /// Anahtar kimliği, tarihleri ve gizli değerin kendisi değişmez. Değiştirilen bölüm sayısını döner.
    /// </summary>
    public static int Encrypt(XElement row, IXmlEncryptor encryptor)
    {
        var secrets = PlainSecrets(row);
        foreach (var secret in secrets)
        {
            var encrypted = encryptor.Encrypt(new XElement(secret));
            secret.ReplaceWith(new XElement(
                DataProtectionNamespace + "encryptedSecret",
                new XAttribute("decryptorType", encrypted.DecryptorType.AssemblyQualifiedName!),
                encrypted.EncryptedElement));
        }

        return secrets.Count;
    }

    /// <summary>Şifreli bölümleri çözülmüş halleriyle değiştirilmiş bir kopya döner; şifreleme sonucunu aslıyla karşılaştırmak içindir.</summary>
    public static XElement Decrypt(XElement row, IXmlDecryptor decryptor)
    {
        XElement copy = new(row);
        foreach (var secret in EncryptedSecrets(copy))
        {
            secret.ReplaceWith(decryptor.Decrypt(new XElement(secret.Elements().Single())));
        }

        return copy;
    }

    /// <summary>İki elemanın içeriği aynı mı; ad alanı bildirimlerinin yeri (XML çözücü taşıyabilir) farktan sayılmaz.</summary>
    public static bool SameContent(XElement left, XElement right) =>
        XNode.DeepEquals(WithoutNamespaceDeclarations(left), WithoutNamespaceDeclarations(right));

    private static XElement WithoutNamespaceDeclarations(XElement element) =>
        new(
            element.Name,
            element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration),
            element.Nodes().Select(node => node is XElement child ? WithoutNamespaceDeclarations(child) : node));
}

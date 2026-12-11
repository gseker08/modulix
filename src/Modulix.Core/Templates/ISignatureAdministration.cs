using System.Net;
using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Templates;

public sealed record SignatureView(
    Guid Id, SignatureKind Kind, Guid? OwnerUserId, string Name, string BodyHtml, bool IsDefault, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version);

/// <summary>İmza yazılırken verilen değerler. Kuruluş imzasında ad boş olabilir; <paramref name="IsDefault"/> yalnızca kullanıcı imzasında anlamlıdır.</summary>
public sealed record SignatureInput(string? Name, string? BodyHtml, bool IsDefault = false);

/// <summary>İmza iletileri (ADR-0034 §6, ADR-0066 d1b). Anahtarlar <c>templates.server.signature-*</c>.</summary>
public static class SignatureMessages
{
    public static ServerMessage NotFound => ServerMessage.Of("templates.server.signature-not-found", "İmza bulunamadı.");

    public static ServerMessage NameInvalid(int maxLength) =>
        ServerMessage.Of("templates.server.signature-name-invalid", "İmza adı zorunludur ve en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage BodyInvalid(int maxLength) =>
        ServerMessage.Of("templates.server.signature-body-invalid", "İmza gövdesi zorunludur ve en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage FieldUnknown(string placeholder) =>
        ServerMessage.Of("templates.server.signature-field-unknown", "İmzada bilinmeyen alan var: {0}. Yalnızca gönderen adı ve e-postası kullanılabilir.", placeholder);

    public static ServerMessage UserSignaturesDisabled =>
        ServerMessage.Of("templates.server.signature-user-disabled", "Bu firmada kullanıcıların kendi imzasını tanımlaması kapalı.");

    public static ServerMessage TooMany(int max) =>
        ServerMessage.Of("templates.server.signature-too-many", "Kullanıcı başına en çok {0} imza tanımlanabilir.", max);

    public static ServerMessage Conflict =>
        ServerMessage.Of("templates.server.signature-conflict", "İmza başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");

    public static ServerMessage DeleteVersionRequired =>
        ServerMessage.Of("templates.server.signature-delete-version-required", "Silmek için sürüm (version) gerekli.");
}

/// <summary>Kuruluş imzasındaki ve kullanıcı imzalarındaki <c>{{gonderen.*}}</c> alanlarının doldurulması.</summary>
public static class SignatureRules
{
    /// <summary>İmzada kullanılabilen alanlar (imzanın içinde imza alanı ve kayıt alanı yoktur).</summary>
    public static IReadOnlyList<string> AllowedFields { get; } = [TemplateRules.SenderName, TemplateRules.SenderEmail];

    /// <summary>Gönderen alanlarını kodlanmış değerle doldurur; bilinmeyen alan boş kalır. Sonuç temizlenir.</summary>
    public static string Fill(string bodyHtml, string displayName, string email) =>
        HtmlSanitizer.Sanitize(TemplateRules.PlaceholderPattern().Replace(bodyHtml, match => WebUtility.HtmlEncode(match.Groups[1].Value switch
        {
            TemplateRules.SenderName => displayName,
            TemplateRules.SenderEmail => email,
            _ => string.Empty,
        })));
}

/// <summary>
/// E-posta imzaları (ADR-0066 d1b). Kuruluş imzasını yazmak <c>core.signatures.manage</c> izni ister (uç noktada denetlenir); kullanıcı imzaları
/// yalnızca sahibinin etkin üyeliğiyle ve ayar açıkken yazılır (<c>core.signatures.user-enabled</c>). Başkasının imzası "yok" sayılır (null/false).
/// Her yazma denetim kaydına yazılır (gövde içeriği olmadan).
/// </summary>
public interface ISignatureAdministration
{
    Task<SignatureView?> GetOrganizationAsync(CancellationToken cancellationToken);

    /// <summary>Kuruluş imzasını yazar: yoksa oluşturur (sürüm yok sayılır), varsa sürüm eşleşmelidir.</summary>
    Task<SignatureView> SaveOrganizationAsync(SignatureInput input, long expectedVersion, CancellationToken cancellationToken);

    /// <returns>Kuruluş imzası yoksa false.</returns>
    Task<bool> DeleteOrganizationAsync(long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Çağıranın kendi imzaları (ayar kapalıyken de listelenir; kayıtlar saklanır).</summary>
    Task<IReadOnlyList<SignatureView>> ListMineAsync(CancellationToken cancellationToken);

    Task<SignatureView> CreateMineAsync(SignatureInput input, CancellationToken cancellationToken);

    /// <returns>İmza yoksa ya da çağıranın değilse null.</returns>
    Task<SignatureView?> UpdateMineAsync(Guid id, SignatureInput input, long expectedVersion, CancellationToken cancellationToken);

    /// <returns>İmza yoksa ya da çağıranın değilse false.</returns>
    Task<bool> DeleteMineAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>İmzayı çağıranın varsayılanı yapar; eskisi aynı işlemde kalkar.</summary>
    /// <returns>İmza yoksa ya da çağıranın değilse null.</returns>
    Task<SignatureView?> SetDefaultAsync(Guid id, CancellationToken cancellationToken);
}

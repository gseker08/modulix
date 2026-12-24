namespace Modulix.Shared.Templates;

/// <summary>Belge şablonunun bir dildeki gövdesi (temizlenmiş HTML) ile üst ve alt bilgisi. Dil: tr, en, az.</summary>
public sealed record DocumentTemplateTextDto(string Language, string BodyHtml, string? HeaderText = null, string? FooterText = null);

/// <summary>Belge şablonu (ADR-0066 dilim d4). Kapsam: Organization, Team, Personal; durum: Draft, Active.</summary>
public sealed record DocumentTemplateDto(
    Guid Id, string Name, string EntityKey, string? DocumentKind, string Scope, Guid? TeamId, Guid OwnerUserId, string Status,
    int MarginMm, bool ShowLogo, bool ShowPageNumber, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version,
    IReadOnlyList<DocumentTemplateTextDto> Texts);

/// <summary>Oluşturma ve güncelleme isteği; güncellemede <see cref="Version"/> okunan sürümdür. Kenar boşluğu milimetredir (10-40).</summary>
public sealed record SaveDocumentTemplateRequest(
    string? Name, string? EntityKey, string? DocumentKind, string? Scope, Guid? TeamId, string? Status,
    IReadOnlyList<DocumentTemplateTextDto>? Texts, int MarginMm = 20, bool ShowLogo = true, bool ShowPageNumber = true, long Version = 0);

/// <summary>Kullanılabilir kayıt türleri, alanları ve kayıt türünden bağımsız alanlar.</summary>
public sealed record DocumentTemplateCatalogDto(
    IReadOnlyList<TemplateEntityDto> Entities, IReadOnlyList<string> CommonFields,
    IReadOnlyDictionary<string, IReadOnlyList<TemplateFieldDto>>? LineFields = null);

/// <summary>Kayıttan oluşturulabilecek (görünen ve etkin) şablon ve dolu dilleri.</summary>
public sealed record DocumentTemplateChoiceDto(Guid Id, string Name, string? DocumentKind, IReadOnlyList<string> Languages);

/// <summary>Kayıttan belge oluşturma ve önizleme isteği. <see cref="Attach"/>: PDF kaydın dosyalarına da eklenir.</summary>
public sealed record GenerateDocumentRequest(Guid RecordId, string? EntityKey = null, string? Language = null, string? FileName = null, bool Attach = false);

/// <summary>Doldurulmuş önizleme; gövde temizlenmiş HTML'dir, üst/alt bilgi düz metindir.</summary>
public sealed record DocumentPreviewDto(string Language, string FileName, string BodyHtml, string HeaderText, string FooterText);

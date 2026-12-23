namespace Modulix.Shared.Templates;

/// <summary>Şablonun bir dildeki konusu ve gövdesi (gövde temizlenmiş HTML). Dil: tr, en, az.</summary>
public sealed record TemplateTextDto(string Language, string Subject, string BodyHtml);

/// <summary>E-posta şablonu (ADR-0066). Kapsam: Organization, Team, Personal; durum: Draft, Active.</summary>
public sealed record TemplateDto(
    Guid Id, string Name, string? EntityKey, string? UsageLabel, string Scope, Guid? TeamId, Guid OwnerUserId, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version, IReadOnlyList<TemplateTextDto> Texts,
    IReadOnlyList<TemplateAttachmentDto>? Attachments = null);

/// <summary>Şablon eki; yalnızca tekil okumada ve ek işlemi yanıtında dolar.</summary>
public sealed record TemplateAttachmentDto(Guid Id, string FileName, string ContentType, long SizeBytes, DateTimeOffset CreatedAt);

/// <summary>Oluşturma ve güncelleme isteği; güncellemede <see cref="Version"/> okunan sürümdür.</summary>
public sealed record SaveTemplateRequest(
    string? Name, string? EntityKey, string? UsageLabel, string? Scope, Guid? TeamId, string? Status, IReadOnlyList<TemplateTextDto>? Texts, long Version = 0);

/// <summary>Etkinleştirme / devre dışı bırakma isteği; <see cref="Version"/> okunan sürümdür.</summary>
public sealed record SetTemplateStatusRequest(long Version = 0);

/// <summary>Sahip değiştirme isteği: yeni sahip firmanın etkin üyesidir.</summary>
public sealed record ChangeTemplateOwnerRequest(Guid? OwnerUserId, long Version = 0);

/// <summary>
/// Önizleme ve deneme e-postası isteği: dil (boşsa firma varsayılanı), alanları dolduracak kayıt ve imza seçimi. İmza verilmezse gönderenin
/// varsayılanı kullanılır; <see cref="WithoutSignature"/> imzasız doldurur.
/// </summary>
public sealed record FillTemplateRequest(string? Language = null, Guid? RecordId = null, Guid? SignatureId = null, bool WithoutSignature = false);

/// <summary>Doldurulmuş e-posta: konu düz metin, gövde temizlenmiş HTML; <see cref="BodyText"/> gövdenin düz metin karşılığıdır.</summary>
public sealed record FilledTemplateDto(string Language, string Subject, string BodyHtml, string BodyText = "");

public sealed record TemplateFieldDto(string Name, string Label, string Type);

public sealed record TemplateEntityDto(string EntityKey, string DisplayName, string ModuleKey, IReadOnlyList<TemplateFieldDto> Fields);

/// <summary>Alan kataloğu: kullanıcının görebildiği kayıt türleri ve alanları; gönderen alanları her şablonda vardır.</summary>
public sealed record TemplateCatalogDto(IReadOnlyList<TemplateEntityDto> Entities, IReadOnlyList<string> SenderFields);

/// <summary>E-posta imzası (ADR-0066 d1b). Tür: Organization (kuruluş, tek), User (kullanıcı); gövde temizlenmiş HTML.</summary>
public sealed record SignatureDto(
    Guid Id, string Kind, Guid? OwnerUserId, string Name, string BodyHtml, bool IsDefault, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version);

/// <summary>İmza yazma isteği: kuruluş imzasında ad boş olabilir; <see cref="Version"/> güncellemede okunan sürümdür (kuruluş imzası yoksa yok sayılır).</summary>
public sealed record SaveSignatureRequest(string? Name, string? BodyHtml, bool IsDefault = false, long Version = 0);

using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Templates.Documents;

public sealed record DocumentTemplateTextView(string Language, string BodyHtml, string HeaderText, string FooterText);

public sealed record DocumentTemplateView(
    Guid Id, string Name, string EntityKey, string? DocumentKind, TemplateScope Scope, Guid? TeamId, Guid OwnerUserId, TemplateStatus Status,
    int MarginMm, bool ShowLogo, bool ShowPageNumber, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version,
    IReadOnlyList<DocumentTemplateTextView> Texts);

public sealed record DocumentTemplateTextInput(string? Language, string? BodyHtml, string? HeaderText, string? FooterText);

public sealed record DocumentTemplateInput(
    string? Name, string? EntityKey, string? DocumentKind, TemplateScope Scope, Guid? TeamId, TemplateStatus Status,
    int MarginMm, bool ShowLogo, bool ShowPageNumber, IReadOnlyList<DocumentTemplateTextInput>? Texts);

/// <param name="LineFields">Kayıt türü → kalem alanları; kalemi olmayan tür listede yoktur.</param>
public sealed record DocumentTemplateCatalog(
    IReadOnlyList<TemplateEntityOption> Entities, IReadOnlyList<string> CommonFields,
    IReadOnlyDictionary<string, IReadOnlyList<TemplateFieldOption>>? LineFields = null);

/// <summary>Kayıttan belge oluşturma isteği. <see cref="EntityKey"/> verilirse şablonun kayıt türüyle aynı olmalıdır.</summary>
public sealed record DocumentGenerateInput(Guid RecordId, string? EntityKey, string? Language, string? FileName, bool Attach);

/// <summary>Kayıttan oluşturulabilecek (görünen ve etkin) şablon.</summary>
public sealed record DocumentTemplateChoice(Guid Id, string Name, string? DocumentKind, IReadOnlyList<string> Languages);

/// <summary>Doldurulmuş önizleme; gövde temizlenmiş HTML'dir, üst/alt bilgi düz metindir.</summary>
public sealed record DocumentFillPreview(string Language, string FileName, string BodyHtml, string HeaderText, string FooterText);

/// <summary>Üretim sonucu: dosya ya da (kayda ekleme reddedildiyse) kayıt hatası.</summary>
public sealed record DocumentGenerationResult(DocumentFile? File, string Language, RecordError? Error);

/// <summary>Belge şablonlarının firma yönetimi (ADR-0066 dilim d4). Görünmeyen şablon için null / false döner.</summary>
public interface IDocumentTemplateAdministration
{
    Task<IReadOnlyList<DocumentTemplateView>> ListAsync(CancellationToken cancellationToken);

    Task<DocumentTemplateCatalog> CatalogAsync(CancellationToken cancellationToken);

    Task<DocumentTemplateView?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Kayıtlı sürümden örnek PDF: kayıt okunmaz, kayıt alanları [Alan adı] biçiminde basılır, "ÖRNEK" ibaresi taşır; denetime yazılmaz.
    /// </summary>
    Task<DocumentFile?> RenderSampleAsync(Guid id, string? language, CancellationToken cancellationToken);

    /// <summary>Kayıt türü için görünen ve etkin şablonlar; tür kullanılamıyorsa boş.</summary>
    Task<IReadOnlyList<DocumentTemplateChoice>> AvailableAsync(string? entityKey, CancellationToken cancellationToken);

    /// <summary>Kayıttan doldurulmuş önizleme; yazmaz. Şablon ya da kayıt görünmüyorsa null.</summary>
    Task<DocumentFillPreview?> PreviewGenerationAsync(Guid id, DocumentGenerateInput input, CancellationToken cancellationToken);

    /// <summary>Kayıttan PDF üretir, istenirse kayda ekler ve denetime yazar. Şablon ya da kayıt görünmüyorsa null.</summary>
    Task<DocumentGenerationResult?> GenerateAsync(Guid id, DocumentGenerateInput input, CancellationToken cancellationToken);

    Task<DocumentTemplateView> CreateAsync(DocumentTemplateInput input, CancellationToken cancellationToken);

    Task<DocumentTemplateView?> UpdateAsync(Guid id, DocumentTemplateInput input, long expectedVersion, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Aynı içerik ve kapsamla yeni taslak; sahibi kopyalayandır.</summary>
    Task<DocumentTemplateView?> CopyAsync(Guid id, CancellationToken cancellationToken);

    Task<DocumentTemplateView?> SetStatusAsync(Guid id, TemplateStatus status, long expectedVersion, CancellationToken cancellationToken);
}

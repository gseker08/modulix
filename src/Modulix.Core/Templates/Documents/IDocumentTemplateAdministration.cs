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

public sealed record DocumentTemplateCatalog(IReadOnlyList<TemplateEntityOption> Entities, IReadOnlyList<string> CommonFields);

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

    Task<DocumentTemplateView> CreateAsync(DocumentTemplateInput input, CancellationToken cancellationToken);

    Task<DocumentTemplateView?> UpdateAsync(Guid id, DocumentTemplateInput input, long expectedVersion, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Aynı içerik ve kapsamla yeni taslak; sahibi kopyalayandır.</summary>
    Task<DocumentTemplateView?> CopyAsync(Guid id, CancellationToken cancellationToken);

    Task<DocumentTemplateView?> SetStatusAsync(Guid id, TemplateStatus status, long expectedVersion, CancellationToken cancellationToken);
}

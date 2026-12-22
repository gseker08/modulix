using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Templates;

/// <summary>İş kuralı ihlali (400); ileti kullanıcıya gösterilir.</summary>
public sealed class TemplateValidationException(ServerMessage message, string? field = null) : Exception(message.Text)
{
    public string? Field { get; } = field;

    public ServerMessage Localized { get; } = message;
}

/// <summary>Eşzamanlı değişiklik ya da yinelenen ad (409).</summary>
public sealed class TemplateConflictException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

/// <summary>Yetki ya da lisans engeli (403).</summary>
public sealed class TemplateForbiddenException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

/// <summary>İstenen alt kayıt (ör. seçilen imza) yok ya da çağırana görünmüyor (404).</summary>
public sealed class TemplateNotFoundException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

/// <summary>Hız sınırı (429).</summary>
public sealed class TemplateRateLimitException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

public sealed record TemplateTextView(string Language, string Subject, string BodyHtml);

public sealed record TemplateView(
    Guid Id, string Name, string? EntityKey, string? UsageLabel, TemplateScope Scope, Guid? TeamId, Guid OwnerUserId, TemplateStatus Status,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version, IReadOnlyList<TemplateTextView> Texts)
{
    /// <summary>Ek dosyalar; yalnızca tekil okumada ve ek ekleme/silme sonucunda doldurulur.</summary>
    public IReadOnlyList<TemplateAttachmentView> Attachments { get; init; } = [];
}

/// <summary>Şablon ekinin dışarı verilen bilgisi; depo anahtarı taşımaz.</summary>
public sealed record TemplateAttachmentView(Guid Id, string FileName, string ContentType, long SizeBytes, DateTimeOffset CreatedAt);

public sealed record TemplateAttachmentContent(Stream Content, string FileName, string ContentType);

public sealed record TemplateTextInput(string? Language, string? Subject, string? BodyHtml);

/// <summary>Şablon yazılırken verilen değerler.</summary>
public sealed record TemplateInput(
    string? Name, string? EntityKey, string? UsageLabel, TemplateScope Scope, Guid? TeamId, TemplateStatus Status, IReadOnlyList<TemplateTextInput>? Texts);

/// <summary>Sahip değişikliğinin sonucu; <see cref="View"/> boşsa şablon artık çağırana görünmez (kişisel devir).</summary>
public sealed record TemplateOwnerResult(TemplateView? View);

/// <summary>Önizleme ve deneme e-postası isteği: dil (boşsa firma varsayılanı) ve alanları dolduracak kayıt (kayıt türü olan şablonda).</summary>
public sealed record TemplateFillRequest(string? Language, Guid? RecordId, Guid? SignatureId = null, bool WithoutSignature = false);

public sealed record TemplateFieldOption(string Name, string Label, string Type);

public sealed record TemplateEntityOption(string EntityKey, string DisplayName, string ModuleKey, IReadOnlyList<TemplateFieldOption> Fields);

/// <summary>Alan kataloğu: kullanıcının görebildiği kayıt türleri ve alanları; gönderen alanları her şablonda vardır.</summary>
public sealed record TemplateCatalogView(IReadOnlyList<TemplateEntityOption> Entities, IReadOnlyList<string> SenderFields);

/// <summary>
/// Firmanın e-posta şablonları (ADR-0066). Okuma izni <c>core.templates.read</c> uç noktadadır; kuruluş ve ekip şablonlarını yazmak için
/// <c>core.templates.manage</c>, kişisel şablonu sahibi okuma izniyle yönetir (kontrol serviste). Görünürlük sorgu seviyesindedir; görünmeyen
/// şablon "yok" sayılır (null). Yazma, silme ve denetim kaydı (<c>core.email-template</c>, gövde içeriği olmadan) burada yapılır.
/// </summary>
public interface ITemplateAdministration
{
    Task<IReadOnlyList<TemplateView>> ListAsync(CancellationToken cancellationToken);

    Task<TemplateCatalogView> CatalogAsync(CancellationToken cancellationToken);

    /// <returns>Şablon yoksa ya da çağırana görünmüyorsa null.</returns>
    Task<TemplateView?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<TemplateView> CreateAsync(TemplateInput input, CancellationToken cancellationToken);

    /// <returns>Şablon yoksa ya da görünmüyorsa null.</returns>
    Task<TemplateView?> UpdateAsync(Guid id, TemplateInput input, long expectedVersion, CancellationToken cancellationToken);

    /// <returns>Şablon yoksa ya da görünmüyorsa false.</returns>
    Task<bool> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Yalnızca durumu değiştirir. Zaten istenen durumdaysa sürüm denetlenmez, hiçbir şey yazılmaz.</summary>
    /// <returns>Şablon yoksa ya da görünmüyorsa null.</returns>
    Task<TemplateView?> SetStatusAsync(Guid id, TemplateStatus status, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Sahibi firmanın etkin bir üyesine devreder; kişisel şablonda yeni sahibin okuma izni olmalıdır. Aynı sahipse hiçbir şey yazılmaz.</summary>
    /// <returns>Şablon yoksa ya da görünmüyorsa null.</returns>
    Task<TemplateOwnerResult?> ChangeOwnerAsync(Guid id, Guid? ownerUserId, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Etkin şablonu çağıranın yetkisiyle doldurur. Hiçbir şey yazmaz.</summary>
    /// <returns>Şablon ya da kayıt yoksa / görünmüyorsa null (ayrım yapılmaz).</returns>
    Task<TemplateFillResult?> PreviewAsync(Guid id, TemplateFillRequest request, CancellationToken cancellationToken);

    /// <summary>Doldurulmuş e-postayı yalnızca çağıranın kendi adresine "[Deneme]" önekiyle kuyruğa yazar (otomatik üretilmiş sayılır; saatlik sınır vardır).</summary>
    /// <returns>Şablon ya da kayıt yoksa null.</returns>
    Task<TemplateFillResult?> SendTestAsync(Guid id, TemplateFillRequest request, CancellationToken cancellationToken);

    /// <summary>Şablona ek dosya yükler (şablon yazma kuralı; sürüm artar).</summary>
    /// <returns>Şablon yoksa ya da görünmüyorsa null.</returns>
    Task<TemplateView?> AddAttachmentAsync(Guid id, string? fileName, byte[] content, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Eki indirmek için açar; şablonu görebilen indirir.</summary>
    /// <returns>Şablon ya da ek yoksa / görünmüyorsa null.</returns>
    Task<TemplateAttachmentContent?> OpenAttachmentAsync(Guid id, Guid attachmentId, CancellationToken cancellationToken);

    /// <summary>Eki şablondan kaldırır; içerik, kuyrukta bekleyen e-posta kalmayınca yetim temizliğinde silinir.</summary>
    /// <returns>Şablon ya da ek yoksa / görünmüyorsa null.</returns>
    Task<TemplateView?> DeleteAttachmentAsync(Guid id, Guid attachmentId, long expectedVersion, CancellationToken cancellationToken);
}

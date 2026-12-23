using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Templates.Documents;

/// <summary>
/// Belge şablonu (ADR-0066 dilim d4): kayıttan PDF belge üretmek için ad, kayıt türü, isteğe bağlı belge türü, kapsam, durum ve sayfa ayarları.
/// Dil başına gövde ve üst/alt bilgi <see cref="DocumentTemplateText"/>'tedir. Tenant verisidir: Row-Level Security ile korunur,
/// tenant dışa aktarımına ve silmesine girer.
/// </summary>
public sealed class DocumentTemplate : ITenantEntity, ICompanyShared, ITemplateScoped
{
    public const int NameMaxLength = 100;
    public const int DocumentKindMaxLength = 100;
    public const int EntityKeyMaxLength = 100;
    public const int ScopeKeyMaxLength = 60;

    /// <summary>Sayfa kenar boşluğu sınırları (milimetre).</summary>
    public const int MinMarginMm = 10;

    public const int MaxMarginMm = 40;
    public const int DefaultMarginMm = 20;

    private DocumentTemplate()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Kapsam içinde benzersizliğin anahtarı: normalize ad (<see cref="TemplateRules.NameKey"/>).</summary>
    public string NameKey { get; private set; } = string.Empty;

    /// <summary>Kapsamın benzersizlik anahtarı (<see cref="TemplateRules.ScopeKey"/>).</summary>
    public string ScopeKey { get; private set; } = string.Empty;

    /// <summary>Alan kataloğunun kayıt türü (modül beyanı); zorunludur.</summary>
    public string EntityKey { get; private set; } = string.Empty;

    /// <summary>Serbest metin "Belge türü"; isteğe bağlı.</summary>
    public string? DocumentKind { get; private set; }

    public TemplateScope Scope { get; private set; }

    public Guid? TeamId { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public TemplateStatus Status { get; private set; }

    public int MarginMm { get; private set; } = DefaultMarginMm;

    public bool ShowLogo { get; private set; }

    public bool ShowPageNumber { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid UpdatedBy { get; private set; }

    /// <summary>Eşzamanlılık belirteci: her değişiklikte bir artar.</summary>
    public long Version { get; private set; }

    public static DocumentTemplate Create(
        string name, string entityKey, string? documentKind, TemplateScope scope, Guid? teamId, TemplateStatus status,
        int marginMm, bool showLogo, bool showPageNumber, Guid userId, DateTimeOffset now)
    {
        DocumentTemplate template = new()
        {
            Id = Guid.CreateVersion7(),
            OwnerUserId = userId,
            CreatedAt = now,
            CreatedBy = userId,
            Version = 1,
        };
        template.Apply(name, entityKey, documentKind, scope, teamId, status, marginMm, showLogo, showPageNumber, userId, now);
        return template;
    }

    public void Update(
        string name, string entityKey, string? documentKind, TemplateScope scope, Guid? teamId, TemplateStatus status,
        int marginMm, bool showLogo, bool showPageNumber, Guid userId, DateTimeOffset now)
    {
        // Kişisel kapsama geçen şablonun sahibi onu değiştiren kişidir.
        if (scope == TemplateScope.Personal && Scope != TemplateScope.Personal)
        {
            OwnerUserId = userId;
        }

        Apply(name, entityKey, documentKind, scope, teamId, status, marginMm, showLogo, showPageNumber, userId, now);
        Version++;
    }

    /// <summary>Yalnızca durumu değiştirir (listeden etkinleştir / devre dışı bırak).</summary>
    public void SetStatus(TemplateStatus status, Guid userId, DateTimeOffset now)
    {
        Status = status;
        UpdatedAt = now;
        UpdatedBy = userId;
        Version++;
    }

    private void Apply(
        string name, string entityKey, string? documentKind, TemplateScope scope, Guid? teamId, TemplateStatus status,
        int marginMm, bool showLogo, bool showPageNumber, Guid userId, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);
        ArgumentOutOfRangeException.ThrowIfLessThan(marginMm, MinMarginMm);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(marginMm, MaxMarginMm);

        Name = name.Trim();
        NameKey = TemplateRules.NameKey(name);
        EntityKey = entityKey.Trim();
        DocumentKind = string.IsNullOrWhiteSpace(documentKind) ? null : documentKind.Trim();
        Scope = scope;
        TeamId = scope == TemplateScope.Team ? teamId : null;
        Status = status;
        MarginMm = marginMm;
        ShowLogo = showLogo;
        ShowPageNumber = showPageNumber;
        ScopeKey = TemplateRules.ScopeKey(scope, TeamId, OwnerUserId);
        UpdatedAt = now;
        UpdatedBy = userId;
    }
}

/// <summary>Belge şablonunun bir dildeki gövdesi (temizlenmiş HTML) ile üst ve alt bilgi metni. Şablonla birlikte silinir.</summary>
public sealed class DocumentTemplateText : ITenantEntity, ICompanyShared
{
    public const int HeaderTextMaxLength = 500;
    public const int FooterTextMaxLength = 500;

    private DocumentTemplateText()
    {
        // EF Core için
    }

    public DocumentTemplateText(Guid templateId, string language, string bodyHtml, string headerText, string footerText)
    {
        Id = Guid.CreateVersion7();
        TemplateId = templateId;
        Language = language;
        BodyHtml = bodyHtml;
        HeaderText = headerText;
        FooterText = footerText;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid TemplateId { get; private set; }

    public string Language { get; private set; } = string.Empty;

    public string BodyHtml { get; private set; } = string.Empty;

    public string HeaderText { get; private set; } = string.Empty;

    public string FooterText { get; private set; } = string.Empty;

    public void Set(string bodyHtml, string headerText, string footerText)
    {
        BodyHtml = bodyHtml;
        HeaderText = headerText;
        FooterText = footerText;
    }
}

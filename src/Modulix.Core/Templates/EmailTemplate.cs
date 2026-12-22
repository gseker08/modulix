using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Templates;

/// <summary>Şablonun kimlere göründüğü (ADR-0066).</summary>
public enum TemplateScope
{
    /// <summary>Kuruluş: herkes okur, yönetici yazar.</summary>
    Organization = 1,

    /// <summary>Ekip: yalnızca ekip üyeleri (ve yöneticiler) görür; tek ekip.</summary>
    Team = 2,

    /// <summary>Yalnızca ben: yalnızca sahibi görür; yönetici dahil başkası göremez.</summary>
    Personal = 3,
}

public enum TemplateStatus
{
    Draft = 1,
    Active = 2,
}

/// <summary>
/// E-posta şablonu (ADR-0066): ad, kayıt türü, kullanım etiketi, kapsam ve durum. Dil başına konu ve gövde <see cref="EmailTemplateText"/>'tedir.
/// Tenant verisidir: Row-Level Security ile korunur, tenant dışa aktarımına ve silmesine girer.
/// </summary>
public sealed class EmailTemplate : ITenantEntity, ICompanyShared
{
    public const int NameMaxLength = 100;
    public const int UsageLabelMaxLength = 100;
    public const int EntityKeyMaxLength = 100;
    public const int ScopeKeyMaxLength = 60;

    private EmailTemplate()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Kapsam içinde benzersizliğin anahtarı: normalize ad (<see cref="TemplateRules.NameKey"/>).</summary>
    public string NameKey { get; private set; } = string.Empty;

    /// <summary>Kapsamın benzersizlik anahtarı: "o" (kuruluş), "t:{ekip}" ya da "p:{sahip}".</summary>
    public string ScopeKey { get; private set; } = string.Empty;

    /// <summary>Alan kataloğunun kayıt türü (modül beyanı); genel şablonda boş.</summary>
    public string? EntityKey { get; private set; }

    public string? UsageLabel { get; private set; }

    public TemplateScope Scope { get; private set; }

    public Guid? TeamId { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public TemplateStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid UpdatedBy { get; private set; }

    /// <summary>Eşzamanlılık belirteci: her değişiklikte bir artar.</summary>
    public long Version { get; private set; }

    public static EmailTemplate Create(
        string name, string? entityKey, string? usageLabel, TemplateScope scope, Guid? teamId, TemplateStatus status, Guid userId, DateTimeOffset now)
    {
        EmailTemplate template = new()
        {
            Id = Guid.CreateVersion7(),
            OwnerUserId = userId,
            CreatedAt = now,
            CreatedBy = userId,
            Version = 1,
        };
        template.Apply(name, entityKey, usageLabel, scope, teamId, status, userId, now);
        return template;
    }

    public void Update(
        string name, string? entityKey, string? usageLabel, TemplateScope scope, Guid? teamId, TemplateStatus status, Guid userId, DateTimeOffset now)
    {
        // Kişisel kapsama geçen şablonun sahibi onu değiştiren kişidir.
        if (scope == TemplateScope.Personal && Scope != TemplateScope.Personal)
        {
            OwnerUserId = userId;
        }

        Apply(name, entityKey, usageLabel, scope, teamId, status, userId, now);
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

    /// <summary>İçeriğe bağlı ama bu satırda olmayan değişiklik (ek dosya): sürüm artar.</summary>
    public void Touch(Guid userId, DateTimeOffset now)
    {
        UpdatedAt = now;
        UpdatedBy = userId;
        Version++;
    }

    /// <summary>Sahibi devreder; kişisel şablonda benzersizlik anahtarı yeni sahibe göre güncellenir.</summary>
    public void ChangeOwner(Guid ownerUserId, Guid userId, DateTimeOffset now)
    {
        OwnerUserId = ownerUserId;
        ScopeKey = ScopeKeyFor(Scope);
        UpdatedAt = now;
        UpdatedBy = userId;
        Version++;
    }

    private string ScopeKeyFor(TemplateScope scope) => scope switch
    {
        TemplateScope.Team => $"t:{TeamId:N}",
        TemplateScope.Personal => $"p:{OwnerUserId:N}",
        _ => "o",
    };

    private void Apply(
        string name, string? entityKey, string? usageLabel, TemplateScope scope, Guid? teamId, TemplateStatus status, Guid userId, DateTimeOffset now)
    {
        Name = name.Trim();
        NameKey = TemplateRules.NameKey(name);
        EntityKey = string.IsNullOrWhiteSpace(entityKey) ? null : entityKey.Trim();
        UsageLabel = string.IsNullOrWhiteSpace(usageLabel) ? null : usageLabel.Trim();
        Scope = scope;
        TeamId = scope == TemplateScope.Team ? teamId : null;
        Status = status;
        ScopeKey = ScopeKeyFor(scope);
        UpdatedAt = now;
        UpdatedBy = userId;
    }
}

/// <summary>Şablonun bir dildeki konusu ve gövdesi (gövde temizlenmiş HTML'dir). Şablonla birlikte silinir.</summary>
public sealed class EmailTemplateText : ITenantEntity, ICompanyShared
{
    public const int SubjectMaxLength = 300;

    private EmailTemplateText()
    {
        // EF Core için
    }

    public EmailTemplateText(Guid templateId, string language, string subject, string bodyHtml)
    {
        Id = Guid.CreateVersion7();
        TemplateId = templateId;
        Language = language;
        Subject = subject;
        BodyHtml = bodyHtml;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid TemplateId { get; private set; }

    public string Language { get; private set; } = string.Empty;

    public string Subject { get; private set; } = string.Empty;

    public string BodyHtml { get; private set; } = string.Empty;

    public void Set(string subject, string bodyHtml)
    {
        Subject = subject;
        BodyHtml = bodyHtml;
    }
}

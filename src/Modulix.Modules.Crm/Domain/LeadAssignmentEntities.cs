namespace Modulix.Modules.Crm.Domain;

/// <summary>Atama kuralının dağıtım yöntemi: sırayla (round-robin) ya da en az açık adayı olana.</summary>
public static class LeadAssignmentDistribution
{
    public const string RoundRobin = "RoundRobin";
    public const string LeastLoaded = "LeastLoaded";

    public static IReadOnlyList<string> All { get; } = [RoundRobin, LeastLoaded];
}

/// <summary>
/// Müşteri adayı atama kuralı. Koşullar VE ile birleşir; boş koşul uygulanmaz. Sahibi boş yeni adaya, sıra (<see cref="Position"/>) küçük olan
/// ilk eşleşen etkin kural uygulanır ve aday kuralın havuzundaki bir kullanıcıya atanır. Rakip kalıbıyla sahipsizdir (kapsam yoktur);
/// okuma <c>crm.assignment-rules.read</c>, yazma <c>crm.assignment-rules.manage</c> izniyledir.
/// </summary>
public sealed class LeadAssignmentRule : CrmEntity
{
    public const int NameMaxLength = 120;
    public const int ConditionMaxLength = 100;
    public const int MaxMembersPerRule = 50;
    public const int MaxOpenLeadsLimit = 100000;

    public string Name { get; internal set; } = string.Empty;

    public int Position { get; internal set; }

    public bool IsActive { get; internal set; } = true;

    /// <summary>Aday kaynağı (<c>Lead.Source</c> seçim değeri anahtarı).</summary>
    public string? Source { get; internal set; }

    /// <summary>Sektör kodu (<c>Lead.IndustryCode</c>).</summary>
    public string? SectorKey { get; internal set; }

    public string? City { get; internal set; }

    public string? Country { get; internal set; }

    /// <summary>Kampanya (Pazarlama kaydı); modüller arası bağ olduğundan veritabanında yabancı anahtar yoktur.</summary>
    public Guid? CampaignId { get; internal set; }

    /// <summary>Aday önceliği (<see cref="LeadPriority"/>).</summary>
    public string? Priority { get; internal set; }

    public string Distribution { get; internal set; } = LeadAssignmentDistribution.RoundRobin;

    /// <summary>Satıcı başına açık aday üst sınırı; boş = sınırsız.</summary>
    public int? MaxOpenLeads { get; internal set; }
}

/// <summary>
/// Kuralın havuzundaki kullanıcı. Yazarken etkin tenant üyesi olduğu doğrulanır; atama anında yeniden doğrulanır. Üyelik kimliği
/// <c>Core.Contracts</c>'tan okunamadığı için <c>platform.Memberships</c>'e yabancı anahtar yoktur.
/// </summary>
public sealed class LeadAssignmentRuleMember : CrmEntity
{
    public Guid RuleId { get; internal set; }

    public Guid UserId { get; internal set; }

    public int Position { get; internal set; }
}

/// <summary>
/// Kuralın havuzundaki ekip: ekibin atama anındaki etkin üyeleri havuza katılır. Ekip Core'a aittir ve silinebilir; yabancı anahtar yoktur,
/// silinmiş ekibin satırı atamada yok sayılır.
/// </summary>
public sealed class LeadAssignmentRuleTeam : CrmEntity
{
    public Guid RuleId { get; internal set; }

    public Guid TeamId { get; internal set; }

    public int Position { get; internal set; }
}

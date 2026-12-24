namespace Modulix.Shared.Crm;

/// <summary>Müşteri adayı atama kuralı (okuma).</summary>
public sealed record LeadAssignmentRuleDto(
    Guid Id, long Version, string Name, int Position, bool IsActive, string? Source, string? SectorKey, string? City, string? Country,
    Guid? CampaignId, string? Priority, string Distribution, int? MaxOpenLeads);

/// <summary>Atama kuralı isteği. Koşullar boşsa uygulanmaz; <paramref name="Distribution"/>: RoundRobin ya da LeastLoaded.</summary>
public sealed record SaveLeadAssignmentRuleRequest(
    string Name, int Position = 0, bool IsActive = true, string? Source = null, string? SectorKey = null, string? City = null,
    string? Country = null, Guid? CampaignId = null, string? Priority = null, string Distribution = "RoundRobin", int? MaxOpenLeads = null,
    long? Version = null);

/// <summary>Kuralın havuzundaki kullanıcı (okuma).</summary>
public sealed record LeadAssignmentRuleMemberDto(Guid Id, long Version, Guid RuleId, Guid UserId, int Position);

/// <summary>Havuza kullanıcı ekler ya da sırasını değiştirir; <paramref name="RuleId"/> ve <paramref name="UserId"/> yalnızca oluştururken kullanılır.</summary>
public sealed record SaveLeadAssignmentRuleMemberRequest(Guid RuleId, Guid UserId, int Position = 0, long? Version = null);

/// <summary>Atama kurallarını sahipsiz adaylara uygulama isteği; kimlik verilmezse sahipsiz açık adayların ilk 200'üne uygulanır.</summary>
public sealed record ApplyLeadAssignmentRulesRequest(IReadOnlyList<Guid>? Ids = null);

/// <summary>Uygulama sonucu: atanan ve atlanan aday sayısı.</summary>
public sealed record ApplyLeadAssignmentRulesResult(int Assigned, int Skipped);

/// <summary>Kuralın havuzundaki ekip (okuma).</summary>
public sealed record LeadAssignmentRuleTeamDto(Guid Id, long Version, Guid RuleId, Guid TeamId, int Position);

/// <summary>Havuza ekip ekler ya da sırasını değiştirir; <paramref name="RuleId"/> ve <paramref name="TeamId"/> yalnızca oluştururken kullanılır.</summary>
public sealed record SaveLeadAssignmentRuleTeamRequest(Guid RuleId, Guid TeamId, int Position = 0, long? Version = null);

/// <summary>Havuza eklenebilecek ekip ve şu anki atanabilir (etkin) üye sayısı.</summary>
public sealed record LeadAssignmentTeamOptionDto(Guid Id, string Name, int AssignableMemberCount);

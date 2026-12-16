namespace Modulix.Shared.Crm;

/// <summary>Mükerrer algılama kuralı (okuma). <paramref name="EntityType"/>: company, contact, lead; <paramref name="Status"/>: Draft ya da Published.</summary>
public sealed record DuplicateRuleDto(Guid Id, long Version, string Name, string EntityType, bool IgnoreEmpty, string Status);

/// <summary>Mükerrer kuralı isteği. Yayınlı kural değiştirilemez; yayın ve geri alma ayrı uçlardadır.</summary>
public sealed record SaveDuplicateRuleRequest(string Name, string EntityType, bool IgnoreEmpty = true, long? Version = null);

/// <summary>Kural koşulu (okuma). <paramref name="Mode"/>: Exact, FirstN, LastN, Similar; <paramref name="Length"/> yalnız ilk/son N için (1-50).</summary>
public sealed record DuplicateRuleConditionDto(Guid Id, long Version, Guid RuleId, string Field, string Mode, int? Length, int Position);

/// <summary>Koşul isteği; <paramref name="RuleId"/> yalnızca oluştururken kullanılır.</summary>
public sealed record SaveDuplicateRuleConditionRequest(Guid RuleId, string Field, string Mode, int? Length = null, int Position = 0, long? Version = null);

/// <summary>Yayınlama ya da geri alma isteği; okunan sürümü taşır (çakışmada 409).</summary>
public sealed record DuplicateRuleActionRequest(long? Version = null);

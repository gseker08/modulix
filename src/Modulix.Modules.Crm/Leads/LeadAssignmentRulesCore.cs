using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Leads;

/// <summary>Atama kuralı (bellekteki görünüm). Boş koşul uygulanmaz; koşullar VE ile birleşir.</summary>
public sealed record AssignmentRule(
    Guid Id, string Name, int Position, bool IsActive, string? Source, string? SectorKey, string? City, string? Country,
    Guid? CampaignId, string? Priority, string Distribution, int? MaxOpenLeads);

/// <summary>Kural havuzundaki kullanıcı.</summary>
public sealed record AssignmentMember(Guid UserId, int Position);

/// <summary>Atamaya giren aday özellikleri.</summary>
public sealed record AssignmentFacts(string? Source, string? SectorKey, string? City, string? Country, Guid? CampaignId, string? Priority);

/// <summary>Bir satıcının yük bilgisi: açık aday sayısı ve (aynı kuralla) son atanma anı.</summary>
public sealed record AssignmentLoad(int OpenLeads, DateTimeOffset? LastAssignedAt);

/// <summary>Kuralın seçtiği sonuç.</summary>
public sealed record AssignmentChoice(Guid RuleId, Guid UserId);

/// <summary>
/// Atama kurallarının saf çekirdeği (veritabanı yok). Eşleşme: yalnızca etkin kurallar, sırası (Position), adı, kimliği; koşullar VE ile,
/// şehir ve ülke büyük-küçük harf duyarsız. Seçim: round-robin = bu kuralla en eski atanan (hiç atanmamış önce), en az yük = en az açık aday;
/// beraberlikte üye sırası. Kapasitesi dolu üye atlanır; kural eşleşir ama uygun üye yoksa sonraki kurala geçilir.
/// </summary>
public static class LeadAssignmentRulesCore
{
    /// <summary>Aday özelliklerine uyan etkin kurallar, değerlendirme sırasıyla.</summary>
    public static IReadOnlyList<AssignmentRule> Matching(IEnumerable<AssignmentRule> rules, AssignmentFacts facts) =>
        [.. rules.Where(r => r.IsActive && Matches(r, facts))
            .OrderBy(r => r.Position).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id)];

    public static bool Matches(AssignmentRule rule, AssignmentFacts facts) =>
        Same(rule.Source, facts.Source)
        && Same(rule.SectorKey, facts.SectorKey)
        && Same(rule.City, facts.City)
        && Same(rule.Country, facts.Country)
        && (rule.CampaignId is null || rule.CampaignId == facts.CampaignId)
        && Same(rule.Priority, facts.Priority);

    /// <summary>
    /// İlk uygun kuralın seçtiği kullanıcı; yoksa boş (aday sahipsiz kalır). <paramref name="membersOf"/> kuralın havuzunu (yalnız etkin üyeler),
    /// <paramref name="loadOf"/> kullanıcının kural bağlamındaki yükünü verir (kayıt yoksa yük sıfırdır).
    /// </summary>
    public static AssignmentChoice? Choose(
        IEnumerable<AssignmentRule> rules, AssignmentFacts facts,
        Func<Guid, IReadOnlyList<AssignmentMember>> membersOf, Func<Guid, Guid, AssignmentLoad?> loadOf)
    {
        foreach (var rule in Matching(rules, facts))
        {
            if (PickMember(rule, membersOf(rule.Id), user => loadOf(rule.Id, user)) is { } user)
            {
                return new AssignmentChoice(rule.Id, user);
            }
        }

        return null;
    }

    /// <summary>
    /// Doğrudan üyeler ile ekiplerden gelen üyeleri tek havuzda birleştirir: kişi bir kez sayılır; doğrudan üyelik sırası önceliklidir,
    /// yalnız ekipten gelen kişi en küçük ekip sırasını alır.
    /// </summary>
    public static IReadOnlyList<AssignmentMember> MergePool(IEnumerable<AssignmentMember> direct, IEnumerable<AssignmentMember> fromTeams)
    {
        Dictionary<Guid, int> pool = fromTeams.GroupBy(m => m.UserId).ToDictionary(g => g.Key, g => g.Min(m => m.Position));
        foreach (AssignmentMember member in direct)
        {
            pool[member.UserId] = member.Position;
        }

        return [.. pool.Select(p => new AssignmentMember(p.Key, p.Value))];
    }

    /// <summary>Kuralın havuzundan uygun kullanıcıyı seçer; kapasitesi dolu üyeler atlanır, uygun üye yoksa boş döner.</summary>
    public static Guid? PickMember(AssignmentRule rule, IReadOnlyList<AssignmentMember> members, Func<Guid, AssignmentLoad?> loadOf)
    {
        var candidates = members
            .Select(m => (Member: m, Load: loadOf(m.UserId) ?? new AssignmentLoad(0, null)))
            .Where(c => rule.MaxOpenLeads is not { } max || c.Load.OpenLeads < max)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        // Hiç atanmamış (null) en eskidir.
        DateTimeOffset Last((AssignmentMember Member, AssignmentLoad Load) c) => c.Load.LastAssignedAt ?? DateTimeOffset.MinValue;

        var ordered = rule.Distribution == LeadAssignmentDistribution.LeastLoaded
            ? candidates.OrderBy(c => c.Load.OpenLeads).ThenBy(Last).ThenBy(c => c.Member.Position).ThenBy(c => c.Member.UserId)
            : candidates.OrderBy(Last).ThenBy(c => c.Member.Position).ThenBy(c => c.Member.UserId);
        return ordered.First().Member.UserId;
    }

    private static bool Same(string? ruleValue, string? factValue) =>
        string.IsNullOrWhiteSpace(ruleValue)
        || string.Equals(Fold(ruleValue), Fold(factValue), StringComparison.Ordinal);

    // Büyük-küçük harf duyarsız karşılaştırma; Türkçe "ı"/"İ"/"i" tek harfe iner ("izmir" ile "İzmir" eşleşir).
    private static string Fold(string? value) =>
        (value ?? string.Empty).Trim().Replace('ı', 'I').Replace('İ', 'I').ToUpperInvariant();
}

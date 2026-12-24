using Microsoft.EntityFrameworkCore;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Leads;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Atama kurallarının veri katmanı: yeni (sahipsiz) adaya etkin kurallardan ilk eşleşeni uygular ve sahibi, atanma anını ve kuralı yazar
/// (seçim <see cref="LeadAssignmentRulesCore"/>'dadır). Kural bir sunucu kararıdır: kural okuma izni gerekmez. Hiçbir durumda istisna
/// fırlatmaz; kural yoksa, uygun üye yoksa ya da okuma başarısız olursa aday sahipsiz kalır (false).
/// Eşzamanlılık: kayıt boru hattı oluşturmayı açık bir işlem içinde yapmaz, bu yüzden uygulama kilidi alınmaz; aynı anda gelen iki aday
/// aynı üyeyi seçebilir (sıra yalnızca kaydedilmiş atamalara bakar). Bu bilinen sınırdır.
/// </summary>
internal static class LeadAssignmentEngine
{
    public static async Task<bool> TryAssignAsync(CrmStoreContext context, Lead lead, CancellationToken cancellationToken)
    {
        if (lead.OwnerId is not null || !LeadStatus.IsOpen(lead.Status))
        {
            return false;
        }

        AssignmentFacts facts = new(lead.Source, lead.IndustryCode, lead.City, lead.Country, lead.CampaignId, lead.Priority);
        if (await ChooseAsync(context, facts, cancellationToken) is not { } choice)
        {
            return false;
        }

        lead.OwnerId = choice.UserId;
        lead.AssignedAt = context.Now;
        lead.AssignedByRuleId = choice.RuleId;
        return true;
    }

    /// <summary>Özelliklere uyan ilk etkin kuralın seçtiği satıcı; yoksa ya da hata olursa boş. İstisna fırlatmaz (iptal hariç).</summary>
    public static async Task<AssignmentChoice?> ChooseAsync(CrmStoreContext context, AssignmentFacts facts, CancellationToken cancellationToken)
    {
        try
        {
            List<LeadAssignmentRule> ruleRows = await context.Data.Set<LeadAssignmentRule>().AsNoTracking()
                .Where(r => r.IsActive).ToListAsync(cancellationToken);
            if (ruleRows.Count == 0)
            {
                return null;
            }

            List<AssignmentRule> rules = [.. ruleRows.Select(r => new AssignmentRule(
                r.Id, r.Name, r.Position, r.IsActive, r.Source, r.SectorKey, r.City, r.Country, r.CampaignId, r.Priority, r.Distribution, r.MaxOpenLeads))];
            List<Guid> matchingIds = [.. LeadAssignmentRulesCore.Matching(rules, facts).Select(r => r.Id)];
            if (matchingIds.Count == 0)
            {
                return null;
            }

            List<LeadAssignmentRuleMember> memberRows = await context.Data.Set<LeadAssignmentRuleMember>().AsNoTracking()
                .Where(m => matchingIds.Contains(m.RuleId)).ToListAsync(cancellationToken);

            List<LeadAssignmentRuleTeam> teamRows = await context.Data.Set<LeadAssignmentRuleTeam>().AsNoTracking()
                .Where(t => matchingIds.Contains(t.RuleId)).ToListAsync(cancellationToken);
            IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> teamUsers = teamRows.Count == 0
                ? new Dictionary<Guid, IReadOnlyList<Guid>>()
                : await context.TeamMemberUserIdsAsync([.. teamRows.Select(t => t.TeamId).Distinct()], cancellationToken);

            // Havuz yalnızca etkin üyelerden oluşur (destek üyeliği ve pasif üyeler ListActiveAsync'te yoktur).
            HashSet<Guid> active = [.. (await context.Members.ListActiveAsync(cancellationToken)).Select(m => m.UserId)];
            // Silinmiş ekibin üyesi yoktur: satırı kendiliğinden yok sayılır.
            Dictionary<Guid, IReadOnlyList<AssignmentMember>> pools = matchingIds.ToDictionary(id => id, id => LeadAssignmentRulesCore.MergePool(
                memberRows.Where(m => m.RuleId == id && active.Contains(m.UserId)).Select(m => new AssignmentMember(m.UserId, m.Position)),
                teamRows.Where(t => t.RuleId == id).SelectMany(t => teamUsers.TryGetValue(t.TeamId, out IReadOnlyList<Guid>? users)
                    ? users.Where(active.Contains).Select(u => new AssignmentMember(u, t.Position))
                    : [])));
            List<Guid> poolUsers = [.. pools.Values.SelectMany(p => p.Select(m => m.UserId)).Distinct()];
            if (poolUsers.Count == 0)
            {
                return null;
            }

            Dictionary<Guid, int> open = (await context.Data.Set<Lead>().AsNoTracking()
                    .Where(l => l.OwnerId != null && poolUsers.Contains(l.OwnerId.Value) && LeadStatus.Open.Contains(l.Status))
                    .GroupBy(l => l.OwnerId!.Value)
                    .Select(g => new { UserId = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken))
                .ToDictionary(x => x.UserId, x => x.Count);

            var lastRows = await context.Data.Set<Lead>().AsNoTracking()
                .Where(l => l.AssignedByRuleId != null && matchingIds.Contains(l.AssignedByRuleId.Value)
                    && l.OwnerId != null && poolUsers.Contains(l.OwnerId.Value) && l.AssignedAt != null)
                .GroupBy(l => new { RuleId = l.AssignedByRuleId!.Value, UserId = l.OwnerId!.Value })
                .Select(g => new { g.Key.RuleId, g.Key.UserId, Last = g.Max(l => l.AssignedAt) })
                .ToListAsync(cancellationToken);
            Dictionary<(Guid, Guid), DateTimeOffset?> last = lastRows.ToDictionary(x => (x.RuleId, x.UserId), x => x.Last);

            return LeadAssignmentRulesCore.Choose(
                rules, facts,
                ruleId => pools.TryGetValue(ruleId, out IReadOnlyList<AssignmentMember>? pool) ? pool : [],
                (ruleId, userId) => new AssignmentLoad(
                    open.GetValueOrDefault(userId), last.TryGetValue((ruleId, userId), out DateTimeOffset? at) ? at : null));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Atama en iyi çabadır: hata adayın oluşmasını engellemez, aday sahipsiz kalır.
            return null;
        }
    }
}

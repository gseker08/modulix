using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Reporting;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Satış hedefinin kayıt kapsamı (ADR-0081); liste, tek kayıt, revizyon ve satış raporları aynı kuralı kullanır. Sahip kümesi "Tümü" ise (null) süzgeç yoktur.
/// Okuma: firma hedefi izni olan herkese; kullanıcı hedefi sahibi kapsamdaysa; ekip hedefi okuyan ekip üyesiyse ya da ekibin bütün etkin üyeleri kapsamdaysa.
/// Yazma: firma hedefi yazılamaz; ekip hedefi yalnız bütün etkin üyeler kapsamdaysa (üyelik yazma vermez); kullanıcı hedefi sahibi kapsamdaysa.
/// Üyesi olmayan (ya da silinmiş) ekibin hedefi yalnız "Tümü" kapsamında görünür.
/// </summary>
internal sealed class SalesTargetScope(CrmStoreContext context)
{
    /// <summary>Hedef okumanın sahip kümesi; null ise kısıt yoktur.</summary>
    public Task<IReadOnlySet<Guid>?> ReadOwnersAsync(CancellationToken cancellationToken) =>
        context.Access.GetOwnersAsync(CrmModule.Entities.SalesTarget, RecordScopeOperation.Read, cancellationToken);

    /// <summary>Okuma kuralını sorguya uygular (sayfalama ve toplam doğru kalır).</summary>
    public async Task<IQueryable<SalesTarget>> VisibleAsync(IQueryable<SalesTarget> source, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        var teamIds = await context.Data.Set<SalesTarget>().AsNoTracking()
            .Where(t => t.ScopeType == TargetScope.Team && t.ScopeTeamId != null)
            .Select(t => t.ScopeTeamId!.Value).Distinct().ToListAsync(cancellationToken);
        var members = await context.TeamMemberUserIdsAsync(teamIds, cancellationToken);
        var teams = members.Where(m => IsMember(m.Value) || Covers(owners, m.Value)).Select(m => (Guid?)m.Key).ToList();
        var users = owners.Select(id => (Guid?)id).ToList();
        return source.Where(t => t.ScopeType == TargetScope.Tenant
            || (t.ScopeType == TargetScope.User && users.Contains(t.ScopeUserId))
            || (t.ScopeType == TargetScope.Team && teams.Contains(t.ScopeTeamId)));
    }

    /// <summary>Tek hedef için işleme göre kapsam kuralı.</summary>
    public async Task<bool> AllowsAsync(RecordData record, IReadOnlySet<Guid> owners, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        var reading = operation == RecordScopeOperation.Read;
        switch (Text(record, "scopeType"))
        {
            case TargetScope.Tenant:
                return reading;
            case TargetScope.User:
                return Guid.TryParse(Text(record, "scopeUserId"), out var user) && owners.Contains(user);
            case TargetScope.Team when Guid.TryParse(Text(record, "scopeTeamId"), out var teamId):
                var members = await context.TeamMemberUserIdsAsync([teamId], cancellationToken);
                return members.TryGetValue(teamId, out var users) && ((reading && IsMember(users)) || Covers(owners, users));
            default:
                return false;
        }
    }

    private bool IsMember(IReadOnlyList<Guid> members) => context.CurrentUserId is { } current && members.Contains(current);

    private static bool Covers(IReadOnlySet<Guid> owners, IReadOnlyList<Guid> members) => members.Count > 0 && members.All(owners.Contains);

    private static string? Text(RecordData record, string name) => record.Values[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

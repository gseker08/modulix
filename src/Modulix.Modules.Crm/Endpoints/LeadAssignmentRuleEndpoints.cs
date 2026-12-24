using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Müşteri adayı atama kuralı tanım uçları (/api/crm/lead-assignment-rules, /lead-assignment-rule-members ve /lead-assignment-rule-teams). Kayıt boru hattındandır;
/// okuma <c>crm.assignment-rules.read</c>, yazma <c>crm.assignment-rules.manage</c>. Havuz listesi <c>?ruleId=</c> ile süzülür.
/// </summary>
internal static class LeadAssignmentRuleEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        ResourceEndpoints.MapResource<LeadAssignmentRuleDto, SaveLeadAssignmentRuleRequest>(crm, "/api/crm", "lead-assignment-rules",
            CrmModule.Entities.LeadAssignmentRule, CrmModule.Permissions.AssignmentRulesRead, CrmModule.Permissions.AssignmentRulesManage);
        ResourceEndpoints.MapResource<LeadAssignmentRuleMemberDto, SaveLeadAssignmentRuleMemberRequest>(crm, "/api/crm", "lead-assignment-rule-members",
            CrmModule.Entities.LeadAssignmentRuleMember, CrmModule.Permissions.AssignmentRulesRead, CrmModule.Permissions.AssignmentRulesManage);
        ResourceEndpoints.MapResource<LeadAssignmentRuleTeamDto, SaveLeadAssignmentRuleTeamRequest>(crm, "/api/crm", "lead-assignment-rule-teams",
            CrmModule.Entities.LeadAssignmentRuleTeam, CrmModule.Permissions.AssignmentRulesRead, CrmModule.Permissions.AssignmentRulesManage);

        // Ekip listesi (/api/teams) kullanıcı yönetimi izni ister; kural ekranı için ad ve atanabilir üye sayısı burada verilir.
        crm.MapGet("/lead-assignment-rule-teams/options", TeamOptionsAsync).RequirePermission(CrmModule.Permissions.AssignmentRulesRead);
    }

    private static async Task<IResult> TeamOptionsAsync(ITeamDirectory teams, CancellationToken cancellationToken)
    {
        IReadOnlyList<TeamInfo> list = await teams.ListAsync(cancellationToken);
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> members = await teams.ActiveMemberUserIdsAsync([.. list.Select(t => t.Id)], cancellationToken);
        return Results.Ok(list.Select(t => new LeadAssignmentTeamOptionDto(
            t.Id, t.Name, members.TryGetValue(t.Id, out IReadOnlyList<Guid>? users) ? users.Count : 0)).ToList());
    }
}

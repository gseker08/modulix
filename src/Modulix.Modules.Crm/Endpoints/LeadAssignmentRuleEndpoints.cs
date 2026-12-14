using Microsoft.AspNetCore.Routing;
using Modulix.Core.Hosting;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Müşteri adayı atama kuralı tanım uçları (/api/crm/lead-assignment-rules ve /lead-assignment-rule-members). Kayıt boru hattındandır;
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
    }
}

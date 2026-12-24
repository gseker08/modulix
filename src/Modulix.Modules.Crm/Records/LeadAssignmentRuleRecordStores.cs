using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Müşteri adayı atama kuralı: "crm.lead-assignment-rule". Rakip kalıbıyla sahipsizdir; okuma <c>crm.assignment-rules.read</c>,
/// yazma ve silme <c>crm.assignment-rules.manage</c>. Ad tenant içinde benzersizdir; kural silinince havuz üyeleri de silinir.
/// </summary>
internal sealed class LeadAssignmentRuleRecordStore(CrmStoreContext context) : CrmRecordStore<LeadAssignmentRule>(context)
{
    public override string EntityKey => CrmModule.Entities.LeadAssignmentRule;

    protected override string ReadPermission => CrmModule.Permissions.AssignmentRulesRead;

    protected override string WritePermission => CrmModule.Permissions.AssignmentRulesManage;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<LeadAssignmentRule>> Fields { get; } =
    [
        Field.Text<LeadAssignmentRule>("name", LeadAssignmentRule.NameMaxLength, r => r.Name, (r, v) => r.Name = v!, required: true),
        Field.Count<LeadAssignmentRule>("position", r => r.Position, (r, v) => r.Position = v),
        Field.Flag<LeadAssignmentRule>("isActive", r => r.IsActive, (r, v) => r.IsActive = v),
        Field.ListChoice<LeadAssignmentRule>("source", CrmModule.Lists.LeadSource, r => r.Source, (r, v) => r.Source = v, required: false),
        Field.Text<LeadAssignmentRule>("sectorKey", LeadAssignmentRule.ConditionMaxLength, r => r.SectorKey, (r, v) => r.SectorKey = v),
        Field.Text<LeadAssignmentRule>("city", LeadAssignmentRule.ConditionMaxLength, r => r.City, (r, v) => r.City = v),
        Field.Text<LeadAssignmentRule>("country", LeadAssignmentRule.ConditionMaxLength, r => r.Country, (r, v) => r.Country = v),
        Field.Id<LeadAssignmentRule>("campaignId", r => r.CampaignId, (r, v) => r.CampaignId = v),
        Field.OptionalChoice<LeadAssignmentRule>("priority", LeadPriority.All, r => r.Priority, (r, v) => r.Priority = v),
        Field.Choice<LeadAssignmentRule>("distribution", LeadAssignmentDistribution.All, r => r.Distribution, (r, v) => r.Distribution = v),
        OptionalCount("maxOpenLeads", 1, LeadAssignmentRule.MaxOpenLeadsLimit, r => r.MaxOpenLeads, (r, v) => r.MaxOpenLeads = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<LeadAssignmentRule>> Filters { get; } =
        new Dictionary<string, RecordFilter<LeadAssignmentRule>>
        {
            ["isActive"] = (q, v, _) => bool.TryParse(v, out bool active) ? q.Where(r => r.IsActive == active) : null,
        };

    protected override IOrderedQueryable<LeadAssignmentRule> Order(IQueryable<LeadAssignmentRule> source) =>
        source.OrderBy(r => r.Position).ThenBy(r => r.Name);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = ["position", "-position", "name", "-name"];

    protected override IOrderedQueryable<LeadAssignmentRule> Order(IQueryable<LeadAssignmentRule> source, string? sort) => sort switch
    {
        "-position" => source.OrderByDescending(r => r.Position).ThenBy(r => r.Name),
        "name" => source.OrderBy(r => r.Name),
        "-name" => source.OrderByDescending(r => r.Name),
        _ => Order(source),
    };

    protected override IQueryable<LeadAssignmentRule> Search(IQueryable<LeadAssignmentRule> source, string term) =>
        source.Where(r => r.Name.Contains(term));

    protected override async Task AppliedAsync(LeadAssignmentRule entity, JsonObject values, CancellationToken cancellationToken)
    {
        entity.Name = entity.Name.Trim();
        if (entity.Name.Length == 0)
        {
            throw new RecordValidationException([new RecordFieldError("name", ServerMessages.Validation.Required)]);
        }

        // Koşul metinleri kırpılır; boş metin "koşul yok" demektir.
        entity.Source = Clean(entity.Source);
        entity.SectorKey = Clean(entity.SectorKey);
        entity.City = Clean(entity.City);
        entity.Country = Clean(entity.Country);

        if (await Context.Data.Set<LeadAssignmentRule>().AnyAsync(r => r.Id != entity.Id && r.Name == entity.Name, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("name", CrmMessages.AssignmentRule.NameTaken)]);
        }
    }

    protected override async Task BeforeDeleteAsync(LeadAssignmentRule entity, CancellationToken cancellationToken)
    {
        // Havuz kuralın parçasıdır: kuralla birlikte kalkar. Adaydaki AssignedByRuleId izi yabancı anahtarsızdır, eski kimlik olarak kalır.
        var members = await Context.Data.Set<LeadAssignmentRuleMember>().Where(m => m.RuleId == entity.Id).ToListAsync(cancellationToken);
        Context.Data.Set<LeadAssignmentRuleMember>().RemoveRange(members);
        var teams = await Context.Data.Set<LeadAssignmentRuleTeam>().Where(t => t.RuleId == entity.Id).ToListAsync(cancellationToken);
        Context.Data.Set<LeadAssignmentRuleTeam>().RemoveRange(teams);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Boş bırakılabilen pozitif tam sayı alanı (ör. açık aday üst sınırı); boş = sınırsız.</summary>
    private static RecordField<LeadAssignmentRule> OptionalCount(
        string name, int min, int max, Func<LeadAssignmentRule, int?> get, Action<LeadAssignmentRule, int?> set) =>
        new(name, required: false, nullable: true, node =>
                node.GetValueKind() == JsonValueKind.Number && node.AsValue().TryGetValue<int>(out int number) && number >= min && number <= max
                    ? ParsedValue.Of(number)
                    : ParsedValue.Fail(ServerMessages.Validation.IntegerRange(min, max)),
            e => get(e) is { } value ? JsonValue.Create(value) : null,
            (e, v) => set(e, (int?)v));
}

/// <summary>
/// Atama kuralı havuz üyesi: "crm.lead-assignment-rule-member". İzinler kuralla aynıdır. Kullanıcı yalnızca oluştururken verilir ve etkin
/// tenant üyesi olmalıdır; kural başına en çok 50 kullanıcı, aynı kullanıcı kuralda bir kez bulunur.
/// </summary>
internal sealed class LeadAssignmentRuleMemberRecordStore(CrmStoreContext context) : CrmRecordStore<LeadAssignmentRuleMember>(context)
{
    private bool creating;

    public override string EntityKey => CrmModule.Entities.LeadAssignmentRuleMember;

    protected override string ReadPermission => CrmModule.Permissions.AssignmentRulesRead;

    protected override string WritePermission => CrmModule.Permissions.AssignmentRulesManage;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<LeadAssignmentRuleMember>> Fields { get; } =
    [
        Field.SharedId<LeadAssignmentRuleMember>("ruleId", m => m.RuleId),
        Field.CreateOnlyId<LeadAssignmentRuleMember>("userId", m => m.UserId == Guid.Empty ? null : m.UserId),
        Field.Count<LeadAssignmentRuleMember>("position", m => m.Position, (m, v) => m.Position = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<LeadAssignmentRuleMember>> Filters { get; } =
        new Dictionary<string, RecordFilter<LeadAssignmentRuleMember>>
        {
            ["ruleId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(m => m.RuleId == id) : null,
        };

    protected override IOrderedQueryable<LeadAssignmentRuleMember> Order(IQueryable<LeadAssignmentRuleMember> source) =>
        source.OrderBy(m => m.RuleId).ThenBy(m => m.Position).ThenBy(m => m.CreatedAt);

    protected override IQueryable<LeadAssignmentRuleMember> Search(IQueryable<LeadAssignmentRuleMember> source, string term) => source;

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        LeadAssignmentRuleMember entity, JsonObject values, CancellationToken cancellationToken)
    {
        Guid? ruleId = FieldNamed("ruleId").Parse(values["ruleId"]).Value as Guid?;
        Guid? userId = FieldNamed("userId").Parse(values["userId"]).Value as Guid?;
        if (ruleId is null)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", ServerMessages.Validation.Required)]);
        }

        if (userId is null)
        {
            throw new RecordValidationException([new RecordFieldError("userId", ServerMessages.Validation.Required)]);
        }

        if (!await Context.Data.Set<LeadAssignmentRule>().AnyAsync(r => r.Id == ruleId.Value, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", CrmMessages.AssignmentRule.RuleNotFound)]);
        }

        if (!await Context.Members.IsActiveMemberAsync(userId.Value, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("userId", CrmMessages.AssignmentRule.UserNotMember)]);
        }

        if (await Context.Data.Set<LeadAssignmentRuleMember>().AnyAsync(m => m.RuleId == ruleId.Value && m.UserId == userId.Value, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("userId", CrmMessages.AssignmentRule.MemberExists)]);
        }

        if (await LeadAssignmentPool.CountRowsAsync(Context, ruleId.Value, cancellationToken) >= LeadAssignmentRule.MaxMembersPerRule)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", CrmMessages.AssignmentRule.MemberLimit(LeadAssignmentRule.MaxMembersPerRule))]);
        }

        creating = true;
        entity.RuleId = ruleId.Value;
        entity.UserId = userId.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(LeadAssignmentRuleMember entity, JsonObject values, CancellationToken cancellationToken)
    {
        bool isNew = creating;
        creating = false;

        // Sıra verilmezse (0) üye havuzun sonuna eklenir.
        if (isNew && entity.Position == 0)
        {
            int? last = await Context.Data.Set<LeadAssignmentRuleMember>().Where(m => m.RuleId == entity.RuleId)
                .Select(m => (int?)m.Position).MaxAsync(cancellationToken);
            entity.Position = (last ?? 0) + 1;
        }
    }
}

/// <summary>Kural havuzunun satır sayısı: 50 sınırı kullanıcı ve ekip satırlarının toplamına uygulanır.</summary>
internal static class LeadAssignmentPool
{
    public static async Task<int> CountRowsAsync(CrmStoreContext context, Guid ruleId, CancellationToken cancellationToken) =>
        await context.Data.Set<LeadAssignmentRuleMember>().CountAsync(m => m.RuleId == ruleId, cancellationToken)
        + await context.Data.Set<LeadAssignmentRuleTeam>().CountAsync(t => t.RuleId == ruleId, cancellationToken);
}

/// <summary>
/// Atama kuralı havuz ekibi: "crm.lead-assignment-rule-team". İzinler kuralla aynıdır. Ekip yalnızca oluştururken verilir; firmanın ekibi
/// olmalıdır (departman varsayılan ekibi seçilemez) ve aynı ekip kuralda bir kez bulunur.
/// </summary>
internal sealed class LeadAssignmentRuleTeamRecordStore(CrmStoreContext context) : CrmRecordStore<LeadAssignmentRuleTeam>(context)
{
    private bool creating;

    public override string EntityKey => CrmModule.Entities.LeadAssignmentRuleTeam;

    protected override string ReadPermission => CrmModule.Permissions.AssignmentRulesRead;

    protected override string WritePermission => CrmModule.Permissions.AssignmentRulesManage;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<LeadAssignmentRuleTeam>> Fields { get; } =
    [
        Field.SharedId<LeadAssignmentRuleTeam>("ruleId", t => t.RuleId),
        Field.CreateOnlyId<LeadAssignmentRuleTeam>("teamId", t => t.TeamId == Guid.Empty ? null : t.TeamId),
        Field.Count<LeadAssignmentRuleTeam>("position", t => t.Position, (t, v) => t.Position = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<LeadAssignmentRuleTeam>> Filters { get; } =
        new Dictionary<string, RecordFilter<LeadAssignmentRuleTeam>>
        {
            ["ruleId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(t => t.RuleId == id) : null,
        };

    protected override IOrderedQueryable<LeadAssignmentRuleTeam> Order(IQueryable<LeadAssignmentRuleTeam> source) =>
        source.OrderBy(t => t.RuleId).ThenBy(t => t.Position).ThenBy(t => t.CreatedAt);

    protected override IQueryable<LeadAssignmentRuleTeam> Search(IQueryable<LeadAssignmentRuleTeam> source, string term) => source;

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        LeadAssignmentRuleTeam entity, JsonObject values, CancellationToken cancellationToken)
    {
        Guid? ruleId = FieldNamed("ruleId").Parse(values["ruleId"]).Value as Guid?;
        Guid? teamId = FieldNamed("teamId").Parse(values["teamId"]).Value as Guid?;
        if (ruleId is null)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", ServerMessages.Validation.Required)]);
        }

        if (teamId is null)
        {
            throw new RecordValidationException([new RecordFieldError("teamId", ServerMessages.Validation.Required)]);
        }

        if (!await Context.Data.Set<LeadAssignmentRule>().AnyAsync(r => r.Id == ruleId.Value, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", CrmMessages.AssignmentRule.RuleNotFound)]);
        }

        if (!await Context.TeamExistsAsync(teamId.Value, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("teamId", CrmMessages.AssignmentRule.TeamNotFound)]);
        }

        if (await Context.Data.Set<LeadAssignmentRuleTeam>().AnyAsync(t => t.RuleId == ruleId.Value && t.TeamId == teamId.Value, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("teamId", CrmMessages.AssignmentRule.TeamExists)]);
        }

        if (await LeadAssignmentPool.CountRowsAsync(Context, ruleId.Value, cancellationToken) >= LeadAssignmentRule.MaxMembersPerRule)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", CrmMessages.AssignmentRule.MemberLimit(LeadAssignmentRule.MaxMembersPerRule))]);
        }

        creating = true;
        entity.RuleId = ruleId.Value;
        entity.TeamId = teamId.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(LeadAssignmentRuleTeam entity, JsonObject values, CancellationToken cancellationToken)
    {
        bool isNew = creating;
        creating = false;

        // Sıra verilmezse (0) ekip havuzun sonuna eklenir.
        if (isNew && entity.Position == 0)
        {
            int? last = await Context.Data.Set<LeadAssignmentRuleTeam>().Where(t => t.RuleId == entity.RuleId)
                .Select(t => (int?)t.Position).MaxAsync(cancellationToken);
            entity.Position = (last ?? 0) + 1;
        }
    }
}

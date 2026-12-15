using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Mükerrer algılama kuralı: "crm.duplicate-rule". Okuma <c>crm.duplicate-rules.read</c>, yazma ve silme <c>crm.duplicate-rules.manage</c>.
/// Yayınlı kural salt okunurdur (409); yayına geçişte koşullar doğrulanır ve tür başına en çok 5 yayınlı kural kuralı, işlem kapsamlı kilit
/// altında sayılıp yazılır (eşzamanlı iki yayın sınırı aşamaz).
/// </summary>
internal sealed class DuplicateRuleRecordStore(CrmStoreContext context) : CrmRecordStore<DuplicateRule>(context)
{
    public override string EntityKey => CrmModule.Entities.DuplicateRule;

    protected override string ReadPermission => CrmModule.Permissions.DuplicateRulesRead;

    protected override string WritePermission => CrmModule.Permissions.DuplicateRulesManage;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<DuplicateRule>> Fields { get; } =
    [
        Field.Text<DuplicateRule>("name", DuplicateRule.NameMaxLength, r => r.Name, (r, v) => r.Name = v!, required: true),
        Field.Choice<DuplicateRule>("entityType", DuplicateRuleTypes.All, r => r.EntityType, (r, v) => r.EntityType = v),
        Field.Flag<DuplicateRule>("ignoreEmpty", r => r.IgnoreEmpty, (r, v) => r.IgnoreEmpty = v),
        Field.Choice<DuplicateRule>("status", DuplicateRuleStatus.All, r => r.Status, (r, v) => r.Status = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DuplicateRule>> Filters { get; } =
        new Dictionary<string, RecordFilter<DuplicateRule>>
        {
            ["entityType"] = (q, v, _) => q.Where(r => r.EntityType == v),
            ["status"] = (q, v, _) => q.Where(r => r.Status == v),
        };

    protected override IOrderedQueryable<DuplicateRule> Order(IQueryable<DuplicateRule> source) => source.OrderBy(r => r.EntityType).ThenBy(r => r.Name);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = ["name", "-name", "entityType", "-entityType", "status", "-status"];

    protected override IOrderedQueryable<DuplicateRule> Order(IQueryable<DuplicateRule> source, string? sort) => sort switch
    {
        "name" => source.OrderBy(r => r.Name),
        "-name" => source.OrderByDescending(r => r.Name),
        "entityType" => source.OrderBy(r => r.EntityType).ThenBy(r => r.Name),
        "-entityType" => source.OrderByDescending(r => r.EntityType).ThenBy(r => r.Name),
        "status" => source.OrderBy(r => r.Status).ThenBy(r => r.Name),
        "-status" => source.OrderByDescending(r => r.Status).ThenBy(r => r.Name),
        _ => Order(source),
    };

    protected override IQueryable<DuplicateRule> Search(IQueryable<DuplicateRule> source, string term) => source.Where(r => r.Name.Contains(term));

    protected override async Task AppliedAsync(DuplicateRule entity, JsonObject values, CancellationToken cancellationToken)
    {
        entity.Name = entity.Name.Trim();
        if (entity.Name.Length == 0)
        {
            throw new RecordValidationException([new RecordFieldError("name", ServerMessages.Validation.Required)]);
        }

        // Kaydın veritabanındaki hali: yayınlı kuralın değişmediğini ve durum geçişini buradan anlarız.
        var before = await Context.Data.Set<DuplicateRule>().AsNoTracking().Where(r => r.Id == entity.Id)
            .Select(r => new { r.Name, r.EntityType, r.IgnoreEmpty, r.Status }).SingleOrDefaultAsync(cancellationToken);

        if (await Context.Data.Set<DuplicateRule>().AnyAsync(r => r.Id != entity.Id && r.EntityType == entity.EntityType && r.Name == entity.Name, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("name", CrmMessages.DuplicateRules.NameTaken)]);
        }

        if (before is null)
        {
            // Yeni kural her zaman taslaktır; koşullar sonra eklenir, yayın ayrı adımdır.
            entity.Status = DuplicateRuleStatus.Draft;
            return;
        }

        // Durum yalnızca yayınlama/yayından kaldırma uçlarından (kilitli işlem, kapı açık) değişir; genel yazma yolu yayın sınırını atlayamaz.
        if (entity.Status != before.Status && !Context.DuplicateRuleGate.IsOpen)
        {
            throw new RecordValidationException([new RecordFieldError("status", CrmMessages.DuplicateRules.StatusActionOnly)]);
        }

        bool changed = before.Name != entity.Name || before.EntityType != entity.EntityType || before.IgnoreEmpty != entity.IgnoreEmpty;
        if (before.Status == DuplicateRuleStatus.Published && (changed || entity.Status == DuplicateRuleStatus.Published))
        {
            throw new RecordConflictException(CrmMessages.DuplicateRules.PublishedReadOnly);
        }

        if (before.Status == DuplicateRuleStatus.Draft && entity.Status == DuplicateRuleStatus.Published)
        {
            await EnsurePublishableAsync(entity, cancellationToken);
        }
    }

    private async Task EnsurePublishableAsync(DuplicateRule entity, CancellationToken cancellationToken)
    {
        // Sayım ile yazma aynı işlemde: tenant başına işlem kapsamlı kilit, kilidi bekleyen yayın öncekinin yazdığını görerek sayar.
        // Kilit yayın ucunda (RunAtomicAsync içinde, kayıt yüklenmeden önce) alınır: ITransactionLock izleyiciyi temizlediği için
        // burada alınırsa yazılacak kayıt kaybolur. Sayım ve yazma aynı kilit ve işlem altındadır.
        var set = Context.Data.Set<DuplicateRule>();

        List<DuplicateRuleCondition> conditions = await Context.Data.Set<DuplicateRuleCondition>().AsNoTracking()
            .Where(c => c.RuleId == entity.Id).ToListAsync(cancellationToken);
        if (conditions.Count is 0 or > DuplicateRule.MaxConditions)
        {
            throw new RecordValidationException([new RecordFieldError("status", CrmMessages.DuplicateRules.ConditionCount(DuplicateRule.MaxConditions))]);
        }

        foreach (DuplicateRuleCondition condition in conditions)
        {
            if (DuplicateFieldCatalog.Validate(entity.EntityType, condition.Field, condition.Mode, condition.Length) is { } error)
            {
                throw new RecordValidationException([new RecordFieldError("status", error.Message)]);
            }
        }

        if (DuplicateFieldCatalog.ValidateSet(entity.EntityType, conditions.Select(c => c.Field)) is { } setError)
        {
            throw new RecordValidationException([new RecordFieldError("status", setError.Message)]);
        }

        int published = await set.AsNoTracking().CountAsync(
            r => r.Id != entity.Id && r.EntityType == entity.EntityType && r.Status == DuplicateRuleStatus.Published, cancellationToken);
        if (published >= DuplicateRule.MaxPublishedPerType)
        {
            throw new RecordValidationException([new RecordFieldError("status", CrmMessages.DuplicateRules.PublishLimit(DuplicateRule.MaxPublishedPerType))]);
        }
    }

    protected override async Task BeforeDeleteAsync(DuplicateRule entity, CancellationToken cancellationToken)
    {
        if (entity.Status == DuplicateRuleStatus.Published)
        {
            throw new RecordConflictException(CrmMessages.DuplicateRules.PublishedReadOnly);
        }

        // Koşullar kuralın parçasıdır: kuralla birlikte kalkar.
        List<DuplicateRuleCondition> conditions = await Context.Data.Set<DuplicateRuleCondition>().Where(c => c.RuleId == entity.Id).ToListAsync(cancellationToken);
        Context.Data.Set<DuplicateRuleCondition>().RemoveRange(conditions);
    }
}

/// <summary>
/// Mükerrer kuralı koşulu: "crm.duplicate-rule-condition". İzinler kuralla aynıdır. Yalnızca taslak kurala koşul eklenir, değiştirilir ya da
/// silinir; kural başına en çok 3 koşul; alan, eşleşme biçimi ve N, kuralın türünün kataloğuna göre doğrulanır.
/// </summary>
internal sealed class DuplicateRuleConditionRecordStore(CrmStoreContext context) : CrmRecordStore<DuplicateRuleCondition>(context)
{
    private bool creating;

    public override string EntityKey => CrmModule.Entities.DuplicateRuleCondition;

    protected override string ReadPermission => CrmModule.Permissions.DuplicateRulesRead;

    protected override string WritePermission => CrmModule.Permissions.DuplicateRulesManage;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<DuplicateRuleCondition>> Fields { get; } =
    [
        Field.SharedId<DuplicateRuleCondition>("ruleId", c => c.RuleId),
        Field.Choice<DuplicateRuleCondition>("field", [.. DuplicateFieldCatalog.AllKeys], c => c.Field, (c, v) => c.Field = v),
        Field.Choice<DuplicateRuleCondition>("mode", DuplicateRuleMode.All, c => c.Mode, (c, v) => c.Mode = v),
        OptionalLength("length", c => c.Length, (c, v) => c.Length = v),
        Field.Count<DuplicateRuleCondition>("position", c => c.Position, (c, v) => c.Position = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DuplicateRuleCondition>> Filters { get; } =
        new Dictionary<string, RecordFilter<DuplicateRuleCondition>>
        {
            ["ruleId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(c => c.RuleId == id) : null,
        };

    protected override IOrderedQueryable<DuplicateRuleCondition> Order(IQueryable<DuplicateRuleCondition> source) =>
        source.OrderBy(c => c.RuleId).ThenBy(c => c.Position).ThenBy(c => c.CreatedAt);

    protected override IQueryable<DuplicateRuleCondition> Search(IQueryable<DuplicateRuleCondition> source, string term) => source;

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        DuplicateRuleCondition entity, JsonObject values, CancellationToken cancellationToken)
    {
        Guid? ruleId = FieldNamed("ruleId").Parse(values["ruleId"]).Value as Guid?;
        if (ruleId is null)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", ServerMessages.Validation.Required)]);
        }

        string? status = await Context.Data.Set<DuplicateRule>().AsNoTracking().Where(r => r.Id == ruleId.Value)
            .Select(r => r.Status).SingleOrDefaultAsync(cancellationToken);
        if (status is null)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", CrmMessages.DuplicateRules.RuleNotFound)]);
        }

        if (status != DuplicateRuleStatus.Draft)
        {
            throw new RecordConflictException(CrmMessages.DuplicateRules.PublishedReadOnly);
        }

        if (await Context.Data.Set<DuplicateRuleCondition>().CountAsync(c => c.RuleId == ruleId.Value, cancellationToken) >= DuplicateRule.MaxConditions)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", CrmMessages.DuplicateRules.ConditionCount(DuplicateRule.MaxConditions))]);
        }

        creating = true;
        entity.RuleId = ruleId.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(DuplicateRuleCondition entity, JsonObject values, CancellationToken cancellationToken)
    {
        bool isNew = creating;
        creating = false;

        var rule = await Context.Data.Set<DuplicateRule>().AsNoTracking().Where(r => r.Id == entity.RuleId)
            .Select(r => new { r.EntityType, r.Status }).SingleOrDefaultAsync(cancellationToken);
        if (rule is null)
        {
            throw new RecordValidationException([new RecordFieldError("ruleId", CrmMessages.DuplicateRules.RuleNotFound)]);
        }

        if (rule.Status != DuplicateRuleStatus.Draft)
        {
            throw new RecordConflictException(CrmMessages.DuplicateRules.PublishedReadOnly);
        }

        if (!DuplicateRuleMode.UsesLength(entity.Mode))
        {
            entity.Length = null;
        }

        if (DuplicateFieldCatalog.Validate(rule.EntityType, entity.Field, entity.Mode, entity.Length) is { } error)
        {
            throw new RecordValidationException([error]);
        }

        // Kuralın diğer koşullarıyla birlikte küme kuralı (firma/kişide en çok bir e-posta/telefon).
        List<string> siblings = await Context.Data.Set<DuplicateRuleCondition>().AsNoTracking()
            .Where(c => c.RuleId == entity.RuleId && c.Id != entity.Id).Select(c => c.Field).ToListAsync(cancellationToken);
        if (DuplicateFieldCatalog.ValidateSet(rule.EntityType, [.. siblings, entity.Field]) is { } setError)
        {
            throw new RecordValidationException([setError]);
        }

        // Sıra verilmezse koşul kuralın sonuna eklenir.
        if (isNew && entity.Position == 0)
        {
            int? last = await Context.Data.Set<DuplicateRuleCondition>().Where(c => c.RuleId == entity.RuleId)
                .Select(c => (int?)c.Position).MaxAsync(cancellationToken);
            entity.Position = (last ?? 0) + 1;
        }
    }

    protected override async Task BeforeDeleteAsync(DuplicateRuleCondition entity, CancellationToken cancellationToken)
    {
        string? status = await Context.Data.Set<DuplicateRule>().AsNoTracking().Where(r => r.Id == entity.RuleId)
            .Select(r => r.Status).SingleOrDefaultAsync(cancellationToken);
        if (status is not null && status != DuplicateRuleStatus.Draft)
        {
            throw new RecordConflictException(CrmMessages.DuplicateRules.PublishedReadOnly);
        }
    }

    /// <summary>İlk/son N uzunluğu: boş bırakılabilir; verilirse 1-50 tam sayı (kural türüne göre zorunluluk <c>AppliedAsync</c>'te).</summary>
    private static RecordField<DuplicateRuleCondition> OptionalLength(
        string name, Func<DuplicateRuleCondition, int?> get, Action<DuplicateRuleCondition, int?> set) =>
        new(name, required: false, nullable: true, node =>
                node.GetValueKind() == JsonValueKind.Number && node.AsValue().TryGetValue<int>(out int number)
                    && number >= DuplicateRuleCondition.MinLength && number <= DuplicateRuleCondition.MaxLength
                    ? ParsedValue.Of(number)
                    : ParsedValue.Fail(ServerMessages.Validation.IntegerRange(DuplicateRuleCondition.MinLength, DuplicateRuleCondition.MaxLength)),
            e => get(e) is { } value ? JsonValue.Create(value) : null,
            (e, v) => set(e, (int?)v));
}

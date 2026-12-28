using Modulix.Core.Automation;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Customization;
using Modulix.Core.Modules;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing.Journeys;

namespace Modulix.Modules.Marketing.Tests;

/// <summary>
/// Yolculuk kural şablonları (ADR-0027, ADR-0056): gerçek katalog ve doğrulayıcıyla yalnızca içerik kimlikleri firmaya kalır; şablon kullanılırken
/// verilen bağ koşula eklenir. Veritabanı gerektiren yol entegrasyon testindedir.
/// </summary>
public class JourneyAutomationTemplateTests
{
    private const string JourneyField = "marketing.journey-enrollment.journeyId";

    private static readonly ModuleCatalog Catalog = ModuleCatalog.Create(new CrmModule(), new MarketingModule());

    private static FakeAccess Access() => new(
        [.. Catalog.Modules.SelectMany(m => m.Permissions).Select(p => p.Key), JourneyAutomation.CrmContactsRead],
        [CrmModule.ModuleKey, MarketingModule.ModuleKey]);

    private static AutomationDefinitionValidator Validator(ICurrentAccess access) =>
        new(Catalog, new AutomationCatalogService(Catalog, access, new NoCustomFields()), access);

    private static async Task<AutomationVersionContent> UseAsync(string key, AutomationTemplateUse? use)
    {
        var access = Access();
        var rules = new CapturingRules();
        var service = new AutomationTemplateService(Catalog, access, Validator(access), rules);
        await Assert.ThrowsAsync<CapturedException>(() => service.UseAsync(key, use, CancellationToken.None));
        return rules.Content!;
    }

    [Fact]
    public async Task Both_templates_are_available_and_only_the_contents_are_left_to_the_company()
    {
        var access = Access();
        var listed = (await new AutomationTemplateService(Catalog, access, Validator(access), null!).ListAsync(CancellationToken.None))
            .Where(t => t.ModuleKey == MarketingModule.ModuleKey).ToList();

        Assert.Equal([JourneyAutomationTemplates.Welcome, JourneyAutomationTemplates.Nurture], listed.Select(t => t.Key));
        Assert.All(listed, t => Assert.True(t.Available, $"{t.Key}: {string.Join(" | ", t.Issues.Select(i => $"{i.Path}: {i.Message}"))}"));

        foreach (var template in JourneyAutomationTemplates.All)
        {
            var completed = AutomationJson.Deserialize(AutomationJson.Serialize(template.Definition));
            foreach (var blank in template.ToComplete)
            {
                completed.Actions.Single(a => a.Id == blank.StepId).Parameters[blank.Parameter] = Guid.NewGuid().ToString();
            }

            var issues = await Validator(access).ValidateAsync(MarketingModule.ModuleKey, template.EntityKey, completed, CancellationToken.None);
            Assert.True(issues.Count == 0, $"{template.Key}: {string.Join(" | ", issues.Select(i => $"{i.Path}: {i.Message}"))}");
        }
    }

    [Fact]
    public async Task A_binding_adds_an_equality_to_the_condition_and_names_the_rule()
    {
        var id = Guid.NewGuid().ToString();

        var content = await UseAsync(JourneyAutomationTemplates.Welcome, new("Bahar: Karşılama", new(JourneyField, id)));

        Assert.Equal("Bahar: Karşılama", content.Name);
        var leaf = Assert.IsType<ConditionLeaf>(content.Definition.Condition);
        Assert.Equal(JourneyField, leaf.Field);
        Assert.Equal(AutomationOperator.Eq, leaf.Operator);
        Assert.Equal([id], leaf.Values);
    }

    [Fact]
    public async Task Without_settings_the_template_is_copied_as_it_is()
    {
        var content = await UseAsync(JourneyAutomationTemplates.Welcome, null);

        Assert.Equal("Karşılama iletisi", content.Name);
        Assert.Null(content.Definition.Condition);
    }

    [Theory]
    [InlineData("marketing.journey-enrollment.yok", "a")]
    [InlineData("marketing.journey-enrollment.status", "Active")]
    [InlineData(null, "a")]
    [InlineData(JourneyField, "  ")]
    [InlineData(JourneyField, null)]
    public async Task An_invalid_binding_is_refused(string? field, string? value)
    {
        var access = Access();
        var service = new AutomationTemplateService(Catalog, access, Validator(access), new CapturingRules());

        await Assert.ThrowsAsync<AutomationRuleException>(
            () => service.UseAsync(JourneyAutomationTemplates.Welcome, new(null, new(field, value)), CancellationToken.None));
    }

    // İçerik yakalandıktan sonra akış kesilir; kural ayrıntısı bu testlerde gerekmez.
    private sealed class CapturedException : Exception;

    private sealed class CapturingRules : IAutomationRuleService
    {
        public AutomationVersionContent? Content { get; private set; }

        public Task<AutomationRuleDetail> CreateAsync(string moduleKey, string entityKey, AutomationVersionContent content, CancellationToken cancellationToken)
        {
            Content = content;
            throw new CapturedException();
        }

        public Task<AutomationRulePage> ListAsync(AutomationRuleQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AutomationRuleDetail?> GetAsync(Guid ruleId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AutomationRuleDetail?> UpdateDraftAsync(Guid ruleId, AutomationVersionContent content, long? expectedVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AutomationRuleDetail?> PublishAsync(Guid ruleId, bool activate, long? expectedVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AutomationRuleDetail?> SetActiveAsync(Guid ruleId, bool active, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> DiscardDraftAsync(Guid ruleId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeAccess(IEnumerable<string> permissions, IEnumerable<string> enabledModules) : ICurrentAccess
    {
        private readonly HashSet<string> granted = [.. permissions];
        private readonly HashSet<string> enabled = [.. enabledModules];

        public Task<bool> IsModuleEnabledAsync(string moduleKey, CancellationToken cancellationToken) =>
            Task.FromResult(moduleKey == CoreModule.ModuleKey || enabled.Contains(moduleKey));

        public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken) => Task.FromResult(granted.Contains(permission));

        public Task<IReadOnlySet<string>> GetPermissionsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(granted);

        public Task<RecordScope> GetScopeAsync(CancellationToken cancellationToken) => Task.FromResult(RecordScope.All);
    }

    private sealed class NoCustomFields : ICustomFieldService
    {
        public Task<IReadOnlyList<CustomizableEntity>> ListEntitiesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CustomizableEntity>>([]);

        public Task<IReadOnlyList<CustomFieldInfo>> ListAsync(string? entityKey, bool includeArchived, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CustomFieldInfo>>([]);

        public Task<CustomFieldInfo> CreateAsync(string entityKey, CustomFieldInput input, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CustomFieldInfo?> UpdateAsync(Guid id, CustomFieldInput input, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CustomFieldInfo?> SetArchivedAsync(Guid id, bool archived, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ReorderAsync(string entityKey, IReadOnlyList<Guid> ids, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

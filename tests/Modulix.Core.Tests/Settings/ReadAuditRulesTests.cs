using Modulix.Core.Contracts.Modules;
using Modulix.Core.Modules;

namespace Modulix.Core.Tests.Settings;

/// <summary>ADR-0074: okuma denetimi ayarının üretimi ve değer kuralı.</summary>
public class ReadAuditRulesTests
{
    private static readonly ModuleCatalog Catalog = ModuleCatalog.Create(new DemoModule());

    [Fact]
    public void Module_with_audited_records_gets_an_empty_text_setting()
    {
        var found = Catalog.FindSetting("demo.audit.viewed");

        Assert.NotNull(found);
        Assert.Equal(("demo", "", SettingType.Text), (found.Value.ModuleKey, found.Value.Definition.DefaultValue, found.Value.Definition.Type));
        Assert.Equal(ReadAuditRules.ValueMaxLength, found.Value.Definition.MaxLength);
        Assert.Contains(Catalog.Settings, s => s.Definition.Key == "demo.audit.viewed");
        Assert.Null(Catalog.FindSetting("core.audit.viewed"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("demo.a")]
    [InlineData("demo.a,demo.b")]
    [InlineData(" demo.a , demo.b ,")]
    public void Keys_of_the_module_are_accepted(string value) => Assert.Null(ReadAuditRules.Validate(Catalog, "demo", value));

    [Theory]
    [InlineData("demo.yok")]
    [InlineData("demo.a,core.role")]
    [InlineData("evet")]
    public void Unknown_or_foreign_keys_are_rejected(string value) =>
        Assert.Equal("server.setting.read-audit-unknown", ReadAuditRules.Validate(Catalog, "demo", value)?.Key);

    [Fact]
    public void Setting_key_names_the_module()
    {
        Assert.Equal("demo", ReadAuditRules.ModuleOfSettingKey(ReadAuditRules.SettingKey("demo")));
        Assert.Null(ReadAuditRules.ModuleOfSettingKey("core.audit.sign-ins"));
        Assert.Null(ReadAuditRules.ModuleOfSettingKey(".audit.viewed"));
    }

    private sealed class DemoModule : IModule
    {
        public string Key => "demo";

        public string DisplayName => "Demo";

        public IReadOnlyList<PermissionDefinition> Permissions { get; } = [new("demo.a.read", "A")];

        public IReadOnlyList<AuditedEntity> AuditedEntities { get; } =
        [
            new("demo.a", "A", null, new Dictionary<string, string>()),
            new("demo.b", "B", null, new Dictionary<string, string>()),
        ];
    }
}

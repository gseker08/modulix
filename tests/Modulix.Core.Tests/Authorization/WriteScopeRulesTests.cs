using Modulix.Core.Authorization;

namespace Modulix.Core.Tests.Authorization;

public class WriteScopeRulesTests
{
    private const string Lead = "crm.lead";

    private static readonly TestRole Writer = new("yazar", ["crm.leads.read", "crm.leads.write"]);
    private static readonly TestRole Reader = new("okur", ["crm.leads.read", "crm.companies.read"]);

    [Fact]
    public void Read_only_role_does_not_contribute() =>
        Assert.Equal([Writer], Contributors(Lead, Writer, Reader));

    [Fact]
    public void Role_with_only_an_action_permission_contributes()
    {
        TestRole approver = new("onaycı", ["crm.quotes.read", "crm.quotes.approve"]);
        Assert.Equal([Writer, approver], Contributors(Lead, Writer, approver));
    }

    [Theory]
    [InlineData("crm.leads.read")]
    [InlineData("crm.reports.view")]
    [InlineData("crm.leads.export")]
    [InlineData("crm.activities.view-private")]
    [InlineData("crm.documents.download")]
    [InlineData("crm.payroll.own-payslips")]
    public void Read_suffixes_do_not_count_as_write(string permission) =>
        Assert.Equal([Writer], Contributors(Lead, Writer, new TestRole("okur", [permission])));

    [Fact]
    public void Write_permission_of_another_module_does_not_count()
    {
        TestRole other = new("depo", ["crm.leads.read", "warehouse.stocks.write", "crmx.leads.write"]);
        Assert.Equal([Writer], Contributors(Lead, Writer, other));
    }

    [Fact]
    public void System_role_always_contributes()
    {
        TestRole system = new("sistem", [], IsSystem: true);
        Assert.Equal([system], Contributors(Lead, Reader, system));
    }

    [Fact]
    public void All_roles_contribute_when_none_qualifies()
    {
        TestRole empty = new("boş", []);
        Assert.Equal([Reader, empty], Contributors(Lead, Reader, empty));
    }

    private static IReadOnlyList<TestRole> Contributors(string entityKey, params TestRole[] roles) =>
        WriteScopeRules.Contributors(entityKey, roles, role => role.IsSystem, role => role.Permissions);

    private sealed record TestRole(string Name, string[] Permissions, bool IsSystem = false);
}

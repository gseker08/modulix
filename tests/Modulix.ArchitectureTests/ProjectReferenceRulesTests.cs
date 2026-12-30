namespace Modulix.ArchitectureTests;

/// <summary>
/// Talimat Bölüm 3, kural 10 ve 11: modüller yalnızca Core sözleşmelerine bağımlıdır,
/// birbirlerine ve Core'un iç koduna erişemez; arayüz yalnızca API sözleşmelerini görür.
/// Bir modül başka bir modüle yalnızca onun sözleşme projesi (<c>Modulix.Modules.&lt;Ad&gt;.Contracts</c>, ADR-0044)
/// üzerinden bağlanır ve bu bağımlılık aşağıdaki tabloda açıkça yazılır.
/// Yeni bir proje eklendiğinde önce buradaki kural tablosuna eklenmelidir.
/// </summary>
public class ProjectReferenceRulesTests
{
    private const string CoreContracts = "Modulix.Core.Contracts";
    private const string CoreHosting = "Modulix.Core.Hosting";
    private const string Shared = "Modulix.Shared";
    private const string ModulePrefix = "Modulix.Modules.";
    private const string FleetContracts = "Modulix.Modules.Fleet.Contracts";
    private const string CrmContracts = "Modulix.Modules.Crm.Contracts";
    private const string MarketingContracts = "Modulix.Modules.Marketing.Contracts";
    private const string WarehouseContracts = "Modulix.Modules.Warehouse.Contracts";
    private const string AccountingContracts = "Modulix.Modules.Accounting.Contracts";
    private const string OrdersContracts = "Modulix.Modules.Orders.Contracts";
    private const string CustomsContracts = "Modulix.Modules.Customs.Contracts";

    /// <summary>Her src projesinin referans verebileceği projeler.</summary>
    private static readonly Dictionary<string, string[]> AllowedReferences = new()
    {
        [CoreContracts] = [],
        ["Modulix.Shared"] = [],

        // Modüllerin uç nokta yazabilmesi için ASP.NET yardımcıları (ADR-0046). Uç noktası modüle taşınan modül buna ve DTO'lar için
        // Modulix.Shared'a başvurur; sözleşme projeleri başvuramaz.
        // Ortak kaynak uç noktalarının sayfalı yanıtı (PagedResult) için Shared; Shared hiçbir projeye başvurmadığından döngü olmaz.
        [CoreHosting] = [CoreContracts, Shared],
        ["Modulix.Core"] = [CoreContracts],
        ["Modulix.Infrastructure"] = ["Modulix.Core", CoreContracts],
        ["Modulix.Modules.Crm"] = [CoreContracts, CoreHosting, Shared, CrmContracts, MarketingContracts],
        ["Modulix.Modules.Logistics"] = [CoreContracts, CoreHosting, Shared, FleetContracts, CrmContracts, OrdersContracts, AccountingContracts],
        ["Modulix.Modules.Contracts"] = [CoreContracts, CoreHosting, Shared, CrmContracts],
        ["Modulix.Modules.Orders"] = [CoreContracts, CoreHosting, Shared, CrmContracts, OrdersContracts],
        ["Modulix.Modules.Support"] = [CoreContracts, CoreHosting, Shared, CrmContracts],
        ["Modulix.Modules.Marketing"] = [CoreContracts, CoreHosting, Shared, CrmContracts, MarketingContracts],
        ["Modulix.Modules.Warehouse"] = [CoreContracts, CoreHosting, Shared, WarehouseContracts, CrmContracts, OrdersContracts, CustomsContracts],
        ["Modulix.Modules.Customs"] = [CoreContracts, CoreHosting, Shared, CustomsContracts],
        ["Modulix.Modules.Fleet"] = [CoreContracts, FleetContracts, CrmContracts, AccountingContracts],
        ["Modulix.Modules.Hr"] = [CoreContracts, CoreHosting, Shared, AccountingContracts],
        ["Modulix.Modules.Accounting"] = [CoreContracts, CoreHosting, Shared, CrmContracts, OrdersContracts, AccountingContracts],

        // Modül sözleşme projeleri (ADR-0044): yalnızca arayüz ve veri tipleri; başka modüle ya da sözleşmeye bağlanmaz.
        [CrmContracts] = [CoreContracts],
        [FleetContracts] = [CoreContracts],
        [MarketingContracts] = [CoreContracts],
        [WarehouseContracts] = [CoreContracts],
        [AccountingContracts] = [CoreContracts],
        [OrdersContracts] = [CoreContracts],
        [CustomsContracts] = [CoreContracts],

        ["Modulix.AI"] = [CoreContracts],
        ["Modulix.Web"] = ["Modulix.Shared"],

        // Host: modülleri kaydeder, uç noktalarını eşler ve arayüzü (Modulix.Web) aynı adresten sunar.
        ["Modulix.Api"] =
        [
            CoreContracts,
            CoreHosting,
            "Modulix.Core",
            "Modulix.Infrastructure",
            "Modulix.Modules.Crm",
            "Modulix.Modules.Logistics",
            "Modulix.Modules.Contracts",
            "Modulix.Modules.Orders",
            "Modulix.Modules.Marketing",
            "Modulix.Modules.Support",
            "Modulix.Modules.Warehouse",
            "Modulix.Modules.Fleet",
            "Modulix.Modules.Customs",
            "Modulix.Modules.Hr",
            "Modulix.Modules.Accounting",
            "Modulix.AI",
            "Modulix.Shared",
            "Modulix.Web",
        ],
    };

    public static TheoryData<string> SourceProjectNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in AllowedReferences.Keys.Order())
        {
            data.Add(name);
        }

        return data;
    }

    [Fact]
    public void Every_source_project_has_a_reference_rule()
    {
        var actual = RepositoryLayout.SourceProjects().Select(RepositoryLayout.ProjectName).ToHashSet();
        var expected = AllowedReferences.Keys.ToHashSet();

        var withoutRule = actual.Except(expected).Order().ToList();
        var missingProject = expected.Except(actual).Order().ToList();

        Assert.True(
            withoutRule.Count == 0,
            $"Kural tablosunda olmayan proje(ler): {string.Join(", ", withoutRule)}. "
            + "Önce ProjectReferenceRulesTests.AllowedReferences'a ekleyin.");
        Assert.True(
            missingProject.Count == 0,
            $"Kural tablosunda olup src altında bulunamayan proje(ler): {string.Join(", ", missingProject)}.");
    }

    [Theory]
    [MemberData(nameof(SourceProjectNames))]
    public void Source_project_references_only_allowed_projects(string projectName)
    {
        var csproj = RepositoryLayout.SourceProject(projectName);
        var forbidden = RepositoryLayout.ProjectReferences(csproj)
            .Except(AllowedReferences[projectName])
            .Order()
            .ToList();

        Assert.True(
            forbidden.Count == 0,
            $"{projectName} izin verilmeyen projelere referans veriyor: {string.Join(", ", forbidden)}.");
    }

    [Fact]
    public void Rule_table_keeps_modules_isolated()
    {
        // Kural tablosu gevşetilerek bir modülün başka bir modüle veya Core iç koduna
        // bağlanmasına izin verilmesin.
        var modules = AllowedReferences.Where(rule => rule.Key.StartsWith(ModulePrefix, StringComparison.Ordinal));

        foreach (var (module, allowed) in modules)
        {
            if (RepositoryLayout.IsModuleContracts(module))
            {
                // Sözleşme projesi başka bir sözleşmeye bağlanamaz; böylece sözleşmeler arasında döngü oluşamaz.
                Assert.True(
                    allowed.SequenceEqual(new[] { CoreContracts }),
                    $"{module} (sözleşme projesi) yalnızca {CoreContracts} projesine referans verebilir.");
                continue;
            }

            // Modül: Core sözleşmeleri + (kendi ya da başka modülün) sözleşme projeleri; uç noktası modülde olan modül ayrıca
            // Core.Hosting ve Shared (ADR-0046). Başka modülün ana projesi, Core ve Infrastructure asla.
            var forbidden = allowed
                .Where(reference => reference != CoreContracts && reference != CoreHosting && reference != Shared
                                    && !RepositoryLayout.IsModuleContracts(reference))
                .ToList();
            Assert.True(
                allowed.Contains(CoreContracts) && forbidden.Count == 0,
                $"{module} yalnızca {CoreContracts}, {CoreHosting}, {Shared} ve modül sözleşme projelerine referans verebilir; izin verilmeyen: {string.Join(", ", forbidden)}.");
        }

        Assert.True(
            AllowedReferences["Modulix.AI"].SequenceEqual(new[] { CoreContracts }),
            $"Modulix.AI yalnızca {CoreContracts} projesine referans verebilir.");
    }

    [Fact]
    public void Rule_table_keeps_web_on_api_contracts_only()
    {
        // Arayüz verilere yalnızca HTTP API üzerinden ulaşır (ADR-003).
        Assert.True(
            AllowedReferences["Modulix.Web"].SequenceEqual(new[] { "Modulix.Shared" }),
            "Modulix.Web yalnızca Modulix.Shared projesine referans verebilir.");
    }

    [Fact]
    public void Source_projects_do_not_reference_test_projects()
    {
        var testProjects = RepositoryLayout.TestProjects().Select(RepositoryLayout.ProjectName).ToHashSet();

        var violations = RepositoryLayout.SourceProjects()
            .SelectMany(csproj => RepositoryLayout.ProjectReferences(csproj)
                .Where(testProjects.Contains)
                .Select(reference => $"{RepositoryLayout.ProjectName(csproj)} -> {reference}"))
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"Kaynak projeler test projelerine referans veremez: {string.Join(", ", violations)}.");
    }
}

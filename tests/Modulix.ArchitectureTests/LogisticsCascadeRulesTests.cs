using System.Text.RegularExpressions;

namespace Modulix.ArchitectureTests;

/// <summary>
/// Lojistik kayıt kapsamını gevşeten iki iş akışı bayrağı yalnız tek bir yerde açılır: <c>cascade: true</c> (birincil işlemin kademeli etkisi;
/// kapsam aranmaz) yalnız <c>LogisticsWorkflow.cs</c>'te, <c>driverAllowed: true</c> (sürücünün de yapabildiği teslim) yalnız
/// <c>ShipmentDelivery.cs</c>'te.
/// </summary>
public class LogisticsCascadeRulesTests
{
    [Theory]
    [InlineData("cascade", "Lifecycle/LogisticsWorkflow.cs")]
    [InlineData("driverAllowed", "Lifecycle/ShipmentDelivery.cs")]
    public void Gate_flag_is_opened_only_in_its_owner_file(string flag, string allowed)
    {
        var root = Path.Combine(RepositoryLayout.Root.FullName, "src", "Modulix.Modules.Logistics");
        var pattern = new Regex($@"\b{flag}\s*:\s*true\b");

        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(root, f).Replace('\\', '/'), Text: File.ReadAllText(f)))
            .Where(f => !f.Relative.StartsWith("obj/", StringComparison.Ordinal) && !f.Relative.StartsWith("bin/", StringComparison.Ordinal))
            .Where(f => pattern.IsMatch(f.Text))
            .Select(f => f.Relative)
            .ToList();

        Assert.Equal([allowed], files);
    }
}

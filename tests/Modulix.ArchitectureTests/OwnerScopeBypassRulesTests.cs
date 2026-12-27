using System.Text.RegularExpressions;

namespace Modulix.ArchitectureTests;

/// <summary>Sorumlu kapsamını atlayan okuma (ADR-0080) yalnız listedeki yerlerden istenir.</summary>
public partial class OwnerScopeBypassRulesTests
{
    /// <summary>Sözleşmenin tanımı ve uygulaması dışındaki çağıranlar.</summary>
    private static readonly HashSet<string> Allowed =
    [
        "src/Modulix.Core.Contracts/Records/RecordContracts.cs",
        "src/Modulix.Core/Records/RecordPipeline.cs",
        "src/Modulix.Infrastructure/Lookups/LookupService.cs",

        // İK rehberi ve organizasyon şeması (ADR-0082): dar alanlı DTO, sicille eşleşmeyen arama; çalışan kartı kapsamı orada uygulanmaz.
        "src/Modulix.Modules.Hr/Endpoints/HrEndpoints.cs",

        // Zimmet tutanağındaki sicil ve unvan (ADR-0082): çağıran zimmeti boru hattından görmüş olmalıdır.
        "src/Modulix.Modules.Hr/Endpoints/AssetAssignmentPdf.cs",
    ];

    [Fact]
    public void Only_the_listed_callers_may_bypass_the_owner_scope()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src")))
        {
            root = Directory.GetParent(root)!.FullName;
        }

        List<string> offenders = [.. Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(root, f).Replace('\\', '/'), File: f))
            .Where(f => !f.Path.Contains("/bin/") && !f.Path.Contains("/obj/") && !Allowed.Contains(f.Path))
            .Where(f => File.ReadAllText(f.File) is var text
                && (text.Contains("IgnoreOwnerScope =", StringComparison.Ordinal) || text.Contains("GetIgnoringOwnerScopeAsync", StringComparison.Ordinal)))
            .Select(f => f.Path)];

        Assert.Empty(offenders);
    }

    /// <summary>
    /// Sorumlu kapsamından muaf seçiciler sabittir; yeni muafiyet bu listeyi değiştirmeden eklenemez. Mimari testlerin proje başvurusu
    /// olmadığı için modül kataloğu yerine kaynak taranır.
    /// </summary>
    [Fact]
    public void Only_the_listed_lookups_ignore_the_owner_scope()
    {
        const string logistics = "src/Modulix.Modules.Logistics/LogisticsLookupDefinitions.cs";

        // Yönetici seçicisi (ADR-0082): yönetici, kartı yazanın kayıt kapsamı dışında olabilir.
        const string hr = "src/Modulix.Modules.Hr/HrLookupDefinitions.cs";
        string root = RepositoryLayout.Root.FullName;
        List<string> exempt = [];
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string path = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (path.Contains("/bin/") || path.Contains("/obj/"))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            var definitions = LookupKey().Matches(text);
            foreach (Match assignment in OwnerScopeExemption().Matches(text))
            {
                // Atamadan önceki son "new(Anahtar," tanımın anahtarıdır.
                string? key = definitions.LastOrDefault(d => d.Index < assignment.Index)?.Groups["key"].Value;
                exempt.Add($"{path}:{key}");
            }
        }

        Assert.Equal(
            [$"{hr}:EmployeeManager", $"{logistics}:DriverVehicle", $"{logistics}:TripTrailer", $"{logistics}:TripVehicle"],
            exempt.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex(@"\bIgnoresOwnerScope\s*=(?!=)")]
    private static partial Regex OwnerScopeExemption();

    [GeneratedRegex(@"\bnew\(\s*(?<key>\w+)\s*,")]
    private static partial Regex LookupKey();
}

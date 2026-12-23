using System.Xml.Linq;

namespace Modulix.ArchitectureTests;

/// <summary>
/// ADR-0040 K3: modül, tarama kapısından geçmeden dosya yazamaz. Kapıyı atlayan tek yol eski içerik taşımasıdır (<c>ILegacyFileImport</c>);
/// kullanan dosyaların listesi sabittir ve yalnızca küçülür.
/// </summary>
public class FileScanRulesTests
{
    private const string Marker = "ILegacyFileImport";

    private static readonly string[] AllowedLegacyImports = ["Modulix.Modules.Support/Records/SlaScheduler.cs"];

    [Fact]
    public void Only_the_listed_legacy_move_may_write_files_without_scanning()
    {
        var users = new List<string>();
        foreach (var project in RepositoryLayout.SourceProjects())
        {
            string name = RepositoryLayout.ProjectName(project);
            if (name is "Modulix.Core.Contracts" or "Modulix.Infrastructure")
            {
                continue;
            }

            var directory = project.Directory!;
            users.AddRange(directory.EnumerateFiles("*.*", SearchOption.AllDirectories)
                .Where(f => f.Extension is ".cs" or ".razor")
                .Where(f => !f.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                            && !f.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                .Where(f => File.ReadAllText(f.FullName).Contains(Marker, StringComparison.Ordinal))
                .Select(f => $"{name}/{Path.GetRelativePath(directory.FullName, f.FullName).Replace('\\', '/')}"));
        }

        Assert.Equal(AllowedLegacyImports, users.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Scanned_content_can_only_be_created_by_the_infrastructure()
    {
        var friends = XDocument.Load(RepositoryLayout.SourceProject("Modulix.Core.Contracts").FullName)
            .Descendants("InternalsVisibleTo")
            .Select(element => (string?)element.Attribute("Include"));

        Assert.Equal(["Modulix.Infrastructure"], friends);
    }
}

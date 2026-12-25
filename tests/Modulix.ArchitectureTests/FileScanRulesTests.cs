using System.Xml.Linq;

namespace Modulix.ArchitectureTests;

/// <summary>
/// ADR-0040 K3: modül, tarama kapısından geçmeden dosya yazamaz. Kapıyı atlayan tek yol eski içerik taşımasıdır (<c>ILegacyFileImport</c>);
/// kullanan dosyaların listesi sabittir ve yalnızca küçülür
/// (eklemeler: sözleşme imza dosyası ve taahhüt kanıtının taşınması, kullanıcı onayı 24 Aralık 2026; sipariş teslim kanıtının taşınması,
/// kullanıcı onayı 25 Aralık 2026). Sistemin ürettiği dosyayı yazan <c>IGeneratedModuleFiles</c> da sabit listelidir.
/// </summary>
public class FileScanRulesTests
{
    private const string Marker = "ILegacyFileImport";

    private static readonly string[] AllowedLegacyImports =
    [
        "Modulix.Modules.Contracts/Lifecycle/ContractDocumentMove.cs", "Modulix.Modules.Orders/Lifecycle/DeliveryEvidenceMove.cs",
        "Modulix.Modules.Support/Records/SlaScheduler.cs",
    ];

    private static readonly string[] AllowedGeneratedWriters =
    [
        "Modulix.Modules.Contracts/Lifecycle/ContractDocumentMove.cs", "Modulix.Modules.Contracts/Lifecycle/ContractDocuments.cs",
        "Modulix.Modules.Crm/Quotes/QuoteDocumentMove.cs", "Modulix.Modules.Crm/Quotes/QuoteSharingService.cs",
    ];

    // Üretilmiş belgeyi sabitleyen yöntem yalnızca sunucunun ürettiği PDF ile çağrılır; çağrı yüzeyi büyümemelidir.
    private static readonly string[] AllowedDocumentStores =
        ["Modulix.Modules.Crm/Endpoints/QuoteSharingEndpoints.cs", "Modulix.Modules.Crm/Quotes/QuoteSharing.cs", "Modulix.Modules.Crm/Quotes/QuoteSharingService.cs"];

    [Fact]
    public void Only_the_listed_legacy_move_may_write_files_without_scanning() =>
        Assert.Equal(AllowedLegacyImports, FilesMentioning(Marker));

    [Fact]
    public void Only_the_listed_producers_may_write_generated_files_without_scanning()
    {
        Assert.Equal(AllowedGeneratedWriters, FilesMentioning("IGeneratedModuleFiles"));
        Assert.Equal(AllowedDocumentStores, FilesMentioning("StoreDocumentAsync"));
    }

    private static IEnumerable<string> FilesMentioning(string marker)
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
                .Where(f => File.ReadAllText(f.FullName).Contains(marker, StringComparison.Ordinal))
                .Select(f => $"{name}/{Path.GetRelativePath(directory.FullName, f.FullName).Replace('\\', '/')}"));
        }

        return users.Order(StringComparer.Ordinal);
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

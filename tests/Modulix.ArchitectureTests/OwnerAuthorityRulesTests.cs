namespace Modulix.ArchitectureTests;

/// <summary>
/// ADR-0071: <c>IOwnerAuthorityScopes</c> yalnızca zamanlanmış iş kodundan kullanılır. Uç nokta klasörleri ve arayüz projeleri
/// (<c>Modulix.Web</c>, <c>Modulix.Shared</c>) ona hiç başvuramaz; böylece HTTP yolundan sahip yetkisine ulaşılmaz.
/// </summary>
public class OwnerAuthorityRulesTests
{
    private const string Marker = "IOwnerAuthorityScopes";

    [Fact]
    public void Owner_authority_is_not_reachable_from_endpoints_or_ui()
    {
        var problems = new List<string>();
        foreach (var project in RepositoryLayout.SourceProjects())
        {
            string name = RepositoryLayout.ProjectName(project);
            var directory = project.Directory!;
            bool uiProject = name is "Modulix.Web" or "Modulix.Shared";
            foreach (var file in directory.EnumerateFiles("*.*", SearchOption.AllDirectories)
                         .Where(f => f.Extension is ".cs" or ".razor")
                         .Where(f => !f.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                     && !f.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
            {
                string relative = Path.GetRelativePath(directory.FullName, file.FullName);
                bool endpoint = relative.Split(Path.DirectorySeparatorChar).Contains("Endpoints");
                if ((uiProject || endpoint) && File.ReadAllText(file.FullName).Contains(Marker, StringComparison.Ordinal))
                {
                    problems.Add($"{name}/{relative}: {Marker} uç noktadan ya da arayüzden kullanılamaz (ADR-0071).");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}

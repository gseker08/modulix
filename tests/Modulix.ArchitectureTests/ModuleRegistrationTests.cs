using System.Text.RegularExpressions;

namespace Modulix.ArchitectureTests;

/// <summary>
/// Her modül projesi kendini tek bir <c>IModule</c> uygulamasıyla tanıtır ve API host'u onu kaydeder.
/// Kaydedilmeyen modülün izinleri katalogda olmaz ve tenant'lara açılamaz.
/// </summary>
public partial class ModuleRegistrationTests
{
    private const string ModulePrefix = "Modulix.Modules.";

    public static TheoryData<string> ModuleProjectNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in RepositoryLayout.SourceProjects()
                     .Select(RepositoryLayout.ProjectName)
                     .Where(n => n.StartsWith(ModulePrefix, StringComparison.Ordinal) && !RepositoryLayout.IsModuleContracts(n))
                     .Order())
        {
            data.Add(name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ModuleProjectNames))]
    public void Module_project_declares_one_module_and_the_api_registers_it(string projectName)
    {
        var projectDirectory = RepositoryLayout.SourceProject(projectName).Directory!;
        var modules = projectDirectory
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(f => !IsBuildOutput(f))
            .SelectMany(f => ModuleClassPattern().Matches(File.ReadAllText(f.FullName)).Select(m => m.Groups["name"].Value))
            .ToList();

        var module = Assert.Single(modules);

        var program = File.ReadAllText(Path.Combine(RepositoryLayout.Root.FullName, "src", "Modulix.Api", "ModulixModules.cs"));
        Assert.True(
            program.Contains($"new {module}()", StringComparison.Ordinal),
            $"{projectName}: {module} Modulix.Api/ModulixModules.cs listesinde kaydedilmemiş.");
    }

    // Dış yapay zekâya okunabilir kayıt türleri (ADR-0047 Ek A): anahtar modül önekli ve tekil, açıklama dolu olmalı.
    [Theory]
    [MemberData(nameof(ModuleProjectNames))]
    public void Ai_readable_records_use_module_prefix_unique_keys_and_have_descriptions(string projectName)
    {
        DirectoryInfo projectDirectory = RepositoryLayout.SourceProject(projectName).Directory!;
        string moduleKey = projectName[ModulePrefix.Length..].ToLowerInvariant();
        List<string> sources = projectDirectory
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(f => !IsBuildOutput(f))
            .Select(f => File.ReadAllText(f.FullName))
            .ToList();

        List<string> keys = [];
        foreach (string source in sources)
        {
            Match block = AiReadableBlockPattern().Match(source);
            if (!block.Success)
            {
                continue;
            }

            foreach (Match entry in AiReadableEntryPattern().Matches(block.Groups["body"].Value))
            {
                string description = entry.Groups["desc"].Value;
                Assert.False(string.IsNullOrWhiteSpace(description), $"{projectName}: boş açıklama.");

                string key = entry.Groups["literal"].Success ? entry.Groups["literal"].Value : ResolveConstant(sources, entry.Groups["const"].Value);
                Assert.True(key.StartsWith(moduleKey + ".", StringComparison.Ordinal), $"{projectName}: '{key}' modül önekiyle başlamıyor.");
                keys.Add(key);
            }
        }

        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());

        // Desen hiçbir şey bulamazsa test boşuna yeşil kalmasın: beyanı bilinen modüllerde en az bir tür bulunmalı.
        if (projectName is "Modulix.Modules.Crm" or "Modulix.Modules.Logistics" or "Modulix.Modules.Orders"
            or "Modulix.Modules.Warehouse" or "Modulix.Modules.Fleet" or "Modulix.Modules.Marketing"
            or "Modulix.Modules.Support")
        {
            Assert.NotEmpty(keys);
        }
    }

    private static string ResolveConstant(List<string> sources, string name)
    {
        Regex pattern = new($"const\\s+string\\s+{Regex.Escape(name)}\\s*=\\s*\"(?<value>[^\"]+)\"");
        foreach (string source in sources)
        {
            Match match = pattern.Match(source);
            if (match.Success)
            {
                return match.Groups["value"].Value;
            }
        }

        Assert.Fail($"'{name}' sabiti çözülemedi.");
        return string.Empty;
    }

    [GeneratedRegex(@"IModule\.AiReadableRecords\s*\{\s*get;\s*\}\s*=\s*\[(?<body>.*?)\];", RegexOptions.Singleline)]
    private static partial Regex AiReadableBlockPattern();

    [GeneratedRegex(@"new\(\s*(?:""(?<literal>[^""]+)""|(?:\w+\.)*(?<const>\w+))\s*,\s*""(?<desc>[^""]*)""", RegexOptions.None)]
    private static partial Regex AiReadableEntryPattern();

    private static bool IsBuildOutput(FileInfo file) =>
        file.FullName.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj");

    [GeneratedRegex(@"\bclass\s+(?<name>\w+)\s*:\s*(?:[\w.]+\s*,\s*)*IModule\b")]
    private static partial Regex ModuleClassPattern();
}

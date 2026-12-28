using System.Text.RegularExpressions;

namespace Modulix.Web.Tests;

/// <summary>
/// "+ Yeni" bağlantısı ve <c>?yeni</c> ile açılan liste formu oluşturma izni olmadan sunulmaz. Bileşen test altyapısı olmadığı için
/// kaynak metinden denetlenir.
/// </summary>
public sealed partial class NewRecordLinkPermissionRulesTests
{
    [Fact]
    public void Every_new_record_link_is_inside_a_permission_condition()
    {
        List<string> violations = [];
        int links = 0;
        foreach ((string file, string source) in Pages())
        {
            links += LinkRegex().Count(source);
            violations.AddRange(UnguardedLinks(source).Select(line => $"{file}:{line}"));
        }

        Assert.True(links > 0);
        Assert.Empty(violations);
    }

    [Fact]
    public void Every_page_opening_its_form_from_the_query_checks_the_permission()
    {
        List<string> violations = [];
        int pages = 0;
        foreach ((string file, string source) in Pages())
        {
            Match property = QueryPropertyRegex().Match(source);
            if (!property.Success)
            {
                continue;
            }

            pages++;
            if (!OpensOnlyWithPermission(source, property.Groups["name"].Value))
            {
                violations.Add(file);
            }
        }

        Assert.True(pages > 0);
        Assert.Empty(violations);
    }

    [Theory]
    [InlineData("@if (Session.Can(X.Write))\n{\n<NewRecordLink />\n}", true)]
    [InlineData("@if (item is not null && Session.Can(Kind.Write))\n{\n<NewRecordLink Href=\"@($\"{Kind.Route}/yeni\")\" />\n}", true)]
    [InlineData("@if (CanWrite)\n{\n<NewRecordLink />\n}\n@code { private bool CanWrite => Session.Can(X.Write); }", true)]
    [InlineData("<NewRecordLink />", false)]
    [InlineData("@if (item is not null)\n{\n<NewRecordLink />\n}", false)]
    [InlineData("@if (!Session.Can(X.Write))\n{\n<NewRecordLink />\n}", false)]
    [InlineData("@if (item is not null || Session.Can(X.Write))\n{\n<NewRecordLink />\n}", false)]
    [InlineData("@if (Session.Can(X.Write))\n{\n<b />\n}\nelse\n{\n<NewRecordLink />\n}", false)]
    [InlineData("@if (Session.Can(X.Write))\n{\n@if (item is not null)\n{\n<NewRecordLink />\n}\n}", false)]
    public void The_rule_recognizes_permission_conditions(string source, bool guarded)
    {
        Assert.Equal(guarded, UnguardedLinks(source).Count == 0);
    }

    // Bağlantıyı saran en yakın @if koşulu izin denetlemiyorsa satır numarası döner.
    private static List<int> UnguardedLinks(string source)
    {
        string markup = CommentRegex().Replace(source, m => new string('\n', m.Value.Count(c => c == '\n')));
        List<(int Start, int End, string Condition)> blocks = [];
        foreach (Match match in IfRegex().Matches(markup))
        {
            int close = Closing(markup, match.Index + match.Length - 1, '(', ')');
            int open = close + 1;
            while (open < markup.Length && char.IsWhiteSpace(markup[open]))
            {
                open++;
            }

            if (close > 0 && open < markup.Length && markup[open] == '{')
            {
                blocks.Add((open, Closing(markup, open, '{', '}'), markup[(match.Index + match.Length)..close]));
            }
        }

        // "else" dalı if koşulunu taşımaz.
        foreach (Match match in ElseRegex().Matches(markup))
        {
            int open = match.Index + match.Length - 1;
            blocks.Add((open, Closing(markup, open, '{', '}'), string.Empty));
        }

        return LinkRegex().Matches(markup)
            .Where(link => !ChecksPermission(
                blocks.Where(b => b.Start < link.Index && link.Index < b.End).OrderByDescending(b => b.Start).Select(b => b.Condition).FirstOrDefault(),
                markup))
            .Select(link => markup[..link.Index].Count(c => c == '\n') + 1)
            .ToList();
    }

    // Koşulun "&&" parçalarından biri Session.Can(...) ya da ona eşit bir özellik olmalı; "||" izni zorunlu kılmaz.
    private static bool ChecksPermission(string? condition, string source)
    {
        if (condition is null || condition.Contains("||", StringComparison.Ordinal))
        {
            return false;
        }

        HashSet<string> properties = PermissionPropertyRegex().Matches(source).Select(m => m.Groups["name"].Value).ToHashSet();
        return condition.Split("&&", StringSplitOptions.TrimEntries)
            .Any(part => part.StartsWith("Session.Can(", StringComparison.Ordinal) || properties.Contains(part));
    }

    // Sorgu özelliğini okuyan her koşul izni de denetlemeli ve en az bir böyle koşul bulunmalı.
    private static bool OpensOnlyWithPermission(string source, string property)
    {
        List<string> conditions = [];
        foreach (Match match in IfRegex().Matches(source))
        {
            int close = Closing(source, match.Index + match.Length - 1, '(', ')');
            string condition = source[(match.Index + match.Length)..close];
            if (Regex.IsMatch(condition, $@"\b{property}\b"))
            {
                conditions.Add(condition);
            }
        }

        return conditions.Count > 0 && conditions.All(c => ChecksPermission(c, source));
    }

    private static int Closing(string text, int openIndex, char open, char close)
    {
        int depth = 0;
        for (int i = openIndex; i < text.Length; i++)
        {
            if (text[i] == open)
            {
                depth++;
            }
            else if (text[i] == close && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static IEnumerable<(string File, string Source)> Pages()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        string pages = Path.Combine(directory!.FullName, "src", "Modulix.Web", "Pages");
        return Directory.EnumerateFiles(pages, "*.razor", SearchOption.AllDirectories)
            .Select(f => (Path.GetRelativePath(pages, f), File.ReadAllText(f)));
    }

    [GeneratedRegex(@"<NewRecordLink\b")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\bif\s*\(")]
    private static partial Regex IfRegex();

    [GeneratedRegex(@"\belse\s*\{")]
    private static partial Regex ElseRegex();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"\bbool\s+(?<name>\w+)\s*=>\s*Session\.Can\([\w.]+\)\s*;")]
    private static partial Regex PermissionPropertyRegex();

    [GeneratedRegex("""SupplyParameterFromQuery\(Name = "yeni"\)\]\s*public\s+[\w?]+\s+(?<name>\w+)""")]
    private static partial Regex QueryPropertyRegex();
}

using System.IO;
using System.Text.RegularExpressions;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// Public snapshots must not carry operator profile identifiers. The release
/// once shipped a real profile name in a CLI example; this scan fails the
/// build if any source, doc or script file mentions a profile-shaped
/// "lex_…" identifier again. The token is assembled at runtime so this file
/// does not contain the pattern it looks for.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class PublicHygieneTests
{
    [Fact]
    public void No_operator_profile_identifier_appears_in_shipped_text()
    {
        string root = RepoPaths.Root;
        var pattern = new Regex("(?i)\\b" + "lex" + "_[a-z0-9_]+", RegexOptions.Compiled);
        var violations = new List<string>();
        int scanned = 0;

        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file);
            if (relative.StartsWith(".git" + Path.DirectorySeparatorChar) ||
                relative.StartsWith("bin" + Path.DirectorySeparatorChar) ||
                relative.StartsWith("obj" + Path.DirectorySeparatorChar) ||
                relative.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                relative.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                relative.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar))
            {
                continue;
            }

            string extension = Path.GetExtension(file);
            if (extension is not (".cs" or ".md" or ".json" or ".py" or ".sh" or ".yml" or ".yaml" or ".csproj"))
            {
                continue;
            }

            if (Path.GetFileName(file) == nameof(PublicHygieneTests) + ".cs")
            {
                continue;
            }

            scanned++;
            string text = File.ReadAllText(file);
            foreach (Match match in pattern.Matches(text))
            {
                violations.Add($"{relative}: {match.Value}");
            }
        }

        violations.Should().BeEmpty(
            because: "a public client must not expose an operator profile identifier");
        scanned.Should().BeGreaterThan(100, "the scan must cover the shipped tree");
    }
}

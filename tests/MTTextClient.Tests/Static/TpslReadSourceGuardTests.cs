using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// Structural guard for the read-truth invariant: at every TPSL call site the
/// boolean from <c>ForceRefreshTPSL</c> must be consumed. A bare statement is
/// exactly the shape that let a failed read reach "0 entries", "already_absent"
/// and "cancelled" decisions.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class TpslReadSourceGuardTests
{
    [Fact]
    public void No_Commands_call_site_discards_the_ForceRefreshTPSL_result()
    {
        var offenders = new List<string>();

        foreach (string file in Directory.EnumerateFiles(
                     Path.Combine(RepoPaths.Root, "Commands"), "*.cs", SearchOption.AllDirectories))
        {
            foreach ((string line, int number) in File.ReadLines(file).Select((line, index) => (line, index + 1)))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("conn.ForceRefreshTPSL(") ||
                    trimmed.StartsWith("connection.ForceRefreshTPSL("))
                {
                    offenders.Add($"{Path.GetFileName(file)}:{number}: {trimmed}");
                }
            }
        }

        offenders.Should().BeEmpty(
            "a bare ForceRefreshTPSL call discards the only evidence that a TPSL list arrived; " +
            "a failed read must stay distinguishable from an empty book");
    }
}

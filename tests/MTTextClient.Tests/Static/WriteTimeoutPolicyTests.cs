using System.IO;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// A write that produced no reply was sent, not observed. Every command
/// surface must fail it as unconfirmed; none may wrap it in CommandResult.Ok.
/// The scan is deliberately source-level: it catches a new handler that copies
/// the old "sent (response timed out)" success path even before it has a test.
/// It matches a phrase, not the branch: a no-reply write reported as success
/// with wording that lacks "timed out" (for example "sent, no reply.") passes
/// this scan. Closing that needs a structural scan over the null-reply branch
/// plus a behavioural test with a connection that never answers.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class WriteTimeoutPolicyTests
{
    [Fact]
    public void No_command_reports_a_missing_write_reply_as_success()
    {
        string commands = Path.Combine(RepoPaths.Root, "Commands");
        var violations = new List<string>();
        int matched = 0;

        foreach (string file in Directory.EnumerateFiles(commands, "*.cs"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("timed out", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                matched++;
                int from = Math.Max(0, i - 8);
                for (int j = from; j <= i; j++)
                {
                    if (lines[j].Contains("CommandResult.Ok", StringComparison.Ordinal))
                    {
                        violations.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                        break;
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            because: "a no-reply write is unconfirmed evidence, not completion; "
                + "route it through VendorReply.Unconfirmed or a bulk summary");

        matched.Should().BeGreaterThan(
            0,
            because: "the scan must have found at least one timeout site in Commands/; "
                + "a zero-match scan guards nothing");
    }
}

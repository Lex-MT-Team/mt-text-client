using System.IO;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// Report rows cross three surfaces (CLI query, CSV export, MCP). A null row
/// on any of them is a crash or a silent partial result, so all three must use
/// the same readable-row filter and carry the same build-skew evidence.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class ReportSurfacePolicyTests
{
    [Theory]
    [InlineData("Commands/ReportsCommand.cs")]
    [InlineData("MCP/McpServer.cs")]
    public void Every_reports_surface_uses_the_shared_row_filter(string relativePath)
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, relativePath));

        source.Should().Contain("ReportRows.Readable",
            because: $"{relativePath} must not sort, export or serialise unfiltered wire rows");
    }

    [Fact]
    public void The_query_surface_surfaces_a_detected_build_mismatch()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "Commands", "ReportsCommand.cs"));

        source.Should().Contain("BuildMismatchWarning",
            because: "a wire-skewed decode must be diagnosable on the result, not only in a log");
        source.Should().Contain("ReportRowsOutcome.Empty",
            because: "an authoritative zero-row reply must not be reported as a decode failure");
        source.Should().Contain("ReportRowsOutcome.AllUnreadable",
            because: "an all-null reply must not be reported as an empty success");
    }

    [Fact]
    public void The_fleet_report_summary_uses_the_shared_row_filter()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "Commands", "FleetCommand.cs"));

        source.Should().Contain("ReportRows.Classify",
            because: "a fleet summary must not dereference null report rows");
        source.Should().Contain("\"no reply\"",
            because: "a missing reply is not 0 trades");
        source.Should().Contain("\"unreadable\"",
            because: "an all-null reply is not 0 trades either");
    }
}

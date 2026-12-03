using System.Reflection;
using FluentAssertions;
using MTTextClient.Commands;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// A reports request that produced no reply must not be reported as a successful
/// empty result. The query and export paths share one builder so both carry the
/// same failure code, guidance and build-skew note.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class ReportsReadEvidenceUnitTests
{
    [Fact]
    public void A_reports_reply_that_never_arrived_is_a_failure_with_the_guidance()
    {
        using var conn = new CoreConnection(new ServerProfile { Name = "reports-rig" });
        MethodInfo? builder = typeof(ReportsCommand).GetMethod(
            "TimedOutResult", BindingFlags.NonPublic | BindingFlags.Static);

        builder.Should().NotBeNull(
            "a null reports reply must go through one result builder so query and export agree");
        CommandResult result = (CommandResult)builder!.Invoke(null, new object?[] { conn, null })!;

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
        result.Message.Should().Contain("No report rows returned");
        result.Message.Should().Contain("mt_reports_dates");
    }

    [Fact]
    public void A_build_mismatch_is_surfaced_on_the_timeout_result()
    {
        using var conn = new CoreConnection(new ServerProfile { Name = "reports-rig" });
        MethodInfo builder = typeof(ReportsCommand).GetMethod(
            "TimedOutResult", BindingFlags.NonPublic | BindingFlags.Static)!;

        CommandResult result = (CommandResult)builder.Invoke(
            null, new object?[] { conn, "Connected core build 0.7.1 differs" })!;

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Connected core build 0.7.1 differs");
    }

    [Fact]
    public void An_export_with_no_reply_is_read_failed_not_an_empty_export()
    {
        using var conn = new CoreConnection(new ServerProfile { Name = "reports-rig" });
        using var manager = new ConnectionManager();
        var command = new ReportsCommand(manager, new ReportStore());
        MethodInfo handler = typeof(ReportsCommand).GetMethod(
            "HandleExport", BindingFlags.NonPublic | BindingFlags.Instance)!;

        CommandResult result = (CommandResult)handler.Invoke(
            command, new object?[] { conn, new[] { "7d" } })!;

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
        result.Message.Should().Contain("No report rows returned");
    }

    [Fact]
    public void A_store_with_no_reply_is_read_failed_not_an_empty_set()
    {
        using var conn = new CoreConnection(new ServerProfile { Name = "reports-rig" });
        using var manager = new ConnectionManager();
        var command = new ReportsCommand(manager, new ReportStore());
        MethodInfo handler = typeof(ReportsCommand).GetMethod(
            "HandleStore", BindingFlags.NonPublic | BindingFlags.Instance)!;

        CommandResult result = (CommandResult)handler.Invoke(
            command, new object?[] { conn, new[] { "set", "7d" } })!;

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
        result.Message.Should().Contain("No report rows returned");
    }
}

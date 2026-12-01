using System.Collections.Generic;
using FluentAssertions;
using MTShared.Network;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// A saved report set must keep the decode evidence it was captured with, so a
/// later reader can tell a clean set from one that dropped unreadable rows or
/// was decoded against a skewed core build.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class ReportStoreProvenanceUnitTests
{
    [Fact]
    public void Save_retains_the_provenance_string()
    {
        var store = new ReportStore();

        store.Save("set", "rig", new List<ReportData> { new() { id = 1 } }, 0, 1, "7d",
            "dropped=1; build_warning=core build differs");

        StoredReportSet? saved = store.Get("set");
        saved.Should().NotBeNull();
        saved!.Provenance.Should().Contain("dropped=1");
        saved.Provenance.Should().Contain("build_warning=core build differs");
    }

    [Fact]
    public void SaveMerged_retains_the_provenance_string()
    {
        var store = new ReportStore();
        var byServer = new Dictionary<string, List<ReportData>>
        {
            ["rig"] = new List<ReportData> { new() { id = 2 } },
        };

        store.SaveMerged("merged", byServer, 0, 1, "7d",
            "dropped=0; build_warnings=none; empty=1");

        StoredReportSet? saved = store.Get("merged");
        saved.Should().NotBeNull();
        saved!.Provenance.Should().Contain("empty=1");
        saved.TradeCount.Should().Be(1);
    }
}

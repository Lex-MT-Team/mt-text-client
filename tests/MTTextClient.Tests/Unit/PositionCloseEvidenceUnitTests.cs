using FluentAssertions;
using MTTextClient.Commands;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// A TPSL disappears both when its bracket is cancelled and when the position
/// is closed. Panic therefore needs a second, independent observation: a fresh
/// position-book read. A failed read is not an empty book.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class PositionCloseEvidenceUnitTests
{
    [Fact]
    public void A_tpsl_gone_and_a_fresh_position_read_with_no_match_is_closed()
    {
        PositionCloseState state = PositionCloseEvidence.Classify(
            readCompleted: true, openMatches: 0);

        state.Should().Be(PositionCloseState.Closed);
    }

    [Fact]
    public void A_tpsl_gone_but_a_matching_open_position_is_still_open()
    {
        PositionCloseState state = PositionCloseEvidence.Classify(
            readCompleted: true, openMatches: 1);

        state.Should().Be(PositionCloseState.StillOpen);
    }

    [Fact]
    public void A_tpsl_gone_with_no_position_read_is_read_failed_not_closed()
    {
        PositionCloseState state = PositionCloseEvidence.Classify(
            readCompleted: false, openMatches: 0);

        state.Should().Be(PositionCloseState.ReadFailed);
    }

    [Fact]
    public void An_open_position_wins_over_a_failed_second_read()
    {
        PositionCloseState state = PositionCloseEvidence.Classify(
            readCompleted: false, openMatches: 1);

        state.Should().Be(PositionCloseState.StillOpen,
            because: "an already-visible open exposure must not be hidden by a read failure");
    }
}

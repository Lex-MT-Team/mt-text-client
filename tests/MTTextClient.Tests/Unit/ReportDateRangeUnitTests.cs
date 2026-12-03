using System;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// One date-range calculation, in epoch milliseconds at the Core boundary.
/// The structured reports query used to emit seconds (1795219200) while the
/// export path emitted milliseconds for the same named interval.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class ReportDateRangeUnitTests
{
    private static readonly DateTime Now = new(2026, 11, 23, 10, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void Absolute_dates_resolve_to_the_expected_epoch_milliseconds()
    {
        ReportDateRangeResolver.TryResolve(
                "24h", "2026-11-21", "2026-11-23", Now, out ReportDateRange range, out _)
            .Should().BeTrue();

        range.FromMs.Should().Be(1_795_219_200_000L);
        range.ToMs.Should().Be(1_795_392_000_000L);
        range.Label.Should().Be("2026-11-21 .. 2026-11-23");
    }

    [Fact]
    public void Ninety_days_spans_exactly_7776000000_milliseconds()
    {
        ReportDateRangeResolver.TryResolve(
                "90d", null, null, Now, out ReportDateRange range, out _)
            .Should().BeTrue();

        range.SpanMs.Should().Be(7_776_000_000L);
    }

    [Fact]
    public void Relative_periods_use_one_clock_reading()
    {
        ReportDateRangeResolver.TryResolve(
                "7d", null, null, Now, out ReportDateRange range, out _)
            .Should().BeTrue();

        range.ToMs.Should().Be(new DateTimeOffset(Now).ToUnixTimeMilliseconds());
        range.FromMs.Should().Be(range.ToMs - 7 * ReportDateRangeResolver.DayMs);
    }

    [Fact]
    public void Today_starts_at_utc_midnight()
    {
        ReportDateRangeResolver.TryResolve(
                "today", null, null, Now, out ReportDateRange range, out _)
            .Should().BeTrue();

        range.FromMs.Should().Be(new DateTimeOffset(Now.Date, TimeSpan.Zero).ToUnixTimeMilliseconds());
    }

    [Fact]
    public void A_bare_datetime_is_read_as_utc()
    {
        ReportDateRangeResolver.TryParseUtc("2026-11-21 12:30", out DateTimeOffset value).Should().BeTrue();

        value.Offset.Should().Be(TimeSpan.Zero);
        value.Should().Be(new DateTimeOffset(2026, 11, 21, 12, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void An_explicit_offset_is_honoured()
    {
        ReportDateRangeResolver.TryParseUtc("2026-11-21T12:30:00+02:00", out DateTimeOffset value).Should().BeTrue();

        value.ToUniversalTime().Should().Be(new DateTimeOffset(2026, 11, 21, 10, 30, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData("2026-13-45", null, "invalid_from")]
    [InlineData("2026-11-23", "2026-11-21", "invalid_range")]
    [InlineData("2026-11-21", "not-a-date", "invalid_to")]
    public void Bad_input_returns_a_stable_error_code(string from, string? to, string expected)
    {
        ReportDateRangeResolver.TryResolve("24h", from, to, Now, out _, out string? error).Should().BeFalse();

        error.Should().StartWith(expected + ":");
    }

    [Fact]
    public void An_unknown_period_is_rejected_with_the_allow_list()
    {
        ReportDateRangeResolver.TryResolve("13d", null, null, Now, out _, out string? error).Should().BeFalse();

        error.Should().StartWith("invalid_period:").And.Contain("today|24h|7d|30d|90d");
    }
}

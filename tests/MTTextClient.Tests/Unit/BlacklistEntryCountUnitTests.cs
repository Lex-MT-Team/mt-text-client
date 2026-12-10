using FluentAssertions;
using MTTextClient.Commands;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class BlacklistEntryCountUnitTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("   ", 0)]
    [InlineData("[]", 0)]                       // live 2026-12-04: empty list used to count as 1
    [InlineData(" [ ] ", 0)]
    [InlineData("[{\"MarketType\":3,\"QuoteAsset\":\"USDT\",\"Symbol\":\"btcusdt\",\"TimeFilter\":{}}]", 1)]
    [InlineData("[{\"MarketType\":3,\"QuoteAsset\":\"USDT\",\"Symbol\":\"btcusdt\",\"TimeFilter\":{}}," +
                "{\"MarketType\":1,\"QuoteAsset\":\"USDT\",\"Symbol\":\"ethusdt\",\"TimeFilter\":{}}]", 2)]
    [InlineData("[{\"MarketType\":3,\"TimeFilter\":{}}]", 1)]
    [InlineData("btcusdt,ethusdt", 2)]          // legacy comma-separated text
    [InlineData("btcusdt, ,ethusdt,", 2)]
    [InlineData("[not json", 1)]
    public void Counts_entries_not_commas(string? raw, int expected)
    {
        BlacklistEntryCount.Of(raw).Should().Be(expected);
    }
}

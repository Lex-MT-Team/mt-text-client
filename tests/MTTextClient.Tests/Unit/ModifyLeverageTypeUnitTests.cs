using FluentAssertions;
using MTShared.Types;
using MTTextClient.Core;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class ModifyLeverageTypeUnitTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Okx_leverage_request_uses_cross()
    {
        // OKX keys leverage CROSS / ISOLATED_*; an UNKNOWN request is silently dropped by
        // the core (set-leverage "sent (timed out)"), CROSS is acked and applied.
        CoreConnection.LeverageTypeForModify(ExchangeType.OKX).Should().Be(LeverageType.CROSS);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Binance_leverage_request_stays_unknown()
    {
        // Binance's leverage is keyed UNKNOWN; CROSS made the core refuse every value
        // with "No need to change leverage".
        CoreConnection.LeverageTypeForModify(ExchangeType.BINANCE).Should().Be(LeverageType.UNKNOWN);
    }
}

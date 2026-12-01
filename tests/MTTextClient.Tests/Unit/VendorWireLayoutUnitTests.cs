using System;
using System.IO;
using FluentAssertions;
using MTShared.Network;
using MTShared.Structs;
using MTShared.Types;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Round-trips the wire types the 0.7.26262 pin changed through the vendor's own
/// <c>Serialize</c>/<c>Deserialize</c> pair, and asserts the appended block is actually on the
/// wire: its suffix bytes, that the reader consumes the whole payload, and that the retyped
/// flags move a byte. These prove the client's compiled surface and the pinned serializer agree
/// byte-for-byte; they do not prove a live core accepts the payload.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class VendorWireLayoutUnitTests
{
    /// <summary>Length of the length-prefixed <c>OpenTradesLimitSettings</c> suffix on an order.</summary>
    private const int LimitBlockLength = 6;

    [Fact]
    public void OrderRequest_RoundTripsTheAppendedOpenTradesLimitBlock()
    {
        var request = new OrderRequestData
        {
            symbol = "btcusdt",
            clientOrderId = "wire-1",
            qty = 0.25m,
            price = 21000.5m,
            openTradesLimitSettings = new OpenTradesLimitSettings
            {
                isOn = true,
                scope = OpenTradesLimitScopeType.PER_SYMBOL,
                maxOpenTrades = 7,
            },
        };

        byte[] payload = Serialize(request);
        var restored = new OrderRequestData();
        int consumed = Deserialize(restored, payload);

        restored.symbol.Should().Be("btcusdt");
        restored.clientOrderId.Should().Be("wire-1");
        restored.qty.Should().Be(0.25m);
        restored.price.Should().Be(21000.5m);
        restored.openTradesLimitSettings.isOn.Should().BeTrue();
        restored.openTradesLimitSettings.scope.Should().Be(OpenTradesLimitScopeType.PER_SYMBOL);
        restored.openTradesLimitSettings.maxOpenTrades.Should().Be(7);

        // The appended block is the final field: the reader must consume the whole payload,
        // which is only possible if the suffix was written and read.
        consumed.Should().Be(payload.Length);
    }

    /// <summary>
    /// The client's own builder leaves <c>openTradesLimitSettings</c> unset, so the value on the
    /// wire is the default struct — not the vendor's named <c>OFF</c>, which carries
    /// <c>maxOpenTrades = 1</c>. This drives <see cref="MTTextClient.Commands.OrdersCommand.BuildOrderRequest"/>
    /// and asserts the exact suffix, so the claim is about what the client sends.
    /// </summary>
    [Fact]
    public void ClientOrderBuilder_SendsTheDefaultLimitBlockNotTheNamedOff()
    {
        var request = MTTextClient.Commands.OrdersCommand.BuildOrderRequest(
            ExchangeType.BINANCE, MarketType.FUTURES, "BTCUSDT", OrderSideType.BUY,
            0.1m, 21000m, PositionSide.BOTH, false, OrderType.LIMIT, false, false);

        // The builder leaves the block at its default value, and that default is not OFF.
        request.openTradesLimitSettings.Should().Be(default(OpenTradesLimitSettings));
        request.openTradesLimitSettings.isOn.Should().BeFalse();
        request.openTradesLimitSettings.maxOpenTrades.Should().Be(0);
        request.openTradesLimitSettings.Should().NotBe(OpenTradesLimitSettings.OFF);

        byte[] payload = Serialize(request);
        var restored = new OrderRequestData();
        int consumed = Deserialize(restored, payload);

        // The suffix is the length prefix followed by the six struct bytes, all zero here.
        payload[^10..].Should().Equal(
            new byte[] { 0x06, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        consumed.Should().Be(payload.Length);
        restored.openTradesLimitSettings.Should().Be(default(OpenTradesLimitSettings));

        // Turning the limit on changes the bytes but not the payload length: the block is
        // written unconditionally, so a 0.7.26262 core always reads it.
        var withLimit = MTTextClient.Commands.OrdersCommand.BuildOrderRequest(
            ExchangeType.BINANCE, MarketType.FUTURES, "BTCUSDT", OrderSideType.BUY,
            0.1m, 21000m, PositionSide.BOTH, false, OrderType.LIMIT, false, false);
        withLimit.openTradesLimitSettings = new OpenTradesLimitSettings
        {
            isOn = true,
            scope = OpenTradesLimitScopeType.PER_SYMBOL,
            maxOpenTrades = 7,
        };

        byte[] withLimitPayload = Serialize(withLimit);
        withLimitPayload.Length.Should().Be(payload.Length);

        // Field order in the pinned struct: isOn (1 byte), scope (1 byte), maxOpenTrades (4 bytes).
        // So the suffix reads: length 6, isOn = 1, scope = PER_SYMBOL (1), maxOpenTrades = 7.
        withLimitPayload[^10..].Should().Equal(
            new byte[] { 0x06, 0x00, 0x00, 0x00, 0x01, 0x01, 0x07, 0x00, 0x00, 0x00 });
    }

    [Fact]
    public void OrderRequest_RetypedAutoAdjustmentFlagMovesAByteOnTheWire()
    {
        var request = new OrderRequestData { symbol = "btcusdt", qty = 0.1m };
        request.orderAutoAdjustment = 0;
        byte[] withoutFlag = Serialize(request);

        request.orderAutoAdjustment = OrderAutoAdjustmentType.MIN | OrderAutoAdjustmentType.MAX;
        byte[] withFlag = Serialize(request);

        // The retyped field is a byte in the same position the old bool occupied: exactly one
        // byte differs, and it carries the flags value.
        withFlag.Length.Should().Be(withoutFlag.Length);
        var differing = new System.Collections.Generic.List<int>();
        for (int i = 0; i < withFlag.Length; i++)
        {
            if (withFlag[i] != withoutFlag[i])
            {
                differing.Add(i);
            }
        }

        differing.Should().HaveCount(1);
        withFlag[differing[0]].Should().Be((byte)(OrderAutoAdjustmentType.MIN | OrderAutoAdjustmentType.MAX));

        var restored = new OrderRequestData();
        int consumed = Deserialize(restored, withFlag);
        consumed.Should().Be(withFlag.Length);
        restored.orderAutoAdjustment.Should().Be(OrderAutoAdjustmentType.MIN | OrderAutoAdjustmentType.MAX);
    }

    [Fact]
    public void Signal_RoundTripsTheOrderLifetimeField()
    {
        var signal = new SignalData
        {
            channelId = "wire-channel",
            symbol = "btcusdt",
            price = 21001.25m,
            orderLifetime = 900,
        };

        byte[] payload = Serialize(signal);
        var restored = new SignalData();
        int consumed = Deserialize(restored, payload);

        restored.channelId.Should().Be("wire-channel");
        restored.symbol.Should().Be("btcusdt");
        restored.price.Should().Be(21001.25m);
        restored.orderLifetime.Should().Be(900);
        consumed.Should().Be(payload.Length);
    }

    private static byte[] Serialize(NetworkData value)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            value.Serialize(writer);
        }

        return stream.ToArray();
    }

    /// <summary>Deserializes and returns the number of bytes the reader consumed.</summary>
    private static int Deserialize(NetworkData value, byte[] payload)
    {
        using var stream = new MemoryStream(payload);
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8);
        value.Deserialize(reader);
        return (int)stream.Position;
    }
}

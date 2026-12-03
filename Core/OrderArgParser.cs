using System;
using System.Collections.Generic;
using System.Linq;
using MTShared;
using MTShared.Network;
using MTShared.Structs;
using MTShared.Types;

namespace MTTextClient.Core;

/// <summary>
/// Strict parsers for order-entry enum arguments.
///
/// <para><c>Enum.TryParse</c> alone is not a validator: it accepts numeric
/// strings ("1"), accepts comma-joined flag lists, and — the important one —
/// returning false used to be ignored, so an unknown token silently left the
/// default in place. That turned <c>orders place ... --type WEIRD</c> into a
/// LIMIT order at the supplied price. Every parser here validates the whole
/// token, enforces an explicit allow-list, and returns a domain error code
/// (<c>invalid_order_type</c>, <c>invalid_side</c>, …) instead of a default.</para>
///
/// <para>Error strings are prefixed with the code so the REPL text and the MCP
/// body carry the same machine-readable marker.</para>
/// </summary>
public static class OrderArgParser
{
    /// <summary>Order types the place path can actually express end-to-end.</summary>
    public static readonly string[] PlaceOrderTypes = { "MARKET", "LIMIT" };

    /// <summary>Order types the close-by-tpsl closing leg accepts.</summary>
    public static readonly string[] CloseByTpslOrderTypes = { "MARKET", "LIMIT" };

    public static readonly string[] OrderSideNames = { "BUY", "SELL" };

    public static string Describe(IReadOnlyList<string> allowed) => string.Join("|", allowed);

    /// <summary>True when the token is a bare number ("1", "-2", "+3.0").</summary>
    private static bool IsNumericLiteral(string token)
    {
        if (token.Length == 0) return false;
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            bool numeric = char.IsDigit(c) || c == '.' || c == '-' || c == '+';
            if (!numeric) return false;
        }
        return token.Any(char.IsDigit);
    }

    /// <summary>
    /// Parse an enum argument by name only (never by number), must be a single
    /// token, and must resolve to one of <paramref name="allowed"/>.
    /// </summary>
    private static bool TryParseNamed<T>(
        string? raw,
        IReadOnlyList<string> allowed,
        string code,
        string flag,
        out T value,
        out string? errorCode,
        out string? error)
        where T : struct, Enum
    {
        value = default;
        errorCode = null;
        error = null;

        string token = (raw ?? string.Empty).Trim();
        string allowedText = Describe(allowed);

        if (token.Length == 0)
        {
            errorCode = code;
            error = $"{code}: {flag} needs a value. Allowed: {allowedText}.";
            return false;
        }

        if (IsNumericLiteral(token))
        {
            errorCode = code;
            error = $"{code}: {flag} '{token}' is a number, not a name. Allowed: {allowedText}.";
            return false;
        }

        if (token.Contains(',') || token.Contains(' '))
        {
            errorCode = code;
            error = $"{code}: {flag} '{token}' must be a single name. Allowed: {allowedText}.";
            return false;
        }

        if (!Enum.TryParse<T>(token, ignoreCase: true, out T parsed) || !Enum.IsDefined(parsed))
        {
            errorCode = code;
            error = $"{code}: {flag} '{token}' is not a recognised value. Allowed: {allowedText}.";
            return false;
        }

        string canonical = parsed.ToString();
        if (!allowed.Any(a => string.Equals(a, canonical, StringComparison.OrdinalIgnoreCase)))
        {
            errorCode = code;
            error = $"{code}: {flag} '{token}' resolves to {canonical}, which this path cannot express. " +
                    $"Allowed: {allowedText}.";
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryParsePlaceOrderType(
        string? raw, out OrderType value, out string? errorCode, out string? error)
        => TryParseNamed(raw, PlaceOrderTypes, "invalid_order_type", "--type", out value, out errorCode, out error);

    public static bool TryParseCloseByTpslOrderType(
        string? raw, out OrderType value, out string? errorCode, out string? error)
        => TryParseNamed(raw, CloseByTpslOrderTypes, "invalid_order_type", "--order-type", out value, out errorCode, out error);

    /// <summary>TPSL attach-side order type (tp_type / sl_type). Accepts the
    /// full OrderType enum: the TPSL settings struct carries the enum itself.</summary>
    public static bool TryParseTpslOrderType(
        string? raw, string flag, out OrderType value, out string? errorCode, out string? error)
        => TryParseNamed(raw, Enum.GetNames<OrderType>(), "invalid_order_type", flag, out value, out errorCode, out error);

    public static bool TryParseTimeInForce(
        string? raw, out TimeInForce value, out string? errorCode, out string? error)
        => TryParseNamed(raw, Enum.GetNames<TimeInForce>(), "invalid_time_in_force", "--tif", out value, out errorCode, out error);

    public static bool TryParseOrderSide(
        string? raw, out OrderSideType value, out string? errorCode, out string? error)
        => TryParseNamed(raw, OrderSideNames, "invalid_side", "side", out value, out errorCode, out error);

    public static bool TryParsePositionSide(
        string? raw, out PositionSide value, out string? errorCode, out string? error)
        => TryParseNamed(raw, Enum.GetNames<PositionSide>(), "invalid_position_side", "--position-side", out value, out errorCode, out error);

    public static bool TryParseMarketType(
        string? raw, out MarketType value, out string? errorCode, out string? error)
        => TryParseNamed(raw, Enum.GetNames<MarketType>(), "invalid_market", "--market", out value, out errorCode, out error);

    /// <summary>Build the canonical failure text: "&lt;code&gt;: &lt;message&gt;".</summary>
    public static string FormatError(string? errorCode, string? error)
        => string.IsNullOrEmpty(errorCode) ? (error ?? "invalid_argument") : error!;
}

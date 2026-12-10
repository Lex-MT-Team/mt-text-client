using System;
using MTShared;
using MTShared.Network;
using MTShared.Types;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MTTextClient.Core;

/// <summary>
/// The symbol and market an algorithm trades. MTCore leaves the row's
/// <c>symbol</c> / <c>marketType</c> unset for some single algos (live 2026-12-04:
/// every SA shot, running or not) while the configured values sit in the algo's
/// argsJson (<c>Arguments.symbol</c> / <c>Arguments.marketType</c>). Resolve reads
/// the row first and falls back to the config, so callers don't mistake a blank
/// row for a silent init failure.
/// </summary>
public sealed record AlgoSymbolMarket(
    string Symbol,
    MarketType? Market,
    bool SymbolFromConfig,
    bool MarketFromConfig)
{
    public bool SymbolResolved => !string.IsNullOrWhiteSpace(Symbol);

    public bool MarketResolved => Market.HasValue;

    /// <summary>Market name for display: the resolved market, else the row's raw value.</summary>
    public string MarketName(AlgorithmData algo) => Market?.ToString() ?? algo.marketType.ToString();

    public static AlgoSymbolMarket Resolve(AlgorithmData algo)
    {
        if (algo == null)
        {
            throw new ArgumentNullException(nameof(algo));
        }

        string symbol = algo.symbol ?? "";
        bool symbolFromConfig = false;
        if (string.IsNullOrWhiteSpace(symbol))
        {
            string? configured = ReadArgValue(algo.argsJson, "symbol");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                symbol = configured.Trim();
                symbolFromConfig = true;
            }
        }

        MarketType? market = IsKnown(algo.marketType) ? algo.marketType : null;
        bool marketFromConfig = false;
        if (!market.HasValue)
        {
            market = ParseMarketType(ReadArgValue(algo.argsJson, "marketType"));
            marketFromConfig = market.HasValue;
        }

        return new AlgoSymbolMarket(symbol, market, symbolFromConfig, marketFromConfig);
    }

    /// <summary>
    /// Parse an argsJson <c>marketType</c> value (numeric "3" or a name like "FUTURES").
    /// Returns null for empty, UNKNOWN (0) or unrecognised values.
    /// </summary>
    public static MarketType? ParseMarketType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        string trimmed = raw.Trim();
        if (Int32.TryParse(trimmed, out Int32 numeric))
        {
            // MarketType is byte-backed: Enum.IsDefined needs a MarketType, not an Int32.
            if (numeric <= 0 || numeric > Byte.MaxValue)
            {
                return null;
            }
            MarketType fromNumber = (MarketType)numeric;
            return IsKnown(fromNumber) ? fromNumber : null;
        }
        if (Enum.TryParse<MarketType>(trimmed, ignoreCase: true, out MarketType named) && IsKnown(named))
        {
            return named;
        }
        return null;
    }

    private static bool IsKnown(MarketType market) =>
        Convert.ToInt32(market) != 0
        && Enum.IsDefined(typeof(MarketType), market)
        && !string.Equals(market.ToString(), "UNKNOWN", StringComparison.OrdinalIgnoreCase);

    private static string? ReadArgValue(string? argsJson, string key)
    {
        if (string.IsNullOrWhiteSpace(argsJson))
        {
            return null;
        }
        try
        {
            if (JObject.Parse(argsJson)["Arguments"] is not JObject args)
            {
                return null;
            }
            if (args[key] is not JObject arg)
            {
                return null;
            }
            return arg["value"]?.ToString();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

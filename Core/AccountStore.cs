using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MTShared;
using MTShared.Network;
using MTShared.Types;
namespace MTTextClient.Core;

/// <summary>
/// In-memory store for account data received via UDS (User Data Stream) subscription.
/// Thread-safe. Receives push events for balances, orders, positions, and account info.
///
/// UDS Push Events Handled:
///   UDS_ACCOUNT_INFO_RESULT  (24) → AccountInfoData  — full account snapshot
///   UDS_BALANCE_RESULT       (25) → BalanceData       — single balance update
///   UDS_BALANCE_LIST_RESULT  (26) → BalanceListData   — batch balance update
///   UDS_EXECUTION_RESULT     (27) → OrderData         — trade execution (fill)
///   UDS_LIST_STATUS_RESULT   (28) → UDSListStatusData — OCO/list status
///   UDS_ORDER_LIST_RESULT    (29) → OrderListData     — order-state batch
///   UDS_ORDER_UPDATE_RESULT  (30) → OrderData         — single order update
///   UDS_POSITIONS_RESULT     (31) → PositionListData  — full positions snapshot
/// </summary>
public sealed class AccountStore
{
    // ── Balances ──────────────────────────────────────────────
    // Key: "ASSET:MARKET" (e.g. "USDT:FUTURES")
    private readonly ConcurrentDictionary<string, BalanceSnapshot> _balances = new(StringComparer.OrdinalIgnoreCase);

    // ── Orders ───────────────────────────────────────────────
    // Key: clientOrderId
    private readonly ConcurrentDictionary<string, OrderSnapshot> _orders = new();
    // Raw OrderData kept alongside the snapshot. Wire-level mutators
    // (UpdateOrderTPSL, MoveOrder, …) need the full vendor object — the
    // server identifies the target order by the full identity tuple
    // (clientOrderId + parentClientOrderId + orderSettings + qty + price),
    // not just the clientOrderId. Returned by GetOrderRaw for those paths.
    private readonly ConcurrentDictionary<string, OrderData> _ordersRaw = new();
    // Bounded window of terminal-state order snapshots (FILLED/CANCELED/…)
    // kept for history-style reads — GetOrders(activeOnly: false). Snapshots
    // only; the heavy raw OrderData is dropped on terminal transition since
    // a terminal order can no longer be mutated on the wire.
    private readonly ConcurrentDictionary<string, OrderSnapshot> _terminalOrders = new();
    private readonly ConcurrentQueue<string> _terminalOrderKeys = new();
    private const int MAX_TERMINAL_ORDERS = 200;

    // ── Positions ────────────────────────────────────────────
    // Key: "{symbol}:{positionSide}" (e.g. "BTCUSDT:BOTH")
    private readonly ConcurrentDictionary<string, PositionSnapshot> _positions = new();
    // Raw PositionData kept alongside. ClosePositionByTPSL / ResetTPSL /
    // ChangePositionMargin echo the full vendor object back to the server.
    private readonly ConcurrentDictionary<string, PositionData> _positionsRaw = new();

    // ── Account Info ─────────────────────────────────────────
    // Most-recent snapshot — overwritten on every AccountInfoData drop.
    // Useful for "what did we just see" queries; do NOT use for market-specific
    // fields like PositionMode (BYBIT sends one drop per market, and the SPOT
    // drop's positionModeType is meaningless and defaults to HEDGE=0).
    private volatile AccountInfoSnapshot? _accountInfo;
    // Per-market snapshots — preserved across drops so callers can look up the
    // mode for the specific MarketType they care about (e.g. FUTURES position
    // mode for order placement).
    private readonly ConcurrentDictionary<MarketType, AccountInfoSnapshot> _accountInfoByMarket = new();

    // ── Executions (recent fills) ────────────────────────────
    // Ring buffer of recent executions for display
    private readonly ConcurrentQueue<ExecutionSnapshot> _recentExecutions = new();
    private const int MAX_RECENT_EXECUTIONS = 100;

    // ── Timestamps ───────────────────────────────────────────
    public DateTime LastBalanceUpdate { get; set; }
    public DateTime LastOrderUpdate { get; set; }
    public DateTime LastPositionUpdate { get; set; }
    public DateTime LastAccountInfoUpdate { get; private set; }

    // ── Events ───────────────────────────────────────────────
    public event Action<string>? OnBalanceChanged;
    public event Action<string>? OnOrderChanged;
    public event Action? OnPositionsChanged;
    public event Action? OnAccountInfoChanged;
    public event Action<ExecutionSnapshot>? OnExecution;

    /// <summary>
    /// Process incoming UDS data from subscription callback.
    /// Called by CoreConnection on the ProcessEventData timer thread.
    /// </summary>
    public void ProcessData(NetworkMessageType msgType, NetworkData data)
    {
        switch (msgType)
        {
            case NetworkMessageType.UDS_ACCOUNT_INFO_RESULT:
                ProcessAccountInfo(data);
                break;

            case NetworkMessageType.UDS_BALANCE_RESULT:
                ProcessBalanceUpdate(data);
                break;

            case NetworkMessageType.UDS_BALANCE_LIST_RESULT:
                ProcessBalanceList(data);
                break;

            case NetworkMessageType.UDS_ORDER_LIST_RESULT:
                ProcessOrderList(data);
                break;

            case NetworkMessageType.UDS_ORDER_UPDATE_RESULT:
                ProcessOrderUpdate(data);
                break;

            case NetworkMessageType.UDS_EXECUTION_RESULT:
                ProcessExecution(data);
                break;

            case NetworkMessageType.UDS_POSITIONS_RESULT:
                ProcessPositions(data);
                break;

            case NetworkMessageType.UDS_LIST_STATUS_RESULT:
                // OCO/contingent order status — logged but not stored yet
                break;
        }
    }

    // ── Account Info ─────────────────────────────────────────

    private void ProcessAccountInfo(NetworkData data)
    {
        if (data is not AccountInfoData info)
        {
            return;
        }

        var snapshot = new AccountInfoSnapshot
        {
            MarketType = info.marketType,
            CanTrade = info.canTrade,
            PositionMode = info.positionModeType,
            MultiAssetMode = info.multiAssetModeEnabled,
            EventTime = info.eventTime,
            Timestamp = DateTime.UtcNow
        };

        // Extract balances from account info
        if (info.balances != null)
        {
            foreach (KeyValuePair<string, BalanceData> kvp in info.balances)
            {
                BalanceData bal = kvp.Value;
                if (bal == null)
                {
                    continue;
                }

                UpdateBalance(bal);
            }
        }

        // Extract positions from account info
        if (info.positionList?.positions != null)
        {
            foreach (KeyValuePair<string, ConcurrentDictionary<PositionSide, PositionData>> symbolKvp in info.positionList.positions)
            {
                foreach (KeyValuePair<PositionSide, PositionData> sideKvp in symbolKvp.Value)
                {
                    PositionData pos = sideKvp.Value;
                    if (pos == null)
                    {
                        continue;
                    }

                    UpdatePosition(pos);
                }
            }
            LastPositionUpdate = DateTime.UtcNow;
        }

        _accountInfo = snapshot;
        _accountInfoByMarket[info.marketType] = snapshot;
        LastAccountInfoUpdate = DateTime.UtcNow;
        OnAccountInfoChanged?.Invoke();
    }

    // ── Balances ──────────────────────────────────────────────

    private void ProcessBalanceUpdate(NetworkData data)
    {
        if (data is not BalanceData bal)
        {
            return;
        }

        UpdateBalance(bal);
        LastBalanceUpdate = DateTime.UtcNow;
        OnBalanceChanged?.Invoke(bal.asset ?? "?");
    }

    private void ProcessBalanceList(NetworkData data)
    {
        if (data is not BalanceListData listData)
        {
            return;
        }

        if (listData.balances == null)
        {
            return;
        }

        foreach (KeyValuePair<string, BalanceData> kvp in listData.balances)
        {
            BalanceData bal = kvp.Value;
            if (bal == null)
            {
                continue;
            }

            UpdateBalance(bal);
        }

        LastBalanceUpdate = DateTime.UtcNow;
    }

    // Stablecoins where 1 unit ≈ $1 USDT — estimation should never be 0 if total > 0
    private static readonly HashSet<string> StablecoinAssets = new(StringComparer.OrdinalIgnoreCase)
    {
        "USDT", "USDC", "BUSD", "FDUSD", "TUSD", "DAI", "USDP", "USDD", "PYUSD"
    };

    private void UpdateBalance(BalanceData bal)
    {
        string? assetName = bal.asset ?? "?";
        // Composite key: "ASSET:MARKET" to keep SPOT and FUTURES separate.
        string? key = $"{assetName}:{bal.marketType}";

        // MT-Core may send incorrect estimation for stablecoins (0, partial, or stale values)
        // before exchange price data fully loads. Since stablecoins ≈ $1 USDT each,
        // always use totalAmount as the authoritative estimation for these assets.
        double estimation = bal.estimation;
        if (bal.totalAmount > 0 && StablecoinAssets.Contains(assetName))
        {
            estimation = bal.totalAmount;
        }

        _balances[key] = new BalanceSnapshot
        {
            Asset = assetName,
            MarketType = bal.marketType,
            Total = bal.totalAmount,
            Locked = bal.lockedAmount,
            Available = bal.AvailableAmount,
            EstimationUSDT = estimation,
            IsDust = bal.isDust,
            IsTransferable = bal.isTransferable,
            Timestamp = DateTime.UtcNow
        };
    }

    // ── Orders ───────────────────────────────────────────────

    private void ProcessOrderList(NetworkData data)
    {
        if (data is not OrderListData listData)
        {
            return;
        }

        if (listData.orders == null)
        {
            return;
        }

        // Match MTController / MoonTrader UI semantics: OrderListData is a
        // batch of order states, not a guaranteed full replacement snapshot.
        // Clearing a whole market here lets a partial/empty UDS batch erase
        // active orders that are still open at the venue.
        foreach (KeyValuePair<string, OrderData> kvp in listData.orders)
        {
            OrderData order = kvp.Value;
            if (order == null)
            {
                continue;
            }

            UpdateOrder(order);
        }

        LastOrderUpdate = DateTime.UtcNow;
    }

    private void ProcessOrderUpdate(NetworkData data)
    {
        if (data is not OrderData order)
        {
            return;
        }

        UpdateOrder(order);
        LastOrderUpdate = DateTime.UtcNow;
        OnOrderChanged?.Invoke(order.clientOrderId ?? "?");
    }

    private void UpdateOrder(OrderData order)
    {
        string? key = order.clientOrderId ?? order.orderId ?? Guid.NewGuid().ToString();
        OrderAttribution attribution = ResolveOrderAttribution(order);
        _ordersRaw[key] = order;
        _orders[key] = new OrderSnapshot
        {
            ClientOrderId = order.clientOrderId ?? "",
            OrderId = order.orderId ?? "",
            Symbol = order.symbol ?? "",
            MarketType = order.marketType,
            Side = order.side,
            PositionSide = order.positionSide,
            OrderType = order.orderType,
            Status = order.status,
            Price = order.price,
            AvgPrice = order.avgPrice,
            StopPrice = order.stopPrice,
            Quantity = order.qty,
            ExecutedQty = order.executedQty,
            LastExecutedQty = order.lastExecutedQty,
            Commission = order.commission,
            CommissionAsset = order.commissionAsset ?? "",
            CommissionUSDT = order.commissionUSDT,
            TotalCommission = order.totalCommission,
            TotalCommissionAsset = order.totalCommissionAsset ?? "",
            ExecutedQtyUSDT = order.executedQtyUSDT,
            EstimatedValueUSDT = order.estimatedValueUSDT,
            TimeInForce = order.timeInForce,
            IsStopLoss = order.isStopLoss,
            IsTakeProfit = order.isTakeProfit,
            IsEntryPoint = order.isEntryPoint,
            IsEmulated = order.isEmulated,
            IsArchived = order.isArchived,
            TpslStatus = order.tpslStatus,
            IsAlgoOrder = attribution.IsAlgoOrder,
            IsManualOrder = attribution.IsManualOrder,
            AlgoId = order.info.algorithmId,
            AlgoSignature = attribution.AlgoSignature,
            DerivedAlgoSignature = attribution.DerivedAlgoSignature,
            OrderSource = attribution.OrderSource,
            AlgoName = order.AlgorithmInfo.name ?? "",
            AlgoGroupType = order.info.algorithmGroupType,
            OrderComment = order.info.orderComment ?? "",
            CreationTime = order.creationTime,
            TransactTime = order.transactTime,
            GroupId = order.groupID,
            Timestamp = DateTime.UtcNow
        };
        // Evict terminal orders from the active cache so a long-lived,
        // never-disconnecting session does not accumulate every order it has
        // ever seen. Active = NEW/PARTIALLY_FILLED (IsActiveOrderStatus).
        // The snapshot moves into a bounded terminal-history window so
        // GetOrders(activeOnly: false) still returns recent closed orders;
        // the raw OrderData is dropped (terminal orders cannot be mutated).
        if (!IsActiveOrderStatus(order.status))
        {
            if (_orders.TryRemove(key, out OrderSnapshot? terminal))
            {
                if (_terminalOrders.TryAdd(key, terminal))
                {
                    _terminalOrderKeys.Enqueue(key);
                    while (_terminalOrderKeys.Count > MAX_TERMINAL_ORDERS
                        && _terminalOrderKeys.TryDequeue(out string? evict))
                    {
                        _terminalOrders.TryRemove(evict, out _);
                    }
                }
                else
                {
                    // Same order reached a terminal state again (duplicate
                    // push) — keep the newest snapshot, queue position stands.
                    _terminalOrders[key] = terminal;
                }
            }
            _ordersRaw.TryRemove(key, out _);
        }
    }

    // ── Executions ───────────────────────────────────────────

    private void ProcessExecution(NetworkData data)
    {
        if (data is not OrderData order)
        {
            return;
        }

        // Execution is an order fill event — also update the order store
        UpdateOrder(order);
        OrderAttribution attribution = ResolveOrderAttribution(order);

        var exec = new ExecutionSnapshot
        {
            ClientOrderId = order.clientOrderId ?? "",
            OrderId = order.orderId ?? "",
            Symbol = order.symbol ?? "",
            MarketType = order.marketType,
            Side = order.side,
            PositionSide = order.positionSide,
            OrderType = order.orderType,
            Status = order.status,
            Price = order.avgPrice != 0 ? order.avgPrice : order.price,
            LastFillQty = order.lastExecutedQty,
            CumulativeQty = order.executedQty,
            ExecutedQtyUSDT = order.executedQtyUSDT,
            Commission = order.commission,
            CommissionAsset = order.commissionAsset ?? "",
            CommissionUSDT = order.commissionUSDT,
            IsEmulated = order.isEmulated,
            IsAlgoOrder = attribution.IsAlgoOrder,
            AlgoSignature = attribution.AlgoSignature,
            DerivedAlgoSignature = attribution.DerivedAlgoSignature,
            OrderSource = attribution.OrderSource,
            AlgoId = order.info.algorithmId,
            TransactTime = order.transactTime,
            ExecutionTime = DateTime.UtcNow
        };

        _recentExecutions.Enqueue(exec);
        while (_recentExecutions.Count > MAX_RECENT_EXECUTIONS)
        {
            _recentExecutions.TryDequeue(out _);
        }

        LastOrderUpdate = DateTime.UtcNow;
        OnExecution?.Invoke(exec);
    }

    private static OrderAttribution ResolveOrderAttribution(OrderData order)
    {
        string rawSignature = order.info.signature ?? "";
        string derivedSignature = GetAlgSignatureFromClientOrderId(order.clientOrderId);
        string algoSignature = !string.IsNullOrWhiteSpace(rawSignature)
            ? rawSignature
            : derivedSignature;

        bool isTpsl = order.isTakeProfit
            || order.isStopLoss
            || string.Equals(derivedSignature, "TP", StringComparison.OrdinalIgnoreCase)
            || string.Equals(derivedSignature, "SL", StringComparison.OrdinalIgnoreCase);
        bool isManual = string.Equals(algoSignature, "00", StringComparison.OrdinalIgnoreCase)
            || (order.IsManualOrder && string.IsNullOrWhiteSpace(algoSignature));
        bool isAlgo = !isManual && (order.IsAlgoOrder || !string.IsNullOrWhiteSpace(algoSignature));

        string source = isTpsl
            ? "TPSL"
            : isManual
                ? "MANUAL"
                : isAlgo
                    ? "ALGORITHM"
                    : "UNKNOWN";

        return new OrderAttribution(algoSignature, derivedSignature, source, isAlgo, isManual);
    }

    private static string GetAlgSignatureFromClientOrderId(string? clientOrderId)
    {
        if (string.IsNullOrWhiteSpace(clientOrderId))
        {
            return "";
        }

        // MoonTrader client order ids encode the core instance followed by the
        // 2-character algorithm/source signature: mtc-d0SG..., mtc-d0TP...,
        // mtc-d000... (manual). This mirrors the Unity order table fallback.
        return clientOrderId.Length >= 8
            && clientOrderId.StartsWith("mtc-", StringComparison.OrdinalIgnoreCase)
            ? clientOrderId.Substring(6, 2)
            : "";
    }

    private readonly record struct OrderAttribution(
        string AlgoSignature,
        string DerivedAlgoSignature,
        string OrderSource,
        bool IsAlgoOrder,
        bool IsManualOrder);

    // ── Positions ────────────────────────────────────────────

    private void ProcessPositions(NetworkData data)
    {
        if (data is not PositionListData listData)
        {
            return;
        }

        if (listData.positions == null)
        {
            return;
        }

        // Full snapshot — rebuild
        _positions.Clear();
        _positionsRaw.Clear();

        foreach (KeyValuePair<string, ConcurrentDictionary<PositionSide, PositionData>> symbolKvp in listData.positions)
        {
            foreach (KeyValuePair<PositionSide, PositionData> sideKvp in symbolKvp.Value)
            {
                PositionData pos = sideKvp.Value;
                if (pos == null)
                {
                    continue;
                }

                UpdatePosition(pos);
            }
        }

        LastPositionUpdate = DateTime.UtcNow;
        OnPositionsChanged?.Invoke();
    }

    private void UpdatePosition(PositionData pos)
    {
        string? key = $"{pos.symbol ?? "?"}:{pos.positionSide}";
        _positionsRaw[key] = pos;
        _positions[key] = new PositionSnapshot
        {
            Symbol = pos.symbol ?? "",
            MarketType = pos.marketType,
            PositionSide = pos.positionSide,
            PositionStatus = pos.positionStatus,
            Leverage = pos.leverage,
            Amount = pos.positionAmount,
            EntryPrice = pos.entryPrice,
            UnrealizedPnl = pos.unrealizedPNL,
            LiquidationPrice = pos.liquidationPrice,
            MarginType = pos.marginType,
            Margin = pos.margin,
            IsOpen = pos.IsOpen,
            CreationTime = pos.creationTime,
            Timestamp = DateTime.UtcNow
        };
    }

    // ── Queries ──────────────────────────────────────────────

    public AccountInfoSnapshot? GetAccountInfo() => _accountInfo;

    /// <summary>Get the most-recent snapshot for a SPECIFIC market type.
    /// BYBIT sends one AccountInfoData drop per market, and the SPOT drop's
    /// positionModeType is meaningless (defaults to HEDGE=0). Callers reading
    /// position-mode-sensitive fields MUST use this accessor, not the
    /// market-agnostic GetAccountInfo().</summary>
    public AccountInfoSnapshot? GetAccountInfo(MarketType marketType)
    {
        return _accountInfoByMarket.TryGetValue(marketType, out var snap) ? snap : null;
    }

    /// <summary>Get all balances, optionally excluding dust.</summary>
    public IReadOnlyList<BalanceSnapshot> GetBalances(bool includeDust = false)
    {
        var list = new List<BalanceSnapshot>();
        foreach (BalanceSnapshot b in _balances.Values)
        {
            if (includeDust || (!b.IsDust && b.Total > 0))
            {
                list.Add(b);
            }
        }
        list.Sort((a, b) => b.EstimationUSDT.CompareTo(a.EstimationUSDT));
        return list;
    }

    /// <summary>Get a specific balance by asset name (returns highest-value match across market types).</summary>
    public BalanceSnapshot? GetBalance(string asset)
    {
        BalanceSnapshot? best = null;
        foreach (BalanceSnapshot b in _balances.Values)
        {
            if (b.Asset.Equals(asset, StringComparison.OrdinalIgnoreCase))
            {
                if (best == null || b.EstimationUSDT > best.EstimationUSDT)
                {
                    best = b;
                }
            }
        }
        return best;
    }

    /// <summary>Get all balances for a specific asset across market types (SPOT, FUTURES, etc.).</summary>
    public IReadOnlyList<BalanceSnapshot> GetBalanceAllMarkets(string asset)
    {
        var list = new List<BalanceSnapshot>();
        foreach (BalanceSnapshot b in _balances.Values)
        {
            if (b.Asset.Equals(asset, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(b);
            }
        }
        list.Sort((a, b) => b.EstimationUSDT.CompareTo(a.EstimationUSDT));
        return list;
    }

    /// <summary>
    /// Normalised margin view for one asset. Used/occupied comes from the sum of
    /// open position margins when the core reports them — the same figure the
    /// venue calls used margin — instead of a balance row's lockedAmount, which
    /// a unified account can report under a SPOT market. When no position margin
    /// is known the raw locked amount is reported and flagged as unsplit, so a
    /// dashboard never presents a guessed split as authoritative.
    /// </summary>
    public MarginSnapshot? GetMarginSummary(string asset = "USDT")
    {
        var rows = new List<BalanceSnapshot>();
        foreach (BalanceSnapshot b in _balances.Values)
        {
            if (b.Asset.Equals(asset, StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(b);
            }
        }
        rows.Sort((a, b) => b.Total.CompareTo(a.Total));
        if (rows.Count == 0)
        {
            return null;
        }

        // Prefer the market-specific row over a SPOT row for the same asset: a
        // non-unified account reports both, and the futures row is the one whose
        // locked amount belongs to the margin question.
        BalanceSnapshot? balance = null;
        foreach (BalanceSnapshot row in rows)
        {
            if (row.MarketType != MarketType.SPOT && row.MarketType != MarketType.UNKNOWN)
            {
                balance = row;
                break;
            }
        }
        balance ??= rows[0];

        IReadOnlyList<PositionSnapshot> open = GetPositions(openOnly: true);
        var marginPositions = new List<PositionSnapshot>();
        // Position margins carry no asset on this wire revision and the row
        // market alone cannot attribute them: a DELIVERY row can be
        // coin-margined, and USDC FUTURES margin is not USDT. Count only the
        // case the wire lets us prove: USDT-margined FUTURES positions on a
        // USDT balance (a FUTURES row, or the SPOT-labelled row of a unified
        // account, which is the issue #43 case). Everything else reports the
        // core's locked amount as unsplit instead of guessing.
        bool usdtFutures = string.Equals(balance.Asset, "USDT", StringComparison.OrdinalIgnoreCase)
            && (balance.MarketType == MarketType.FUTURES || balance.MarketType == MarketType.SPOT);
        if (usdtFutures)
        {
            foreach (PositionSnapshot p in open)
            {
                string? quote = QuoteOf(p.Symbol);
                if (p.Margin > 0 && p.MarketType == MarketType.FUTURES &&
                    string.Equals(quote, balance.Asset, StringComparison.OrdinalIgnoreCase))
                {
                    marginPositions.Add(p);
                }
            }
        }

        double positionMargin = 0;
        foreach (PositionSnapshot p in marginPositions)
        {
            positionMargin += (double)p.Margin;
        }

        double locked = balance?.Locked ?? 0;
        double used;
        string source;
        bool split;
        if (marginPositions.Count > 0)
        {
            used = positionMargin;
            source = "positions.margin";
            split = true;
        }
        else if (locked > 0)
        {
            used = locked;
            source = "balance.locked";
            split = false;
        }
        else
        {
            // No position margin and no locked amount: there is nothing to
            // split, so do not present the zero as a confirmed margin view.
            used = 0;
            source = "positions.margin";
            split = false;
        }

        var markets = new List<MarketType>();
        foreach (BalanceSnapshot row in rows)
        {
            if (!markets.Contains(row.MarketType))
            {
                markets.Add(row.MarketType);
            }
        }

        MarketType market = marginPositions.Count > 0
            ? marginPositions[0].MarketType
            : balance?.MarketType ?? MarketType.UNKNOWN;

        return new MarginSnapshot
        {
            Asset = balance?.Asset ?? asset.ToUpperInvariant(),
            Market = market,
            Total = balance?.Total ?? 0,
            Used = used,
            Available = Math.Max(0, (balance?.Total ?? 0) - used),
            LockedRaw = locked,
            UsedSource = source,
            SplitAvailable = split,
            // The count matches the positions whose margin is in Used; a
            // mixed book must not report more positions than the figure covers.
            OpenPositionCount = marginPositions.Count,
            BalanceMarkets = markets,
            Timestamp = DateTime.UtcNow,
        };
    }

    /// <summary>Get total estimated balance in USDT.</summary>
    public double GetTotalBalanceUSDT()
    {
        double total = 0;
        foreach (BalanceSnapshot b in _balances.Values)
        {
            if (!b.IsDust)
            {
                total += b.EstimationUSDT;
            }
        }
        return total;
    }

    /// <summary>Get all active orders; with activeOnly=false, also include
    /// the bounded window of recent terminal orders (history view).</summary>
    public IReadOnlyList<OrderSnapshot> GetOrders(bool activeOnly = true)
    {
        var list = new List<OrderSnapshot>();
        foreach (OrderSnapshot o in _orders.Values)
        {
            if (!activeOnly || IsActiveOrderStatus(o.Status))
            {
                list.Add(o);
            }
        }
        if (!activeOnly)
        {
            list.AddRange(_terminalOrders.Values);
        }
        list.Sort((a, b) => b.CreationTime.CompareTo(a.CreationTime));
        return list;
    }

    /// <summary>Get the raw vendor OrderData for a clientOrderId, or null
    /// if not in cache. Wire-level mutators (UpdateOrderTPSL, MoveOrder) need
    /// the full vendor object — the server identifies the target order by
    /// the full identity tuple, not just the clientOrderId, so a minimal
    /// stub built from MCP arguments is silently rejected.</summary>
    public OrderData? GetOrderRaw(string clientOrderId)
    {
        if (string.IsNullOrEmpty(clientOrderId)) { return null; }
        _ordersRaw.TryGetValue(clientOrderId, out OrderData? raw);
        return raw;
    }

    /// <summary>Get the raw vendor PositionData for a symbol + side, or null
    /// if not in cache. ClosePositionByTPSL / ResetTPSL / ChangePositionMargin
    /// need the full vendor object echoed back.
    /// Only OPEN positions are returned: the CORE snapshot carries every side per
    /// symbol, including CLOSED ones (e.g. a stale <c>avaxusdt:BOTH</c> on a HEDGE
    /// account). Echoing a closed PositionData makes the CORE silently drop the
    /// request with no ack ("No response from reset-tpsl.").</summary>
    public PositionData? GetPositionRaw(string symbol, PositionSide positionSide)
    {
        if (string.IsNullOrEmpty(symbol)) { return null; }
        string key = $"{symbol}:{positionSide}";
        _positionsRaw.TryGetValue(key, out PositionData? raw);
        if (raw != null && raw.IsOpen) { return raw; }
        // Case-insensitive fallback for symbols stored lowercase (BYBIT) or
        // mixed-case (other venues).
        foreach (KeyValuePair<string, PositionData> kvp in _positionsRaw)
        {
            if (kvp.Value.IsOpen
                && string.Equals(kvp.Value.symbol, symbol, StringComparison.OrdinalIgnoreCase)
                && kvp.Value.positionSide == positionSide)
            {
                return kvp.Value;
            }
        }
        return null;
    }

    /// <summary>Get the raw vendor PositionData for a symbol regardless of the
    /// caller-supplied side, or null if not found / ambiguous. One-way (non-hedge)
    /// positions are keyed <c>BOTH</c> in the CORE book but displayed as
    /// LONG/SHORT, so a caller passing <c>side=LONG</c> for such a position would
    /// miss the exact <c>{symbol}:LONG</c> lookup; this recovers it. Returns null
    /// when more than one side is open on the symbol (hedge account) so the
    /// caller must disambiguate with an explicit side. Closed (stale) sides are
    /// ignored, so they neither match nor make the lookup ambiguous.</summary>
    public PositionData? GetPositionRawBySymbol(string symbol)
    {
        if (string.IsNullOrEmpty(symbol)) { return null; }
        PositionData? match = null;
        foreach (KeyValuePair<string, PositionData> kvp in _positionsRaw)
        {
            if (kvp.Value.IsOpen
                && string.Equals(kvp.Value.symbol, symbol, StringComparison.OrdinalIgnoreCase))
            {
                if (match != null) { return null; } // ambiguous — >1 side open
                match = kvp.Value;
            }
        }
        return match;
    }

    /// <summary>Get orders for a specific symbol.</summary>
    public IReadOnlyList<OrderSnapshot> GetOrdersBySymbol(string symbol)
    {
        var list = new List<OrderSnapshot>();
        foreach (OrderSnapshot o in _orders.Values)
        {
            if (o.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(o);
            }
        }
        list.Sort((a, b) => b.CreationTime.CompareTo(a.CreationTime));
        return list;
    }

    /// <summary>Get all positions, optionally only open ones.</summary>
    public IReadOnlyList<PositionSnapshot> GetPositions(bool openOnly = true)
    {
        var list = new List<PositionSnapshot>();
        foreach (PositionSnapshot p in _positions.Values)
        {
            if (!openOnly || p.IsOpen)
            {
                list.Add(p);
            }
        }
        list.Sort((a, b) => string.Compare(a.Symbol, b.Symbol, StringComparison.Ordinal));
        return list;
    }

    /// <summary>Get recent trade executions.</summary>
    public IReadOnlyList<ExecutionSnapshot> GetRecentExecutions(int count = 20)
    {
        ExecutionSnapshot[]? arr = _recentExecutions.ToArray();
        var list = new List<ExecutionSnapshot>();
        for (int i = arr.Length - 1; i >= 0 && list.Count < count; i--)
        {
            list.Add(arr[i]);
        }
        return list;
    }

    /// <summary>Count of active (non-dust, positive) balances.</summary>
    public int BalanceCount
    {
        get
        {
            int count = 0;
            foreach (BalanceSnapshot b in _balances.Values)
            {
                if (!b.IsDust && b.Total > 0)
                {
                    count++;
                }
            }
            return count;
        }
    }

    /// <summary>Count of active orders.</summary>
    public int ActiveOrderCount
    {
        get
        {
            int count = 0;
            foreach (OrderSnapshot o in _orders.Values)
            {
                if (IsActiveOrderStatus(o.Status))
                {
                    count++;
                }
            }
            return count;
        }
    }

    /// <summary>
    /// The quote asset of a linear symbol (BTCUSDT -> USDT). Coin-margined
    /// symbols such as BTCUSD_PERP end in USD and are deliberately not treated
    /// as USDT margin.
    /// </summary>
    private static string? QuoteOf(string symbol)
    {
        foreach (string quote in new[] { "USDT", "USDC", "BUSD" })
        {
            if (symbol.EndsWith(quote, StringComparison.OrdinalIgnoreCase))
            {
                return quote;
            }
        }
        return null;
    }

    private static bool IsActiveOrderStatus(OrderStatus status) =>
        status is OrderStatus.NEW or OrderStatus.PARTIALLY_FILLED;

    /// <summary>Count of open positions.</summary>
    public int OpenPositionCount
    {
        get
        {
            int count = 0;
            foreach (PositionSnapshot p in _positions.Values)
            {
                if (p.IsOpen)
                {
                    count++;
                }
            }
            return count;
        }
    }

    /// <summary>Clear all stored data (on disconnect).</summary>
    public void Clear()
    {
        _balances.Clear();
        _orders.Clear();
        _ordersRaw.Clear();
        _terminalOrders.Clear();
        _terminalOrderKeys.Clear();
        _positions.Clear();
        _positionsRaw.Clear();
        _recentExecutions.Clear();
        _accountInfo = null;
    }
}

// ── Snapshot DTOs ────────────────────────────────────────────
// Immutable snapshots for thread-safe reads. Decoupled from MTShared types.

public sealed class AccountInfoSnapshot
{
    public MarketType MarketType { get; init; }
    public bool CanTrade { get; init; }
    public PositionModeType PositionMode { get; init; }
    public bool MultiAssetMode { get; init; }
    public long EventTime { get; init; }
    public DateTime Timestamp { get; init; }
}

public sealed class BalanceSnapshot
{
    public string Asset { get; init; } = "";
    public MarketType MarketType { get; init; }
    public double Total { get; init; }
    public double Locked { get; init; }
    public double Available { get; init; }
    public double EstimationUSDT { get; init; }
    public bool IsDust { get; init; }
    public bool IsTransferable { get; init; }
    public DateTime Timestamp { get; init; }
}

public sealed class MarginSnapshot
{
    public string Asset { get; init; } = "";
    public MarketType Market { get; init; }
    public double Total { get; init; }
    public double Used { get; init; }
    public double Available { get; init; }
    /// <summary>The balance row's own lockedAmount, kept for comparison.</summary>
    public double LockedRaw { get; init; }
    /// <summary><c>positions.margin</c> or <c>balance.locked</c>.</summary>
    public string UsedSource { get; init; } = "";
    /// <summary>True when used/available came from position margins, not a
    /// single locked amount the core reported for one market.</summary>
    public bool SplitAvailable { get; init; }
    public int OpenPositionCount { get; init; }
    public IReadOnlyList<MarketType> BalanceMarkets { get; init; } = Array.Empty<MarketType>();
    public DateTime Timestamp { get; init; }
}

public sealed class OrderSnapshot
{
    public string ClientOrderId { get; init; } = "";
    public string OrderId { get; init; } = "";
    public string Symbol { get; init; } = "";
    public MarketType MarketType { get; init; }
    public OrderSideType Side { get; init; }
    public PositionSide PositionSide { get; init; }
    public OrderType OrderType { get; init; }
    public OrderStatus Status { get; init; }
    public decimal Price { get; init; }
    public decimal AvgPrice { get; init; }
    public decimal StopPrice { get; init; }
    public decimal Quantity { get; init; }
    public decimal ExecutedQty { get; init; }
    public decimal LastExecutedQty { get; init; }
    public decimal Commission { get; init; }
    public string CommissionAsset { get; init; } = "";
    public double CommissionUSDT { get; init; }
    public decimal TotalCommission { get; init; }
    public string TotalCommissionAsset { get; init; } = "";
    public double ExecutedQtyUSDT { get; init; }
    public uint EstimatedValueUSDT { get; init; }
    public TimeInForce TimeInForce { get; init; }
    public bool IsStopLoss { get; init; }
    public bool IsTakeProfit { get; init; }
    public bool IsEntryPoint { get; init; }
    public bool IsEmulated { get; init; }
    public bool IsArchived { get; init; }
    public TPSLStatus TpslStatus { get; init; }
    public bool IsAlgoOrder { get; init; }
    public bool IsManualOrder { get; init; }
    public long AlgoId { get; init; }
    public string AlgoSignature { get; init; } = "";
    public string DerivedAlgoSignature { get; init; } = "";
    public string OrderSource { get; init; } = "";
    public string AlgoName { get; init; } = "";
    public AlgorithmGroupType AlgoGroupType { get; init; }
    public string OrderComment { get; init; } = "";
    public long CreationTime { get; init; }
    public long TransactTime { get; init; }
    public int GroupId { get; init; }
    public DateTime Timestamp { get; init; }

    public decimal FilledPercent =>
        Quantity == 0 ? 0 : Math.Round(ExecutedQty / Quantity * 100, 2);
}

public sealed class PositionSnapshot
{
    public string Symbol { get; init; } = "";
    public MarketType MarketType { get; init; }
    public PositionSide PositionSide { get; init; }
    public PositionStatus PositionStatus { get; init; }
    public short Leverage { get; init; }
    public decimal Amount { get; init; }
    public decimal EntryPrice { get; init; }
    public double UnrealizedPnl { get; init; }
    public double LiquidationPrice { get; init; }
    public MarginType MarginType { get; init; }
    public decimal Margin { get; init; }
    public bool IsOpen { get; init; }
    public long CreationTime { get; init; }
    public DateTime Timestamp { get; init; }

    /// <summary>Position notional value = |amount| * entryPrice.</summary>
    public decimal NotionalValue =>
        Math.Abs(Amount) * EntryPrice;

    /// <summary>PnL percentage relative to margin.</summary>
    public double PnlPercent =>
        Margin != 0 ? UnrealizedPnl / (double)Margin * 100.0 : 0;
}

public sealed class ExecutionSnapshot
{
    public string ClientOrderId { get; init; } = "";
    public string OrderId { get; init; } = "";
    public string Symbol { get; init; } = "";
    public MarketType MarketType { get; init; }
    public OrderSideType Side { get; init; }
    public PositionSide PositionSide { get; init; }
    public OrderType OrderType { get; init; }
    public OrderStatus Status { get; init; }
    public decimal Price { get; init; }
    public decimal LastFillQty { get; init; }
    public decimal CumulativeQty { get; init; }
    public double ExecutedQtyUSDT { get; init; }
    public decimal Commission { get; init; }
    public string CommissionAsset { get; init; } = "";
    public double CommissionUSDT { get; init; }
    public bool IsEmulated { get; init; }
    public bool IsAlgoOrder { get; init; }
    public string AlgoSignature { get; init; } = "";
    public string DerivedAlgoSignature { get; init; } = "";
    public string OrderSource { get; init; } = "";
    public long AlgoId { get; init; }
    public long TransactTime { get; init; }
    public DateTime ExecutionTime { get; init; }
}

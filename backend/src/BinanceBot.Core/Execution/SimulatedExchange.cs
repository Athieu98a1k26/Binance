using BinanceBot.Core.Domain;
using BinanceBot.Core.Risk;

namespace BinanceBot.Core.Execution;

/// <summary>Trạng thái sàn mô phỏng (lưu DB để Paper chịu được khởi động lại).</summary>
public sealed class SimulatedState
{
    public decimal Wallet { get; set; }
    public decimal SignedQty { get; set; }
    public decimal Entry { get; set; }
    public decimal Margin { get; set; }
    public int Leverage { get; set; } = 20;
    public string MarginType { get; set; } = "cross";
    public bool DualSide { get; set; }
    public decimal LastPrice { get; set; }
    public decimal MarkPrice { get; set; }
    public long NextId { get; set; } = 1;
    public List<OrderResult> Orders { get; set; } = new();
    public List<AlgoOrderResult> Algos { get; set; } = new();
    public List<IncomeRecord> Income { get; set; } = new();
}

/// <summary>
/// Sàn mô phỏng USDⓈ-M (One-way, Isolated) dùng cho Paper Trading và kiểm thử.
/// Mô phỏng ngữ nghĩa quan trọng: clientOrderId trùng bị từ chối, reduceOnly không thể tăng/đảo vị thế,
/// STOP_MARKET kích hoạt theo giá, stop "would immediately trigger" (-2021), funding, thanh lý theo mark price.
/// Có điểm chèn lỗi (timeout, mất kết nối, khớp một phần, từ chối stop) để kiểm thử.
/// </summary>
public sealed class SimulatedExchange : IExchangeClient, ISimulatedExchange
{
    private readonly object _lock = new();
    private readonly CostModel _costs;
    private readonly SymbolFilters _filters;
    private readonly IReadOnlyList<MaintenanceTier> _tiers;
    private readonly Func<DateTime> _now;
    public SimulatedState State { get; private set; }
    public TradingMode Mode { get; }

    // ---- Chèn lỗi (kiểm thử) ----
    /// <summary>Lệnh được sàn thực hiện nhưng phản hồi bị mất (timeout).</summary>
    public int TimeoutAfterApplyNext { get; set; }
    /// <summary>Lệnh không tới được sàn (timeout, không thực hiện).</summary>
    public int DropNext { get; set; }
    public int FailQueriesNext { get; set; }
    public int RejectStopsNext { get; set; }
    public int TimeoutStopAfterApplyNext { get; set; }
    public bool Unavailable { get; set; }
    /// <summary>Tỷ lệ khớp cho lệnh market kế tiếp (vd 0.4 = khớp 40%, phần còn lại EXPIRED).</summary>
    public Queue<decimal> PartialFillRatios { get; } = new();
    public int PlaceOrderCalls { get; private set; }

    public SimulatedExchange(TradingMode mode, decimal initialWallet, decimal price, CostModel costs, SymbolFilters filters,
        IReadOnlyList<MaintenanceTier> tiers, Func<DateTime>? clock = null, SimulatedState? state = null)
    {
        Mode = mode;
        _costs = costs; _filters = filters; _tiers = tiers;
        _now = clock ?? (() => DateTime.UtcNow);
        State = state ?? new SimulatedState { Wallet = initialWallet, LastPrice = price, MarkPrice = price };
    }

    private void Gate()
    {
        if (Unavailable) throw new ExchangeUnavailableException("Sàn mô phỏng: mất kết nối");
    }

    private PositionSide Side => SideExtensions.FromSignedQty(State.SignedQty);

    // ------------------------------------------------------------------ Account

    public Task<AccountConfig> GetAccountConfigAsync(string symbol, CancellationToken ct = default)
    { Gate(); lock (_lock) return Task.FromResult(new AccountConfig(State.DualSide, State.MarginType, State.Leverage)); }

    public Task SetOneWayModeAsync(CancellationToken ct = default)
    { Gate(); lock (_lock) { if (State.SignedQty != 0) throw new ExchangeRejectedException(-4068, "Position exists"); State.DualSide = false; } return Task.CompletedTask; }

    public Task SetIsolatedMarginAsync(string symbol, CancellationToken ct = default)
    { Gate(); lock (_lock) { if (State.SignedQty != 0) throw new ExchangeRejectedException(-4048, "Position exists"); State.MarginType = "isolated"; } return Task.CompletedTask; }

    public Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct = default)
    { Gate(); lock (_lock) State.Leverage = leverage; return Task.CompletedTask; }

    public Task<AccountBalance> GetBalanceAsync(CancellationToken ct = default)
    {
        Gate();
        lock (_lock) return Task.FromResult(new AccountBalance(State.Wallet, State.Wallet - State.Margin + Math.Min(0, Upnl())));
    }

    private decimal Upnl() => State.SignedQty == 0 ? 0 : State.SignedQty * (State.MarkPrice - State.Entry);

    public Task<PositionInfo> GetPositionAsync(string symbol, CancellationToken ct = default)
    {
        Gate();
        lock (_lock)
        {
            if (State.SignedQty == 0) return Task.FromResult(PositionInfo.Flat(symbol) with { MarkPrice = State.MarkPrice, Leverage = State.Leverage });
            var liq = LiquidationMath.IsolatedLiquidationPrice(Side, Math.Abs(State.SignedQty), State.Entry, State.Margin, _tiers);
            return Task.FromResult(new PositionInfo(symbol, State.SignedQty, State.Entry, State.MarkPrice, liq, State.Leverage, State.Margin, Upnl(), State.MarginType));
        }
    }

    // ------------------------------------------------------------------ Orders

    public Task<OrderResult> PlaceMarketOrderAsync(string symbol, OrderSide side, decimal quantity, bool reduceOnly, string clientOrderId, CancellationToken ct = default)
    {
        Gate();
        lock (_lock)
        {
            PlaceOrderCalls++;
            if (DropNext > 0) { DropNext--; throw new ExchangeTimeoutException("Sàn mô phỏng: timeout (lệnh không tới sàn)"); }
            if (State.Orders.Any(o => o.ClientOrderId == clientOrderId))
                throw new ExchangeRejectedException(BinanceErrorCodes.DuplicateClientOrderId, "ClientOrderId is duplicated.");
            if (State.DualSide) throw new ExchangeRejectedException(-4061, "Order's position side does not match user's setting.");

            int dir = side == OrderSide.Buy ? 1 : -1;
            var qty = quantity;
            if (reduceOnly)
            {
                if (State.SignedQty == 0 || Math.Sign(State.SignedQty) == dir)
                    throw new ExchangeRejectedException(BinanceErrorCodes.ReduceOnlyRejected, "ReduceOnly Order is rejected.");
                qty = Math.Min(qty, Math.Abs(State.SignedQty)); // không bao giờ vượt vị thế → không đảo chiều
            }
            var status = OrderStatus.Filled;
            if (PartialFillRatios.Count > 0)
            {
                var ratio = PartialFillRatios.Dequeue();
                var filled = _filters.RoundQtyDown(qty * ratio);
                if (filled < qty) { qty = filled; status = OrderStatus.Expired; }
            }
            var price = State.LastPrice * (1 + dir * _costs.AdverseFraction(false));
            if (qty > 0) Fill(dir, qty, price);
            var r = new OrderResult(clientOrderId, State.NextId++, side, quantity, qty, qty > 0 ? price : 0, status, reduceOnly, _now());
            State.Orders.Add(r);
            if (TimeoutAfterApplyNext > 0) { TimeoutAfterApplyNext--; throw new ExchangeTimeoutException("Sàn mô phỏng: lệnh đã thực hiện nhưng phản hồi bị mất"); }
            return Task.FromResult(r);
        }
    }

    private void Fill(int dir, decimal qty, decimal price)
    {
        var fee = qty * price * _costs.TakerFee;
        State.Wallet -= fee;
        State.Income.Add(new IncomeRecord(_now(), "COMMISSION", -fee, ""));
        var cur = State.SignedQty;
        if (cur == 0 || Math.Sign(cur) == dir)
        {
            var newAbs = Math.Abs(cur) + qty;
            State.Entry = (Math.Abs(cur) * State.Entry + qty * price) / newAbs;
            State.Margin += qty * price / Math.Max(1, State.Leverage);
            State.SignedQty = dir * newAbs;
            return;
        }
        var closeQty = Math.Min(qty, Math.Abs(cur));
        var realized = Math.Sign(cur) * closeQty * (price - State.Entry);
        State.Wallet += realized;
        State.Income.Add(new IncomeRecord(_now(), "REALIZED_PNL", realized, ""));
        State.Margin -= State.Margin * closeQty / Math.Abs(cur);
        State.SignedQty += dir * closeQty;
        if (State.SignedQty == 0) { State.Entry = 0; State.Margin = 0; CancelReduceOnlyAlgos(); }
        var rest = qty - closeQty;
        if (rest > 0)
        {
            State.Entry = price;
            State.Margin = rest * price / Math.Max(1, State.Leverage);
            State.SignedQty = dir * rest;
        }
    }

    private void CancelReduceOnlyAlgos()
    {
        for (int i = 0; i < State.Algos.Count; i++)
            if (State.Algos[i].Status == AlgoStatus.New && (State.Algos[i].ReduceOnly || State.Algos[i].ClosePosition))
                State.Algos[i] = State.Algos[i] with { Status = AlgoStatus.Canceled };
    }

    public Task<OrderResult?> QueryOrderAsync(string symbol, string clientOrderId, CancellationToken ct = default)
    {
        Gate();
        lock (_lock)
        {
            if (FailQueriesNext > 0) { FailQueriesNext--; throw new ExchangeTimeoutException("Sàn mô phỏng: truy vấn timeout"); }
            return Task.FromResult(State.Orders.FirstOrDefault(o => o.ClientOrderId == clientOrderId));
        }
    }

    public Task<OrderResult?> CancelOrderAsync(string symbol, string clientOrderId, CancellationToken ct = default)
    {
        Gate();
        lock (_lock) return Task.FromResult(State.Orders.FirstOrDefault(o => o.ClientOrderId == clientOrderId));
    }

    // ------------------------------------------------------------------ Algo (conditional) orders

    public Task<AlgoOrderResult> PlaceStopMarketAsync(string symbol, OrderSide side, decimal quantity, decimal triggerPrice, string workingType, string clientAlgoId, CancellationToken ct = default)
    {
        Gate();
        lock (_lock)
        {
            if (RejectStopsNext > 0) { RejectStopsNext--; throw new ExchangeRejectedException(-1001, "Sàn mô phỏng: từ chối lệnh stop"); }
            if (State.Algos.Any(a => a.ClientAlgoId == clientAlgoId))
                throw new ExchangeRejectedException(BinanceErrorCodes.DuplicateClientOrderId, "clientAlgoId is duplicated.");
            var refPx = workingType == "MARK_PRICE" ? State.MarkPrice : State.LastPrice;
            bool immediate = side == OrderSide.Sell ? triggerPrice >= refPx : triggerPrice <= refPx;
            if (immediate) throw new ExchangeRejectedException(BinanceErrorCodes.OrderWouldImmediatelyTrigger, "Order would immediately trigger.");
            var a = new AlgoOrderResult(clientAlgoId, State.NextId++, side, quantity, triggerPrice, AlgoStatus.New, true, false, "STOP_MARKET", workingType);
            State.Algos.Add(a);
            if (TimeoutStopAfterApplyNext > 0) { TimeoutStopAfterApplyNext--; throw new ExchangeTimeoutException("Sàn mô phỏng: stop đã đặt nhưng phản hồi bị mất"); }
            return Task.FromResult(a);
        }
    }

    public Task<AlgoOrderResult?> QueryAlgoOrderAsync(string symbol, string clientAlgoId, CancellationToken ct = default)
    {
        Gate();
        lock (_lock) return Task.FromResult(State.Algos.FirstOrDefault(a => a.ClientAlgoId == clientAlgoId));
    }

    public Task CancelAlgoOrderAsync(string symbol, string clientAlgoId, CancellationToken ct = default)
    {
        Gate();
        lock (_lock)
        {
            var i = State.Algos.FindIndex(a => a.ClientAlgoId == clientAlgoId);
            if (i < 0) throw new ExchangeRejectedException(BinanceErrorCodes.OrderDoesNotExist, "Order does not exist.");
            if (State.Algos[i].Status == AlgoStatus.New) State.Algos[i] = State.Algos[i] with { Status = AlgoStatus.Canceled };
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AlgoOrderResult>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct = default)
    {
        Gate();
        lock (_lock) return Task.FromResult<IReadOnlyList<AlgoOrderResult>>(State.Algos.Where(a => a.Status == AlgoStatus.New).ToList());
    }

    public Task<IReadOnlyList<IncomeRecord>> GetIncomeAsync(string symbol, DateTime since, CancellationToken ct = default)
    {
        Gate();
        lock (_lock) return Task.FromResult<IReadOnlyList<IncomeRecord>>(State.Income.Where(i => i.Time >= since).ToList());
    }

    // ------------------------------------------------------------------ Market feed

    public void OnMinuteBar(Candle trade, decimal markClose)
    {
        lock (_lock)
        {
            // Kiểm tra theo thứ tự bất lợi: thanh lý (mark) → stop
            CheckLiquidation(Side == PositionSide.Long ? Math.Min(trade.Low, markClose) : Math.Max(trade.High, markClose));
            TriggerStops(trade.Open, trade.Low, trade.High);
            State.LastPrice = trade.Close;
            State.MarkPrice = markClose;
        }
    }

    public void OnMarket(MarketSnapshot s)
    {
        lock (_lock)
        {
            State.LastPrice = s.LastPrice;
            State.MarkPrice = s.MarkPrice;
            CheckLiquidation(s.MarkPrice);
            TriggerStops(s.LastPrice, s.LastPrice, s.LastPrice);
        }
    }

    /// <summary>Đặt giá trực tiếp (kiểm thử).</summary>
    public void SetPrice(decimal last, decimal? mark = null)
    {
        lock (_lock)
        {
            State.LastPrice = last;
            State.MarkPrice = mark ?? last;
            CheckLiquidation(State.MarkPrice);
            TriggerStops(last, last, last);
        }
    }

    private void TriggerStops(decimal open, decimal low, decimal high)
    {
        for (int i = 0; i < State.Algos.Count; i++)
        {
            var a = State.Algos[i];
            if (a.Status != AlgoStatus.New) continue;
            bool hit = a.Side == OrderSide.Sell ? low <= a.TriggerPrice : high >= a.TriggerPrice;
            if (!hit) continue;
            State.Algos[i] = a with { Status = AlgoStatus.Finished };
            int dir = a.Side == OrderSide.Buy ? 1 : -1;
            if (State.SignedQty == 0 || Math.Sign(State.SignedQty) == dir) continue; // reduceOnly: không có gì để giảm
            var qty = Math.Min(a.Quantity, Math.Abs(State.SignedQty));
            var refPx = a.Side == OrderSide.Sell ? Math.Min(open, a.TriggerPrice) : Math.Max(open, a.TriggerPrice);
            var px = refPx * (1 + dir * _costs.AdverseFraction(true));
            State.Orders.Add(new OrderResult($"stop-{a.ClientAlgoId}", State.NextId++, a.Side, qty, qty, px, OrderStatus.Filled, true, _now()));
            Fill(dir, qty, px);
        }
    }

    private void CheckLiquidation(decimal markExtreme)
    {
        if (State.SignedQty == 0) return;
        var qty = Math.Abs(State.SignedQty);
        if (!LiquidationMath.IsLiquidated(Side, qty, State.Entry, State.Margin, markExtreme, _tiers)) return;
        State.Wallet -= State.Margin;
        State.Income.Add(new IncomeRecord(_now(), "REALIZED_PNL", -State.Margin, "LIQUIDATION"));
        State.SignedQty = 0; State.Entry = 0; State.Margin = 0;
        CancelReduceOnlyAlgos();
        Liquidations++;
    }

    public int Liquidations { get; private set; }

    public void ApplyFunding(decimal rate, decimal markPrice, DateTime time)
    {
        lock (_lock)
        {
            if (State.SignedQty == 0) return;
            var pay = -State.SignedQty * markPrice * rate; // Long trả khi rate > 0
            State.Wallet += pay;
            State.Margin += pay;
            State.Income.Add(new IncomeRecord(time, "FUNDING_FEE", pay, ""));
        }
    }
}

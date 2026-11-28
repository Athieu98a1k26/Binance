using BinanceBot.Core.Domain;
using BinanceBot.Core.Indicators;
using BinanceBot.Core.Risk;
using BinanceBot.Core.Strategies;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Core.Execution;

/// <summary>
/// Một vòng lặp giao dịch (Paper / Demo / Live). Idempotent: chạy lại sau khởi động không gửi trùng lệnh
/// vì clientOrderId gắn với nến tín hiệu và nhật ký được đối soát trước.
/// </summary>
public sealed class TradingEngine(
    IExchangeClient ex, IMarketDataClient md, IOrderJournal journal, IBotStateStore state, INotifier notifier,
    TradingSettings settings, IReadOnlyList<MaintenanceTier> tiers, ILogger logger,
    ExecutionOptions? options = null, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTime>? clock = null)
{
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private SymbolFilters? _filters;
    private OrderExecutor? _executor;
    private Reconciler? _reconciler;
    public string? LiveGuardStatus { get; set; }

    private TradingMode Mode => ex.Mode;

    private async Task InitAsync(CancellationToken ct)
    {
        if (_executor is not null) return;
        _filters = await md.GetSymbolFiltersAsync(settings.Symbol, ct);
        _executor = new OrderExecutor(ex, journal, notifier, state, settings, _filters, logger, options, delay, clock);
        _reconciler = new Reconciler(ex, journal, state, _executor, settings, notifier, logger, clock);
    }

    public OrderExecutor Executor => _executor ?? throw new InvalidOperationException("Engine chưa khởi tạo");

    public async Task RunCycleAsync(CancellationToken ct)
    {
        var control = await state.GetControlAsync(Mode, ct);
        if (control.StartedAt == default) { control.StartedAt = _now(); await state.SaveControlAsync(control, ct); }

        try
        {
            await InitAsync(ct);
            await CycleCoreAsync(control, ct);
            await MarkConnectionAsync(ok: true, ct);
        }
        catch (ExchangeTimeoutException e)
        {
            logger.LogWarning(e, "Mất kết nối sàn trong vòng lặp");
            await MarkConnectionAsync(ok: false, ct);
        }
        catch (OrderOutcomeUnknownException e)
        {
            logger.LogError(e, "Không xác định được trạng thái lệnh");
            var c = await state.GetControlAsync(Mode, ct);
            c.EntriesPaused = true; c.PauseReason = e.Message;
            await state.SaveControlAsync(c, ct);
            await notifier.NotifyAsync(Mode, AlertKind.OrderRejected, $"🚨 {e.Message}. Đã dừng mở vị thế mới; reconciler sẽ tiếp tục kiểm tra.", ct);
            await MarkConnectionAsync(ok: false, ct);
        }
    }

    private async Task MarkConnectionAsync(bool ok, CancellationToken ct)
    {
        var c = await state.GetControlAsync(Mode, ct);
        var now = _now();
        if (ok)
        {
            if (c.ConnectionAlertActive)
                await notifier.NotifyAsync(Mode, AlertKind.ConnectionRestored, "🔌 Kết nối sàn đã khôi phục.", ct);
            c.ConnectionAlertActive = false;
            c.LastExchangeContact = now;
        }
        else
        {
            c.LastExchangeContact ??= now;
            if (!c.ConnectionAlertActive && (now - c.LastExchangeContact.Value).TotalSeconds >= settings.ConnectionAlertSeconds)
            {
                c.ConnectionAlertActive = true;
                await notifier.NotifyAsync(Mode, AlertKind.ConnectionLost,
                    $"📡 MẤT KẾT NỐI sàn > {settings.ConnectionAlertSeconds}s (lần cuối {c.LastExchangeContact:HH:mm:ss} UTC). Lệnh stop phía sàn vẫn bảo vệ vị thế.", ct);
            }
        }
        await state.SaveControlAsync(c, ct);
    }

    private async Task CycleCoreAsync(BotControl control, CancellationToken ct)
    {
        var now = _now();
        var snap = await md.GetSnapshotAsync(settings.Symbol, ct);

        // Paper: đẩy giá vào sàn mô phỏng để kích hoạt stop / funding / thanh lý
        if (ex is ISimulatedExchange sim)
        {
            var minutes = await md.GetClosedKlinesAsync(settings.Symbol, "1m", 10, now, ct);
            foreach (var m in minutes.Where(m => control.LastMinuteBarFed is null || m.OpenTime > control.LastMinuteBarFed))
            {
                sim.OnMinuteBar(m, m.Close);
                control.LastMinuteBarFed = m.OpenTime;
            }
            if (control.NextFundingTime is { } nft && now >= nft)
            {
                var hist = await md.GetFundingHistoryAsync(settings.Symbol, nft.AddMinutes(-1), nft.AddMinutes(5), ct);
                var f = hist.LastOrDefault();
                if (f is not null) sim.ApplyFunding(f.Rate, f.MarkPrice ?? snap.MarkPrice, f.Time);
            }
            control.NextFundingTime = snap.NextFundingTime;
            sim.OnMarket(snap);
            await state.SaveControlAsync(control, ct);
        }

        // Đối soát (khởi động lại, timeout, khớp một phần, stop thiếu)
        var rec = await _reconciler!.RunAsync(ct);
        control = await state.GetControlAsync(Mode, ct);

        var balance = await ex.GetBalanceAsync(ct);
        var pos = rec.Position;
        var equity = balance.WalletBalance + pos.UnrealizedPnl;

        // Sang ngày mới (UTC): tổng kết + đặt lại vốn đầu ngày
        if (control.DayStartDate != now.Date)
        {
            if (control.DayStartDate is { } prev) await SendDailySummaryAsync(prev, equity, ct);
            control.DayStartDate = now.Date;
            control.DayStartEquity = equity;
        }
        if (equity > control.PeakEquity) control.PeakEquity = equity;

        var risk = RiskGuard.Evaluate(new RiskState(equity, control.DayStartEquity, control.PeakEquity,
            control.EntriesPaused, control.StopFailureLock, control.DrawdownLock), settings.Risk);
        if (risk.TriggerDrawdownLock)
        {
            control.DrawdownLock = true;
            await notifier.NotifyAsync(Mode, AlertKind.RiskLimit, $"🛑 Chạm giới hạn DRAWDOWN {RiskGuard.DrawdownPct(new RiskState(equity, 0, control.PeakEquity, false, false, false)):0.##}%. Chặn mở mới tới khi người vận hành reset.", ct);
        }
        if (risk.TriggerDailyLimit && control.DailyLimitNotifiedDate != now.Date)
        {
            control.DailyLimitNotifiedDate = now.Date;
            await notifier.NotifyAsync(Mode, AlertKind.RiskLimit, $"🛑 Chạm giới hạn LỖ NGÀY ({settings.Risk.MaxDailyLossPct}%). Chặn mở mới tới hết ngày UTC.", ct);
        }
        await state.SaveControlAsync(control, ct);

        // Tín hiệu trên nến vừa đóng
        string? lastSignal = null;
        var candles = await md.GetClosedKlinesAsync(settings.Symbol, settings.Interval, 1000, now, ct);
        if (candles.Count > 0 && (control.LastProcessedBarTime is null || candles[^1].OpenTime > control.LastProcessedBarTime))
        {
            var bar = candles[^1];
            var strategy = StrategyFactory.Create(settings.Strategy, new IndicatorCache(candles));
            var sig = candles.Count > strategy.Warmup
                ? strategy.Evaluate(candles.Count - 1, pos.Side)
                : Signal.None($"Chưa đủ {strategy.Warmup} nến khởi động");
            lastSignal = $"{bar.OpenTime:yyyy-MM-dd HH:mm} — {sig.Action}: {sig.Reason}";
            logger.LogInformation("Tín hiệu {Bar}: {Action} ({Reason})", bar.OpenTime, sig.Action, sig.Reason);
            await ActOnSignalAsync(sig, bar, pos, equity, snap, risk, control, ct);
            control = await state.GetControlAsync(Mode, ct);
            control.LastProcessedBarTime = bar.OpenTime;
            control.LastSignal = lastSignal;
            await state.SaveControlAsync(control, ct);
        }

        await WriteSnapshotAsync(control, snap, lastSignal, ct);
    }

    private async Task ActOnSignalAsync(Signal sig, Candle bar, PositionInfo pos, decimal equity, MarketSnapshot snap, RiskDecision risk, BotControl control, CancellationToken ct)
    {
        var target = sig.Action switch { SignalAction.EnterLong => PositionSide.Long, SignalAction.EnterShort => PositionSide.Short, _ => PositionSide.Flat };
        var tag = bar.OpenTime.ToString("yyMMddHH");

        if (pos.AbsQty > 0 && (sig.Action == SignalAction.Exit || (target != PositionSide.Flat && target != pos.Side)))
        {
            await _executor!.ClosePositionAsync(sig.Reason, tag, ct);
            pos = await ex.GetPositionAsync(settings.Symbol, ct);
            equity = (await ex.GetBalanceAsync(ct)).WalletBalance;
        }

        if (target == PositionSide.Flat && pos.AbsQty > 0 && sig.Action == SignalAction.None)
        {
            await TryTrailStopAsync(sig, bar, pos, snap, tag, ct);
            return;
        }

        if (target == PositionSide.Flat || pos.AbsQty > 0) return;

        if (!risk.CanOpen)
        {
            await state.AddEventAsync(new BotEvent(_now(), Mode, AlertKind.RiskLimit, "warn", $"Bỏ qua tín hiệu {target.Vi()}: {string.Join("; ", risk.Reasons)}"), ct);
            return;
        }

        if (!await VerifyAccountConfigAsync(ct)) return;

        var refPrice = snap.LastPrice > 0 ? snap.LastPrice : bar.Close;
        var sz = PositionSizer.Compute(equity, target, refPrice, sig.StopDistance, settings.Risk, _filters!, settings.Costs, tiers);
        if (!sz.Accepted)
        {
            await state.AddEventAsync(new BotEvent(_now(), Mode, AlertKind.RiskLimit, "warn", $"Bỏ qua tín hiệu {target.Vi()}: {sz.Reason}"), ct);
            return;
        }
        logger.LogInformation("Mở {Side} {Qty} rủi ro tại stop {Risk:0.##} USDT, nếu gap {Gap:0.##} USDT", target, sz.Quantity, sz.RiskAtStopUsdt, sz.RiskWithGapUsdt);
        await _executor!.OpenPositionAsync(target, sz.Quantity, sig.StopDistance, bar.OpenTime,
            $"{sig.Reason} | rủi ro {sz.RiskAtStopUsdt:0.##} USDT (gap {sz.RiskWithGapUsdt:0.##})", ct);
    }

    /// <summary>
    /// Dời Stop-loss theo chiều có lợi (Breakeven + Trailing Stop) khi đóng nến và vẫn đang giữ vị thế.
    /// Đặt stop mới được xác minh trên sàn trước rồi mới hủy stop cũ (qua EnsureStopAsync).
    /// </summary>
    private async Task TryTrailStopAsync(Signal sig, Candle bar, PositionInfo pos, MarketSnapshot snap, string tag, CancellationToken ct)
    {
        var control = await state.GetControlAsync(Mode, ct);
        var currentStop = control.ActiveStopPrice;
        if (currentStop is null || currentStop <= 0 || pos.EntryPrice <= 0) return;

        decimal? candidateStop = sig.TrailingStop;
        var breakevenR = settings.Strategy.P("breakevenR", 1.5m);
        var initDist = Math.Abs(pos.EntryPrice - currentStop.Value);
        if (breakevenR > 0 && initDist > 0)
        {
            var feeBuffer = pos.EntryPrice * (settings.Costs.TakerFee * 2m + settings.Costs.AdverseFraction(true));
            if (pos.Side == PositionSide.Long && currentStop.Value < pos.EntryPrice && (bar.Close - pos.EntryPrice) >= initDist * breakevenR)
            {
                var be = pos.EntryPrice + feeBuffer;
                candidateStop = candidateStop is { } cs ? Math.Max(cs, be) : be;
            }
            else if (pos.Side == PositionSide.Short && currentStop.Value > pos.EntryPrice && (pos.EntryPrice - bar.Close) >= initDist * breakevenR)
            {
                var be = pos.EntryPrice - feeBuffer;
                candidateStop = candidateStop is { } cs ? Math.Min(cs, be) : be;
            }
        }

        if (candidateStop is not { } rawStop) return;
        var newStop = _filters!.RoundPrice(rawStop, up: pos.Side == PositionSide.Short);
        var refPx = settings.StopWorkingType == "MARK_PRICE"
            ? (snap.MarkPrice > 0 ? snap.MarkPrice : bar.Close)
            : (snap.LastPrice > 0 ? snap.LastPrice : bar.Close);

        // Chỉ dời khi cải thiện ít nhất 1 tick và nằm đúng phía an toàn của giá tham chiếu hiện tại
        bool improved = pos.Side == PositionSide.Long
            ? (newStop >= currentStop.Value + _filters.TickSize && newStop < refPx - _filters.TickSize)
            : (newStop <= currentStop.Value - _filters.TickSize && newStop > refPx + _filters.TickSize);
        if (!improved) return;

        logger.LogInformation("Dời Trailing Stop {Symbol} ({Side}): {Old:0.##} -> {New:0.##}", settings.Symbol, pos.Side, currentStop.Value, newStop);
        await _executor!.EnsureStopAsync(pos.Side, pos.AbsQty, newStop, $"t{tag}", ct);
    }

    /// <summary>Kiểm tra One-way + Isolated + đòn bẩy ≤ trần trước khi gửi lệnh. Tự cấu hình nếu chưa có vị thế.</summary>
    public async Task<bool> VerifyAccountConfigAsync(CancellationToken ct)
    {
        var sym = settings.Symbol;
        var lev = Math.Min(settings.Risk.Leverage, settings.Risk.MaxLeverage);
        string? error = null;
        try
        {
            var cfg = await ex.GetAccountConfigAsync(sym, ct);
            var pos = await ex.GetPositionAsync(sym, ct);
            if (cfg.DualSidePosition)
            {
                if (pos.AbsQty == 0) await ex.SetOneWayModeAsync(ct); else error = "Tài khoản đang ở Hedge Mode và có vị thế";
            }
            if (error is null && !string.Equals(cfg.MarginType, "isolated", StringComparison.OrdinalIgnoreCase))
            {
                if (pos.AbsQty == 0) await ex.SetIsolatedMarginAsync(sym, ct); else error = "Margin không phải Isolated và đang có vị thế";
            }
            if (error is null && cfg.Leverage != lev) await ex.SetLeverageAsync(sym, lev, ct);
            if (error is null)
            {
                var after = await ex.GetAccountConfigAsync(sym, ct);
                if (after.DualSidePosition) error = "Không chuyển được sang One-way Mode";
                else if (!string.Equals(after.MarginType, "isolated", StringComparison.OrdinalIgnoreCase)) error = "Không chuyển được sang Isolated";
                else if (after.Leverage > settings.Risk.MaxLeverage) error = $"Đòn bẩy {after.Leverage}x vượt trần {settings.Risk.MaxLeverage}x";
            }
        }
        catch (ExchangeRejectedException e) { error = e.Message; }

        var c = await state.GetControlAsync(Mode, ct);
        var wasVerified = c.AccountConfigVerified;
        var prevError = c.AccountConfigError;
        c.AccountConfigVerified = error is null;
        c.AccountConfigError = error;
        await state.SaveControlAsync(c, ct);
        if (error is not null && (wasVerified || prevError != error))
            await notifier.NotifyAsync(Mode, AlertKind.OrderRejected, $"⚠️ Cấu hình tài khoản không hợp lệ, không gửi lệnh: {error}", ct);
        return error is null;
    }

    private async Task SendDailySummaryAsync(DateTime day, decimal equity, CancellationToken ct)
    {
        var inc = await ex.GetIncomeAsync(settings.Symbol, day, ct);
        var dayInc = inc.Where(i => i.Time >= day && i.Time < day.AddDays(1)).ToList();
        decimal realized = dayInc.Where(i => i.IncomeType == "REALIZED_PNL").Sum(i => i.Amount);
        decimal fees = dayInc.Where(i => i.IncomeType == "COMMISSION").Sum(i => i.Amount);
        decimal funding = dayInc.Where(i => i.IncomeType == "FUNDING_FEE").Sum(i => i.Amount);
        var c = await state.GetControlAsync(Mode, ct);
        await notifier.NotifyAsync(Mode, AlertKind.DailySummary,
            $"📊 TỔNG KẾT NGÀY {day:yyyy-MM-dd} (UTC) — {settings.Symbol}\n" +
            $"PnL đã chốt: {realized:+0.##;-0.##;0}\nPhí: {fees:+0.##;-0.##;0}\nFunding: {funding:+0.####;-0.####;0}\n" +
            $"PnL ròng sau chi phí: {realized + fees + funding:+0.##;-0.##;0} USDT\n" +
            $"Vốn: {equity:0.##} (đầu ngày {c.DayStartEquity:0.##})", ct);
    }

    private async Task WriteSnapshotAsync(BotControl control, MarketSnapshot snap, string? lastSignal, CancellationToken ct)
    {
        var pos = await ex.GetPositionAsync(settings.Symbol, ct);
        var balance = await ex.GetBalanceAsync(ct);
        var algos = await ex.GetOpenAlgoOrdersAsync(settings.Symbol, ct);
        var protective = algos.Where(a => a.ReduceOnly || a.ClosePosition).ToList();
        var since = control.StartedAt == default ? _now().Date : control.StartedAt;
        var income = await ex.GetIncomeAsync(settings.Symbol, since < _now().Date ? since : _now().Date, ct);
        var today = income.Where(i => i.Time >= _now().Date).ToList();
        decimal Sum(IEnumerable<IncomeRecord> s, string t) => s.Where(i => i.IncomeType == t).Sum(i => i.Amount);
        var equity = balance.WalletBalance + pos.UnrealizedPnl;
        var risk = RiskGuard.Evaluate(new RiskState(equity, control.DayStartEquity, control.PeakEquity, control.EntriesPaused, control.StopFailureLock, control.DrawdownLock), settings.Risk);
        var exitSide = pos.Side.ExitSide();

        var prev = control.LastSignal ?? lastSignal;
        await state.SaveSnapshotAsync(new BotSnapshot
        {
            Mode = Mode,
            Symbol = settings.Symbol,
            Interval = settings.Interval,
            Strategy = settings.Strategy.Describe(),
            UpdatedAt = _now(),
            PositionSide = pos.Side,
            Quantity = pos.AbsQty,
            EntryPrice = pos.EntryPrice,
            MarkPrice = snap.MarkPrice,
            LastPrice = snap.LastPrice,
            Leverage = pos.Leverage == 0 ? Math.Min(settings.Risk.Leverage, settings.Risk.MaxLeverage) : pos.Leverage,
            IsolatedMargin = pos.IsolatedMargin,
            LiquidationPrice = pos.LiquidationPrice,
            UnrealizedPnl = pos.UnrealizedPnl,
            ProtectiveOrders = protective.Select(p => new ProtectiveOrderView(p.ClientAlgoId, p.Side.ToBinance(), p.Quantity, p.TriggerPrice, p.Status.ToString(), p.ReduceOnly, p.WorkingType)).ToList(),
            StopVerified = pos.AbsQty == 0 || protective.Any(p => p.Side == exitSide && p.Status == AlgoStatus.New && (p.ClosePosition || p.Quantity == pos.AbsQty)),
            WalletBalance = balance.WalletBalance,
            Equity = equity,
            DayStartEquity = control.DayStartEquity,
            PeakEquity = control.PeakEquity,
            DrawdownPct = RiskGuard.DrawdownPct(new RiskState(equity, 0, control.PeakEquity, false, false, false)),
            TodayRealizedPnl = Sum(today, "REALIZED_PNL"),
            TodayFees = Sum(today, "COMMISSION"),
            TodayFunding = Sum(today, "FUNDING_FEE"),
            TodayNetPnl = Sum(today, "REALIZED_PNL") + Sum(today, "COMMISSION") + Sum(today, "FUNDING_FEE"),
            TotalRealizedPnl = Sum(income, "REALIZED_PNL"),
            TotalFees = Sum(income, "COMMISSION"),
            TotalFunding = Sum(income, "FUNDING_FEE"),
            TotalNetPnl = Sum(income, "REALIZED_PNL") + Sum(income, "COMMISSION") + Sum(income, "FUNDING_FEE"),
            EntriesPaused = control.EntriesPaused,
            StopFailureLock = control.StopFailureLock,
            DrawdownLock = control.DrawdownLock,
            AccountConfigVerified = control.AccountConfigVerified,
            RiskBlocks = risk.Reasons,
            LastSignal = prev,
            LastBarTime = control.LastProcessedBarTime,
            ConnectionOk = !control.ConnectionAlertActive,
            LastExchangeContact = _now(),
            LiveGuardStatus = LiveGuardStatus,
        }, ct);
    }
}

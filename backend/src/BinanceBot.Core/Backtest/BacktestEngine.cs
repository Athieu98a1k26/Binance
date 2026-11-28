using BinanceBot.Core.Domain;
using BinanceBot.Core.Indicators;
using BinanceBot.Core.Risk;
using BinanceBot.Core.Strategies;

namespace BinanceBot.Core.Backtest;

/// <summary>Dữ liệu thị trường cho backtest. MarkCandles khớp OpenTime với Candles.</summary>
public sealed class MarketSeries
{
    public IReadOnlyList<Candle> Candles { get; }
    public IReadOnlyList<FundingEvent> Funding { get; }
    private readonly Dictionary<DateTime, Candle> _mark;
    public bool HasMarkData => _mark.Count > 0;
    public IndicatorCache Cache { get; }

    public MarketSeries(IReadOnlyList<Candle> candles, IReadOnlyList<Candle>? markCandles, IReadOnlyList<FundingEvent> funding)
    {
        Candles = candles;
        Funding = funding.OrderBy(f => f.Time).ToList();
        _mark = (markCandles ?? Array.Empty<Candle>()).GroupBy(m => m.OpenTime).ToDictionary(g => g.Key, g => g.First());
        Cache = new IndicatorCache(candles);
    }

    /// <summary>Nến mark price; nếu thiếu dùng nến giá hợp đồng (ghi nhận trong báo cáo).</summary>
    public Candle MarkAt(int i, out bool fallback)
    {
        if (_mark.TryGetValue(Candles[i].OpenTime, out var m)) { fallback = false; return m; }
        fallback = true;
        return Candles[i];
    }

    public int IndexAtOrAfter(DateTime t)
    {
        int lo = 0, hi = Candles.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (Candles[mid].OpenTime < t) lo = mid + 1; else hi = mid; }
        return lo;
    }
}

/// <summary>Cung cấp nến 1 phút (giá hợp đồng + mark) cho một giờ để phân định thứ tự chạm.</summary>
public interface IIntrabarProvider
{
    IReadOnlyList<(Candle Trade, Candle Mark)>? GetMinuteBars(DateTime barOpen, DateTime barClose);
}

public sealed record BacktestConfig(
    StrategySpec Strategy,
    CostModel Costs,
    RiskSettings Risk,
    SymbolFilters Filters,
    IReadOnlyList<MaintenanceTier> Tiers,
    decimal InitialEquity,
    bool ApplyRiskLimits = true);

public enum ExitReason { Signal, Reverse, StopLoss, TakeProfit, Liquidation, EndOfData }

public sealed record TradeRecord(
    PositionSide Side, DateTime EntryTime, DateTime ExitTime, decimal EntryPrice, decimal ExitPrice, decimal Quantity,
    int Leverage, decimal GrossPnl, decimal Fees, decimal Funding, decimal SlippageCost, decimal NetPnl,
    ExitReason ExitReason, bool AmbiguousResolvedAdversely, string EntryReason);

public sealed record SideStats(int Trades, int Wins, decimal NetPnl, decimal Fees, decimal Funding)
{
    public decimal WinRate => Trades == 0 ? 0 : (decimal)Wins / Trades;
}

public sealed record EquityPoint(DateTime Time, decimal Equity);

public sealed record BacktestResult
{
    public required string Strategy { get; init; }
    public required DateTime From { get; init; }
    public required DateTime To { get; init; }
    public required decimal InitialEquity { get; init; }
    public required decimal FinalEquity { get; init; }
    public decimal NetPnl => FinalEquity - InitialEquity;
    public decimal NetReturnPct => InitialEquity == 0 ? 0 : NetPnl / InitialEquity * 100m;
    public required decimal MaxDrawdownPct { get; init; }
    public required int Trades { get; init; }
    public required decimal WinRate { get; init; }
    public required decimal ProfitFactor { get; init; }
    public required SideStats Long { get; init; }
    public required SideStats Short { get; init; }
    public required int Liquidations { get; init; }
    public required decimal TotalFees { get; init; }
    /// <summary>Âm = trả funding, dương = nhận funding.</summary>
    public required decimal TotalFunding { get; init; }
    public required decimal TotalSlippageAndSpread { get; init; }
    public required int AmbiguousBars { get; init; }
    public required int AmbiguousResolvedByLowerTimeframe { get; init; }
    public required int MarkPriceFallbackBars { get; init; }
    public required decimal ExposurePct { get; init; }
    public required int RiskBlockedEntries { get; init; }
    public required IReadOnlyList<TradeRecord> TradeList { get; init; }
    public required IReadOnlyList<EquityPoint> EquityCurve { get; init; }
    public string AmbiguityAssumption => "Khi một nến 1h chạm cả stop và take-profit/thanh lý và không có dữ liệu 1m: giả định kết cục bất lợi xảy ra trước.";
}

/// <summary>
/// Backtest hướng sự kiện trên nến đã đóng:
/// - Tín hiệu tính tại đóng nến i, khớp tại giá mở nến i+1 cộng spread + trượt giá bất lợi.
/// - Funding áp dụng tại thời điểm thanh toán theo chiều vị thế (Long trả khi rate &gt; 0), trên mark price.
/// - Thanh lý kiểm tra bằng mark price high/low và ký quỹ duy trì theo bậc.
/// - Stop-loss kiểm tra bằng giá hợp đồng; gap qua stop khớp tại giá mở (xấu hơn).
/// </summary>
public static class BacktestEngine
{
    private sealed class Pos
    {
        public PositionSide Side;
        public decimal Qty, Entry, InitialStopDist, Stop, Tp, Margin, Liq, Fees, Funding, Slip;
        public int Leverage;
        public DateTime EntryTime;
        public string Reason = "";
    }

    public static BacktestResult Run(MarketSeries data, int startIndex, int endIndex, BacktestConfig cfg, IIntrabarProvider? intrabar = null)
    {
        var c = data.Candles;
        endIndex = Math.Min(endIndex, c.Count);
        var strategy = StrategyFactory.Create(cfg.Strategy, data.Cache);
        startIndex = Math.Max(startIndex, Math.Min(strategy.Warmup, endIndex));
        decimal tpR = cfg.Strategy.P("tpR", 0);
        decimal breakevenR = cfg.Strategy.P("breakevenR", 1.5m);

        decimal cash = cfg.InitialEquity;
        Pos? pos = null;
        Signal? pending = null;
        var trades = new List<TradeRecord>();
        var curve = new List<EquityPoint>();
        decimal peak = cash, maxDd = 0, dayStart = cash;
        DateTime? curDay = null;
        bool ddLock = false;
        int ambiguous = 0, ambiguousLtf = 0, markFallback = 0, barsInPos = 0, riskBlocked = 0, liquidations = 0;

        int fIdx = 0;
        // Bỏ qua funding trước vùng chạy
        if (startIndex < c.Count)
            while (fIdx < data.Funding.Count && data.Funding[fIdx].Time <= c[startIndex].OpenTime) fIdx++;

        decimal Adv(bool stop) => cfg.Costs.AdverseFraction(stop);

        void Close(DateTime t, decimal refPrice, ExitReason why, bool stopFill, bool ambiguousAdverse)
        {
            var p = pos!;
            var s = p.Side.Sign();
            var fill = refPrice * (1 - s * Adv(stopFill));
            var fee = fill * p.Qty * cfg.Costs.TakerFee;
            var gross = s * p.Qty * (fill - p.Entry);
            p.Slip += Math.Abs(refPrice - fill) * p.Qty;
            cash += gross - fee;
            var totalFees = p.Fees + fee;
            var net = gross - totalFees + p.Funding;
            trades.Add(new TradeRecord(p.Side, p.EntryTime, t, p.Entry, fill, p.Qty, p.Leverage, gross, totalFees, p.Funding, p.Slip, net, why, ambiguousAdverse, p.Reason));
            pos = null;
        }

        void Liquidate(DateTime t, bool ambiguousAdverse)
        {
            var p = pos!;
            // Mất toàn bộ ký quỹ isolated (giả định bất lợi: không hoàn phần dư sau phí thanh lý).
            cash -= p.Margin;
            var exitPx = p.Liq;
            // Funding đã cộng/trừ vào cả cash lẫn margin => tổng mất = ký quỹ ban đầu + phí.
            var gross = -p.Margin;
            var net = gross - p.Fees + p.Funding;
            trades.Add(new TradeRecord(p.Side, p.EntryTime, t, p.Entry, exitPx, p.Qty, p.Leverage, gross, p.Fees, p.Funding, p.Slip, net, ExitReason.Liquidation, ambiguousAdverse, p.Reason));
            liquidations++;
            pos = null;
        }

        for (int i = startIndex; i < endIndex; i++)
        {
            var bar = c[i];
            var day = bar.OpenTime.Date;
            if (curDay != day)
            {
                curDay = day;
                dayStart = cash + (pos is null ? 0 : pos.Side.Sign() * pos.Qty * (bar.Open - pos.Entry));
            }

            // 1) Funding tại thời điểm thanh toán <= OpenTime nến này
            while (fIdx < data.Funding.Count && data.Funding[fIdx].Time <= bar.OpenTime)
            {
                var f = data.Funding[fIdx++];
                if (pos is not null && pos.EntryTime < f.Time)
                {
                    var mark = f.MarkPrice ?? data.MarkAt(i, out _).Open;
                    var pay = -pos.Side.Sign() * pos.Qty * mark * f.Rate * cfg.Costs.FundingMultiplier;
                    cash += pay;
                    pos.Funding += pay;
                    pos.Margin += pay; // funding trừ/cộng vào ký quỹ isolated
                    pos.Liq = LiquidationMath.IsolatedLiquidationPrice(pos.Side, pos.Qty, pos.Entry, pos.Margin, cfg.Tiers);
                }
            }

            // 2) Thực hiện lệnh chờ tại giá mở
            if (pending is { } sig)
            {
                pending = null;
                var target = sig.Action switch
                {
                    SignalAction.EnterLong => PositionSide.Long,
                    SignalAction.EnterShort => PositionSide.Short,
                    _ => PositionSide.Flat,
                };
                if (pos is not null && (sig.Action == SignalAction.Exit || target != pos.Side))
                    Close(bar.OpenTime, bar.Open, target == PositionSide.Flat ? ExitReason.Signal : ExitReason.Reverse, false, false);

                if (pos is null && target != PositionSide.Flat)
                {
                    var equityNow = cash;
                    var allowed = true;
                    if (cfg.ApplyRiskLimits)
                    {
                        var rs = new RiskState(equityNow, dayStart, peak, false, false, ddLock);
                        var d = RiskGuard.Evaluate(rs, cfg.Risk);
                        if (d.TriggerDrawdownLock) ddLock = true;
                        allowed = d.CanOpen;
                    }
                    if (!allowed) riskBlocked++;
                    else
                    {
                        int s = target.Sign();
                        var fill = bar.Open * (1 + s * Adv(false));
                        var sz = PositionSizer.Compute(equityNow, target, fill, sig.StopDistance, cfg.Risk, cfg.Filters, cfg.Costs, cfg.Tiers);
                        if (!sz.Accepted) riskBlocked++;
                        else
                        {
                            var fee = fill * sz.Quantity * cfg.Costs.TakerFee;
                            cash -= fee;
                            pos = new Pos
                            {
                                Side = target, Qty = sz.Quantity, Entry = fill, InitialStopDist = sig.StopDistance, Stop = sz.StopPrice, Leverage = sz.Leverage,
                                Margin = sz.InitialMargin, Liq = sz.EstimatedLiquidationPrice, Fees = fee, EntryTime = bar.OpenTime,
                                Slip = Math.Abs(fill - bar.Open) * sz.Quantity, Reason = sig.Reason,
                                Tp = tpR > 0 ? fill + s * sig.StopDistance * tpR : 0,
                            };
                        }
                    }
                }
            }

            // 3) Sự kiện trong nến: thanh lý (mark), stop, take-profit (giá hợp đồng)
            if (pos is not null)
            {
                barsInPos++;
                var mk = data.MarkAt(i, out var fb);
                if (fb) markFallback++;
                var evt = DetectIntrabar(pos, bar, mk, cfg, intrabar, ref ambiguous, ref ambiguousLtf, out var adverse);
                switch (evt)
                {
                    case IntrabarEvent.Liquidation: Liquidate(bar.OpenTime.AddMinutes(30), adverse); break;
                    case IntrabarEvent.Stop:
                        {
                            int s = pos.Side.Sign();
                            var refPx = s > 0 ? Math.Min(bar.Open, pos.Stop) : Math.Max(bar.Open, pos.Stop);
                            Close(bar.OpenTime.AddMinutes(30), refPx, ExitReason.StopLoss, true, adverse);
                            break;
                        }
                    case IntrabarEvent.TakeProfit:
                        {
                            int s = pos.Side.Sign();
                            var refPx = s > 0 ? Math.Max(bar.Open, pos.Tp) : Math.Min(bar.Open, pos.Tp);
                            Close(bar.OpenTime.AddMinutes(30), refPx, ExitReason.TakeProfit, true, adverse);
                            break;
                        }
                }
            }

            // 4) Đánh giá vốn tại đóng nến
            var eq = cash + (pos is null ? 0 : pos.Side.Sign() * pos.Qty * (bar.Close - pos.Entry));
            if (eq > peak) peak = eq;
            var dd = peak > 0 ? (peak - eq) / peak * 100m : 0;
            if (dd > maxDd) maxDd = dd;
            if (curve.Count == 0 || bar.OpenTime.Hour == 0 || i == endIndex - 1) curve.Add(new EquityPoint(bar.CloseTime, eq));

            // 5) Tín hiệu tại đóng nến i -> khớp ở nến i+1 (hoặc cập nhật Trailing Stop / Breakeven cho nến i+1)
            if (i < endIndex - 1)
            {
                var nextSig = strategy.Evaluate(i, pos?.Side ?? PositionSide.Flat);
                if (nextSig.Action != SignalAction.None)
                {
                    bool sameSideEntry = pos is not null &&
                        ((nextSig.Action == SignalAction.EnterLong && pos.Side == PositionSide.Long) ||
                         (nextSig.Action == SignalAction.EnterShort && pos.Side == PositionSide.Short));
                    bool exitWhileFlat = pos is null && nextSig.Action == SignalAction.Exit;
                    if (!sameSideEntry && !exitWhileFlat) pending = nextSig;
                }
                else if (pos is not null)
                {
                    // Dời Stop về Hòa vốn (cộng bù phí + trượt giá) khi đã chạy thuận chiều >= breakevenR
                    decimal? candidateStop = nextSig.TrailingStop;
                    if (breakevenR > 0 && pos.InitialStopDist > 0)
                    {
                        var feeBuffer = pos.Entry * (cfg.Costs.TakerFee * 2m + cfg.Costs.AdverseFraction(true));
                        if (pos.Side == PositionSide.Long && bar.Close - pos.Entry >= pos.InitialStopDist * breakevenR)
                        {
                            var be = pos.Entry + feeBuffer;
                            candidateStop = candidateStop is { } cs ? Math.Max(cs, be) : be;
                        }
                        else if (pos.Side == PositionSide.Short && pos.Entry - bar.Close >= pos.InitialStopDist * breakevenR)
                        {
                            var be = pos.Entry - feeBuffer;
                            candidateStop = candidateStop is { } cs ? Math.Min(cs, be) : be;
                        }
                    }

                    if (candidateStop is { } rawStop)
                    {
                        var rounded = cfg.Filters.RoundPrice(rawStop, up: pos.Side == PositionSide.Short);
                        // Chỉ dời theo chiều có lợi (ratchet) và không vượt quá giá đóng hiện tại
                        if (pos.Side == PositionSide.Long && rounded > pos.Stop && rounded < bar.Close)
                            pos.Stop = rounded;
                        else if (pos.Side == PositionSide.Short && rounded < pos.Stop && rounded > bar.Close)
                            pos.Stop = rounded;
                    }
                }
            }
        }

        if (pos is not null && endIndex > startIndex)
        {
            var last = c[endIndex - 1];
            Close(last.CloseTime, last.Close, ExitReason.EndOfData, false, false);
            var eq = cash;
            if (curve.Count > 0) curve[^1] = new EquityPoint(last.CloseTime, eq);
        }

        return Summarize(cfg, startIndex < endIndex ? c[startIndex].OpenTime : DateTime.MinValue,
            endIndex > 0 ? c[endIndex - 1].CloseTime : DateTime.MinValue, cash, maxDd, trades, curve,
            liquidations, ambiguous, ambiguousLtf, markFallback, endIndex - startIndex, barsInPos, riskBlocked);
    }

    private enum IntrabarEvent { None, Stop, TakeProfit, Liquidation }

    private static IntrabarEvent DetectIntrabar(Pos p, Candle bar, Candle mark, BacktestConfig cfg, IIntrabarProvider? intrabar,
        ref int ambiguous, ref int ambiguousLtf, out bool adverse)
    {
        adverse = false;
        bool isLong = p.Side == PositionSide.Long;
        bool liqHit = p.Liq > 0 && (isLong ? mark.Low <= p.Liq : mark.High >= p.Liq);
        bool stopHit = isLong ? bar.Low <= p.Stop : bar.High >= p.Stop;
        bool tpHit = p.Tp > 0 && (isLong ? bar.High >= p.Tp : bar.Low <= p.Tp);
        int count = (liqHit ? 1 : 0) + (stopHit ? 1 : 0) + (tpHit ? 1 : 0);
        if (count == 0) return IntrabarEvent.None;

        // Gap tại giá mở: sự kiện xảy ra ngay lập tức, không mơ hồ.
        bool openBeyondStop = isLong ? bar.Open <= p.Stop : bar.Open >= p.Stop;
        bool openBeyondTp = p.Tp > 0 && (isLong ? bar.Open >= p.Tp : bar.Open <= p.Tp);
        bool openLiq = p.Liq > 0 && (isLong ? mark.Open <= p.Liq : mark.Open >= p.Liq);
        if (openLiq) return IntrabarEvent.Liquidation;
        if (openBeyondStop) return IntrabarEvent.Stop;
        if (openBeyondTp) return IntrabarEvent.TakeProfit;

        if (count == 1)
            return liqHit ? IntrabarEvent.Liquidation : stopHit ? IntrabarEvent.Stop : IntrabarEvent.TakeProfit;

        // Mơ hồ: thử dữ liệu 1m
        ambiguous++;
        var minutes = intrabar?.GetMinuteBars(bar.OpenTime, bar.CloseTime);
        if (minutes is { Count: > 0 })
        {
            foreach (var (t, m) in minutes)
            {
                bool l = liqHit && (isLong ? m.Low <= p.Liq : m.High >= p.Liq);
                bool s = stopHit && (isLong ? t.Low <= p.Stop : t.High >= p.Stop);
                bool tp = tpHit && (isLong ? t.High >= p.Tp : t.Low <= p.Tp);
                int n = (l ? 1 : 0) + (s ? 1 : 0) + (tp ? 1 : 0);
                if (n == 0) continue;
                ambiguousLtf++;
                if (n > 1) adverse = true; // vẫn mơ hồ trong 1 phút -> bất lợi
                if (l) return IntrabarEvent.Liquidation;
                if (s) return IntrabarEvent.Stop;
                return IntrabarEvent.TakeProfit;
            }
        }
        // Không phân định được: kết cục bất lợi nhất
        adverse = true;
        if (liqHit) return IntrabarEvent.Liquidation;
        return IntrabarEvent.Stop;
    }

    private static BacktestResult Summarize(BacktestConfig cfg, DateTime from, DateTime to, decimal finalEquity, decimal maxDd,
        List<TradeRecord> trades, List<EquityPoint> curve, int liq, int amb, int ambLtf, int markFb, int bars, int barsInPos, int blocked)
    {
        SideStats Stats(PositionSide s)
        {
            var t = trades.Where(x => x.Side == s).ToList();
            return new SideStats(t.Count, t.Count(x => x.NetPnl > 0), t.Sum(x => x.NetPnl), t.Sum(x => x.Fees), t.Sum(x => x.Funding));
        }
        var grossWin = trades.Where(t => t.NetPnl > 0).Sum(t => t.NetPnl);
        var grossLoss = -trades.Where(t => t.NetPnl < 0).Sum(t => t.NetPnl);
        return new BacktestResult
        {
            Strategy = cfg.Strategy.Describe(),
            From = from,
            To = to,
            InitialEquity = cfg.InitialEquity,
            FinalEquity = finalEquity,
            MaxDrawdownPct = Math.Round(maxDd, 4),
            Trades = trades.Count,
            WinRate = trades.Count == 0 ? 0 : (decimal)trades.Count(t => t.NetPnl > 0) / trades.Count,
            ProfitFactor = grossLoss == 0 ? (grossWin > 0 ? 99m : 0m) : Math.Round(grossWin / grossLoss, 4),
            Long = Stats(PositionSide.Long),
            Short = Stats(PositionSide.Short),
            Liquidations = liq,
            TotalFees = trades.Sum(t => t.Fees),
            TotalFunding = trades.Sum(t => t.Funding),
            TotalSlippageAndSpread = trades.Sum(t => t.SlippageCost),
            AmbiguousBars = amb,
            AmbiguousResolvedByLowerTimeframe = ambLtf,
            MarkPriceFallbackBars = markFb,
            ExposurePct = bars == 0 ? 0 : Math.Round((decimal)barsInPos / bars * 100m, 2),
            RiskBlockedEntries = blocked,
            TradeList = trades,
            EquityCurve = curve,
        };
    }
}

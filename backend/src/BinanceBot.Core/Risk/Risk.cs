using BinanceBot.Core.Domain;

namespace BinanceBot.Core.Risk;

/// <summary>Toán học ký quỹ isolated / thanh lý theo công thức Binance USDⓈ-M (một vị thế, One-way).</summary>
public static class LiquidationMath
{
    /// <summary>
    /// Giá thanh lý isolated: LP = (WB + cum − side·Q·EP) / (Q·MMR − side·Q),
    /// trong đó WB là ký quỹ isolated, cum là maintenance amount của bậc.
    /// </summary>
    public static decimal IsolatedLiquidationPrice(PositionSide side, decimal qty, decimal entry, decimal isolatedMargin, IReadOnlyList<MaintenanceTier> tiers)
    {
        if (qty <= 0 || side == PositionSide.Flat) return 0m;
        int s = side.Sign();
        var tier = MaintenanceTiers.For(tiers, qty * entry);
        decimal lp = 0;
        for (int iter = 0; iter < 3; iter++)
        {
            var denom = qty * tier.MaintMarginRatio - s * qty;
            lp = (isolatedMargin + tier.MaintAmount - s * qty * entry) / denom;
            if (lp <= 0) return 0m; // không thể thanh lý (ký quỹ > giá trị vị thế với Long)
            var t2 = MaintenanceTiers.For(tiers, qty * lp);
            if (t2 == tier) break;
            tier = t2;
        }
        return Math.Max(0m, lp);
    }

    public static decimal MaintenanceMargin(decimal qty, decimal markPrice, IReadOnlyList<MaintenanceTier> tiers)
    {
        var notional = qty * markPrice;
        var tier = MaintenanceTiers.For(tiers, notional);
        return notional * tier.MaintMarginRatio - tier.MaintAmount;
    }

    /// <summary>Có bị thanh lý tại mark price này không (equity isolated ≤ ký quỹ duy trì).</summary>
    public static bool IsLiquidated(PositionSide side, decimal qty, decimal entry, decimal isolatedMargin, decimal markPrice, IReadOnlyList<MaintenanceTier> tiers)
    {
        if (qty <= 0) return false;
        var upnl = side.Sign() * qty * (markPrice - entry);
        return isolatedMargin + upnl <= MaintenanceMargin(qty, markPrice, tiers);
    }
}

public sealed record SizingResult(
    bool Accepted,
    string Reason,
    decimal Quantity,
    decimal Notional,
    int Leverage,
    decimal InitialMargin,
    decimal StopPrice,
    decimal EstimatedLiquidationPrice,
    decimal RiskAtStopUsdt,
    decimal RiskWithGapUsdt,
    decimal RiskBudgetUsdt);

public static class PositionSizer
{
    /// <summary>
    /// Quy mô = ngân sách lỗ / (khoảng cách stop + chi phí dự kiến mỗi đơn vị).
    /// Sau đó áp trần đòn bẩy, trần giá trị vị thế, bậc ký quỹ, bước khối lượng và kiểm tra
    /// giá thanh lý phải xa hơn stop một biên an toàn.
    /// </summary>
    public static SizingResult Compute(
        decimal equity, PositionSide side, decimal entryPrice, decimal stopDistance,
        RiskSettings risk, SymbolFilters filters, CostModel costs, IReadOnlyList<MaintenanceTier> tiers)
    {
        SizingResult Reject(string why, decimal budget = 0) => new(false, why, 0, 0, 0, 0, 0, 0, 0, 0, budget);

        if (side == PositionSide.Flat) return Reject("Không có chiều vị thế");
        if (equity <= 0) return Reject("Vốn không dương");
        if (stopDistance <= 0 || entryPrice <= 0) return Reject("Khoảng cách stop không hợp lệ");

        var budget = equity * risk.RiskPerTradePct / 100m;
        if (risk.RiskPerTradeUsdt is { } abs) budget = Math.Min(budget, abs);

        // Lỗ mỗi đơn vị nếu dính stop: khoảng cách + trượt giá stop + phí vào/ra
        var perUnitLoss = stopDistance + entryPrice * costs.AdverseFraction(isStop: true) + entryPrice * costs.TakerFee * 2m;
        var qtyByRisk = budget / perUnitLoss;

        var leverage = Math.Min(risk.Leverage, risk.MaxLeverage);
        if (leverage < 1) return Reject("Đòn bẩy cấu hình không hợp lệ");
        var notionalCap = Math.Min(risk.MaxNotionalUsdt, equity * leverage * 0.95m);
        var tierForCap = MaintenanceTiers.For(tiers, notionalCap);
        if (leverage > tierForCap.MaxLeverage) leverage = tierForCap.MaxLeverage;

        var qty = Math.Min(qtyByRisk, notionalCap / entryPrice);
        qty = filters.RoundQtyDown(Math.Min(qty, filters.MaxQty));
        if (qty < filters.MinQty || qty * entryPrice < filters.MinNotional)
            return Reject($"Quy mô {qty} dưới mức tối thiểu của sàn (minQty {filters.MinQty}, minNotional {filters.MinNotional})", budget);

        var notional = qty * entryPrice;
        var margin = notional / leverage;
        var stopPrice = side == PositionSide.Long ? entryPrice - stopDistance : entryPrice + stopDistance;
        stopPrice = filters.RoundPrice(stopPrice, up: side == PositionSide.Short);
        if (stopPrice <= 0) return Reject("Giá stop không hợp lệ", budget);

        var liq = LiquidationMath.IsolatedLiquidationPrice(side, qty, entryPrice, margin, tiers);
        if (liq > 0)
        {
            var liqDist = Math.Abs(entryPrice - liq);
            if (liqDist < stopDistance * risk.MinLiqToStopRatio)
                return Reject($"Giá thanh lý {liq:0.##} quá gần so với stop {stopPrice:0.##} — giảm đòn bẩy", budget);
            bool stopBeyondLiq = side == PositionSide.Long ? stopPrice <= liq : stopPrice >= liq;
            if (stopBeyondLiq) return Reject("Stop nằm sau giá thanh lý", budget);
        }

        var riskAtStop = qty * perUnitLoss;
        var gapRisk = qty * (perUnitLoss + entryPrice * risk.GapRiskPct / 100m);
        return new SizingResult(true, "OK", qty, notional, leverage, margin, stopPrice, liq, riskAtStop, gapRisk, budget);
    }
}

public sealed record RiskState(
    decimal Equity,
    decimal DayStartEquity,
    decimal PeakEquity,
    bool EntriesPausedByOperator,
    bool StopFailureLock,
    bool DrawdownLock);

public sealed record RiskDecision(bool CanOpen, IReadOnlyList<string> Reasons, bool TriggerDailyLimit, bool TriggerDrawdownLock);

public static class RiskGuard
{
    public static decimal DailyLossPct(RiskState s) => s.DayStartEquity <= 0 ? 0 : Math.Max(0, (s.DayStartEquity - s.Equity) / s.DayStartEquity * 100m);
    public static decimal DrawdownPct(RiskState s) => s.PeakEquity <= 0 ? 0 : Math.Max(0, (s.PeakEquity - s.Equity) / s.PeakEquity * 100m);

    public static RiskDecision Evaluate(RiskState s, RiskSettings r)
    {
        var reasons = new List<string>();
        if (s.EntriesPausedByOperator) reasons.Add("Người vận hành đã dừng mở vị thế mới");
        if (s.StopFailureLock) reasons.Add("Khóa do stop-loss không được xác nhận");
        bool daily = DailyLossPct(s) >= r.MaxDailyLossPct;
        if (daily) reasons.Add($"Chạm giới hạn lỗ ngày {DailyLossPct(s):0.##}% ≥ {r.MaxDailyLossPct}%");
        bool dd = s.DrawdownLock || DrawdownPct(s) >= r.MaxDrawdownPct;
        if (dd) reasons.Add($"Chạm giới hạn drawdown {DrawdownPct(s):0.##}% (ngưỡng {r.MaxDrawdownPct}%)");
        if (r.Leverage > r.MaxLeverage) reasons.Add("Đòn bẩy cấu hình vượt trần");
        return new RiskDecision(reasons.Count == 0, reasons, daily, dd && !s.DrawdownLock);
    }
}

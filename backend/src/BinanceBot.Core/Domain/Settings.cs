namespace BinanceBot.Core.Domain;

/// <summary>Chi phí giao dịch dùng cho backtest và ước tính rủi ro.</summary>
public sealed record CostModel
{
    /// <summary>Phí taker (market/stop-market). 0.0005 = 0.05%.</summary>
    public decimal TakerFee { get; init; } = 0.0005m;
    /// <summary>Nửa spread (bps) cộng bất lợi vào mỗi lần khớp.</summary>
    public decimal HalfSpreadBps { get; init; } = 0.5m;
    /// <summary>Trượt giá (bps) cộng bất lợi vào mỗi lần khớp market.</summary>
    public decimal SlippageBps { get; init; } = 2m;
    /// <summary>Trượt giá thêm cho lệnh stop-market (khớp trong lúc giá chạy nhanh).</summary>
    public decimal StopExtraSlippageBps { get; init; } = 3m;
    /// <summary>Hệ số nhân funding (1 = thực tế).</summary>
    public decimal FundingMultiplier { get; init; } = 1m;

    public decimal AdverseFraction(bool isStop) => (HalfSpreadBps + SlippageBps + (isStop ? StopExtraSlippageBps : 0m)) / 10_000m;

    public CostModel Scale(decimal k) => this with
    {
        TakerFee = TakerFee * k,
        HalfSpreadBps = HalfSpreadBps * k,
        SlippageBps = SlippageBps * k,
        StopExtraSlippageBps = StopExtraSlippageBps * k,
    };
}

public sealed record RiskSettings
{
    /// <summary>Lỗ tối đa mỗi lệnh tính theo % vốn (nếu RiskPerTradeUsdt không đặt).</summary>
    public decimal RiskPerTradePct { get; init; } = 0.5m;
    /// <summary>Lỗ tối đa mỗi lệnh tuyệt đối (USDT). Nếu đặt thì lấy min với RiskPerTradePct.</summary>
    public decimal? RiskPerTradeUsdt { get; init; }
    /// <summary>Đòn bẩy sử dụng (cũng là trần). Isolated margin.</summary>
    public int Leverage { get; init; } = 3;
    /// <summary>Trần đòn bẩy cứng — không bao giờ vượt.</summary>
    public int MaxLeverage { get; init; } = 5;
    /// <summary>Trần giá trị vị thế (USDT).</summary>
    public decimal MaxNotionalUsdt { get; init; } = 5_000m;
    /// <summary>Giới hạn lỗ trong ngày (% vốn đầu ngày). Chạm thì chặn mở mới tới hết ngày UTC.</summary>
    public decimal MaxDailyLossPct { get; init; } = 2m;
    /// <summary>Giới hạn drawdown từ đỉnh vốn (%). Chạm thì chặn mở mới tới khi người vận hành reset.</summary>
    public decimal MaxDrawdownPct { get; init; } = 10m;
    /// <summary>Giả định giá nhảy qua stop thêm bao nhiêu % để ước tính rủi ro gap.</summary>
    public decimal GapRiskPct { get; init; } = 1.0m;
    /// <summary>Khoảng cách tới giá thanh lý phải lớn hơn khoảng cách stop ít nhất bấy nhiêu lần.</summary>
    public decimal MinLiqToStopRatio { get; init; } = 2m;
}

public enum StopFailurePolicy
{
    /// <summary>Đóng toàn bộ vị thế bằng lệnh market reduceOnly.</summary>
    ClosePosition,
    /// <summary>Giữ vị thế, chặn mở mới, cảnh báo liên tục (chỉ khuyên dùng khi có người trực).</summary>
    KeepAndAlert,
}

public sealed record TradingSettings
{
    public TradingMode Mode { get; init; } = TradingMode.Paper;
    public string Symbol { get; init; } = "BTCUSDT";
    public string Interval { get; init; } = "1h";
    public decimal PaperInitialBalance { get; init; } = 10_000m;
    public RiskSettings Risk { get; init; } = new();
    public CostModel Costs { get; init; } = new();
    public StopFailurePolicy StopFailurePolicy { get; init; } = StopFailurePolicy.ClosePosition;
    /// <summary>Số lần thử đặt lại stop trước khi coi là thất bại.</summary>
    public int StopPlacementAttempts { get; init; } = 3;
    /// <summary>Stop khẩn cấp (% từ giá vào) khi phải tạo lại stop mà không còn dữ liệu stop gốc.</summary>
    public decimal EmergencyStopPct { get; init; } = 3m;
    /// <summary>Thời gian mất kết nối (giây) trước khi gửi cảnh báo Telegram.</summary>
    public int ConnectionAlertSeconds { get; init; } = 120;
    /// <summary>Chu kỳ vòng lặp worker (giây).</summary>
    public int LoopSeconds { get; init; } = 15;
    /// <summary>Trigger stop theo MARK_PRICE hoặc CONTRACT_PRICE.</summary>
    public string StopWorkingType { get; init; } = "MARK_PRICE";
    /// <summary>Chiến lược và tham số chạy Paper/Demo/Live (nên lấy từ báo cáo nghiên cứu đã chốt).</summary>
    public StrategySpec Strategy { get; init; } = StrategySpec.DefaultBreakout;
}

/// <summary>Mô tả chiến lược + tham số (serializable).</summary>
public sealed record StrategySpec(string Family, bool AllowShort, IReadOnlyDictionary<string, decimal> Params)
{
    public static StrategySpec DefaultBreakout => new("Breakout", true, new Dictionary<string, decimal>
    {
        ["entry"] = 48, ["exit"] = 24, ["trendEma"] = 200, ["atr"] = 14, ["atrStop"] = 2.5m,
        ["breakevenR"] = 1.5m, ["volMult"] = 1.1m, ["maxBarAtr"] = 3.0m,
    });

    public static StrategySpec DefaultTrendFilter => new("TrendFilter", true, new Dictionary<string, decimal>
    {
        ["entry"] = 48, ["exit"] = 24, ["trendEma"] = 200, ["slope"] = 50, ["atr"] = 14, ["atrStop"] = 2.5m,
        ["adxMin"] = 18m, ["volMult"] = 1.1m, ["maxBarAtr"] = 3.0m, ["breakevenR"] = 1.5m,
    });

    public decimal P(string key, decimal fallback) => Params.TryGetValue(key, out var v) ? v : fallback;

    public string Describe()
    {
        var ps = string.Join(", ", Params.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value:0.##}"));
        return $"{Family}{(AllowShort ? " L/S" : " LongOnly")}({ps})";
    }
}

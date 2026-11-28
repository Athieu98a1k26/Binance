namespace BinanceBot.Core.Domain;

public enum TradingMode { Backtest, Paper, Demo, Live }

/// <summary>Chiều vị thế. Giá trị số dùng làm dấu (+1 Long, -1 Short).</summary>
public enum PositionSide { Flat = 0, Long = 1, Short = -1 }

public enum OrderSide { Buy, Sell }

public static class SideExtensions
{
    public static int Sign(this PositionSide s) => (int)s;
    public static OrderSide EntrySide(this PositionSide s) => s == PositionSide.Long ? OrderSide.Buy : OrderSide.Sell;
    public static OrderSide ExitSide(this PositionSide s) => s == PositionSide.Long ? OrderSide.Sell : OrderSide.Buy;
    public static PositionSide FromSignedQty(decimal qty) => qty > 0 ? PositionSide.Long : qty < 0 ? PositionSide.Short : PositionSide.Flat;
    public static string ToBinance(this OrderSide s) => s == OrderSide.Buy ? "BUY" : "SELL";
    public static string Vi(this PositionSide s) => s switch { PositionSide.Long => "LONG", PositionSide.Short => "SHORT", _ => "ĐỨNG NGOÀI" };
}

/// <summary>Nến đã đóng. OpenTime/CloseTime theo UTC.</summary>
public sealed record Candle(DateTime OpenTime, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume, DateTime CloseTime);

/// <summary>Sự kiện funding. Rate dương: Long trả Short.</summary>
public sealed record FundingEvent(DateTime Time, decimal Rate, decimal? MarkPrice);

/// <summary>Bậc ký quỹ duy trì (leverage bracket) của Binance.</summary>
public sealed record MaintenanceTier(decimal NotionalFloor, decimal NotionalCap, decimal MaintMarginRatio, decimal MaintAmount, int MaxLeverage);

public sealed record SymbolFilters(string Symbol, decimal TickSize, decimal StepSize, decimal MinQty, decimal MaxQty, decimal MinNotional)
{
    public static SymbolFilters BtcUsdtDefault => new("BTCUSDT", 0.1m, 0.001m, 0.001m, 1000m, 100m);

    public decimal RoundQtyDown(decimal qty) => StepSize <= 0 ? qty : Math.Floor(qty / StepSize) * StepSize;

    public decimal RoundPrice(decimal price, bool up)
    {
        if (TickSize <= 0) return price;
        var steps = price / TickSize;
        return (up ? Math.Ceiling(steps) : Math.Floor(steps)) * TickSize;
    }
}

public static class MaintenanceTiers
{
    /// <summary>
    /// Bậc mặc định gần đúng cho BTCUSDT (dùng khi chưa lấy được /fapi/v1/leverageBracket).
    /// Có thể ghi đè trong cấu hình. Đây là giả định — luôn ưu tiên dữ liệu sàn khi có.
    /// </summary>
    public static IReadOnlyList<MaintenanceTier> BtcUsdtDefault { get; } = new[]
    {
        new MaintenanceTier(0m, 300_000m, 0.004m, 0m, 125),
        new MaintenanceTier(300_000m, 800_000m, 0.005m, 300m, 100),
        new MaintenanceTier(800_000m, 3_000_000m, 0.0065m, 1_500m, 75),
        new MaintenanceTier(3_000_000m, 12_000_000m, 0.01m, 12_000m, 50),
        new MaintenanceTier(12_000_000m, 70_000_000m, 0.02m, 132_000m, 25),
        new MaintenanceTier(70_000_000m, decimal.MaxValue, 0.025m, 482_000m, 20),
    };

    public static MaintenanceTier For(IReadOnlyList<MaintenanceTier> tiers, decimal notional)
    {
        foreach (var t in tiers)
            if (notional >= t.NotionalFloor && notional < t.NotionalCap) return t;
        return tiers[^1];
    }
}

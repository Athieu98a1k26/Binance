using BinanceBot.Core.Backtest;
using BinanceBot.Core.Domain;

namespace BinanceBot.Tests;

public class BacktestTests
{
    private static MarketSeries Synthetic(int bars)
    {
        var candles = new List<Candle>();
        var t = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        decimal price = 40_000m;
        for (int i = 0; i < bars; i++)
        {
            var open = price;
            price *= 1.001m; // xu hướng tăng nhẹ
            var close = price;
            var high = Math.Max(open, close) * 1.002m;
            var low = Math.Min(open, close) * 0.998m;
            candles.Add(new Candle(t, open, high, low, close, 10m, t.AddHours(1)));
            t = t.AddHours(1);
        }
        return new MarketSeries(candles, null, Array.Empty<FundingEvent>());
    }

    [Fact]
    public void FlatStrategy_MakesNoTrades()
    {
        var series = Synthetic(300);
        var spec = new StrategySpec("Flat", false, new Dictionary<string, decimal>());
        var cfg = new BacktestConfig(spec, new CostModel(), new RiskSettings(), SymbolFilters.BtcUsdtDefault,
            MaintenanceTiers.BtcUsdtDefault, 10_000m);

        var r = BacktestEngine.Run(series, 0, series.Candles.Count, cfg);

        Assert.Equal(0, r.Trades);
        Assert.Equal(r.InitialEquity, r.FinalEquity);
    }

    [Fact]
    public void Breakout_RunsAndReportsDeterministically()
    {
        var series = Synthetic(600);
        var spec = new StrategySpec("Breakout", true, new Dictionary<string, decimal>
        {
            ["entry"] = 24, ["exit"] = 12, ["trendEma"] = 100, ["atr"] = 14, ["atrStop"] = 2.5m,
        });
        var cfg = new BacktestConfig(spec, new CostModel(), new RiskSettings(), SymbolFilters.BtcUsdtDefault,
            MaintenanceTiers.BtcUsdtDefault, 10_000m);

        var r1 = BacktestEngine.Run(series, 0, series.Candles.Count, cfg);
        var r2 = BacktestEngine.Run(series, 0, series.Candles.Count, cfg);

        Assert.Equal(r1.FinalEquity, r2.FinalEquity); // tái lập được
        Assert.True(r1.Trades >= 0);
    }

    [Fact]
    public void TrendFilter_TrailsStopAndProtectsProfitOnReversal()
    {
        // Chuỗi nến đi ngang 260 giờ đầu, sau đó tăng mạnh 40 giờ rồi đảo chiều giảm
        var candles = new List<Candle>();
        var t = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        decimal price = 40_000m;
        for (int i = 0; i < 340; i++)
        {
            var open = price;
            if (i < 260) price += (i % 2 == 0 ? 30m : -28m);
            else if (i < 300) price *= 1.006m; // tăng mạnh
            else price *= 0.992m;               // giảm mạnh kích hoạt trailing stop
            var close = price;
            var high = Math.Max(open, close) + 50m;
            var low = Math.Min(open, close) - 50m;
            var vol = i >= 260 && i < 300 ? 50m : 10m;
            candles.Add(new Candle(t, open, high, low, close, vol, t.AddHours(1)));
            t = t.AddHours(1);
        }
        var series = new MarketSeries(candles, null, Array.Empty<FundingEvent>());
        var spec = StrategySpec.DefaultTrendFilter;
        var cfg = new BacktestConfig(spec, new CostModel(), new RiskSettings(), SymbolFilters.BtcUsdtDefault,
            MaintenanceTiers.BtcUsdtDefault, 10_000m);

        var r = BacktestEngine.Run(series, 0, series.Candles.Count, cfg);

        Assert.True(r.Trades >= 1);
        // Lệnh Long đầu tiên khi giá tăng mạnh rồi đảo chiều phải giữ được lãi nhờ Trailing Stop / Breakeven
        var firstLong = r.TradeList.First(x => x.Side == PositionSide.Long);
        Assert.True(firstLong.ExitPrice > firstLong.EntryPrice, $"Trailing stop phải nâng giá thoát ({firstLong.ExitPrice}) cao hơn giá vào ({firstLong.EntryPrice})");
        Assert.True(firstLong.NetPnl > 0);
    }
}

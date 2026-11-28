using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Core.Risk;

namespace BinanceBot.Tests;

public class SimulationTests
{
    private static readonly DateTime Bar = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Funding_LongPaysWhenRatePositive()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper();
        await exec.OpenPositionAsync(PositionSide.Long, 0.01m, 1000m, Bar, "test", default);
        var before = (await ex.GetBalanceAsync()).WalletBalance;

        ex.ApplyFunding(0.0001m, 50_000m, Bar);

        var after = (await ex.GetBalanceAsync()).WalletBalance;
        Assert.True(after < before, "Long phải TRẢ funding khi rate > 0");
    }

    [Fact]
    public async Task Funding_ShortReceivesWhenRatePositive()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper();
        await exec.OpenPositionAsync(PositionSide.Short, 0.01m, 1000m, Bar, "test", default);
        var before = (await ex.GetBalanceAsync()).WalletBalance;

        ex.ApplyFunding(0.0001m, 50_000m, Bar);

        var after = (await ex.GetBalanceAsync()).WalletBalance;
        Assert.True(after > before, "Short NHẬN funding khi rate > 0");
    }

    [Fact]
    public async Task Liquidation_TriggeredByMarkPrice()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper(price: 50_000m);
        await exec.OpenPositionAsync(PositionSide.Long, 0.02m, 500m, Bar, "test", default);

        // Mark price lao xuống sâu → thanh lý (isolated, đòn bẩy mặc định 20x)
        ex.OnMinuteBar(new Candle(Bar, 50_000m, 50_000m, 46_000m, 47_000m, 1m, Bar.AddMinutes(1)), markClose: 46_000m);

        Assert.Equal(1, ex.Liquidations);
        Assert.Equal(0m, ex.State.SignedQty);
    }

    [Fact]
    public async Task Liquidation_NotTriggeredByContractWick_WhenMarkPriceSafe()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper(price: 50_000m);
        // Đặt stop rộng (45_000) để kiểm tra riêng cơ chế thanh lý (~47_690 ở 20x)
        await exec.OpenPositionAsync(PositionSide.Long, 0.02m, 5_000m, Bar, "test", default);

        // Râu nến giá hợp đồng (trade.Low = 46_000) quét qua ngưỡng thanh lý, nhưng markClose vẫn ở 49_800 (an toàn)
        ex.OnMinuteBar(new Candle(Bar, 50_000m, 50_000m, 46_000m, 49_800m, 1m, Bar.AddMinutes(1)), markClose: 49_800m);

        Assert.Equal(0, ex.Liquidations);
        Assert.True(ex.State.SignedQty > 0);
    }

    [Fact]
    public void LiquidationMath_IsLiquidated_RespectsMaintenanceMargin()
    {
        var tiers = MaintenanceTiers.BtcUsdtDefault;
        Assert.True(LiquidationMath.IsLiquidated(PositionSide.Long, 0.02m, 50_000m, 50m, 46_000m, tiers));
        Assert.False(LiquidationMath.IsLiquidated(PositionSide.Long, 0.02m, 50_000m, 50m, 49_500m, tiers));
    }

    [Fact]
    public void LiquidationPrice_LongBelowEntry()
    {
        var tiers = MaintenanceTiers.BtcUsdtDefault;
        var liq = LiquidationMath.IsolatedLiquidationPrice(PositionSide.Long, 0.02m, 50_000m, 50m, tiers);
        Assert.True(liq > 0 && liq < 50_000m);
    }
}

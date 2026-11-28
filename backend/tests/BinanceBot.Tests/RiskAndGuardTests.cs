using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Core.Risk;

namespace BinanceBot.Tests;

public class RiskAndGuardTests
{
    private static readonly IReadOnlyList<MaintenanceTier> Tiers = MaintenanceTiers.BtcUsdtDefault;
    private static readonly SymbolFilters Filters = SymbolFilters.BtcUsdtDefault;

    [Fact]
    public void PositionSizer_AcceptsNormalSetup()
    {
        var r = PositionSizer.Compute(10_000m, PositionSide.Long, 50_000m, 1_000m,
            new RiskSettings(), Filters, new CostModel(), Tiers);

        Assert.True(r.Accepted, r.Reason);
        Assert.True(r.Quantity > 0);
        Assert.True(r.RiskAtStopUsdt > 0);
        Assert.True(r.EstimatedLiquidationPrice is 0 or > 0);
    }

    [Fact]
    public void PositionSizer_RejectsWhenBelowExchangeMinimum()
    {
        var r = PositionSizer.Compute(100m, PositionSide.Long, 50_000m, 1_000m,
            new RiskSettings(), Filters, new CostModel(), Tiers);

        Assert.False(r.Accepted);
    }

    [Fact]
    public void RiskGuard_BlocksOnDailyLoss()
    {
        var r = RiskGuard.Evaluate(new RiskState(900m, 1_000m, 1_000m, false, false, false), new RiskSettings { MaxDailyLossPct = 2m });
        Assert.False(r.CanOpen);
        Assert.True(r.TriggerDailyLimit);
    }

    [Fact]
    public void RiskGuard_BlocksOnDrawdown()
    {
        var r = RiskGuard.Evaluate(new RiskState(800m, 1_000m, 1_000m, false, false, false), new RiskSettings { MaxDrawdownPct = 10m });
        Assert.False(r.CanOpen);
        Assert.True(r.TriggerDrawdownLock);
    }

    [Fact]
    public void LiveGuard_LockedByDefault()
    {
        var res = LiveGuard.Evaluate(new LiveGuardInputs(
            RequestedMode: TradingMode.Live, EnvironmentUnlock: false, LatestDemo: null, LatestApproval: null,
            ResearchPassed: false, ResearchHash: null, Symbol: "BTCUSDT", Now: DateTime.UtcNow));

        Assert.False(res.Allowed);
        Assert.NotEmpty(res.Reasons);
    }

    [Fact]
    public void LiveGuard_RejectsNonLiveMode()
    {
        var res = LiveGuard.Evaluate(new LiveGuardInputs(
            RequestedMode: TradingMode.Paper, EnvironmentUnlock: true, LatestDemo: null, LatestApproval: null,
            ResearchPassed: true, ResearchHash: null, Symbol: "BTCUSDT", Now: DateTime.UtcNow));

        Assert.False(res.Allowed);
    }
}

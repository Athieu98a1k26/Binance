using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;

namespace BinanceBot.Tests;

public class ExecutionTests
{
    private static readonly DateTime Bar = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task OpenLong_FillsAndPlacesVerifiedStop()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper();

        var outcome = await exec.OpenPositionAsync(PositionSide.Long, 0.01m, 1000m, Bar, "test", default);

        Assert.True(outcome.Opened);
        Assert.Equal(StopOutcome.Verified, outcome.Stop);
        Assert.True(ex.State.SignedQty > 0);
        var algos = await ex.GetOpenAlgoOrdersAsync("BTCUSDT");
        Assert.Contains(algos, a => a.Side == OrderSide.Sell && a.ReduceOnly && a.Status == AlgoStatus.New);
    }

    [Fact]
    public async Task OpenShort_FillsAndPlacesBuyStop()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper();

        var outcome = await exec.OpenPositionAsync(PositionSide.Short, 0.01m, 1000m, Bar, "test", default);

        Assert.True(outcome.Opened);
        Assert.Equal(StopOutcome.Verified, outcome.Stop);
        Assert.True(ex.State.SignedQty < 0);
        var algos = await ex.GetOpenAlgoOrdersAsync("BTCUSDT");
        Assert.Contains(algos, a => a.Side == OrderSide.Buy && a.ReduceOnly);
    }

    [Fact]
    public async Task Timeout_AfterApply_DoesNotResendDuplicate()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper();
        ex.TimeoutAfterApplyNext = 1; // lệnh thực hiện nhưng phản hồi bị mất

        var outcome = await exec.OpenPositionAsync(PositionSide.Long, 0.01m, 1000m, Bar, "test", default);

        Assert.True(outcome.Opened);
        Assert.Equal(1, ex.PlaceOrderCalls);          // chỉ gửi đúng 1 lần
        Assert.Equal(0.01m, ex.State.SignedQty);       // không mở gấp đôi
    }

    [Fact]
    public async Task ReduceOnly_CannotReversePosition()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper();
        await exec.OpenPositionAsync(PositionSide.Long, 0.01m, 1000m, Bar, "test", default);

        // Lệnh reduceOnly với khối lượng lớn hơn vị thế → chỉ đóng, không đảo chiều
        var r = await exec.SubmitMarketAsync("bbp-x-manual-1", JournalKind.Exit, OrderSide.Sell, 0.05m, reduceOnly: true, default);

        Assert.NotNull(r);
        Assert.Equal(0m, ex.State.SignedQty); // về 0, không thành -0.04
    }

    [Fact]
    public async Task StopPlacementFailure_LocksAndClosesPosition()
    {
        var settings = new TradingSettings { Mode = TradingMode.Paper, StopPlacementAttempts = 2, StopFailurePolicy = StopFailurePolicy.ClosePosition };
        var (ex, exec, _, state, _) = TestHelpers.NewPaper(settings: settings);
        ex.RejectStopsNext = 10; // từ chối mọi lệnh stop

        var outcome = await exec.OpenPositionAsync(PositionSide.Long, 0.01m, 1000m, Bar, "test", default);

        Assert.Equal(StopOutcome.Failed, outcome.Stop);
        var c = await state.GetControlAsync(TradingMode.Paper);
        Assert.True(c.StopFailureLock);
        Assert.Equal(0m, ex.State.SignedQty); // chính sách ClosePosition đã đóng vị thế
    }

    [Fact]
    public async Task ClosePosition_CompletesAcrossRoundsWhenPartiallyFilled()
    {
        var (ex, exec, _, _, _) = TestHelpers.NewPaper();
        await exec.OpenPositionAsync(PositionSide.Long, 0.01m, 1000m, Bar, "test", default);

        ex.PartialFillRatios.Enqueue(0.5m); // vòng đóng đầu chỉ khớp 50%

        var ok = await exec.ClosePositionAsync("đóng", "250101", default);

        Assert.True(ok);
        Assert.Equal(0m, ex.State.SignedQty);
    }
}

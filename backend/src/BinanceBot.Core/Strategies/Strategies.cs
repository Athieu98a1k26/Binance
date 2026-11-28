using BinanceBot.Core.Domain;
using BinanceBot.Core.Indicators;

namespace BinanceBot.Core.Strategies;

public enum SignalAction { None, EnterLong, EnterShort, Exit }

/// <summary>
/// Tín hiệu sinh ra tại thời điểm ĐÓNG nến i. Lệnh được mô phỏng/khớp sau đó (mở nến i+1).
/// StopDistance là khoảng cách giá từ giá khớp tới stop-loss.
/// </summary>
public sealed record Signal(SignalAction Action, decimal StopDistance, string Reason)
{
    public static Signal None(string reason = "Không có tín hiệu hợp lệ — đứng ngoài") => new(SignalAction.None, 0, reason);
}

public interface IStrategy
{
    StrategySpec Spec { get; }
    int Warmup { get; }
    /// <summary>Chỉ được đọc dữ liệu tại index &lt;= i.</summary>
    Signal Evaluate(int i, PositionSide current);
}

public static class StrategyFactory
{
    public static readonly string[] Families = { "MaCross", "Breakout", "Flat" };

    public static IStrategy Create(StrategySpec spec, IndicatorCache cache) => spec.Family switch
    {
        "MaCross" => new MaCrossStrategy(spec, cache),
        "Breakout" => new BreakoutStrategy(spec, cache),
        "Flat" => new FlatStrategy(spec),
        _ => throw new ArgumentException($"Chiến lược không hỗ trợ: {spec.Family}"),
    };

    /// <summary>Lưới tham số cho walk-forward (giữ nhỏ để tránh overfit).</summary>
    public static IEnumerable<StrategySpec> Grid(string family, bool allowShort)
    {
        if (family == "MaCross")
        {
            foreach (var fast in new[] { 12m, 24m, 48m })
            foreach (var slow in new[] { 96m, 168m, 336m })
            foreach (var atrStop in new[] { 2m, 3m })
                yield return new StrategySpec("MaCross", allowShort, new Dictionary<string, decimal>
                    { ["fast"] = fast, ["slow"] = slow, ["atr"] = 14, ["atrStop"] = atrStop });
        }
        else if (family == "Breakout")
        {
            foreach (var entry in new[] { 24m, 48m, 96m })
            foreach (var exitRatio in new[] { 0.5m })
            foreach (var trend in new[] { 100m, 200m })
            foreach (var atrStop in new[] { 2m, 3m })
                yield return new StrategySpec("Breakout", allowShort, new Dictionary<string, decimal>
                    { ["entry"] = entry, ["exit"] = Math.Max(6, Math.Round(entry * exitRatio)), ["trendEma"] = trend, ["atr"] = 14, ["atrStop"] = atrStop });
        }
        else if (family == "Flat")
        {
            yield return new StrategySpec("Flat", false, new Dictionary<string, decimal>());
        }
    }
}

/// <summary>Đối chứng: luôn đứng ngoài.</summary>
public sealed class FlatStrategy(StrategySpec spec) : IStrategy
{
    public StrategySpec Spec { get; } = spec;
    public int Warmup => 0;
    public Signal Evaluate(int i, PositionSide current) =>
        current == PositionSide.Flat ? Signal.None("Đối chứng đứng ngoài") : new Signal(SignalAction.Exit, 0, "Flat");
}

/// <summary>
/// Giao cắt EMA nhanh/chậm. Chỉ vào lệnh tại đúng nến giao cắt; nếu đã bị stop thì
/// đứng ngoài cho tới giao cắt kế tiếp. Giao cắt ngược: đảo chiều (L/S) hoặc thoát (LongOnly).
/// </summary>
public sealed class MaCrossStrategy : IStrategy
{
    private readonly decimal?[] _fast, _slow, _atr;
    private readonly decimal _atrStop;
    public StrategySpec Spec { get; }
    public int Warmup { get; }

    public MaCrossStrategy(StrategySpec spec, IndicatorCache cache)
    {
        Spec = spec;
        int fast = (int)spec.P("fast", 24), slow = (int)spec.P("slow", 168), atr = (int)spec.P("atr", 14);
        if (fast >= slow) throw new ArgumentException("fast phải nhỏ hơn slow");
        _fast = cache.Ema(fast); _slow = cache.Ema(slow); _atr = cache.Atr(atr);
        _atrStop = spec.P("atrStop", 2.5m);
        Warmup = Math.Max(slow, atr) + 2;
    }

    public Signal Evaluate(int i, PositionSide current)
    {
        if (i < 1 || _fast[i] is not { } f || _slow[i] is not { } s || _fast[i - 1] is not { } fp || _slow[i - 1] is not { } sp || _atr[i] is not { } atr)
            return Signal.None("Chưa đủ dữ liệu chỉ báo");
        bool crossUp = f > s && fp <= sp;
        bool crossDown = f < s && fp >= sp;
        var dist = atr * _atrStop;

        switch (current)
        {
            case PositionSide.Flat:
                if (crossUp) return new Signal(SignalAction.EnterLong, dist, "EMA nhanh cắt lên EMA chậm");
                if (crossDown && Spec.AllowShort) return new Signal(SignalAction.EnterShort, dist, "EMA nhanh cắt xuống EMA chậm");
                return Signal.None();
            case PositionSide.Long:
                if (crossDown) return Spec.AllowShort
                    ? new Signal(SignalAction.EnterShort, dist, "Giao cắt xuống — đảo chiều sang Short")
                    : new Signal(SignalAction.Exit, 0, "Giao cắt xuống — thoát Long");
                return Signal.None("Giữ Long");
            case PositionSide.Short:
                if (crossUp) return new Signal(SignalAction.EnterLong, dist, "Giao cắt lên — đảo chiều sang Long");
                return Signal.None("Giữ Short");
        }
        return Signal.None();
    }
}

/// <summary>
/// Breakout theo xu hướng (Donchian + lọc EMA). Long khi đóng cửa vượt đỉnh N nến trước và trên EMA xu hướng;
/// Short đối xứng. Thoát khi phá kênh M nến ngược chiều (trailing) hoặc chạm stop ATR.
/// </summary>
public sealed class BreakoutStrategy : IStrategy
{
    private readonly decimal?[] _hhEntry, _llEntry, _hhExit, _llExit, _ema, _atr;
    private readonly decimal _atrStop;
    private readonly IReadOnlyList<Candle> _c;
    public StrategySpec Spec { get; }
    public int Warmup { get; }

    public BreakoutStrategy(StrategySpec spec, IndicatorCache cache)
    {
        Spec = spec;
        _c = cache.Candles;
        int entry = (int)spec.P("entry", 48), exit = (int)spec.P("exit", 24), trend = (int)spec.P("trendEma", 200), atr = (int)spec.P("atr", 14);
        _hhEntry = cache.HighestPrior(entry); _llEntry = cache.LowestPrior(entry);
        _hhExit = cache.HighestPrior(exit); _llExit = cache.LowestPrior(exit);
        _ema = cache.Ema(trend); _atr = cache.Atr(atr);
        _atrStop = spec.P("atrStop", 2.5m);
        Warmup = Math.Max(Math.Max(entry, exit), Math.Max(trend, atr)) + 1;
    }

    public Signal Evaluate(int i, PositionSide current)
    {
        if (_hhEntry[i] is not { } hh || _llEntry[i] is not { } ll || _hhExit[i] is not { } hx || _llExit[i] is not { } lx
            || _ema[i] is not { } ema || _atr[i] is not { } atr)
            return Signal.None("Chưa đủ dữ liệu chỉ báo");
        var close = _c[i].Close;
        var dist = atr * _atrStop;
        bool longEntry = close > hh && close > ema;
        bool shortEntry = Spec.AllowShort && close < ll && close < ema;

        switch (current)
        {
            case PositionSide.Flat:
                if (longEntry) return new Signal(SignalAction.EnterLong, dist, $"Phá đỉnh {hh:0.##} trên EMA xu hướng");
                if (shortEntry) return new Signal(SignalAction.EnterShort, dist, $"Phá đáy {ll:0.##} dưới EMA xu hướng");
                return Signal.None();
            case PositionSide.Long:
                if (shortEntry) return new Signal(SignalAction.EnterShort, dist, "Phá đáy kênh vào lệnh — đảo chiều Short");
                if (close < lx) return new Signal(SignalAction.Exit, 0, $"Thủng đáy kênh thoát {lx:0.##}");
                return Signal.None("Giữ Long");
            case PositionSide.Short:
                if (longEntry) return new Signal(SignalAction.EnterLong, dist, "Phá đỉnh kênh vào lệnh — đảo chiều Long");
                if (close > hx) return new Signal(SignalAction.Exit, 0, $"Vượt đỉnh kênh thoát {hx:0.##}");
                return Signal.None("Giữ Short");
        }
        return Signal.None();
    }
}

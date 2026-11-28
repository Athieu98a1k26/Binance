using BinanceBot.Core.Domain;
using BinanceBot.Core.Indicators;

namespace BinanceBot.Core.Strategies;

public enum SignalAction { None, EnterLong, EnterShort, Exit }

/// <summary>
/// Tín hiệu sinh ra tại thời điểm ĐÓNG nến i. Lệnh được mô phỏng/khớp sau đó (mở nến i+1).
/// StopDistance là khoảng cách giá từ giá khớp tới stop-loss.
/// TrailingStop là mức stop-loss đề xuất dời theo xu hướng khi đang giữ vị thế (chỉ dời theo chiều có lợi).
/// </summary>
public sealed record Signal(SignalAction Action, decimal StopDistance, string Reason, decimal? TrailingStop = null)
{
    public static Signal None(string reason = "Không có tín hiệu hợp lệ — đứng ngoài", decimal? trailingStop = null) =>
        new(SignalAction.None, 0, reason, trailingStop);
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
    public static readonly string[] Families = { "MaCross", "Breakout", "TrendFilter", "Flat" };

    public static IStrategy Create(StrategySpec spec, IndicatorCache cache) => spec.Family switch
    {
        "MaCross" => new MaCrossStrategy(spec, cache),
        "Breakout" => new BreakoutStrategy(spec, cache),
        "TrendFilter" => new TrendFilterStrategy(spec, cache),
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
                    { ["fast"] = fast, ["slow"] = slow, ["atr"] = 14, ["atrStop"] = atrStop, ["adxMin"] = 18m, ["breakevenR"] = 1.5m });
        }
        else if (family == "Breakout")
        {
            foreach (var entry in new[] { 24m, 48m, 96m })
            foreach (var exitRatio in new[] { 0.5m })
            foreach (var trend in new[] { 100m, 200m })
            foreach (var atrStop in new[] { 2m, 3m })
                yield return new StrategySpec("Breakout", allowShort, new Dictionary<string, decimal>
                {
                    ["entry"] = entry, ["exit"] = Math.Max(6, Math.Round(entry * exitRatio)),
                    ["trendEma"] = trend, ["atr"] = 14, ["atrStop"] = atrStop,
                    ["volMult"] = 1.1m, ["maxBarAtr"] = 3.0m, ["breakevenR"] = 1.5m,
                });
        }
        else if (family == "TrendFilter")
        {
            foreach (var entry in new[] { 48m, 96m })
            foreach (var trend in new[] { 200m })
            foreach (var slope in new[] { 50m, 100m })
            foreach (var atrStop in new[] { 2.5m, 3m })
                yield return new StrategySpec("TrendFilter", allowShort, new Dictionary<string, decimal>
                {
                    ["entry"] = entry, ["exit"] = Math.Max(12, Math.Round(entry / 2)),
                    ["trendEma"] = trend, ["slope"] = slope, ["atr"] = 14, ["atrStop"] = atrStop,
                    ["adxMin"] = 18m, ["volMult"] = 1.1m, ["maxBarAtr"] = 3.0m, ["breakevenR"] = 1.5m,
                });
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
/// Giao cắt EMA nhanh/chậm có lọc ADX + trailing stop theo ATR.
/// Chỉ vào lệnh tại đúng nến giao cắt khi xu hướng đủ mạnh (ADX >= adxMin);
/// nếu đã bị stop thì đứng ngoài cho tới giao cắt kế tiếp.
/// </summary>
public sealed class MaCrossStrategy : IStrategy
{
    private readonly decimal?[] _fast, _slow, _atr, _adx;
    private readonly decimal _atrStop, _adxMin;
    private readonly IReadOnlyList<Candle> _c;
    public StrategySpec Spec { get; }
    public int Warmup { get; }

    public MaCrossStrategy(StrategySpec spec, IndicatorCache cache)
    {
        Spec = spec;
        _c = cache.Candles;
        int fast = (int)spec.P("fast", 24), slow = (int)spec.P("slow", 168), atr = (int)spec.P("atr", 14);
        if (fast >= slow) throw new ArgumentException("fast phải nhỏ hơn slow");
        _fast = cache.Ema(fast); _slow = cache.Ema(slow); _atr = cache.Atr(atr); _adx = cache.Adx(atr);
        _atrStop = spec.P("atrStop", 2.5m);
        _adxMin = spec.P("adxMin", 0m);
        Warmup = Math.Max(slow, atr * 2) + 2;
    }

    public Signal Evaluate(int i, PositionSide current)
    {
        if (i < 1 || _fast[i] is not { } f || _slow[i] is not { } s || _fast[i - 1] is not { } fp || _slow[i - 1] is not { } sp || _atr[i] is not { } atr)
            return Signal.None("Chưa đủ dữ liệu chỉ báo");
        bool crossUp = f > s && fp <= sp;
        bool crossDown = f < s && fp >= sp;
        bool adxOk = _adxMin <= 0 || (_adx[i] is { } adx && adx >= _adxMin);
        var dist = atr * _atrStop;
        var close = _c[i].Close;

        switch (current)
        {
            case PositionSide.Flat:
                if (crossUp && adxOk) return new Signal(SignalAction.EnterLong, dist, "EMA nhanh cắt lên EMA chậm (xu hướng mạnh)");
                if (crossDown && Spec.AllowShort && adxOk) return new Signal(SignalAction.EnterShort, dist, "EMA nhanh cắt xuống EMA chậm (xu hướng mạnh)");
                return Signal.None();
            case PositionSide.Long:
                if (crossDown) return Spec.AllowShort && adxOk
                    ? new Signal(SignalAction.EnterShort, dist, "Giao cắt xuống — đảo chiều sang Short")
                    : new Signal(SignalAction.Exit, 0, "Giao cắt xuống — thoát Long");
                return Signal.None("Giữ Long", trailingStop: close - dist);
            case PositionSide.Short:
                if (crossUp) return adxOk
                    ? new Signal(SignalAction.EnterLong, dist, "Giao cắt lên — đảo chiều sang Long")
                    : new Signal(SignalAction.Exit, 0, "Giao cắt lên — thoát Short");
                return Signal.None("Giữ Short", trailingStop: close + dist);
        }
        return Signal.None();
    }
}

/// <summary>
/// Breakout theo xu hướng (Donchian + lọc EMA + lọc Volume & biên độ nến chống fakeout).
/// Long khi đóng cửa vượt đỉnh N nến trước, trên EMA xu hướng, thanh khoản đạt ngưỡng và nến chưa giãn quá mức;
/// Short đối xứng. Khi giữ vị thế, dời trailing stop theo kênh thoát M nến (và ATR).
/// </summary>
public sealed class BreakoutStrategy : IStrategy
{
    private readonly decimal?[] _hhEntry, _llEntry, _hhExit, _llExit, _ema, _atr, _volSma;
    private readonly decimal _atrStop, _volMult, _maxBarAtr;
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
        _volSma = cache.VolumeSma(20);
        _atrStop = spec.P("atrStop", 2.5m);
        _volMult = spec.P("volMult", 0m);
        _maxBarAtr = spec.P("maxBarAtr", 0m);
        Warmup = Math.Max(Math.Max(entry, exit), Math.Max(trend, atr)) + 1;
    }

    public Signal Evaluate(int i, PositionSide current)
    {
        if (_hhEntry[i] is not { } hh || _llEntry[i] is not { } ll || _hhExit[i] is not { } hx || _llExit[i] is not { } lx
            || _ema[i] is not { } ema || _atr[i] is not { } atr)
            return Signal.None("Chưa đủ dữ liệu chỉ báo");
        var bar = _c[i];
        var close = bar.Close;
        var dist = atr * _atrStop;

        bool volOk = _volMult <= 0 || _volSma[i] is not { } vs || vs <= 0 || bar.Volume <= 0 || bar.Volume >= vs * _volMult;
        bool rangeOk = _maxBarAtr <= 0 || atr <= 0 || (bar.High - bar.Low) <= atr * _maxBarAtr;
        bool qualityEntry = volOk && rangeOk;

        bool longEntry = close > hh && close > ema && qualityEntry;
        bool shortEntry = Spec.AllowShort && close < ll && close < ema && qualityEntry;

        switch (current)
        {
            case PositionSide.Flat:
                if (longEntry) return new Signal(SignalAction.EnterLong, dist, $"Phá đỉnh {hh:0.##} trên EMA xu hướng");
                if (shortEntry) return new Signal(SignalAction.EnterShort, dist, $"Phá đáy {ll:0.##} dưới EMA xu hướng");
                return Signal.None();
            case PositionSide.Long:
                if (shortEntry) return new Signal(SignalAction.EnterShort, dist, "Phá đáy kênh vào lệnh — đảo chiều Short");
                if (close < lx) return new Signal(SignalAction.Exit, 0, $"Thủng đáy kênh thoát {lx:0.##}");
                return Signal.None("Giữ Long", trailingStop: Math.Max(lx, close - dist));
            case PositionSide.Short:
                if (longEntry) return new Signal(SignalAction.EnterLong, dist, "Phá đỉnh kênh vào lệnh — đảo chiều Long");
                if (close > hx) return new Signal(SignalAction.Exit, 0, $"Vượt đỉnh kênh thoát {hx:0.##}");
                return Signal.None("Giữ Short", trailingStop: Math.Min(hx, close + dist));
        }
        return Signal.None();
    }
}

/// <summary>
/// Breakout + BỘ LỌC XU HƯỚNG (độ dốc EMA + ADX + Volume + chống nến giãn quá mức):
/// - Chỉ vào Long khi EMA đang DỐC LÊN, giá phá đỉnh trên EMA, ADX &amp; Volume xác nhận xung lực.
/// - Chỉ vào Short khi EMA đang DỐC XUỐNG đối xứng.
/// - Khi đã giữ vị thế: KHÔNG thoát non chỉ vì EMA đi ngang ngắn hạn; để cho kênh thoát Donchian
///   và Trailing Stop (kết hợp dời Breakeven) bảo vệ lợi nhuận và nuôi trọn xu hướng.
/// </summary>
public sealed class TrendFilterStrategy : IStrategy
{
    private readonly decimal?[] _hhEntry, _llEntry, _hhExit, _llExit, _ema, _atr, _adx, _volSma;
    private readonly int _slope;
    private readonly decimal _atrStop, _adxMin, _volMult, _maxBarAtr;
    private readonly IReadOnlyList<Candle> _c;
    public StrategySpec Spec { get; }
    public int Warmup { get; }

    public TrendFilterStrategy(StrategySpec spec, IndicatorCache cache)
    {
        Spec = spec;
        _c = cache.Candles;
        int entry = (int)spec.P("entry", 48), exit = (int)spec.P("exit", 24), trend = (int)spec.P("trendEma", 200), atr = (int)spec.P("atr", 14);
        _slope = (int)spec.P("slope", 50);
        _hhEntry = cache.HighestPrior(entry); _llEntry = cache.LowestPrior(entry);
        _hhExit = cache.HighestPrior(exit); _llExit = cache.LowestPrior(exit);
        _ema = cache.Ema(trend); _atr = cache.Atr(atr);
        _adx = cache.Adx(atr); _volSma = cache.VolumeSma(20);
        _atrStop = spec.P("atrStop", 2.5m);
        _adxMin = spec.P("adxMin", 0m);
        _volMult = spec.P("volMult", 0m);
        _maxBarAtr = spec.P("maxBarAtr", 0m);
        Warmup = Math.Max(Math.Max(entry, exit), Math.Max(trend + _slope, atr * 2)) + 1;
    }

    public Signal Evaluate(int i, PositionSide current)
    {
        if (i < _slope || _hhEntry[i] is not { } hh || _llEntry[i] is not { } ll || _hhExit[i] is not { } hx || _llExit[i] is not { } lx
            || _ema[i] is not { } ema || _ema[i - _slope] is not { } emaPrev || _atr[i] is not { } atr)
            return Signal.None("Chưa đủ dữ liệu chỉ báo");
        var bar = _c[i];
        var close = bar.Close;
        var dist = atr * _atrStop;
        bool rising = ema > emaPrev;
        bool falling = ema < emaPrev;

        bool adxOk = _adxMin <= 0 || (_adx[i] is { } adx && adx >= _adxMin);
        bool volOk = _volMult <= 0 || _volSma[i] is not { } vs || vs <= 0 || bar.Volume <= 0 || bar.Volume >= vs * _volMult;
        bool rangeOk = _maxBarAtr <= 0 || atr <= 0 || (bar.High - bar.Low) <= atr * _maxBarAtr;
        bool qualityEntry = adxOk && volOk && rangeOk;

        bool longEntry = close > hh && close > ema && rising && qualityEntry;
        bool shortEntry = Spec.AllowShort && close < ll && close < ema && falling && qualityEntry;

        switch (current)
        {
            case PositionSide.Flat:
                if (longEntry) return new Signal(SignalAction.EnterLong, dist, $"Phá đỉnh {hh:0.##}, EMA dốc lên");
                if (shortEntry) return new Signal(SignalAction.EnterShort, dist, $"Phá đáy {ll:0.##}, EMA dốc xuống");
                return Signal.None();
            case PositionSide.Long:
                if (shortEntry) return new Signal(SignalAction.EnterShort, dist, "Đảo chiều: EMA dốc xuống, phá đáy");
                if (close < lx) return new Signal(SignalAction.Exit, 0, $"Thủng kênh thoát {lx:0.##}");
                return Signal.None("Giữ Long", trailingStop: Math.Max(lx, close - dist));
            case PositionSide.Short:
                if (longEntry) return new Signal(SignalAction.EnterLong, dist, "Đảo chiều: EMA dốc lên, phá đỉnh");
                if (close > hx) return new Signal(SignalAction.Exit, 0, $"Vượt kênh thoát {hx:0.##}");
                return Signal.None("Giữ Short", trailingStop: Math.Min(hx, close + dist));
        }
        return Signal.None();
    }
}

using BinanceBot.Core.Domain;

namespace BinanceBot.Core.Indicators;

/// <summary>
/// Chỉ báo tính trên chuỗi nến đã đóng. Giá trị tại index i chỉ dùng dữ liệu &lt;= i
/// (không nhìn trước). NaN được biểu diễn bằng null.
/// </summary>
public static class Ind
{
    public static decimal?[] Sma(IReadOnlyList<decimal> x, int period)
    {
        var r = new decimal?[x.Count];
        decimal sum = 0;
        for (int i = 0; i < x.Count; i++)
        {
            sum += x[i];
            if (i >= period) sum -= x[i - period];
            if (i >= period - 1) r[i] = sum / period;
        }
        return r;
    }

    public static decimal?[] Ema(IReadOnlyList<decimal> x, int period)
    {
        var r = new decimal?[x.Count];
        if (x.Count < period) return r;
        decimal k = 2m / (period + 1);
        decimal seed = 0;
        for (int i = 0; i < period; i++) seed += x[i];
        decimal ema = seed / period;
        r[period - 1] = ema;
        for (int i = period; i < x.Count; i++)
        {
            ema = x[i] * k + ema * (1 - k);
            r[i] = ema;
        }
        return r;
    }

    /// <summary>ATR kiểu Wilder.</summary>
    public static decimal?[] Atr(IReadOnlyList<Candle> c, int period)
    {
        var r = new decimal?[c.Count];
        if (c.Count <= period) return r;
        var tr = new decimal[c.Count];
        tr[0] = c[0].High - c[0].Low;
        for (int i = 1; i < c.Count; i++)
        {
            var pc = c[i - 1].Close;
            tr[i] = Math.Max(c[i].High - c[i].Low, Math.Max(Math.Abs(c[i].High - pc), Math.Abs(c[i].Low - pc)));
        }
        decimal atr = 0;
        for (int i = 1; i <= period; i++) atr += tr[i];
        atr /= period;
        r[period] = atr;
        for (int i = period + 1; i < c.Count; i++)
        {
            atr = (atr * (period - 1) + tr[i]) / period;
            r[i] = atr;
        }
        return r;
    }

    /// <summary>Đỉnh cao nhất của N nến TRƯỚC nến i (không gồm nến i). O(n) bằng deque đơn điệu.</summary>
    public static decimal?[] HighestPrior(IReadOnlyList<Candle> c, int n) => WindowExtreme(c, n, true);

    /// <summary>Đáy thấp nhất của N nến TRƯỚC nến i (không gồm nến i).</summary>
    public static decimal?[] LowestPrior(IReadOnlyList<Candle> c, int n) => WindowExtreme(c, n, false);

    private static decimal?[] WindowExtreme(IReadOnlyList<Candle> c, int n, bool max)
    {
        var r = new decimal?[c.Count];
        var dq = new LinkedList<int>();
        decimal V(int j) => max ? c[j].High : c[j].Low;
        for (int i = 0; i < c.Count; i++)
        {
            while (dq.Count > 0 && dq.First!.Value < i - n) dq.RemoveFirst();
            // cửa sổ cho nến i là [i-n, i-1]
            if (i >= n) r[i] = V(dq.First!.Value);
            while (dq.Count > 0 && (max ? V(dq.Last!.Value) <= V(i) : V(dq.Last!.Value) >= V(i))) dq.RemoveLast();
            dq.AddLast(i);
        }
        return r;
    }
}

/// <summary>Bộ nhớ đệm chỉ báo trên toàn chuỗi (chỉ báo nhân quả nên không gây look-ahead).</summary>
public sealed class IndicatorCache
{
    private readonly IReadOnlyList<Candle> _c;
    private readonly Dictionary<string, decimal?[]> _cache = new();
    private decimal[]? _closes;

    public IndicatorCache(IReadOnlyList<Candle> candles) => _c = candles;
    public IReadOnlyList<Candle> Candles => _c;
    private decimal[] Closes => _closes ??= _c.Select(x => x.Close).ToArray();

    private decimal?[] Get(string key, Func<decimal?[]> f)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var v)) return v;
        }
        var computed = f();
        lock (_cache) { _cache[key] = computed; }
        return computed;
    }

    public decimal?[] Ema(int p) => Get($"ema{p}", () => Ind.Ema(Closes, p));
    public decimal?[] Sma(int p) => Get($"sma{p}", () => Ind.Sma(Closes, p));
    public decimal?[] Atr(int p) => Get($"atr{p}", () => Ind.Atr(_c, p));
    public decimal?[] HighestPrior(int n) => Get($"hh{n}", () => Ind.HighestPrior(_c, n));
    public decimal?[] LowestPrior(int n) => Get($"ll{n}", () => Ind.LowestPrior(_c, n));
}

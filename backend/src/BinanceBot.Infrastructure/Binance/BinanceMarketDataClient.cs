using System.Text.Json;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;

namespace BinanceBot.Infrastructure.Binance;

/// <summary>Dữ liệu thị trường công khai USDⓈ-M (không cần key).</summary>
public sealed class BinanceMarketDataClient(BinanceHttp http) : IMarketDataClient
{
    private readonly Dictionary<string, SymbolFilters> _filters = new();
    private static KeyValuePair<string, string?> P(string k, string? v) => new(k, v);

    public static long IntervalMs(string interval)
    {
        var n = long.Parse(interval[..^1]);
        return interval[^1] switch
        {
            'm' => n * 60_000, 'h' => n * 3_600_000, 'd' => n * 86_400_000, 'w' => n * 7 * 86_400_000,
            _ => throw new ArgumentException($"Khung nến không hỗ trợ: {interval}"),
        };
    }

    public async Task<IReadOnlyList<Candle>> GetClosedKlinesAsync(string symbol, string interval, int limit, DateTime now, CancellationToken ct = default)
    {
        var arr = await http.PublicGetAsync("/fapi/v1/klines",
            new[] { P("symbol", symbol), P("interval", interval), P("limit", Math.Min(limit + 1, 1500).ToString()) }, ct);
        return ParseKlines(arr).Where(c => c.CloseTime < now).TakeLast(limit).ToList();
    }

    /// <summary>Tải nến theo khoảng thời gian (phân trang). path: /fapi/v1/klines hoặc /fapi/v1/markPriceKlines.</summary>
    public async Task<List<Candle>> GetKlinesRangeAsync(string path, string symbol, string interval, DateTime from, DateTime to,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var all = new List<Candle>();
        var start = J.Ms(from);
        var end = J.Ms(to);
        var step = IntervalMs(interval);
        while (start < end)
        {
            var arr = await http.PublicGetAsync(path, new[]
            {
                P("symbol", symbol), P("interval", interval), P("startTime", start.ToString()), P("endTime", end.ToString()), P("limit", "1500"),
            }, ct);
            var batch = ParseKlines(arr);
            if (batch.Count == 0) break;
            all.AddRange(batch);
            start = J.Ms(batch[^1].OpenTime) + step;
            progress?.Report($"{path} {symbol} {interval}: {all.Count} nến, tới {batch[^1].OpenTime:yyyy-MM-dd}");
            await Task.Delay(120, ct); // tôn trọng giới hạn tốc độ
        }
        return all;
    }

    internal static List<Candle> ParseKlines(JsonElement arr)
    {
        var list = new List<Candle>();
        foreach (var k in arr.EnumerateArray())
            list.Add(new Candle(J.T(k[0].GetInt64()), k.D(1), k.D(2), k.D(3), k.D(4), k.D(5), J.T(k[6].GetInt64())));
        return list;
    }

    public async Task<MarketSnapshot> GetSnapshotAsync(string symbol, CancellationToken ct = default)
    {
        var pi = await http.PublicGetAsync("/fapi/v1/premiumIndex", new[] { P("symbol", symbol) }, ct);
        var tp = await http.PublicGetAsync("/fapi/v1/ticker/price", new[] { P("symbol", symbol) }, ct);
        return new MarketSnapshot(tp.D("price"), pi.D("markPrice"), pi.D("lastFundingRate"), J.T(pi.L("nextFundingTime")), J.T(pi.L("time")));
    }

    public async Task<SymbolFilters> GetSymbolFiltersAsync(string symbol, CancellationToken ct = default)
    {
        if (_filters.TryGetValue(symbol, out var cached)) return cached;
        var info = await http.PublicGetAsync("/fapi/v1/exchangeInfo", null, ct);
        foreach (var s in info.GetProperty("symbols").EnumerateArray())
        {
            if (s.S("symbol") != symbol) continue;
            decimal tick = 0, step = 0, minQty = 0, maxQty = decimal.MaxValue, minNotional = 0;
            foreach (var f in s.GetProperty("filters").EnumerateArray())
            {
                switch (f.S("filterType"))
                {
                    case "PRICE_FILTER": tick = f.D("tickSize"); break;
                    // Lệnh market bị giới hạn bởi MARKET_LOT_SIZE; lấy giới hạn chặt hơn của hai bộ lọc
                    case "LOT_SIZE":
                    case "MARKET_LOT_SIZE":
                        step = Math.Max(step, f.D("stepSize"));
                        minQty = Math.Max(minQty, f.D("minQty"));
                        maxQty = Math.Min(maxQty, f.D("maxQty"));
                        break;
                    case "MIN_NOTIONAL": minNotional = f.D("notional"); break;
                }
            }
            var r = new SymbolFilters(symbol, tick, step, minQty, maxQty, minNotional);
            _filters[symbol] = r;
            return r;
        }
        throw new ExchangeRejectedException(-1121, $"Không tìm thấy symbol {symbol} trên {http.BaseUrl}");
    }

    public async Task<IReadOnlyList<FundingEvent>> GetFundingHistoryAsync(string symbol, DateTime from, DateTime to, CancellationToken ct = default)
    {
        var list = new List<FundingEvent>();
        var start = J.Ms(from);
        var end = J.Ms(to);
        while (start < end)
        {
            var arr = await http.PublicGetAsync("/fapi/v1/fundingRate", new[]
            {
                P("symbol", symbol), P("startTime", start.ToString()), P("endTime", end.ToString()), P("limit", "1000"),
            }, ct);
            int n = 0;
            foreach (var f in arr.EnumerateArray())
            {
                n++;
                var mark = f.D("markPrice");
                list.Add(new FundingEvent(J.T(f.L("fundingTime")), f.D("fundingRate"), mark > 0 ? mark : null));
            }
            if (n < 1000) break;
            start = J.Ms(list[^1].Time) + 1;
            await Task.Delay(120, ct);
        }
        return list;
    }
}

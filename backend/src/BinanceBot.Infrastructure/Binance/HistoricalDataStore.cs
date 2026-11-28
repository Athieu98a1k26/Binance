using System.Globalization;
using System.Text;
using BinanceBot.Core.Backtest;
using BinanceBot.Core.Domain;

namespace BinanceBot.Infrastructure.Binance;

/// <summary>
/// Tải và lưu đệm dữ liệu lịch sử (CSV) để tái lập backtest:
///   {dir}/{SYMBOL}_{interval}_trade.csv, _mark.csv, {SYMBOL}_funding.csv
/// Lần chạy sau chỉ tải phần còn thiếu ở cuối.
/// </summary>
public sealed class HistoricalDataStore(BinanceMarketDataClient md, string dir)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public async Task<MarketSeries> LoadOrDownloadAsync(string symbol, string interval, DateTime from, DateTime to,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dir);
        var trade = await SyncKlinesAsync("/fapi/v1/klines", Path.Combine(dir, $"{symbol}_{interval}_trade.csv"), symbol, interval, from, to, progress, ct);
        var mark = await SyncKlinesAsync("/fapi/v1/markPriceKlines", Path.Combine(dir, $"{symbol}_{interval}_mark.csv"), symbol, interval, from, to, progress, ct);
        var funding = await SyncFundingAsync(Path.Combine(dir, $"{symbol}_funding.csv"), symbol, from, to, progress, ct);
        // chỉ giữ nến đã đóng trong khoảng
        trade = trade.Where(c => c.OpenTime >= from && c.CloseTime < to).ToList();
        return new MarketSeries(trade, mark, funding.Where(f => f.Time >= from && f.Time < to).ToList());
    }

    /// <summary>Chỉ đọc từ đệm (không mạng) — dùng để tái lập chính xác một lần chạy.</summary>
    public MarketSeries LoadCached(string symbol, string interval, DateTime? from = null, DateTime? to = null)
    {
        var trade = ReadCandles(Path.Combine(dir, $"{symbol}_{interval}_trade.csv"));
        var mark = ReadCandles(Path.Combine(dir, $"{symbol}_{interval}_mark.csv"));
        var funding = ReadFunding(Path.Combine(dir, $"{symbol}_funding.csv"));
        if (trade.Count == 0) throw new FileNotFoundException($"Chưa có dữ liệu đệm trong {dir}. Chạy lệnh download trước.");
        var f = from ?? DateTime.MinValue; var t = to ?? DateTime.MaxValue;
        return new MarketSeries(trade.Where(c => c.OpenTime >= f && c.CloseTime < t).ToList(), mark,
            funding.Where(x => x.Time >= f && x.Time < t).ToList());
    }

    private async Task<List<Candle>> SyncKlinesAsync(string path, string file, string symbol, string interval, DateTime from, DateTime to,
        IProgress<string>? progress, CancellationToken ct)
    {
        var existing = ReadCandles(file);
        var step = TimeSpan.FromMilliseconds(BinanceMarketDataClient.IntervalMs(interval));
        if (existing.Count == 0 || existing[0].OpenTime > from)
        {
            existing = await md.GetKlinesRangeAsync(path, symbol, interval, from, to, progress, ct);
        }
        else if (existing[^1].OpenTime + step < to)
        {
            var more = await md.GetKlinesRangeAsync(path, symbol, interval, existing[^1].OpenTime + step, to, progress, ct);
            existing.AddRange(more.Where(m => m.OpenTime > existing[^1].OpenTime));
        }
        WriteCandles(file, existing);
        return existing;
    }

    private async Task<List<FundingEvent>> SyncFundingAsync(string file, string symbol, DateTime from, DateTime to, IProgress<string>? progress, CancellationToken ct)
    {
        var existing = ReadFunding(file);
        if (existing.Count == 0 || existing[0].Time > from.AddHours(8))
            existing = (await md.GetFundingHistoryAsync(symbol, from, to, ct)).ToList();
        else
        {
            var more = await md.GetFundingHistoryAsync(symbol, existing[^1].Time.AddSeconds(1), to, ct);
            existing.AddRange(more.Where(m => m.Time > existing[^1].Time));
        }
        progress?.Report($"Funding {symbol}: {existing.Count} mốc");
        var sb = new StringBuilder("time,rate,mark\n");
        foreach (var f in existing) sb.Append(Inv, $"{f.Time:O},{f.Rate},{f.MarkPrice}\n");
        File.WriteAllText(file, sb.ToString());
        return existing;
    }

    private static List<Candle> ReadCandles(string file)
    {
        if (!File.Exists(file)) return new();
        return File.ReadLines(file).Skip(1).Where(l => l.Length > 0).Select(l =>
        {
            var p = l.Split(',');
            return new Candle(DateTime.Parse(p[0], Inv, DateTimeStyles.RoundtripKind), decimal.Parse(p[1], Inv), decimal.Parse(p[2], Inv),
                decimal.Parse(p[3], Inv), decimal.Parse(p[4], Inv), decimal.Parse(p[5], Inv), DateTime.Parse(p[6], Inv, DateTimeStyles.RoundtripKind));
        }).OrderBy(c => c.OpenTime).ToList();
    }

    private static void WriteCandles(string file, List<Candle> c)
    {
        var sb = new StringBuilder("open_time,open,high,low,close,volume,close_time\n");
        foreach (var x in c) sb.Append(Inv, $"{x.OpenTime:O},{x.Open},{x.High},{x.Low},{x.Close},{x.Volume},{x.CloseTime:O}\n");
        File.WriteAllText(file, sb.ToString());
    }

    private static List<FundingEvent> ReadFunding(string file)
    {
        if (!File.Exists(file)) return new();
        return File.ReadLines(file).Skip(1).Where(l => l.Length > 0).Select(l =>
        {
            var p = l.Split(',');
            return new FundingEvent(DateTime.Parse(p[0], Inv, DateTimeStyles.RoundtripKind), decimal.Parse(p[1], Inv),
                p.Length > 2 && p[2].Length > 0 ? decimal.Parse(p[2], Inv) : null);
        }).OrderBy(f => f.Time).ToList();
    }
}

/// <summary>
/// Lấy nến 1m (giá hợp đồng + mark) cho đúng những giờ mơ hồ, có đệm file. Dùng trong nghiên cứu (đồng bộ).
/// </summary>
public sealed class BinanceIntrabarProvider(BinanceMarketDataClient md, string symbol, string cacheDir) : IIntrabarProvider
{
    private readonly Dictionary<DateTime, IReadOnlyList<(Candle, Candle)>> _mem = new();
    private readonly object _lock = new();

    public IReadOnlyList<(Candle Trade, Candle Mark)>? GetMinuteBars(DateTime barOpen, DateTime barClose)
    {
        lock (_lock)
        {
            if (_mem.TryGetValue(barOpen, out var hit)) return hit;
            var file = Path.Combine(cacheDir, "intrabar", $"{symbol}_{barOpen:yyyyMMddHH}.csv");
            List<Candle> trade, mark;
            try
            {
                if (File.Exists(file))
                {
                    var lines = File.ReadAllLines(file).Skip(1).Select(l => l.Split(',')).ToList();
                    var inv = CultureInfo.InvariantCulture;
                    Candle Row(string[] p, int o) => new(DateTime.Parse(p[0], inv, DateTimeStyles.RoundtripKind),
                        decimal.Parse(p[o], inv), decimal.Parse(p[o + 1], inv), decimal.Parse(p[o + 2], inv), decimal.Parse(p[o + 3], inv), 0, DateTime.Parse(p[0], inv, DateTimeStyles.RoundtripKind).AddMinutes(1));
                    trade = lines.Select(p => Row(p, 1)).ToList();
                    mark = lines.Select(p => Row(p, 5)).ToList();
                }
                else
                {
                    trade = md.GetKlinesRangeAsync("/fapi/v1/klines", symbol, "1m", barOpen, barClose).GetAwaiter().GetResult();
                    mark = md.GetKlinesRangeAsync("/fapi/v1/markPriceKlines", symbol, "1m", barOpen, barClose).GetAwaiter().GetResult();
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var markBy = mark.ToDictionary(m => m.OpenTime);
                    var sb = new StringBuilder("time,o,h,l,c,mo,mh,ml,mc\n");
                    foreach (var t in trade)
                    {
                        var m = markBy.GetValueOrDefault(t.OpenTime) ?? t;
                        sb.Append(CultureInfo.InvariantCulture, $"{t.OpenTime:O},{t.Open},{t.High},{t.Low},{t.Close},{m.Open},{m.High},{m.Low},{m.Close}\n");
                    }
                    File.WriteAllText(file, sb.ToString());
                }
            }
            catch (Exception)
            {
                return null; // không có dữ liệu chi tiết → engine dùng giả định bất lợi
            }
            var markMap = mark.ToDictionary(m => m.OpenTime);
            IReadOnlyList<(Candle, Candle)> res = trade.Select(t => (t, markMap.GetValueOrDefault(t.OpenTime) ?? t)).ToList();
            _mem[barOpen] = res;
            return res;
        }
    }
}

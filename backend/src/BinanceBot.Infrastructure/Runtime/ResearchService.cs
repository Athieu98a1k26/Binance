using BinanceBot.Core.Execution;
using BinanceBot.Core.Research;
using BinanceBot.Infrastructure.Binance;
using BinanceBot.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Infrastructure.Runtime;

/// <summary>
/// Chạy quy trình NGHIÊN CỨU (walk-forward dò tham số + holdout kiểm chứng) ở chế độ nền, lưu báo cáo.
/// Đây là cách "fix" backtest đơn hay lỗ: tự dò nhiều bộ tham số, chọn bộ tốt nhất (đạt tiêu chí ngoài mẫu),
/// rồi chốt — thay vì một bộ tham số cố định.
/// </summary>
public sealed class ResearchService(
    IMarketDataClient md,
    ReportStore reports,
    IHoldoutLedger ledger,
    IConfiguration config,
    ILogger<ResearchService> log)
{
    private int _running;
    public string Status { get; private set; } = "Chưa chạy lần nào.";
    public bool IsRunning => Volatile.Read(ref _running) == 1;
    public string? CurrentSymbol { get; private set; }

    public bool TryStart(string symbol, DateTime from, DateTime to)
    {
        symbol = symbol.ToUpperInvariant();
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return false;
        CurrentSymbol = symbol;
        Status = $"Đang tải dữ liệu {symbol}...";
        _ = Task.Run(async () =>
        {
            try
            {
                var dir = config["Data:Dir"] ?? "data";
                if (!Path.IsPathRooted(dir)) dir = Path.Combine(AppContext.BaseDirectory, dir);
                var concrete = (BinanceMarketDataClient)md;
                var store = new HistoricalDataStore(concrete, dir);
                var series = await store.LoadOrDownloadAsync(symbol, "1h", from, to);
                Status = $"Đang nghiên cứu {symbol} ({series.Candles.Count} nến)...";
                var intrabar = new BinanceIntrabarProvider(concrete, symbol, dir);
                var cfg = new ResearchConfig { Symbol = symbol, Interval = "1h" };
                var runner = new ResearchRunner(cfg, ledger, intrabar);
                var report = runner.Run(series);
                await reports.SaveAsync(report);
                Status = $"Xong {symbol}: {report.Verdict.Message}";
                log.LogInformation("Research {Symbol} xong: {Verdict}", symbol, report.Verdict.Message);
            }
            catch (HoldoutAlreadyOpenedException e)
            {
                Status = "Holdout đã mở với cấu hình trước — đổi khoảng thời gian để nghiên cứu lại. " + e.Message;
            }
            catch (Exception e)
            {
                Status = "Lỗi: " + e.Message;
                log.LogError(e, "Research {Symbol} thất bại", symbol);
            }
            finally { Interlocked.Exchange(ref _running, 0); }
        });
        return true;
    }
}

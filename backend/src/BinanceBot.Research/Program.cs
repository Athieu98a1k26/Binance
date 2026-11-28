using System.Globalization;
using BinanceBot.Core.Backtest;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Research;
using BinanceBot.Core.Strategies;
using BinanceBot.Infrastructure.Binance;

// ======================================================================================
// Công cụ dòng lệnh: tải NẾN THẬT (API công khai, không cần key) và chạy backtest / nghiên cứu
// trên dữ liệu nến. Không gửi lệnh, không kết nối tài khoản.
//
//   download  --symbol BTCUSDT --interval 1h --from 2019-09-01 --to 2025-11-01 [--dir data]
//   backtest  --symbol BTCUSDT --interval 1h --from .. --to .. [--family Breakout] [--short] [--dir data]
//   research  --symbol BTCUSDT --interval 1h --from .. --to .. [--dir data] [--ledger data/holdout.json]
// ======================================================================================

var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
var opt = ParseOptions(args);
string Sym() => opt.GetValueOrDefault("symbol", "BTCUSDT");
string Itv() => opt.GetValueOrDefault("interval", "1h");
string Dir() => opt.GetValueOrDefault("dir", "data");
DateTime From() => ParseDate(opt.GetValueOrDefault("from", "2019-09-01"));
DateTime To() => ParseDate(opt.GetValueOrDefault("to", DateTime.UtcNow.ToString("yyyy-MM-dd")));

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
var baseUrl = opt.GetValueOrDefault("baseurl", "https://fapi.binance.com");
var md = new BinanceMarketDataClient(new BinanceHttp(http, baseUrl));
var progress = new Progress<string>(m => Console.WriteLine("  " + m));

try
{
    switch (cmd)
    {
        case "download":
        {
            var store = new HistoricalDataStore(md, Dir());
            Console.WriteLine($"Tải {Sym()} {Itv()} {From():yyyy-MM-dd} → {To():yyyy-MM-dd} vào {Dir()}/ ...");
            var s = await store.LoadOrDownloadAsync(Sym(), Itv(), From(), To(), progress);
            Console.WriteLine($"Xong: {s.Candles.Count} nến, {s.Funding.Count} mốc funding, mark={(s.HasMarkData ? "có" : "KHÔNG")}.");
            break;
        }
        case "backtest":
        {
            var store = new HistoricalDataStore(md, Dir());
            var series = await store.LoadOrDownloadAsync(Sym(), Itv(), From(), To(), progress);
            var family = opt.GetValueOrDefault("family", "Breakout");
            var allowShort = opt.ContainsKey("short") || opt.GetValueOrDefault("short", "true") == "true";
            var spec = StrategyFactory.Grid(family, allowShort).First();
            if (opt.TryGetValue("params", out var pjson)) spec = spec with { Params = ParseParams(pjson) };
            var filters = SymbolFilters.BtcUsdtDefault;
            try { filters = await md.GetSymbolFiltersAsync(Sym()); } catch { /* dùng mặc định */ }
            var cfg = new BacktestConfig(spec, new CostModel(), new RiskSettings(), filters, MaintenanceTiers.BtcUsdtDefault, 10_000m);
            var r = BacktestEngine.Run(series, 0, series.Candles.Count, cfg);
            PrintBacktest(r, series);
            break;
        }
        case "diag":
        {
            var store = new HistoricalDataStore(md, Dir());
            var series = await store.LoadOrDownloadAsync(Sym(), Itv(), From(), To(), progress);
            var family = opt.GetValueOrDefault("family", "Breakout");
            var allowShort = opt.ContainsKey("short") || opt.GetValueOrDefault("short", "true") == "true";
            var spec = StrategyFactory.Grid(family, allowShort).First();
            if (opt.TryGetValue("params", out var pjson)) spec = spec with { Params = ParseParams(pjson) };
            var filters = SymbolFilters.BtcUsdtDefault;
            try { filters = await md.GetSymbolFiltersAsync(Sym()); } catch { }
            var cfg = new BacktestConfig(spec, new CostModel(), new RiskSettings(), filters, MaintenanceTiers.BtcUsdtDefault, 10_000m);
            var r = BacktestEngine.Run(series, 0, series.Candles.Count, cfg);
            PrintBacktest(r, series);
            PrintLossAnalysis(r);
            break;
        }
        case "research":
        {
            var store = new HistoricalDataStore(md, Dir());
            var series = await store.LoadOrDownloadAsync(Sym(), Itv(), From(), To(), progress);
            var ledgerPath = opt.GetValueOrDefault("ledger", System.IO.Path.Combine(Dir(), "holdout.json"));
            var ledger = new FileHoldoutLedger(ledgerPath);
            var intrabar = new BinanceIntrabarProvider(md, Sym(), Dir());
            var cfg = new ResearchConfig { Symbol = Sym(), Interval = Itv() };
            var runner = new ResearchRunner(cfg, ledger, intrabar);
            runner.Progress += m => Console.WriteLine("  " + m);
            var report = runner.Run(series);
            PrintResearch(report);
            break;
        }
        default:
            Console.WriteLine("Lệnh: download | backtest | research");
            Console.WriteLine("Ví dụ: dotnet run --project src/BinanceBot.Research -- research --from 2019-09-01 --to 2025-11-01");
            break;
    }
}
catch (HoldoutAlreadyOpenedException e)
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine("[HOLDOUT] " + e.Message);
    Console.ResetColor();
    Environment.ExitCode = 2;
}
catch (Exception e)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine("[LỖI] " + e.Message);
    Console.ResetColor();
    Environment.ExitCode = 1;
}

return;

// ---------------------------------------------------------------------------- helpers

static Dictionary<string, string> ParseOptions(string[] args)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 1; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--")) continue;
        var key = args[i][2..];
        if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) { d[key] = args[++i]; }
        else d[key] = "true";
    }
    return d;
}

static DateTime ParseDate(string s) =>
    DateTime.SpecifyKind(DateTime.Parse(s, CultureInfo.InvariantCulture), DateTimeKind.Utc);

static Dictionary<string, decimal> ParseParams(string s)
{
    var d = new Dictionary<string, decimal>();
    foreach (var pair in s.Split(',', StringSplitOptions.RemoveEmptyEntries))
    {
        var kv = pair.Split('=');
        if (kv.Length == 2 && decimal.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            d[kv[0].Trim()] = v;
    }
    return d;
}

static void PrintBacktest(BacktestResult r, MarketSeries series)
{
    Console.WriteLine();
    Console.WriteLine($"=== {r.Strategy} ===");
    Console.WriteLine($"Thời gian: {r.From:yyyy-MM-dd} → {r.To:yyyy-MM-dd} ({series.Candles.Count} nến, mark={(series.HasMarkData ? "có" : "KHÔNG")})");
    Console.WriteLine($"Vốn: {r.InitialEquity:0.##} → {r.FinalEquity:0.##}  | PnL ròng {r.NetPnl:+0.##;-0.##;0} ({r.NetReturnPct:0.##}%)");
    Console.WriteLine($"Drawdown tối đa: {r.MaxDrawdownPct:0.##}%  | Giao dịch: {r.Trades}  | Thắng: {r.WinRate:P0}  | PF: {r.ProfitFactor:0.##}");
    Console.WriteLine($"Long: {r.Long.Trades} lệnh, PnL {r.Long.NetPnl:0.##}  | Short: {r.Short.Trades} lệnh, PnL {r.Short.NetPnl:0.##}");
    Console.WriteLine($"Phí: {r.TotalFees:0.##}  | Funding: {r.TotalFunding:0.##}  | Trượt giá+spread: {r.TotalSlippageAndSpread:0.##}  | Thanh lý: {r.Liquidations}");
    Console.WriteLine($"Nến mơ hồ: {r.AmbiguousBars} (phân định bằng 1m: {r.AmbiguousResolvedByLowerTimeframe})");
}

static void PrintLossAnalysis(BinanceBot.Core.Backtest.BacktestResult r)
{
    var t = r.TradeList;
    if (t.Count == 0) { Console.WriteLine("Không có lệnh để phân tích."); return; }
    var wins = t.Where(x => x.NetPnl > 0).ToList();
    var losses = t.Where(x => x.NetPnl <= 0).ToList();
    Console.WriteLine();
    Console.WriteLine("===== PHÂN TÍCH NGUYÊN NHÂN THUA =====");
    Console.WriteLine($"Tổng {t.Count} lệnh | thắng {wins.Count} ({(t.Count > 0 ? (decimal)wins.Count / t.Count : 0):P0}) | thua {losses.Count}");
    Console.WriteLine($"Lãi TB/lệnh thắng: {(wins.Count > 0 ? wins.Average(x => x.NetPnl) : 0):0.##}  |  Lỗ TB/lệnh thua: {(losses.Count > 0 ? losses.Average(x => x.NetPnl) : 0):0.##}");
    var payoff = losses.Count > 0 && losses.Average(x => x.NetPnl) != 0 && wins.Count > 0
        ? Math.Abs(wins.Average(x => x.NetPnl) / losses.Average(x => x.NetPnl)) : 0;
    Console.WriteLine($"Tỷ lệ lãi/lỗ trung bình (payoff): {payoff:0.##}");
    Console.WriteLine();
    Console.WriteLine("-- Theo LÝ DO THOÁT (PnL ròng | số lệnh | thắng) --");
    foreach (var g in t.GroupBy(x => x.ExitReason).OrderBy(g => g.Sum(x => x.NetPnl)))
        Console.WriteLine($"  {g.Key,-12}: {g.Sum(x => x.NetPnl),10:0.##} | {g.Count(),4} lệnh | thắng {g.Count(x => x.NetPnl > 0)}");
    Console.WriteLine();
    Console.WriteLine("-- Theo CHIỀU --");
    foreach (var g in t.GroupBy(x => x.Side))
        Console.WriteLine($"  {g.Key,-6}: {g.Sum(x => x.NetPnl),10:0.##} | {g.Count(),4} lệnh | thắng {(g.Any() ? (decimal)g.Count(x => x.NetPnl > 0) / g.Count() : 0):P0}");
    Console.WriteLine();
    decimal fees = t.Sum(x => x.Fees), fund = t.Sum(x => x.Funding), slip = t.Sum(x => x.SlippageCost);
    Console.WriteLine($"-- CHI PHÍ: phí {fees:0.##} (trừ thẳng) | funding {fund:0.##} | trượt giá {slip:0.##} (đã nằm trong giá khớp) --");
    Console.WriteLine();
    Console.WriteLine("-- 5 lệnh LỖ NẶNG nhất --");
    foreach (var x in t.OrderBy(x => x.NetPnl).Take(5))
        Console.WriteLine($"  {x.Side,-5} {x.EntryTime:yyyy-MM-dd}→{x.ExitTime:yyyy-MM-dd} [{x.ExitReason}] {x.NetPnl:0.##}");
}

static void PrintResearch(ResearchReport rep)
{
    Console.WriteLine();
    Console.WriteLine("================= BÁO CÁO NGHIÊN CỨU =================");
    Console.WriteLine($"{rep.Symbol} {rep.Interval} | {rep.DataFrom:yyyy-MM-dd} → {rep.DataTo:yyyy-MM-dd} ({rep.Bars} nến)");
    Console.WriteLine($"Holdout: {rep.HoldoutFrom:yyyy-MM-dd} → {rep.HoldoutTo:yyyy-MM-dd} | Hash chốt: {rep.PreRegistrationHash}");
    Console.WriteLine();
    foreach (var c in rep.Candidates)
    {
        if (c.Holdout is null) { Console.WriteLine($"- {c.Name}: (đối chứng)"); continue; }
        var h = c.Holdout;
        Console.WriteLine($"- {c.Name} [{(c.Passed ? "ĐẠT" : "chưa")}] holdout: {h.NetReturnPct:0.##}% | DD {h.MaxDrawdownPct:0.##}% | {h.Trades} lệnh | PF {h.ProfitFactor:0.##} | thanh lý {h.Liquidations}");
        foreach (var chk in c.Checks)
            Console.WriteLine($"    {(chk.Passed ? "✓" : "✗")} {chk.Name}: {chk.Detail}");
    }
    Console.WriteLine();
    Console.ForegroundColor = rep.Verdict.Passed ? ConsoleColor.Green : ConsoleColor.Yellow;
    Console.WriteLine("KẾT LUẬN: " + rep.Verdict.Message);
    Console.ResetColor();
    if (rep.Verdict.Selected is { } sel) Console.WriteLine("Chiến lược đề xuất: " + sel.Describe());
    Console.WriteLine();
    Console.WriteLine("Giả định:");
    foreach (var a in rep.Assumptions) Console.WriteLine("  • " + a);
}

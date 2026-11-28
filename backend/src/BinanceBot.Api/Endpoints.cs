using System.Net;
using BinanceBot.Core.Backtest;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Infrastructure.Binance;
using BinanceBot.Infrastructure.Persistence;
using BinanceBot.Infrastructure.Runtime;

namespace BinanceBot.Api;

public static class Endpoints
{
    public static void MapBotEndpoints(this WebApplication app)
    {
        // -------- Sức khỏe (cho deploy / giám sát) --------
        app.MapGet("/health/live", () => Results.Ok(new { status = "alive" }));
        app.MapGet("/health/ready", (BotHealth h) =>
        {
            var body = new { ready = h.IsReady(), started = h.Started, lastCycle = h.LastCycleUtc, lastError = h.LastError };
            return h.IsReady() ? Results.Ok(body) : Results.Json(body, statusCode: 503);
        });

        // -------- Dashboard (đa-coin) --------
        app.MapGet("/api/dashboard", async (EfBotStateStore store, BotHealth h, TradingSettings s, BotSymbolList syms, CancellationToken ct) =>
        {
            var coins = new List<object>();
            decimal totEquity = 0, totWallet = 0, totToday = 0, totNet = 0;
            int openPos = 0;
            foreach (var sym in syms.Symbols)
            {
                var snap = await store.GetSnapshotAsync(s.Mode, sym, ct);
                var control = await store.GetControlAsync(s.Mode, sym, ct);
                if (snap is not null)
                {
                    totEquity += snap.Equity; totWallet += snap.WalletBalance;
                    totToday += snap.TodayNetPnl; totNet += snap.TotalNetPnl;
                    if (snap.PositionSide != BinanceBot.Core.Domain.PositionSide.Flat) openPos++;
                }
                coins.Add(new { symbol = sym, snapshot = snap, control });
            }
            // Chế độ danh mục: cộng thêm tiền mặt trong túi chung (__CASH__)
            decimal cash = 0; string? activeNote = null;
            if (syms.Portfolio)
            {
                var cashSnap = await store.GetSnapshotAsync(s.Mode, "__CASH__", ct);
                if (cashSnap is not null) { cash = cashSnap.Equity; totEquity += cash; totWallet += cash; activeNote = cashSnap.LastSignal; }
            }
            return Results.Ok(new
            {
                mode = s.Mode.ToString(),
                interval = s.Interval,
                strategy = s.Strategy.Describe(),
                symbols = syms.Symbols,
                portfolio = syms.Portfolio,
                aggregate = new { totalEquity = totEquity, totalWallet = totWallet, todayNetPnl = totToday, totalNetPnl = totNet, openPositions = openPos, coins = syms.Symbols.Count, cash, active = activeNote },
                coins,
                health = new { ready = h.IsReady(), started = h.Started, lastCycle = h.LastCycleUtc, lastError = h.LastError, loopSeconds = h.LoopSeconds },
            });
        });

        app.MapGet("/api/events", async (EfBotStateStore store, TradingSettings s, string? symbol, int? limit, CancellationToken ct) =>
        {
            var events = await store.GetEventsAsync(s.Mode, symbol, Math.Clamp(limit ?? 100, 1, 500), ct);
            return Results.Ok(events);
        });

        app.MapGet("/api/settings", (TradingSettings s, BotSymbolList syms) => Results.Ok(new
        {
            mode = s.Mode.ToString(),
            symbols = syms.Symbols,
            interval = s.Interval,
            loopSeconds = s.LoopSeconds,
            paperInitialBalance = s.PaperInitialBalance,
            strategy = s.Strategy.Describe(),
            risk = s.Risk,
            costs = s.Costs,
        }));

        // -------- Điều khiển (cần admin token) --------
        var control = app.MapGroup("/api/control");

        // Mỗi lệnh điều khiển áp cho TẤT CẢ symbol (hoặc một symbol nếu truyền ?symbol=).
        static async Task ForEach(EfBotStateStore store, TradingSettings s, BotSymbolList syms, string? symbol, Func<BotControl, Task> act, CancellationToken ct)
        {
            foreach (var sym in syms.Symbols)
            {
                if (!string.IsNullOrEmpty(symbol) && !string.Equals(sym, symbol, StringComparison.OrdinalIgnoreCase)) continue;
                var c = await store.GetControlAsync(s.Mode, sym, ct);
                await act(c);
                await store.SaveControlAsync(c, ct);
            }
        }

        control.MapPost("/pause", async (HttpContext ctx, IConfiguration cfg, EfBotStateStore store, TradingSettings s, BotSymbolList syms, INotifier n, PauseRequest? body, string? symbol, CancellationToken ct) =>
        {
            if (AdminAuth.Check(ctx, cfg) is { } deny) return deny;
            var reason = string.IsNullOrWhiteSpace(body?.Reason) ? "Người vận hành tạm dừng" : body!.Reason!;
            await ForEach(store, s, syms, symbol, c => { c.EntriesPaused = true; c.PauseReason = reason; return Task.CompletedTask; }, ct);
            await n.NotifyAsync(s.Mode, AlertKind.Info, $"⏸️ Đã TẠM DỪNG mở vị thế mới ({symbol ?? "tất cả"}): {reason}", ct);
            return Results.Ok(new { ok = true });
        });

        control.MapPost("/resume", async (HttpContext ctx, IConfiguration cfg, EfBotStateStore store, TradingSettings s, BotSymbolList syms, INotifier n, string? symbol, CancellationToken ct) =>
        {
            if (AdminAuth.Check(ctx, cfg) is { } deny) return deny;
            await ForEach(store, s, syms, symbol, c => { c.EntriesPaused = false; c.PauseReason = null; return Task.CompletedTask; }, ct);
            await n.NotifyAsync(s.Mode, AlertKind.Info, $"▶️ Đã TIẾP TỤC mở vị thế mới ({symbol ?? "tất cả"}).", ct);
            return Results.Ok(new { ok = true });
        });

        control.MapPost("/reset-stop-lock", async (HttpContext ctx, IConfiguration cfg, EfBotStateStore store, TradingSettings s, BotSymbolList syms, INotifier n, string? symbol, CancellationToken ct) =>
        {
            if (AdminAuth.Check(ctx, cfg) is { } deny) return deny;
            await ForEach(store, s, syms, symbol, c => { c.StopFailureLock = false; c.StopFailureReason = null; return Task.CompletedTask; }, ct);
            await n.NotifyAsync(s.Mode, AlertKind.Info, $"🔓 Đã gỡ KHÓA stop ({symbol ?? "tất cả"}).", ct);
            return Results.Ok(new { ok = true });
        });

        control.MapPost("/reset-drawdown-lock", async (HttpContext ctx, IConfiguration cfg, EfBotStateStore store, TradingSettings s, BotSymbolList syms, INotifier n, string? symbol, CancellationToken ct) =>
        {
            if (AdminAuth.Check(ctx, cfg) is { } deny) return deny;
            await ForEach(store, s, syms, symbol, c => { c.DrawdownLock = false; return Task.CompletedTask; }, ct);
            await n.NotifyAsync(s.Mode, AlertKind.Info, $"🔓 Đã gỡ KHÓA drawdown ({symbol ?? "tất cả"}).", ct);
            return Results.Ok(new { ok = true });
        });

        // -------- Backtest (nến thật tải về, cần admin token) --------
        app.MapPost("/api/backtest", async (HttpContext ctx, IConfiguration cfg, IMarketDataClient md, TradingSettings s, BacktestRequest req, CancellationToken ct) =>
        {
            if (AdminAuth.Check(ctx, cfg) is { } deny) return deny;
            if (req.From == default || req.To == default || req.To <= req.From)
                return Results.BadRequest(new { error = "Cần From < To (UTC)." });
            if (req.To - req.From > TimeSpan.FromDays(366 * 6))
                return Results.BadRequest(new { error = "Khoảng thời gian tối đa 6 năm." });

            var symbol = string.IsNullOrWhiteSpace(req.Symbol) ? s.Symbol : req.Symbol!;
            var interval = string.IsNullOrWhiteSpace(req.Interval) ? s.Interval : req.Interval!;
            var family = string.IsNullOrWhiteSpace(req.Family) ? s.Strategy.Family : req.Family!;
            var allowShort = req.AllowShort ?? s.Strategy.AllowShort;
            var ps = req.Params is { Count: > 0 } ? req.Params : (Dictionary<string, decimal>)s.Strategy.Params.ToDictionary(k => k.Key, v => v.Value);
            var spec = new StrategySpec(family, allowShort, ps);

            var filters = await md.GetSymbolFiltersAsync(symbol, ct);
            var dataDir = cfg["Data:Dir"] ?? "data";
            if (!System.IO.Path.IsPathRooted(dataDir)) dataDir = System.IO.Path.Combine(AppContext.BaseDirectory, dataDir);
            var store = new HistoricalDataStore((BinanceMarketDataClient)md, dataDir);
            var series = await store.LoadOrDownloadAsync(symbol, interval, req.From, req.To, null, ct);
            if (series.Candles.Count < 50)
                return Results.BadRequest(new { error = $"Không đủ nến ({series.Candles.Count}) trong khoảng này." });

            var initial = req.InitialEquity ?? s.PaperInitialBalance;
            var bt = new BacktestConfig(spec, s.Costs, s.Risk, filters, MaintenanceTiers.BtcUsdtDefault, initial);
            var r = BacktestEngine.Run(series, 0, series.Candles.Count, bt);
            return Results.Ok(new
            {
                strategy = r.Strategy, from = r.From, to = r.To, bars = series.Candles.Count,
                initialEquity = r.InitialEquity, finalEquity = r.FinalEquity, netPnl = r.NetPnl, netReturnPct = r.NetReturnPct,
                maxDrawdownPct = r.MaxDrawdownPct, trades = r.Trades, winRate = r.WinRate, profitFactor = r.ProfitFactor,
                liquidations = r.Liquidations, totalFees = r.TotalFees, totalFunding = r.TotalFunding,
                @long = r.Long, @short = r.Short, hasMarkData = series.HasMarkData,
                ambiguousBars = r.AmbiguousBars, ambiguousResolved = r.AmbiguousResolvedByLowerTimeframe,
            });
        });

        // -------- Trạng thái Telegram (đã cấu hình trên server chưa — che bớt) --------
        app.MapGet("/api/telegram/status", (IConfiguration cfg) =>
        {
            var token = cfg["Telegram:BotToken"] ?? "";
            var chat = cfg["Telegram:ChatId"] ?? "";
            var enabled = cfg.GetValue("Telegram:Enabled", true) && token.Length > 0 && chat.Length > 0;
            string chatMask = chat.Length >= 4 ? new string('•', Math.Min(6, Math.Max(0, chat.Length - 4))) + chat[^4..] : (chat.Length > 0 ? "••••" : "");
            string tokenMask = token.Length >= 4 ? token[..Math.Min(6, token.Length)] + "•••" : (token.Length > 0 ? "•••" : "");
            return Results.Ok(new { enabled, hasToken = token.Length > 0, hasChat = chat.Length > 0, chat = chatMask, token = tokenMask });
        });

        // -------- Test Telegram (cần admin token) --------
        app.MapPost("/api/telegram/test", async (HttpContext ctx, IConfiguration cfg, TelegramNotifier tg, TelegramTestRequest? body, CancellationToken ct) =>
        {
            if (AdminAuth.Check(ctx, cfg) is { } deny) return deny;
            var (ok, detail) = await tg.SendTestAsync(body?.BotToken, body?.ChatId, ct);
            return Results.Ok(new { ok, detail });
        });

        // -------- Nghiên cứu (walk-forward + holdout) chạy nền --------
        app.MapPost("/api/research/run", (HttpContext ctx, IConfiguration cfg, ResearchService rs, TradingSettings s, ResearchRunRequest? body) =>
        {
            if (AdminAuth.Check(ctx, cfg) is { } deny) return deny;
            var symbol = string.IsNullOrWhiteSpace(body?.Symbol) ? s.Symbol : body!.Symbol!;
            var from = body?.From ?? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var to = body?.To ?? DateTime.UtcNow;
            var started = rs.TryStart(symbol, from, to);
            return Results.Ok(new { started, running = rs.IsRunning, status = rs.Status, symbol = rs.CurrentSymbol });
        });

        app.MapGet("/api/research/status", (ResearchService rs) =>
            Results.Ok(new { running = rs.IsRunning, status = rs.Status, symbol = rs.CurrentSymbol }));

        app.MapGet("/api/research/latest", async (ReportStore reports, string symbol, CancellationToken ct) =>
        {
            var row = await reports.LatestAsync(symbol.ToUpperInvariant(), ct);
            return row is null
                ? Results.Ok(new { exists = false })
                : Results.Content($"{{\"exists\":true,\"id\":{row.Id},\"passed\":{row.Passed.ToString().ToLowerInvariant()},\"report\":{row.Json}}}", "application/json");
        });

        // -------- Báo cáo nghiên cứu --------
        app.MapGet("/api/reports", async (ReportStore reports, int? limit, CancellationToken ct) =>
            Results.Ok(await reports.ListAsync(Math.Clamp(limit ?? 20, 1, 100), ct)));

        app.MapGet("/api/reports/{id:long}", async (long id, ReportStore reports, CancellationToken ct) =>
        {
            var row = await reports.GetAsync(id, ct);
            return row is null ? Results.NotFound() : Results.Content(
                $"{{\"id\":{row.Id},\"hash\":\"{row.Hash}\",\"passed\":{row.Passed.ToString().ToLowerInvariant()},\"report\":{row.Json}}}",
                "application/json");
        });
    }
}

internal static class AdminAuth
{
    /// <summary>Trả về IResult từ chối nếu không hợp lệ; null nếu được phép.</summary>
    public static IResult? Check(HttpContext ctx, IConfiguration cfg)
    {
        var token = cfg["Admin:Token"];
        if (string.IsNullOrWhiteSpace(token))
        {
            // Chưa đặt token: chỉ cho phép từ localhost (dev). Sản xuất phải đặt Admin:Token.
            var ip = ctx.Connection.RemoteIpAddress;
            if (ip is not null && (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Loopback))) return null;
            return Results.Json(new { error = "Chưa cấu hình Admin:Token trên server." }, statusCode: 503);
        }
        var sent = ctx.Request.Headers["X-Admin-Token"].ToString();
        if (!string.IsNullOrEmpty(sent) && CryptographicEquals(sent, token)) return null;
        return Results.Json(new { error = "Thiếu hoặc sai admin token." }, statusCode: 401);
    }

    private static bool CryptographicEquals(string a, string b)
    {
        var ba = System.Text.Encoding.UTF8.GetBytes(a);
        var bb = System.Text.Encoding.UTF8.GetBytes(b);
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}

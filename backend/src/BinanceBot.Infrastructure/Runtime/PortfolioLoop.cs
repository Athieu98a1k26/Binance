using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Core.Indicators;
using BinanceBot.Core.Strategies;
using BinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Infrastructure.Runtime;

/// <summary>
/// Chế độ DANH MỤC: MỘT túi tiền chung, tối đa MỘT vị thế mỗi lúc. Khi rảnh (không giữ lệnh) thì quét
/// tất cả coin, chọn coin có tín hiệu vào và ƯU TIÊN cao nhất (theo Trading:Priority — coin "win cao"),
/// dồn TOÀN BỘ vốn vào đánh coin đó. Giải quyết được vấn đề vốn nhỏ: mỗi lệnh dùng cả $300 nên đủ mức
/// tối thiểu của sàn. Chạy trên nến thật, mô phỏng.
/// </summary>
public sealed class PortfolioLoop(
    IDbContextFactory<BotDbContext> dbFactory,
    IMarketDataClient md,
    IOrderJournal journal,
    EfBotStateStore stateStore,
    INotifier notifier,
    PaperStateStore paperStore,
    BotHealth health,
    BotSymbolList symbolList,
    TradingSettings baseSettings,
    ILoggerFactory loggerFactory) : BackgroundService
{
    private const string MetaKey = "__META__";
    private const string CashKey = "__CASH__";
    private readonly ILogger _log = loggerFactory.CreateLogger("PortfolioLoop");
    private readonly Dictionary<string, SymbolFilters> _filters = new();

    private decimal _pool;
    private string? _active;
    private IReadOnlyList<string> _priority = Array.Empty<string>();
    private SimulatedExchange? _activeSim;
    private TradingEngine? _activeEngine;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var mode = baseSettings.Mode;
        health.LoopSeconds = baseSettings.LoopSeconds;
        _priority = symbolList.Priority.Count > 0 ? symbolList.Priority : symbolList.Symbols;
        _log.LogInformation("Khởi động PortfolioLoop: {Coins}; vốn chung {Pool:0.##}; ưu tiên {Prio}; chiến lược {Strat}",
            string.Join(",", symbolList.Symbols), baseSettings.PaperInitialBalance, string.Join(">", _priority), baseSettings.Strategy.Describe());

        if (!await MigrateWithRetryAsync(ct)) { _log.LogError("Không khởi tạo được DB — dừng."); return; }

        // Nạp trạng thái danh mục
        var meta = await paperStore.LoadAsync(mode, MetaKey, ct);
        _pool = meta?.Wallet ?? baseSettings.PaperInitialBalance;
        _active = string.IsNullOrEmpty(meta?.MarginType) || meta!.MarginType == "cross" ? null : meta.MarginType;

        try { foreach (var s in symbolList.Symbols) _filters[s] = await md.GetSymbolFiltersAsync(s, ct); }
        catch (Exception e) { _log.LogWarning(e, "Chưa lấy được bộ lọc symbol (sẽ thử lại trong vòng lặp)"); }

        if (_active is not null) await BuildActiveAsync(_active, restore: true, ct);

        health.Started = true;
        while (!ct.IsCancellationRequested)
        {
            try { await TickAsync(mode, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { _log.LogError(e, "Lỗi vòng lặp danh mục"); health.LastError = e.Message; }
            health.MarkCycle();
            await DelaySafe(TimeSpan.FromSeconds(baseSettings.LoopSeconds), ct);
        }

        await PersistAsync(mode, ct);
    }

    private async Task TickAsync(TradingMode mode, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        if (_active is not null && _activeEngine is not null && _activeSim is not null)
        {
            // Đang giữ lệnh coin _active: quản lý nó
            await _activeEngine.RunCycleAsync(ct);
            await paperStore.SaveAsync(mode, _active, _activeSim.State, ct);
            var pos = await _activeSim.GetPositionAsync(_active, ct);
            if (pos.AbsQty == 0)
            {
                // Đã đóng → trả tiền về túi chung
                _pool = (await _activeSim.GetBalanceAsync(ct)).WalletBalance;
                _log.LogInformation("Đã đóng vị thế {Symbol}, tiền về túi chung: {Pool:0.##}", _active, _pool);
                await notifier.NotifyAsync(mode, AlertKind.Info, $"🔁 Đóng {_active}, tiền về túi chung: {_pool:0.##} USDT. Quay lại quét coin.", ct);
                _active = null; _activeEngine = null; _activeSim = null;
            }
        }

        if (_active is null)
        {
            // Rảnh: quét tất cả coin, thu thập danh sách ứng viên có tín hiệu vào trên nến MỚI và sắp theo thứ tự ưu tiên
            var candidates = new List<(string Symbol, int Rank, string Reason)>();
            foreach (var sym in symbolList.Symbols)
            {
                var (enter, reason) = await EvaluateEntryAsync(mode, sym, now, ct);
                await WriteIdleSnapshotAsync(mode, sym, reason, ct);
                if (!enter) continue;
                var rank = _priority.ToList().IndexOf(sym);
                if (rank < 0) rank = 1000 + symbolList.Symbols.ToList().IndexOf(sym);
                candidates.Add((sym, rank, reason));
            }

            if (candidates.Count > 0 && _pool > 0)
            {
                foreach (var (best, bestRank, bestReason) in candidates.OrderBy(c => c.Rank))
                {
                    _log.LogInformation("Chọn {Symbol} để vào lệnh (ưu tiên {Rank}): {Reason}", best, bestRank, bestReason);
                    await BuildActiveAsync(best, restore: false, ct);
                    await _activeEngine!.RunCycleAsync(ct);
                    await paperStore.SaveAsync(mode, best, _activeSim!.State, ct);
                    var pos = await _activeSim.GetPositionAsync(best, ct);
                    if (pos.AbsQty > 0)
                    {
                        _active = best;
                        _log.LogInformation("Đã VÀO lệnh {Symbol}", best);
                        break;
                    }

                    // Không mở được (vd. dưới mức tối thiểu hoặc bị RiskGuard chặn) → trả tiền về túi, thử ứng viên ưu tiên kế tiếp
                    _pool = (await _activeSim.GetBalanceAsync(ct)).WalletBalance;
                    _activeEngine = null; _activeSim = null;
                    _log.LogInformation("{Symbol}: không mở được lệnh (có thể dưới mức tối thiểu hoặc bị chặn rủi ro) — thử coin tiếp theo nếu có.", best);
                }
            }
        }

        await PersistAsync(mode, ct);
    }

    private async Task<(bool Enter, string Reason)> EvaluateEntryAsync(TradingMode mode, string symbol, DateTime now, CancellationToken ct)
    {
        try
        {
            var candles = await md.GetClosedKlinesAsync(symbol, baseSettings.Interval, 1000, now, ct);
            if (candles.Count == 0) return (false, "chưa có nến");
            var lastBar = candles[^1];
            var strat = StrategyFactory.Create(baseSettings.Strategy, new IndicatorCache(candles));
            var sig = candles.Count > strat.Warmup ? strat.Evaluate(candles.Count - 1, PositionSide.Flat) : Signal.None("chưa đủ nến khởi động");
            var control = await stateStore.GetControlAsync(mode, symbol, ct);
            bool alreadyProcessed = control.LastProcessedBarTime is not null && lastBar.OpenTime <= control.LastProcessedBarTime;
            bool enter = !alreadyProcessed && sig.Action is SignalAction.EnterLong or SignalAction.EnterShort;
            var dir = sig.Action == SignalAction.EnterLong ? "LONG" : sig.Action == SignalAction.EnterShort ? "SHORT" : "—";
            return (enter, enter ? $"{dir}: {sig.Reason}" : (control.LastSignal ?? sig.Reason));
        }
        catch (Exception e) { return (false, "lỗi: " + e.Message); }
    }

    private async Task BuildActiveAsync(string symbol, bool restore, CancellationToken ct)
    {
        if (!_filters.TryGetValue(symbol, out var filters)) { filters = await md.GetSymbolFiltersAsync(symbol, ct); _filters[symbol] = filters; }
        var snap = await md.GetSnapshotAsync(symbol, ct);
        var price = snap.LastPrice > 0 ? snap.LastPrice : snap.MarkPrice;
        var tiers = MaintenanceTiers.BtcUsdtDefault;
        SimulatedState? state = restore ? await paperStore.LoadAsync(baseSettings.Mode, symbol, ct) : null;
        var wallet = state?.Wallet ?? _pool;
        var sim = new SimulatedExchange(baseSettings.Mode, wallet, price, baseSettings.Costs, filters, tiers, state: state);
        var s = baseSettings with { Symbol = symbol, PaperInitialBalance = wallet };
        var scoped = new SymbolScopedStateStore(stateStore, symbol);
        _activeSim = sim;
        _activeEngine = new TradingEngine(sim, md, journal, scoped, notifier, s, tiers, loggerFactory.CreateLogger($"Engine:{symbol}"));
    }

    private async Task WriteIdleSnapshotAsync(TradingMode mode, string symbol, string signal, CancellationToken ct)
    {
        if (symbol == _active) return;
        await stateStore.SaveSnapshotAsync(new BotSnapshot
        {
            Mode = mode, Symbol = symbol, Interval = baseSettings.Interval, Strategy = baseSettings.Strategy.Describe(),
            UpdatedAt = DateTime.UtcNow, PositionSide = PositionSide.Flat, Equity = 0, WalletBalance = 0,
            LastSignal = signal, ConnectionOk = true, StopVerified = true,
        }, ct);
    }

    private async Task PersistAsync(TradingMode mode, CancellationToken ct)
    {
        // Lưu meta (túi tiền + coin đang đánh) và snapshot tiền mặt cho dashboard.
        await paperStore.SaveAsync(mode, MetaKey, new SimulatedState { Wallet = _pool, MarginType = _active ?? "" }, ct);
        await stateStore.SaveSnapshotAsync(new BotSnapshot
        {
            Mode = mode, Symbol = CashKey, Interval = baseSettings.Interval, Strategy = baseSettings.Strategy.Describe(),
            UpdatedAt = DateTime.UtcNow, PositionSide = PositionSide.Flat,
            Equity = _pool, WalletBalance = _pool, LastSignal = _active is null ? "Đang quét coin" : $"Đang đánh {_active}",
            ConnectionOk = true, StopVerified = true,
        }, ct);
    }

    private async Task<bool> MigrateWithRetryAsync(CancellationToken ct)
    {
        for (int attempt = 1; attempt <= 15 && !ct.IsCancellationRequested; attempt++)
        {
            try { await using var db = await dbFactory.CreateDbContextAsync(ct); await db.Database.MigrateAsync(ct); return true; }
            catch (Exception e) { health.LastError = "DB: " + e.Message; _log.LogWarning("Chờ DB ({A}/15): {M}", attempt, e.Message); await DelaySafe(TimeSpan.FromSeconds(3), ct); }
        }
        return false;
    }

    private static async Task DelaySafe(TimeSpan d, CancellationToken ct)
    {
        try { await Task.Delay(d, ct); } catch (OperationCanceledException) { }
    }
}

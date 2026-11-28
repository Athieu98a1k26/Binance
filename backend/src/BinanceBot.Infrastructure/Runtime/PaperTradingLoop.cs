using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Infrastructure.Runtime;

/// <summary>
/// Vòng lặp Paper ĐA-COIN: mỗi symbol là một "tài khoản mô phỏng" riêng (vốn chia đều), chạy chiến lược
/// trên NẾN THẬT (API công khai). Mỗi chu kỳ chạy lần lượt tất cả symbol. Trạng thái từng symbol lưu DB
/// theo (Mode, Symbol) để chịu được khởi động lại. Không gửi lệnh ra sàn, không kết nối tài khoản.
/// </summary>
public sealed class PaperTradingLoop(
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
    private readonly ILogger _log = loggerFactory.CreateLogger("PaperTradingLoop");

    private sealed record Unit(string Symbol, SimulatedExchange Sim, TradingEngine Engine, TradingSettings Settings);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        health.LoopSeconds = baseSettings.LoopSeconds;
        var symbols = symbolList.Symbols;
        var alloc = symbols.Count > 0 ? baseSettings.PaperInitialBalance / symbols.Count : baseSettings.PaperInitialBalance;
        _log.LogInformation("Khởi động Paper loop ĐA-COIN: {Symbols}; vốn mỗi coin {Alloc:0.##}; chu kỳ {Loop}s; chiến lược {Strat}",
            string.Join(", ", symbols), alloc, baseSettings.LoopSeconds, baseSettings.Strategy.Describe());

        if (!await MigrateWithRetryAsync(ct)) { _log.LogError("Không khởi tạo được DB — dừng vòng lặp"); return; }

        var units = new List<Unit>();
        foreach (var sym in symbols)
        {
            var unit = await TryBuildAsync(sym, alloc, ct);
            if (unit is not null) units.Add(unit);
        }
        if (units.Count == 0) { _log.LogError("Không khởi tạo được engine cho symbol nào — dừng."); return; }

        health.Started = true;
        while (!ct.IsCancellationRequested)
        {
            foreach (var u in units)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    await u.Engine.RunCycleAsync(ct);
                    await paperStore.SaveAsync(u.Settings.Mode, u.Symbol, u.Sim.State, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception e)
                {
                    _log.LogError(e, "Lỗi vòng lặp cho {Symbol}", u.Symbol);
                    health.LastError = $"{u.Symbol}: {e.Message}";
                }
            }
            health.MarkCycle();
            await DelaySafe(TimeSpan.FromSeconds(baseSettings.LoopSeconds), ct);
        }

        foreach (var u in units)
            try { await paperStore.SaveAsync(u.Settings.Mode, u.Symbol, u.Sim.State, CancellationToken.None); } catch { }
        _log.LogInformation("Paper loop đã dừng.");
    }

    private async Task<Unit?> TryBuildAsync(string symbol, decimal alloc, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var s = baseSettings with { Symbol = symbol, PaperInitialBalance = alloc };
                var filters = await md.GetSymbolFiltersAsync(symbol, ct);
                var snap = await md.GetSnapshotAsync(symbol, ct);
                var tiers = MaintenanceTiers.BtcUsdtDefault;
                var restored = await paperStore.LoadAsync(s.Mode, symbol, ct);
                var price = snap.LastPrice > 0 ? snap.LastPrice : snap.MarkPrice;
                var sim = new SimulatedExchange(s.Mode, alloc, price, s.Costs, filters, tiers, state: restored);
                var scoped = new SymbolScopedStateStore(stateStore, symbol);
                var engine = new TradingEngine(sim, md, journal, scoped, notifier, s, tiers, loggerFactory.CreateLogger($"Engine:{symbol}"));
                _log.LogInformation("Sẵn sàng {Symbol} (giá {Price:0.##}, vốn {Alloc:0.##})", symbol, price, alloc);
                return new Unit(symbol, sim, engine, s);
            }
            catch (Exception e)
            {
                _log.LogWarning(e, "Không khởi tạo được {Symbol} (lần {A}/2)", symbol, attempt);
                await DelaySafe(TimeSpan.FromSeconds(baseSettings.LoopSeconds), ct);
            }
        }
        return null;
    }

    private async Task<bool> MigrateWithRetryAsync(CancellationToken ct)
    {
        for (int attempt = 1; attempt <= 15 && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                await db.Database.MigrateAsync(ct);
                return true;
            }
            catch (Exception e)
            {
                health.LastError = "DB: " + e.Message;
                _log.LogWarning("Chờ cơ sở dữ liệu (lần {A}/15): {Msg}", attempt, e.Message);
                await DelaySafe(TimeSpan.FromSeconds(3), ct);
            }
        }
        return false;
    }

    private static async Task DelaySafe(TimeSpan d, CancellationToken ct)
    {
        try { await Task.Delay(d, ct); } catch (OperationCanceledException) { }
    }
}

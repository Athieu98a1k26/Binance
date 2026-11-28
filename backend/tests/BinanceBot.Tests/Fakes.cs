using System.Collections.Concurrent;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BinanceBot.Tests;

/// <summary>Nhật ký lệnh trong bộ nhớ (test).</summary>
public sealed class InMemoryJournal : IOrderJournal
{
    private readonly ConcurrentDictionary<string, OrderJournalEntry> _d = new();

    public Task<OrderJournalEntry?> GetAsync(string clientOrderId, CancellationToken ct = default) =>
        Task.FromResult(_d.TryGetValue(clientOrderId, out var e) ? Clone(e) : null);

    public Task UpsertAsync(OrderJournalEntry entry, CancellationToken ct = default)
    {
        _d[entry.ClientOrderId] = Clone(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<OrderJournalEntry>> GetUnresolvedAsync(TradingMode mode, string symbol, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<OrderJournalEntry>>(
            _d.Values.Where(x => x.Mode == mode && x.Symbol == symbol && x.IsUnresolved).Select(Clone).ToList());

    private static OrderJournalEntry Clone(OrderJournalEntry e) => new()
    {
        ClientOrderId = e.ClientOrderId, Mode = e.Mode, Symbol = e.Symbol, Kind = e.Kind, Side = e.Side,
        Quantity = e.Quantity, TriggerPrice = e.TriggerPrice, ReduceOnly = e.ReduceOnly, Status = e.Status,
        ExchangeOrderId = e.ExchangeOrderId, ExecutedQty = e.ExecutedQty, AvgPrice = e.AvgPrice, Attempts = e.Attempts,
        Error = e.Error, Note = e.Note, CreatedAt = e.CreatedAt, UpdatedAt = e.UpdatedAt,
    };
}

/// <summary>Trạng thái điều khiển + sự kiện trong bộ nhớ (test).</summary>
public sealed class InMemoryStateStore : IBotStateStore
{
    private readonly ConcurrentDictionary<TradingMode, BotControl> _control = new();
    public List<BotEvent> Events { get; } = new();
    public BotSnapshot? LastSnapshot { get; private set; }

    public Task<BotControl> GetControlAsync(TradingMode mode, CancellationToken ct = default)
    {
        var c = _control.GetOrAdd(mode, m => new BotControl { Mode = m });
        return Task.FromResult(c);
    }

    public Task SaveControlAsync(BotControl control, CancellationToken ct = default)
    {
        _control[control.Mode] = control;
        return Task.CompletedTask;
    }

    public Task SaveSnapshotAsync(BotSnapshot snapshot, CancellationToken ct = default)
    {
        LastSnapshot = snapshot;
        return Task.CompletedTask;
    }

    public Task AddEventAsync(BotEvent evt, CancellationToken ct = default)
    {
        lock (Events) Events.Add(evt);
        return Task.CompletedTask;
    }
}

/// <summary>Notifier không làm gì (test) — chỉ đếm.</summary>
public sealed class CountingNotifier : INotifier
{
    public List<(TradingMode Mode, AlertKind Kind, string Message)> Messages { get; } = new();

    public Task NotifyAsync(TradingMode mode, AlertKind kind, string message, CancellationToken ct = default)
    {
        lock (Messages) Messages.Add((mode, kind, message));
        return Task.CompletedTask;
    }
}

/// <summary>Factory DbContext dùng SQLite trong bộ nhớ (giữ connection mở suốt vòng đời test).</summary>
public sealed class SqliteDbContextFactory : IDbContextFactory<BotDbContext>, IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly DbContextOptions<BotDbContext> _options;

    public SqliteDbContextFactory()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();
        _options = new DbContextOptionsBuilder<BotDbContext>().UseSqlite(_conn).Options;
        using var ctx = new BotDbContext(_options);
        ctx.Database.EnsureCreated();
    }

    public BotDbContext CreateDbContext() => new(_options);
    public Task<BotDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(new BotDbContext(_options));

    public void Dispose() => _conn.Dispose();
}

internal static class TestHelpers
{
    public static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, _) => Task.CompletedTask;
    public static readonly Func<DateTime> FixedClock = () => new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static (SimulatedExchange Ex, OrderExecutor Exec, InMemoryJournal Journal, InMemoryStateStore State, CountingNotifier Notifier)
        NewPaper(decimal price = 50_000m, decimal wallet = 10_000m, TradingSettings? settings = null)
    {
        var costs = new CostModel();
        var filters = SymbolFilters.BtcUsdtDefault;
        var tiers = MaintenanceTiers.BtcUsdtDefault;
        var ex = new SimulatedExchange(TradingMode.Paper, wallet, price, costs, filters, tiers, FixedClock);
        var journal = new InMemoryJournal();
        var state = new InMemoryStateStore();
        var notifier = new CountingNotifier();
        settings ??= new TradingSettings { Mode = TradingMode.Paper, StopPlacementAttempts = 2 };
        var opts = new ExecutionOptions { QueryDelay = TimeSpan.Zero };
        var exec = new OrderExecutor(ex, journal, notifier, state, settings, filters,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, opts, NoDelay, FixedClock);
        return (ex, exec, journal, state, notifier);
    }
}

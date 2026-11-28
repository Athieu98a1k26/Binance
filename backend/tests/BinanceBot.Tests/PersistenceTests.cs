using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Core.Research;
using BinanceBot.Infrastructure.Persistence;

namespace BinanceBot.Tests;

public class PersistenceTests
{
    [Fact]
    public async Task OrderJournal_UpsertGetAndUnresolved()
    {
        using var f = new SqliteDbContextFactory();
        var journal = new EfOrderJournal(f);

        var e = new OrderJournalEntry
        {
            ClientOrderId = "bbp-e-2501010000-L", Mode = TradingMode.Paper, Symbol = "BTCUSDT", Kind = JournalKind.Entry,
            Side = OrderSide.Buy, Quantity = 0.01m, Status = JournalStatus.Pending, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
        };
        await journal.UpsertAsync(e);

        var got = await journal.GetAsync(e.ClientOrderId);
        Assert.NotNull(got);
        Assert.Equal(0.01m, got!.Quantity);

        var unresolved = await journal.GetUnresolvedAsync(TradingMode.Paper, "BTCUSDT");
        Assert.Single(unresolved);

        e.Status = JournalStatus.Filled;
        e.ExecutedQty = 0.01m;
        await journal.UpsertAsync(e);
        Assert.Empty(await journal.GetUnresolvedAsync(TradingMode.Paper, "BTCUSDT"));
    }

    [Fact]
    public async Task StateStore_ControlRoundTrip()
    {
        using var f = new SqliteDbContextFactory();
        var store = new EfBotStateStore(f);

        var c = await store.GetControlAsync(TradingMode.Paper, "BTCUSDT");
        c.EntriesPaused = true;
        c.PauseReason = "test";
        c.PeakEquity = 12345m;
        await store.SaveControlAsync(c);

        var c2 = await store.GetControlAsync(TradingMode.Paper, "BTCUSDT");
        Assert.True(c2.EntriesPaused);
        Assert.Equal("test", c2.PauseReason);
        Assert.Equal(12345m, c2.PeakEquity);
    }

    [Fact]
    public async Task StateStore_SnapshotAndEvents()
    {
        using var f = new SqliteDbContextFactory();
        var store = new EfBotStateStore(f);

        var snap = new BotSnapshot
        {
            Mode = TradingMode.Paper, Symbol = "BTCUSDT", Interval = "1h", Strategy = "Breakout", UpdatedAt = DateTime.UtcNow,
            PositionSide = PositionSide.Long, Quantity = 0.01m, Equity = 10_000m,
        };
        await store.SaveSnapshotAsync(snap);

        var loaded = await store.GetSnapshotAsync(TradingMode.Paper, "BTCUSDT");
        Assert.NotNull(loaded);
        Assert.Equal(PositionSide.Long, loaded!.PositionSide);
        Assert.Equal(0.01m, loaded.Quantity);

        await store.AddEventAsync(new BotEvent(DateTime.UtcNow, TradingMode.Paper, AlertKind.OrderFilled, "info", "khớp lệnh") { Symbol = "BTCUSDT" });
        var events = await store.GetEventsAsync(TradingMode.Paper, "BTCUSDT", 10);
        Assert.Single(events);
        Assert.Equal("khớp lệnh", events[0].Message);
    }

    [Fact]
    public async Task PaperStateStore_RoundTrip()
    {
        using var f = new SqliteDbContextFactory();
        var store = new PaperStateStore(f);

        var state = new SimulatedState { Wallet = 9_999m, SignedQty = 0.02m, Entry = 50_000m, Margin = 50m };
        await store.SaveAsync(TradingMode.Paper, "BTCUSDT", state);

        var loaded = await store.LoadAsync(TradingMode.Paper, "BTCUSDT");
        Assert.NotNull(loaded);
        Assert.Equal(9_999m, loaded!.Wallet);
        Assert.Equal(0.02m, loaded.SignedQty);
    }

    [Fact]
    public void DbHoldoutLedger_RecordsOnce()
    {
        using var f = new SqliteDbContextFactory();
        var ledger = new DbHoldoutLedger(f);

        Assert.Null(ledger.Find("k1"));
        ledger.Record(new HoldoutLedgerEntry("k1", "hashA", DateTime.UtcNow, "sum"));
        var found = ledger.Find("k1");
        Assert.NotNull(found);
        Assert.Equal("hashA", found!.PreRegistrationHash);

        // Ghi lại cùng key không ghi đè
        ledger.Record(new HoldoutLedgerEntry("k1", "hashB", DateTime.UtcNow, "sum2"));
        Assert.Equal("hashA", ledger.Find("k1")!.PreRegistrationHash);
    }
}

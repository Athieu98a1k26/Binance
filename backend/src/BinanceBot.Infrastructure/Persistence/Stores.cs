using System.Text.Json;
using System.Text.Json.Serialization;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Core.Research;
using Microsoft.EntityFrameworkCore;

namespace BinanceBot.Infrastructure.Persistence;

internal static class BotJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>Nhật ký lệnh lưu bền (EF Core). Mỗi thao tác dùng một DbContext mới (an toàn đa luồng).</summary>
public sealed class EfOrderJournal(IDbContextFactory<BotDbContext> factory) : IOrderJournal
{
    public async Task<OrderJournalEntry?> GetAsync(string clientOrderId, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        return await ctx.OrderJournal.AsNoTracking().FirstOrDefaultAsync(x => x.ClientOrderId == clientOrderId, ct);
    }

    public async Task UpsertAsync(OrderJournalEntry entry, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var existing = await ctx.OrderJournal.FirstOrDefaultAsync(x => x.ClientOrderId == entry.ClientOrderId, ct);
        if (existing is null) ctx.OrderJournal.Add(entry);
        else ctx.Entry(existing).CurrentValues.SetValues(entry);
        await ctx.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<OrderJournalEntry>> GetUnresolvedAsync(TradingMode mode, string symbol, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var unresolved = new[] { JournalStatus.Pending, JournalStatus.Submitted, JournalStatus.Unknown, JournalStatus.PartiallyFilled };
        return await ctx.OrderJournal.AsNoTracking()
            .Where(x => x.Mode == mode && x.Symbol == symbol && unresolved.Contains(x.Status))
            .OrderBy(x => x.CreatedAt).ToListAsync(ct);
    }
}

/// <summary>
/// Trạng thái điều khiển + ảnh chụp + sự kiện (EF Core), CÓ phạm vi theo (Mode, Symbol) để hỗ trợ đa-coin.
/// Dùng qua <see cref="SymbolScopedStateStore"/> cho mỗi engine, hoặc gọi trực tiếp (symbol) cho dashboard.
/// </summary>
public sealed class EfBotStateStore(IDbContextFactory<BotDbContext> factory)
{
    public async Task<BotControl> GetControlAsync(TradingMode mode, string symbol, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var c = await ctx.Controls.AsNoTracking().FirstOrDefaultAsync(x => x.Mode == mode && x.Symbol == symbol, ct);
        return c ?? new BotControl { Mode = mode, Symbol = symbol };
    }

    public async Task SaveControlAsync(BotControl control, CancellationToken ct = default)
    {
        control.UpdatedAt = DateTime.UtcNow;
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var existing = await ctx.Controls.FirstOrDefaultAsync(x => x.Mode == control.Mode && x.Symbol == control.Symbol, ct);
        if (existing is null) ctx.Controls.Add(control);
        else ctx.Entry(existing).CurrentValues.SetValues(control);
        await ctx.SaveChangesAsync(ct);
    }

    public async Task SaveSnapshotAsync(BotSnapshot snapshot, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(snapshot, BotJson.Options);
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var row = await ctx.Snapshots.FirstOrDefaultAsync(x => x.Mode == snapshot.Mode && x.Symbol == snapshot.Symbol, ct);
        if (row is null) ctx.Snapshots.Add(new SnapshotRow { Mode = snapshot.Mode, Symbol = snapshot.Symbol, Json = json, UpdatedAt = snapshot.UpdatedAt });
        else { row.Json = json; row.UpdatedAt = snapshot.UpdatedAt; }
        await ctx.SaveChangesAsync(ct);
    }

    public async Task AddEventAsync(BotEvent evt, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        ctx.Events.Add(new BotEventRow { Time = evt.Time, Mode = evt.Mode, Symbol = evt.Symbol, Kind = evt.Kind, Level = evt.Level, Message = evt.Message });
        await ctx.SaveChangesAsync(ct);
    }

    // ---- Đọc cho dashboard ----

    public async Task<BotSnapshot?> GetSnapshotAsync(TradingMode mode, string symbol, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var row = await ctx.Snapshots.AsNoTracking().FirstOrDefaultAsync(x => x.Mode == mode && x.Symbol == symbol, ct);
        return row is null ? null : JsonSerializer.Deserialize<BotSnapshot>(row.Json, BotJson.Options);
    }

    public async Task<IReadOnlyList<BotEventRow>> GetEventsAsync(TradingMode mode, string? symbol, int limit, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var q = ctx.Events.AsNoTracking().Where(x => x.Mode == mode);
        if (!string.IsNullOrEmpty(symbol)) q = q.Where(x => x.Symbol == symbol);
        return await q.OrderByDescending(x => x.Time).ThenByDescending(x => x.Id).Take(limit).ToListAsync(ct);
    }
}

/// <summary>Bọc <see cref="EfBotStateStore"/> cho MỘT symbol: engine dùng interface mode-only như cũ, store tự gắn symbol.</summary>
public sealed class SymbolScopedStateStore(EfBotStateStore inner, string symbol) : IBotStateStore
{
    public Task<BotControl> GetControlAsync(TradingMode mode, CancellationToken ct = default) => inner.GetControlAsync(mode, symbol, ct);

    public Task SaveControlAsync(BotControl control, CancellationToken ct = default)
    {
        control.Symbol = symbol;
        return inner.SaveControlAsync(control, ct);
    }

    public Task SaveSnapshotAsync(BotSnapshot snapshot, CancellationToken ct = default) => inner.SaveSnapshotAsync(snapshot, ct);

    public Task AddEventAsync(BotEvent evt, CancellationToken ct = default) =>
        inner.AddEventAsync(string.IsNullOrEmpty(evt.Symbol) ? evt with { Symbol = symbol } : evt, ct);
}

/// <summary>Nạp/lưu trạng thái sàn mô phỏng (Paper) để chịu được khởi động lại.</summary>
public sealed class PaperStateStore(IDbContextFactory<BotDbContext> factory)
{
    public async Task<SimulatedState?> LoadAsync(TradingMode mode, string symbol, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var row = await ctx.PaperStates.AsNoTracking().FirstOrDefaultAsync(x => x.Mode == mode && x.Symbol == symbol, ct);
        return row is null ? null : JsonSerializer.Deserialize<SimulatedState>(row.Json, BotJson.Options);
    }

    public async Task SaveAsync(TradingMode mode, string symbol, SimulatedState state, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(state, BotJson.Options);
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var row = await ctx.PaperStates.FirstOrDefaultAsync(x => x.Mode == mode && x.Symbol == symbol, ct);
        if (row is null) ctx.PaperStates.Add(new PaperStateRow { Mode = mode, Symbol = symbol, Json = json, UpdatedAt = DateTime.UtcNow });
        else { row.Json = json; row.UpdatedAt = DateTime.UtcNow; }
        await ctx.SaveChangesAsync(ct);
    }
}

/// <summary>Lưu/đọc báo cáo nghiên cứu.</summary>
public sealed class ReportStore(IDbContextFactory<BotDbContext> factory)
{
    public async Task<long> SaveAsync(ResearchReport report, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        var row = new ResearchReportRow
        {
            Hash = report.PreRegistrationHash,
            GeneratedAt = report.GeneratedAt,
            Symbol = report.Symbol,
            Interval = report.Interval,
            Passed = report.Verdict.Passed,
            VerdictMessage = report.Verdict.Message,
            Json = JsonSerializer.Serialize(report, BotJson.Options),
        };
        ctx.Reports.Add(row);
        await ctx.SaveChangesAsync(ct);
        return row.Id;
    }

    public async Task<IReadOnlyList<ResearchReportRow>> ListAsync(int limit, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        return await ctx.Reports.AsNoTracking().OrderByDescending(x => x.GeneratedAt).Take(limit)
            .Select(x => new ResearchReportRow
            {
                Id = x.Id, Hash = x.Hash, GeneratedAt = x.GeneratedAt, Symbol = x.Symbol,
                Interval = x.Interval, Passed = x.Passed, VerdictMessage = x.VerdictMessage, Json = "",
            }).ToListAsync(ct);
    }

    public async Task<ResearchReportRow?> GetAsync(long id, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        return await ctx.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task<ResearchReportRow?> LatestAsync(string symbol, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        return await ctx.Reports.AsNoTracking().Where(x => x.Symbol == symbol)
            .OrderByDescending(x => x.GeneratedAt).FirstOrDefaultAsync(ct);
    }
}

/// <summary>Lưu/đọc kết quả xác minh Demo.</summary>
public sealed class DemoVerificationStore(IDbContextFactory<BotDbContext> factory)
{
    public async Task<long> SaveAsync(DemoVerificationRecord record, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        ctx.DemoVerifications.Add(record);
        await ctx.SaveChangesAsync(ct);
        return record.Id;
    }

    public async Task<DemoVerificationRecord?> LatestAsync(string symbol, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        return await ctx.DemoVerifications.AsNoTracking().Where(x => x.Symbol == symbol)
            .OrderByDescending(x => x.RanAt).FirstOrDefaultAsync(ct);
    }
}

/// <summary>Lưu/đọc phê duyệt Live của người vận hành.</summary>
public sealed class LiveApprovalStore(IDbContextFactory<BotDbContext> factory)
{
    public async Task<long> SaveAsync(LiveApprovalRecord record, CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        ctx.LiveApprovals.Add(record);
        await ctx.SaveChangesAsync(ct);
        return record.Id;
    }

    public async Task<LiveApprovalRecord?> LatestAsync(CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        return await ctx.LiveApprovals.AsNoTracking().OrderByDescending(x => x.ApprovedAt).FirstOrDefaultAsync(ct);
    }

    public async Task RevokeAllAsync(CancellationToken ct = default)
    {
        await using var ctx = await factory.CreateDbContextAsync(ct);
        await ctx.LiveApprovals.Where(x => !x.Revoked).ExecuteUpdateAsync(s => s.SetProperty(x => x.Revoked, true), ct);
    }
}

/// <summary>Sổ holdout lưu trong DB (chống mở lại holdout với cấu hình khác).</summary>
public sealed class DbHoldoutLedger(IDbContextFactory<BotDbContext> factory) : IHoldoutLedger
{
    public HoldoutLedgerEntry? Find(string key)
    {
        using var ctx = factory.CreateDbContext();
        var row = ctx.HoldoutLedger.AsNoTracking().FirstOrDefault(x => x.Key == key);
        return row is null ? null : new HoldoutLedgerEntry(row.Key, row.PreRegistrationHash, row.OpenedAt, row.Summary);
    }

    public void Record(HoldoutLedgerEntry entry)
    {
        using var ctx = factory.CreateDbContext();
        if (ctx.HoldoutLedger.Any(x => x.Key == entry.Key)) return;
        ctx.HoldoutLedger.Add(new HoldoutLedgerRow
        {
            Key = entry.Key, PreRegistrationHash = entry.PreRegistrationHash, OpenedAt = entry.OpenedAt, Summary = entry.Summary,
        });
        ctx.SaveChanges();
    }
}

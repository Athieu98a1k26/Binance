using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using Microsoft.EntityFrameworkCore;

namespace BinanceBot.Infrastructure.Persistence;

/// <summary>
/// Ngữ cảnh EF Core (PostgreSQL qua Npgsql). Lưu nhật ký lệnh, trạng thái điều khiển, ảnh chụp,
/// sự kiện, báo cáo nghiên cứu, xác minh Demo, phê duyệt Live, trạng thái Paper và sổ holdout.
/// Enum lưu dạng chuỗi cho dễ đọc. Dùng qua IDbContextFactory để an toàn đa luồng.
/// </summary>
public sealed class BotDbContext(DbContextOptions<BotDbContext> options) : DbContext(options)
{
    public DbSet<OrderJournalEntry> OrderJournal => Set<OrderJournalEntry>();
    public DbSet<BotControl> Controls => Set<BotControl>();
    public DbSet<SnapshotRow> Snapshots => Set<SnapshotRow>();
    public DbSet<BotEventRow> Events => Set<BotEventRow>();
    public DbSet<ResearchReportRow> Reports => Set<ResearchReportRow>();
    public DbSet<DemoVerificationRecord> DemoVerifications => Set<DemoVerificationRecord>();
    public DbSet<LiveApprovalRecord> LiveApprovals => Set<LiveApprovalRecord>();
    public DbSet<PaperStateRow> PaperStates => Set<PaperStateRow>();
    public DbSet<HoldoutLedgerRow> HoldoutLedger => Set<HoldoutLedgerRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<OrderJournalEntry>(e =>
        {
            e.ToTable("order_journal");
            e.HasKey(x => x.ClientOrderId);
            e.Property(x => x.ClientOrderId).HasMaxLength(64);
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Side).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Quantity).HasPrecision(38, 18);
            e.Property(x => x.TriggerPrice).HasPrecision(38, 18);
            e.Property(x => x.ExecutedQty).HasPrecision(38, 18);
            e.Property(x => x.AvgPrice).HasPrecision(38, 18);
            e.HasIndex(x => new { x.Mode, x.Symbol, x.Status });
        });

        b.Entity<BotControl>(e =>
        {
            e.ToTable("bot_control");
            e.HasKey(x => new { x.Mode, x.Symbol });
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.DayStartEquity).HasPrecision(38, 18);
            e.Property(x => x.PeakEquity).HasPrecision(38, 18);
            e.Property(x => x.ActiveStopPrice).HasPrecision(38, 18);
        });

        b.Entity<SnapshotRow>(e =>
        {
            e.ToTable("snapshots");
            e.HasKey(x => new { x.Mode, x.Symbol });
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Json).HasColumnType("text");
        });

        b.Entity<BotEventRow>(e =>
        {
            e.ToTable("events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.Level).HasMaxLength(8);
            e.Property(x => x.Message).HasColumnType("text");
            e.HasIndex(x => new { x.Mode, x.Symbol, x.Time });
        });

        b.Entity<ResearchReportRow>(e =>
        {
            e.ToTable("reports");
            e.HasKey(x => x.Id);
            e.Property(x => x.Hash).HasMaxLength(32);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Interval).HasMaxLength(8);
            e.Property(x => x.VerdictMessage).HasColumnType("text");
            e.Property(x => x.Json).HasColumnType("text");
            e.HasIndex(x => x.GeneratedAt);
        });

        b.Entity<DemoVerificationRecord>(e =>
        {
            e.ToTable("demo_verifications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Log).HasColumnType("text");
            e.Ignore(x => x.Passed);
            e.HasIndex(x => new { x.Symbol, x.RanAt });
        });

        b.Entity<LiveApprovalRecord>(e =>
        {
            e.ToTable("live_approvals");
            e.HasKey(x => x.Id);
            e.Property(x => x.ApprovedBy).HasMaxLength(64);
            e.Property(x => x.Note).HasColumnType("text");
            e.Property(x => x.ResearchHash).HasMaxLength(32);
            e.HasIndex(x => x.ApprovedAt);
        });

        b.Entity<PaperStateRow>(e =>
        {
            e.ToTable("paper_state");
            e.HasKey(x => new { x.Mode, x.Symbol });
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Symbol).HasMaxLength(32);
            e.Property(x => x.Json).HasColumnType("text");
        });

        b.Entity<HoldoutLedgerRow>(e =>
        {
            e.ToTable("holdout_ledger");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(128);
            e.Property(x => x.PreRegistrationHash).HasMaxLength(32);
            e.Property(x => x.Summary).HasColumnType("text");
        });
    }
}

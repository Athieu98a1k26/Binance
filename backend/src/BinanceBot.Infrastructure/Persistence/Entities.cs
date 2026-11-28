using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;

namespace BinanceBot.Infrastructure.Persistence;

/// <summary>Ảnh chụp trạng thái bot mới nhất theo từng chế độ (lưu JSON để đơn giản hóa schema).</summary>
public sealed class SnapshotRow
{
    public TradingMode Mode { get; set; }
    public string Symbol { get; set; } = "";
    public string Json { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Nhật ký sự kiện/cảnh báo để dashboard hiển thị.</summary>
public sealed class BotEventRow
{
    public long Id { get; set; }
    public DateTime Time { get; set; }
    public TradingMode Mode { get; set; }
    public string Symbol { get; set; } = "";
    public AlertKind Kind { get; set; }
    public string Level { get; set; } = "info";
    public string Message { get; set; } = "";
}

/// <summary>Báo cáo nghiên cứu đã lưu (JSON đầy đủ + các trường tóm tắt để lọc).</summary>
public sealed class ResearchReportRow
{
    public long Id { get; set; }
    public string Hash { get; set; } = "";
    public DateTime GeneratedAt { get; set; }
    public string Symbol { get; set; } = "";
    public string Interval { get; set; } = "";
    public bool Passed { get; set; }
    public string VerdictMessage { get; set; } = "";
    public string Json { get; set; } = "";
}

/// <summary>Trạng thái sàn mô phỏng (Paper) để chịu được khởi động lại.</summary>
public sealed class PaperStateRow
{
    public TradingMode Mode { get; set; }
    public string Symbol { get; set; } = "";
    public string Json { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Bản ghi sổ holdout (chống mở lại holdout với cấu hình khác).</summary>
public sealed class HoldoutLedgerRow
{
    public string Key { get; set; } = "";
    public string PreRegistrationHash { get; set; } = "";
    public DateTime OpenedAt { get; set; }
    public string Summary { get; set; } = "";
}

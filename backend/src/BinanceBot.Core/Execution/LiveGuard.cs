using BinanceBot.Core.Domain;

namespace BinanceBot.Core.Execution;

/// <summary>Kết quả chạy kịch bản xác minh trên Binance Futures Demo.</summary>
public sealed class DemoVerificationRecord
{
    public long Id { get; set; }
    public string Symbol { get; set; } = "";
    public DateTime RanAt { get; set; }
    public bool AccountConfigOk { get; set; }
    public bool EntryFilled { get; set; }
    public bool StopPlacedAndVerified { get; set; }
    public bool DuplicateSubmitPrevented { get; set; }
    public bool ClosedWithReduceOnly { get; set; }
    public bool FlatAfterClose { get; set; }
    public bool StopsCanceledAfterClose { get; set; }
    public bool ReconcileClean { get; set; }
    public string Log { get; set; } = "";
    public bool Passed => AccountConfigOk && EntryFilled && StopPlacedAndVerified && DuplicateSubmitPrevented
                          && ClosedWithReduceOnly && FlatAfterClose && StopsCanceledAfterClose && ReconcileClean;
}

/// <summary>Phê duyệt của người vận hành cho chế độ Live.</summary>
public sealed class LiveApprovalRecord
{
    public long Id { get; set; }
    public string ApprovedBy { get; set; } = "";
    public DateTime ApprovedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string Note { get; set; } = "";
    public long DemoVerificationId { get; set; }
    public string ResearchHash { get; set; } = "";
    public bool Revoked { get; set; }
}

public sealed record LiveGuardInputs(
    TradingMode RequestedMode,
    bool EnvironmentUnlock,
    DemoVerificationRecord? LatestDemo,
    LiveApprovalRecord? LatestApproval,
    bool ResearchPassed,
    string? ResearchHash,
    string Symbol,
    DateTime Now);

public sealed record LiveGuardResult(bool Allowed, IReadOnlyList<string> Reasons)
{
    public string Describe() => Allowed ? "LIVE đã mở khóa" : "LIVE bị khóa: " + string.Join("; ", Reasons);
}

/// <summary>
/// Khóa Live phía backend. Live chỉ được phép khi TẤT CẢ điều kiện thỏa:
/// 1) Biến môi trường mở khóa (chỉ người vận hành đặt trên server);
/// 2) Đã xác minh luồng đặt / đóng / đối soát lệnh trên Demo cho cùng symbol trong 30 ngày;
/// 3) Có phê duyệt của người vận hành còn hiệu lực, tạo SAU lần xác minh Demo đó;
/// 4) Báo cáo nghiên cứu mới nhất đạt tiêu chí ngoài mẫu.
/// </summary>
public static class LiveGuard
{
    public const string UnlockPhrase = "TOI_HIEU_RUI_RO_TIEN_THAT";
    public static readonly TimeSpan DemoValidity = TimeSpan.FromDays(30);

    public static LiveGuardResult Evaluate(LiveGuardInputs i)
    {
        var reasons = new List<string>();
        if (i.RequestedMode != TradingMode.Live) return new LiveGuardResult(false, new[] { "Chế độ hiện tại không phải LIVE" });
        if (!i.EnvironmentUnlock) reasons.Add($"Thiếu biến môi trường LIVE_TRADING_UNLOCK={UnlockPhrase} trên server");
        var d = i.LatestDemo;
        if (d is null) reasons.Add("Chưa có lần xác minh Demo nào");
        else
        {
            if (!d.Passed) reasons.Add("Lần xác minh Demo gần nhất KHÔNG đạt");
            if (!string.Equals(d.Symbol, i.Symbol, StringComparison.OrdinalIgnoreCase)) reasons.Add($"Xác minh Demo cho {d.Symbol}, không phải {i.Symbol}");
            if (i.Now - d.RanAt > DemoValidity) reasons.Add("Xác minh Demo đã quá 30 ngày");
        }
        var a = i.LatestApproval;
        if (a is null || a.Revoked) reasons.Add("Chưa có phê duyệt Live của người vận hành");
        else
        {
            if (a.ExpiresAt < i.Now) reasons.Add("Phê duyệt Live đã hết hạn");
            if (d is not null && a.DemoVerificationId != d.Id) reasons.Add("Phê duyệt không gắn với lần xác minh Demo mới nhất");
            if (!string.IsNullOrEmpty(i.ResearchHash) && a.ResearchHash != i.ResearchHash) reasons.Add("Phê duyệt không gắn với báo cáo nghiên cứu hiện tại");
        }
        if (!i.ResearchPassed) reasons.Add("Báo cáo nghiên cứu: Chưa đủ bằng chứng để giao dịch Live");
        return new LiveGuardResult(reasons.Count == 0, reasons);
    }
}

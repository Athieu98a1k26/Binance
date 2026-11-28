using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BinanceBot.Core.Backtest;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Strategies;

namespace BinanceBot.Core.Research;

/// <summary>Tiêu chí đạt — phải chốt TRƯỚC khi mở tập kiểm định cuối (holdout).</summary>
public sealed record AcceptanceCriteria
{
    public decimal MinHoldoutNetReturnPct { get; init; } = 0m;
    public decimal MinHoldoutProfitFactor { get; init; } = 1.15m;
    public decimal MaxHoldoutDrawdownPct { get; init; } = 20m;
    public int MinHoldoutTrades { get; init; } = 20;
    /// <summary>Hệ số chi phí khi kiểm tra độ nhạy; vẫn phải có lãi ở mức này.</summary>
    public decimal StressCostMultiplier { get; init; } = 2m;
    public int MaxLiquidations { get; init; } = 0;
    /// <summary>Walk-forward ngoài mẫu (trên tập phát triển) cũng phải có lãi.</summary>
    public bool RequireWalkForwardProfit { get; init; } = true;
    /// <summary>Long/Short phải tốt hơn phiên bản chỉ Long cùng họ trên holdout.</summary>
    public bool RequireBeatLongOnly { get; init; } = true;
}

public sealed record ResearchConfig
{
    public string Symbol { get; init; } = "BTCUSDT";
    public string Interval { get; init; } = "1h";
    public decimal HoldoutFraction { get; init; } = 0.25m;
    public int TrainBars { get; init; } = 24 * 365;
    public int TestBars { get; init; } = 24 * 90;
    public int MinTrainTrades { get; init; } = 8;
    public decimal InitialEquity { get; init; } = 10_000m;
    public CostModel Costs { get; init; } = new();
    public RiskSettings Risk { get; init; } = new();
    public SymbolFilters Filters { get; init; } = SymbolFilters.BtcUsdtDefault;
    public IReadOnlyList<MaintenanceTier> Tiers { get; init; } = MaintenanceTiers.BtcUsdtDefault;
    public AcceptanceCriteria Criteria { get; init; } = new();
    public decimal[] SensitivityMultipliers { get; init; } = { 1m, 1.5m, 2m, 3m };
    public string[] Families { get; init; } = { "MaCross", "Breakout", "TrendFilter" };
}

public sealed record BacktestSummary(
    string Strategy, DateTime From, DateTime To, decimal NetPnl, decimal NetReturnPct, decimal MaxDrawdownPct, int Trades,
    decimal WinRate, decimal ProfitFactor, SideStats Long, SideStats Short, int Liquidations, decimal TotalFees,
    decimal TotalFunding, decimal TotalSlippageAndSpread, int AmbiguousBars, int AmbiguousResolvedByLowerTimeframe, decimal ExposurePct)
{
    public static BacktestSummary Of(BacktestResult r) => new(r.Strategy, r.From, r.To, r.NetPnl, r.NetReturnPct, r.MaxDrawdownPct,
        r.Trades, r.WinRate, r.ProfitFactor, r.Long, r.Short, r.Liquidations, r.TotalFees, r.TotalFunding, r.TotalSlippageAndSpread,
        r.AmbiguousBars, r.AmbiguousResolvedByLowerTimeframe, r.ExposurePct);
}

public sealed record WalkForwardWindow(DateTime TrainFrom, DateTime TrainTo, DateTime TestFrom, DateTime TestTo,
    StrategySpec Chosen, decimal TrainScore, BacktestSummary OutOfSample);

public sealed record SensitivityPoint(decimal CostMultiplier, decimal NetPnl, decimal NetReturnPct, decimal MaxDrawdownPct, int Liquidations);

public sealed record CriterionCheck(string Name, bool Passed, string Detail);

public sealed record CandidateReport(
    string Name, string Family, bool AllowShort,
    IReadOnlyList<WalkForwardWindow> Windows,
    decimal WalkForwardNetPnl, decimal WalkForwardReturnPct, decimal WalkForwardMaxDrawdownPct, int WalkForwardTrades,
    StrategySpec FrozenSpec,
    BacktestResult? Holdout,
    IReadOnlyList<SensitivityPoint> Sensitivity,
    IReadOnlyList<CriterionCheck> Checks,
    bool IsBaseline,
    bool Passed);

public sealed record PreRegistration(
    string Symbol, string Interval, DateTime HoldoutFrom, DateTime HoldoutTo, string DataFingerprint,
    IReadOnlyList<StrategySpec> FrozenSpecs, AcceptanceCriteria Criteria, CostModel Costs, RiskSettings Risk, DateTime RegisteredAt)
{
    public string Hash()
    {
        var json = JsonSerializer.Serialize(this with { RegisteredAt = default });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
    }
}

public sealed record ResearchVerdict(bool Passed, string Message, StrategySpec? Selected);

public sealed record ResearchReport
{
    public required DateTime GeneratedAt { get; init; }
    public required string Symbol { get; init; }
    public required string Interval { get; init; }
    public required DateTime DataFrom { get; init; }
    public required DateTime DataTo { get; init; }
    public required int Bars { get; init; }
    public required DateTime HoldoutFrom { get; init; }
    public required DateTime HoldoutTo { get; init; }
    public required string PreRegistrationHash { get; init; }
    public required PreRegistration PreRegistration { get; init; }
    public required IReadOnlyList<CandidateReport> Candidates { get; init; }
    public required ResearchVerdict Verdict { get; init; }
    public required IReadOnlyList<string> Assumptions { get; init; }
    public required string MachineLearningNote { get; init; }
}

public static class Verdicts
{
    public const string NotEnoughEvidence = "Chưa đủ bằng chứng để giao dịch Live";
}

public sealed class HoldoutAlreadyOpenedException(string message) : Exception(message);

public sealed record HoldoutLedgerEntry(string Key, string PreRegistrationHash, DateTime OpenedAt, string Summary);

/// <summary>
/// Sổ ghi nhận việc mở tập holdout. Mỗi vùng holdout (symbol, interval, khoảng thời gian) chỉ được
/// mở với MỘT bộ tham số/tiêu chí đã chốt; chạy lại với cấu hình khác sẽ bị từ chối để tránh
/// "tối ưu trên holdout".
/// </summary>
public interface IHoldoutLedger
{
    HoldoutLedgerEntry? Find(string key);
    void Record(HoldoutLedgerEntry entry);
}

public sealed class FileHoldoutLedger(string path) : IHoldoutLedger
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    private List<HoldoutLedgerEntry> Load() =>
        File.Exists(path) ? JsonSerializer.Deserialize<List<HoldoutLedgerEntry>>(File.ReadAllText(path)) ?? new() : new();

    public HoldoutLedgerEntry? Find(string key) => Load().FirstOrDefault(e => e.Key == key);

    public void Record(HoldoutLedgerEntry entry)
    {
        var all = Load();
        all.Add(entry);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(all, Opts));
    }
}

public sealed class InMemoryHoldoutLedger : IHoldoutLedger
{
    private readonly List<HoldoutLedgerEntry> _e = new();
    public HoldoutLedgerEntry? Find(string key) => _e.FirstOrDefault(x => x.Key == key);
    public void Record(HoldoutLedgerEntry entry) => _e.Add(entry);
}

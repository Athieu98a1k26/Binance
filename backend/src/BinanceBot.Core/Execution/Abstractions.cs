using BinanceBot.Core.Domain;

namespace BinanceBot.Core.Execution;

public enum OrderStatus { New, PartiallyFilled, Filled, Canceled, Rejected, Expired, Unknown }
public enum AlgoStatus { New, Triggered, Finished, Canceled, Rejected, Expired, Unknown }

public sealed record OrderResult(
    string ClientOrderId, long OrderId, OrderSide Side, decimal OrigQty, decimal ExecutedQty, decimal AvgPrice,
    OrderStatus Status, bool ReduceOnly, DateTime UpdateTime)
{
    public bool IsFinal => Status is OrderStatus.Filled or OrderStatus.Canceled or OrderStatus.Rejected or OrderStatus.Expired;
}

public sealed record AlgoOrderResult(
    string ClientAlgoId, long AlgoId, OrderSide Side, decimal Quantity, decimal TriggerPrice, AlgoStatus Status,
    bool ReduceOnly, bool ClosePosition, string OrderType, string WorkingType);

public sealed record PositionInfo(
    string Symbol, decimal SignedQty, decimal EntryPrice, decimal MarkPrice, decimal LiquidationPrice, int Leverage,
    decimal IsolatedMargin, decimal UnrealizedPnl, string MarginType)
{
    public PositionSide Side => SideExtensions.FromSignedQty(SignedQty);
    public decimal AbsQty => Math.Abs(SignedQty);
    public static PositionInfo Flat(string symbol) => new(symbol, 0, 0, 0, 0, 0, 0, 0, "isolated");
}

public sealed record AccountConfig(bool DualSidePosition, string MarginType, int Leverage);
public sealed record AccountBalance(decimal WalletBalance, decimal AvailableBalance);
public sealed record IncomeRecord(DateTime Time, string IncomeType, decimal Amount, string Symbol);
public sealed record MarketSnapshot(decimal LastPrice, decimal MarkPrice, decimal LastFundingRate, DateTime NextFundingTime, DateTime Time);

/// <summary>Lỗi sàn trả về rõ ràng (lệnh chắc chắn KHÔNG được chấp nhận).</summary>
public class ExchangeRejectedException(int code, string message) : Exception($"[{code}] {message}")
{
    public int Code { get; } = code;
}

/// <summary>Không biết lệnh đã tới sàn hay chưa (timeout, đứt kết nối giữa chừng, 5xx). PHẢI đối soát trước khi gửi lại.</summary>
public class ExchangeTimeoutException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Không kết nối được tới sàn (chưa gửi được yêu cầu).</summary>
public class ExchangeUnavailableException(string message, Exception? inner = null) : ExchangeTimeoutException(message, inner);

/// <summary>Đã thử đối soát nhưng vẫn không xác định được trạng thái lệnh — không được gửi lại.</summary>
public sealed class OrderOutcomeUnknownException(string clientId) : Exception($"Không xác định được trạng thái lệnh {clientId} sau khi đối soát");

public static class BinanceErrorCodes
{
    public const int OrderDoesNotExist = -2013;
    public const int OrderWouldImmediatelyTrigger = -2021;
    public const int ReduceOnlyRejected = -2022;
    public const int DuplicateClientOrderId = -4116;
    public const int NoNeedToChangeMarginType = -4046;
    public const int NoNeedToChangePositionMode = -4059;
}

/// <summary>Các thao tác có ký (Demo/Live) hoặc mô phỏng (Paper).</summary>
public interface IExchangeClient
{
    TradingMode Mode { get; }
    Task<AccountConfig> GetAccountConfigAsync(string symbol, CancellationToken ct = default);
    Task SetOneWayModeAsync(CancellationToken ct = default);
    Task SetIsolatedMarginAsync(string symbol, CancellationToken ct = default);
    Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct = default);
    Task<AccountBalance> GetBalanceAsync(CancellationToken ct = default);
    Task<PositionInfo> GetPositionAsync(string symbol, CancellationToken ct = default);

    Task<OrderResult> PlaceMarketOrderAsync(string symbol, OrderSide side, decimal quantity, bool reduceOnly, string clientOrderId, CancellationToken ct = default);
    /// <summary>null nếu sàn xác nhận lệnh không tồn tại (-2013).</summary>
    Task<OrderResult?> QueryOrderAsync(string symbol, string clientOrderId, CancellationToken ct = default);
    Task<OrderResult?> CancelOrderAsync(string symbol, string clientOrderId, CancellationToken ct = default);

    Task<AlgoOrderResult> PlaceStopMarketAsync(string symbol, OrderSide side, decimal quantity, decimal triggerPrice, string workingType, string clientAlgoId, CancellationToken ct = default);
    /// <summary>null nếu sàn xác nhận không tồn tại.</summary>
    Task<AlgoOrderResult?> QueryAlgoOrderAsync(string symbol, string clientAlgoId, CancellationToken ct = default);
    Task CancelAlgoOrderAsync(string symbol, string clientAlgoId, CancellationToken ct = default);
    Task<IReadOnlyList<AlgoOrderResult>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct = default);

    Task<IReadOnlyList<IncomeRecord>> GetIncomeAsync(string symbol, DateTime since, CancellationToken ct = default);
}

/// <summary>Dữ liệu thị trường công khai (không cần key).</summary>
public interface IMarketDataClient
{
    Task<IReadOnlyList<Candle>> GetClosedKlinesAsync(string symbol, string interval, int limit, DateTime now, CancellationToken ct = default);
    Task<MarketSnapshot> GetSnapshotAsync(string symbol, CancellationToken ct = default);
    Task<SymbolFilters> GetSymbolFiltersAsync(string symbol, CancellationToken ct = default);
    Task<IReadOnlyList<FundingEvent>> GetFundingHistoryAsync(string symbol, DateTime from, DateTime to, CancellationToken ct = default);
}

/// <summary>Sàn mô phỏng nhận giá thị trường để kích hoạt stop / thanh lý / funding.</summary>
public interface ISimulatedExchange
{
    void OnMinuteBar(Candle trade, decimal markClose);
    void OnMarket(MarketSnapshot snapshot);
    void ApplyFunding(decimal rate, decimal markPrice, DateTime time);
}

public enum JournalKind { Entry, Exit, StopLoss }
public enum JournalStatus { Pending, Submitted, PartiallyFilled, Filled, Active, Canceled, Rejected, Expired, Unknown, NotSubmitted }

public sealed class OrderJournalEntry
{
    public string ClientOrderId { get; set; } = "";
    public TradingMode Mode { get; set; }
    public string Symbol { get; set; } = "";
    public JournalKind Kind { get; set; }
    public OrderSide Side { get; set; }
    public decimal Quantity { get; set; }
    public decimal? TriggerPrice { get; set; }
    public bool ReduceOnly { get; set; }
    public JournalStatus Status { get; set; }
    public long? ExchangeOrderId { get; set; }
    public decimal ExecutedQty { get; set; }
    public decimal AvgPrice { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public bool IsUnresolved => Status is JournalStatus.Pending or JournalStatus.Submitted or JournalStatus.Unknown or JournalStatus.PartiallyFilled;
}

public interface IOrderJournal
{
    Task<OrderJournalEntry?> GetAsync(string clientOrderId, CancellationToken ct = default);
    Task UpsertAsync(OrderJournalEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<OrderJournalEntry>> GetUnresolvedAsync(TradingMode mode, string symbol, CancellationToken ct = default);
}

/// <summary>Trạng thái điều khiển + trạng thái chạy được lưu bền (DB) để chịu được khởi động lại.</summary>
public sealed class BotControl
{
    public TradingMode Mode { get; set; }
    public string Symbol { get; set; } = "";
    public bool EntriesPaused { get; set; }
    public string? PauseReason { get; set; }
    public bool StopFailureLock { get; set; }
    public string? StopFailureReason { get; set; }
    public bool DrawdownLock { get; set; }
    public bool AccountConfigVerified { get; set; }
    public string? AccountConfigError { get; set; }
    public DateTime? LastProcessedBarTime { get; set; }
    public DateTime? DayStartDate { get; set; }
    public decimal DayStartEquity { get; set; }
    public decimal PeakEquity { get; set; }
    public decimal? ActiveStopPrice { get; set; }
    public string? ActiveStopClientId { get; set; }
    public DateTime? DailyLimitNotifiedDate { get; set; }
    public bool ConnectionAlertActive { get; set; }
    public DateTime? LastExchangeContact { get; set; }
    public DateTime? NextFundingTime { get; set; }
    public DateTime? LastMinuteBarFed { get; set; }
    public string? LastSignal { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public interface IBotStateStore
{
    Task<BotControl> GetControlAsync(TradingMode mode, CancellationToken ct = default);
    Task SaveControlAsync(BotControl control, CancellationToken ct = default);
    Task SaveSnapshotAsync(BotSnapshot snapshot, CancellationToken ct = default);
    Task AddEventAsync(BotEvent evt, CancellationToken ct = default);
}

public enum AlertKind { OrderFilled, OrderRejected, StopNotConfirmed, RiskLimit, ConnectionLost, ConnectionRestored, DailySummary, Info, LiveGuard }

public sealed record BotEvent(DateTime Time, TradingMode Mode, AlertKind Kind, string Level, string Message)
{
    /// <summary>Symbol phát sinh sự kiện (để lọc theo coin). Mặc định rỗng; được gán bởi store theo phạm vi symbol.</summary>
    public string Symbol { get; init; } = "";
}

public interface INotifier
{
    /// <summary>Gửi cảnh báo. Implementation phải ghi rõ PAPER/DEMO/LIVE trong mỗi tin.</summary>
    Task NotifyAsync(TradingMode mode, AlertKind kind, string message, CancellationToken ct = default);
}

public sealed record ProtectiveOrderView(string ClientAlgoId, string Side, decimal Quantity, decimal TriggerPrice, string Status, bool ReduceOnly, string WorkingType);

public sealed record BotSnapshot
{
    public required TradingMode Mode { get; init; }
    public required string Symbol { get; init; }
    public required string Interval { get; init; }
    public required string Strategy { get; init; }
    public required DateTime UpdatedAt { get; init; }
    public PositionSide PositionSide { get; init; }
    public decimal Quantity { get; init; }
    public decimal EntryPrice { get; init; }
    public decimal MarkPrice { get; init; }
    public decimal LastPrice { get; init; }
    public int Leverage { get; init; }
    public decimal IsolatedMargin { get; init; }
    public decimal LiquidationPrice { get; init; }
    public decimal UnrealizedPnl { get; init; }
    public IReadOnlyList<ProtectiveOrderView> ProtectiveOrders { get; init; } = Array.Empty<ProtectiveOrderView>();
    public bool StopVerified { get; init; }
    public decimal WalletBalance { get; init; }
    public decimal Equity { get; init; }
    public decimal DayStartEquity { get; init; }
    public decimal PeakEquity { get; init; }
    public decimal DrawdownPct { get; init; }
    public decimal TodayRealizedPnl { get; init; }
    public decimal TodayFees { get; init; }
    public decimal TodayFunding { get; init; }
    public decimal TodayNetPnl { get; init; }
    public decimal TotalRealizedPnl { get; init; }
    public decimal TotalFees { get; init; }
    public decimal TotalFunding { get; init; }
    public decimal TotalNetPnl { get; init; }
    public bool EntriesPaused { get; init; }
    public bool StopFailureLock { get; init; }
    public bool DrawdownLock { get; init; }
    public bool AccountConfigVerified { get; init; }
    public IReadOnlyList<string> RiskBlocks { get; init; } = Array.Empty<string>();
    public string? LastSignal { get; init; }
    public DateTime? LastBarTime { get; init; }
    public bool ConnectionOk { get; init; }
    public DateTime? LastExchangeContact { get; init; }
    public string? LiveGuardStatus { get; init; }
}

public static class ClientIds
{
    // Binance: ^[\.A-Z\:/a-z0-9_-]{1,36}$
    private static string M(TradingMode m) => m switch { TradingMode.Paper => "p", TradingMode.Demo => "d", TradingMode.Live => "l", _ => "b" };

    /// <summary>Mã symbol ngắn (loại USDT/USDC, chữ-số, tối đa 6) để clientOrderId KHÔNG trùng giữa các coin.</summary>
    private static string Sym(string symbol)
    {
        var s = (symbol ?? "").ToLowerInvariant();
        if (s.EndsWith("usdt") || s.EndsWith("usdc") || s.EndsWith("busd")) s = s[..^4];
        return new string(s.Where(char.IsLetterOrDigit).Take(6).ToArray());
    }

    /// <summary>Xác định theo nến tín hiệu + symbol → khởi động lại không tạo lệnh vào trùng, và không đụng coin khác.</summary>
    public static string Entry(TradingMode m, string symbol, DateTime signalBar, PositionSide side) =>
        $"bb{M(m)}{Sym(symbol)}-e-{signalBar:yyMMddHH}-{(side == PositionSide.Long ? "L" : "S")}";
    public static string Exit(TradingMode m, string symbol, string tag, int round) => $"bb{M(m)}{Sym(symbol)}-x-{tag}-{round}";
    public static string Stop(TradingMode m, string symbol, string tag, int attempt) => $"bb{M(m)}{Sym(symbol)}-s-{tag}-{attempt}";
}

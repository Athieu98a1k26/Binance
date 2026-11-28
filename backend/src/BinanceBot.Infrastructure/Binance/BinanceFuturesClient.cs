using System.Text.Json;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;

namespace BinanceBot.Infrastructure.Binance;

/// <summary>
/// Client có ký cho Binance USDⓈ-M Futures (Demo hoặc Live). Chỉ khởi tạo qua <see cref="ExchangeClientFactory"/>,
/// nơi kiểm tra khóa Live.
/// Lệnh điều kiện (STOP_MARKET) dùng Algo Service: /fapi/v1/algoOrder (Binance đã chuyển lệnh điều kiện khỏi /fapi/v1/order).
/// </summary>
public sealed class BinanceFuturesClient : IExchangeClient
{
    private readonly BinanceHttp _h;
    public TradingMode Mode { get; }

    internal BinanceFuturesClient(BinanceHttp http, TradingMode mode)
    {
        if (mode is not (TradingMode.Demo or TradingMode.Live)) throw new ArgumentException("Chỉ dùng cho Demo/Live");
        _h = http;
        Mode = mode;
    }

    private static KeyValuePair<string, string?> P(string k, string? v) => new(k, v);

    // ------------------------------------------------------------------ Account

    public async Task<AccountConfig> GetAccountConfigAsync(string symbol, CancellationToken ct = default)
    {
        var dual = await _h.SignedAsync(HttpMethod.Get, "/fapi/v1/positionSide/dual", null, ct);
        var (marginType, lev) = await GetSymbolConfigAsync(symbol, ct);
        return new AccountConfig(dual.B("dualSidePosition"), marginType, lev);
    }

    private async Task<(string MarginType, int Leverage)> GetSymbolConfigAsync(string symbol, CancellationToken ct)
    {
        var cfg = await _h.SignedAsync(HttpMethod.Get, "/fapi/v1/symbolConfig", new[] { P("symbol", symbol) }, ct);
        var row = cfg.ValueKind == JsonValueKind.Array ? cfg.EnumerateArray().FirstOrDefault() : cfg;
        if (row.ValueKind != JsonValueKind.Object) return ("unknown", 0);
        var mt = row.S("marginType").ToUpperInvariant() switch { "ISOLATED" => "isolated", "CROSSED" or "CROSS" => "cross", var x => x.ToLowerInvariant() };
        return (mt, (int)row.L("leverage"));
    }

    public async Task SetOneWayModeAsync(CancellationToken ct = default)
    {
        try { await _h.SignedAsync(HttpMethod.Post, "/fapi/v1/positionSide/dual", new[] { P("dualSidePosition", "false") }, ct); }
        catch (ExchangeRejectedException e) when (e.Code == BinanceErrorCodes.NoNeedToChangePositionMode) { }
    }

    public async Task SetIsolatedMarginAsync(string symbol, CancellationToken ct = default)
    {
        try { await _h.SignedAsync(HttpMethod.Post, "/fapi/v1/marginType", new[] { P("symbol", symbol), P("marginType", "ISOLATED") }, ct); }
        catch (ExchangeRejectedException e) when (e.Code == BinanceErrorCodes.NoNeedToChangeMarginType) { }
    }

    public async Task SetLeverageAsync(string symbol, int leverage, CancellationToken ct = default) =>
        await _h.SignedAsync(HttpMethod.Post, "/fapi/v1/leverage", new[] { P("symbol", symbol), P("leverage", leverage.ToString()) }, ct);

    public async Task<AccountBalance> GetBalanceAsync(CancellationToken ct = default)
    {
        var arr = await _h.SignedAsync(HttpMethod.Get, "/fapi/v2/balance", null, ct);
        foreach (var a in arr.EnumerateArray())
            if (a.S("asset") == "USDT") return new AccountBalance(a.D("balance"), a.D("availableBalance"));
        return new AccountBalance(0, 0);
    }

    public async Task<PositionInfo> GetPositionAsync(string symbol, CancellationToken ct = default)
    {
        var arr = await _h.SignedAsync(HttpMethod.Get, "/fapi/v3/positionRisk", new[] { P("symbol", symbol) }, ct);
        var (marginType, lev) = await GetSymbolConfigAsync(symbol, ct);
        foreach (var p in arr.EnumerateArray())
        {
            if (p.S("symbol") != symbol) continue;
            var ps = p.S("positionSide");
            if (ps is not ("BOTH" or "")) continue; // One-way dùng BOTH
            var amt = p.D("positionAmt");
            if (amt == 0) continue;
            var isoMargin = p.D("isolatedMargin");
            if (isoMargin == 0) isoMargin = p.D("isolatedWallet");
            return new PositionInfo(symbol, amt, p.D("entryPrice"), p.D("markPrice"), p.D("liquidationPrice"), lev,
                isoMargin, p.D("unRealizedProfit"), marginType);
        }
        var mark = arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0 ? arr[0].D("markPrice") : 0m;
        return PositionInfo.Flat(symbol) with { MarkPrice = mark, Leverage = lev, MarginType = marginType };
    }

    // ------------------------------------------------------------------ Orders

    public async Task<OrderResult> PlaceMarketOrderAsync(string symbol, OrderSide side, decimal quantity, bool reduceOnly, string clientOrderId, CancellationToken ct = default)
    {
        var q = new List<KeyValuePair<string, string?>>
        {
            P("symbol", symbol), P("side", side.ToBinance()), P("type", "MARKET"), P("quantity", BinanceHttp.Num(quantity)),
            P("newClientOrderId", clientOrderId), P("newOrderRespType", "RESULT"),
        };
        if (reduceOnly) q.Add(P("reduceOnly", "true"));
        return ParseOrder(await _h.SignedAsync(HttpMethod.Post, "/fapi/v1/order", q, ct));
    }

    public async Task<OrderResult?> QueryOrderAsync(string symbol, string clientOrderId, CancellationToken ct = default)
    {
        try
        {
            return ParseOrder(await _h.SignedAsync(HttpMethod.Get, "/fapi/v1/order", new[] { P("symbol", symbol), P("origClientOrderId", clientOrderId) }, ct));
        }
        catch (ExchangeRejectedException e) when (e.Code == BinanceErrorCodes.OrderDoesNotExist) { return null; }
    }

    public async Task<OrderResult?> CancelOrderAsync(string symbol, string clientOrderId, CancellationToken ct = default)
    {
        try
        {
            return ParseOrder(await _h.SignedAsync(HttpMethod.Delete, "/fapi/v1/order", new[] { P("symbol", symbol), P("origClientOrderId", clientOrderId) }, ct));
        }
        catch (ExchangeRejectedException e) when (e.Code is -2011 or BinanceErrorCodes.OrderDoesNotExist)
        {
            // Đã khớp/hết hạn trước khi hủy → lấy trạng thái cuối
            return await QueryOrderAsync(symbol, clientOrderId, ct);
        }
    }

    internal static OrderResult ParseOrder(JsonElement o) => new(
        o.S("clientOrderId"), o.L("orderId"), o.S("side") == "BUY" ? OrderSide.Buy : OrderSide.Sell,
        o.D("origQty"), o.D("executedQty"), o.D("avgPrice"),
        o.S("status") switch
        {
            "NEW" => OrderStatus.New,
            "PARTIALLY_FILLED" => OrderStatus.PartiallyFilled,
            "FILLED" => OrderStatus.Filled,
            "CANCELED" => OrderStatus.Canceled,
            "REJECTED" => OrderStatus.Rejected,
            "EXPIRED" or "EXPIRED_IN_MATCH" => OrderStatus.Expired,
            _ => OrderStatus.Unknown,
        },
        o.B("reduceOnly"), J.T(o.L("updateTime")));

    // ------------------------------------------------------------------ Algo (conditional) orders

    public async Task<AlgoOrderResult> PlaceStopMarketAsync(string symbol, OrderSide side, decimal quantity, decimal triggerPrice, string workingType, string clientAlgoId, CancellationToken ct = default)
    {
        var q = new[]
        {
            P("algoType", "CONDITIONAL"), P("symbol", symbol), P("side", side.ToBinance()), P("type", "STOP_MARKET"),
            P("quantity", BinanceHttp.Num(quantity)), P("triggerPrice", BinanceHttp.Num(triggerPrice)),
            P("workingType", workingType), P("reduceOnly", "true"), P("priceProtect", "true"),
            P("clientAlgoId", clientAlgoId), P("newOrderRespType", "RESULT"),
        };
        return ParseAlgo(await _h.SignedAsync(HttpMethod.Post, "/fapi/v1/algoOrder", q, ct));
    }

    public async Task<AlgoOrderResult?> QueryAlgoOrderAsync(string symbol, string clientAlgoId, CancellationToken ct = default)
    {
        try
        {
            var r = await _h.SignedAsync(HttpMethod.Get, "/fapi/v1/algoOrder", new[] { P("clientAlgoId", clientAlgoId) }, ct);
            return r.ValueKind == JsonValueKind.Object && r.TryGetProperty("clientAlgoId", out _) ? ParseAlgo(r) : null;
        }
        catch (ExchangeRejectedException e) when (IsNotFound(e)) { return null; }
    }

    public async Task CancelAlgoOrderAsync(string symbol, string clientAlgoId, CancellationToken ct = default) =>
        await _h.SignedAsync(HttpMethod.Delete, "/fapi/v1/algoOrder", new[] { P("clientAlgoId", clientAlgoId) }, ct);

    public async Task<IReadOnlyList<AlgoOrderResult>> GetOpenAlgoOrdersAsync(string symbol, CancellationToken ct = default)
    {
        var r = await _h.SignedAsync(HttpMethod.Get, "/fapi/v1/openAlgoOrders", new[] { P("symbol", symbol) }, ct);
        var arr = r.ValueKind == JsonValueKind.Array ? r : r.TryGetProperty("orders", out var o) ? o : default;
        if (arr.ValueKind != JsonValueKind.Array) return Array.Empty<AlgoOrderResult>();
        return arr.EnumerateArray().Select(ParseAlgo).Where(a => a.Status == AlgoStatus.New).ToList();
    }

    /// <summary>
    /// Mã lỗi "không tồn tại" của algo order chưa được Binance công bố rõ; chấp nhận -2013 hoặc thông điệp tương ứng.
    /// Cần xác nhận lại trên Demo (xem README, mục "Cần credentials Demo").
    /// </summary>
    private static bool IsNotFound(ExchangeRejectedException e) =>
        e.Code == BinanceErrorCodes.OrderDoesNotExist
        || e.Message.Contains("not exist", StringComparison.OrdinalIgnoreCase)
        || e.Message.Contains("not found", StringComparison.OrdinalIgnoreCase);

    internal static AlgoOrderResult ParseAlgo(JsonElement a) => new(
        a.S("clientAlgoId"), a.L("algoId"), a.S("side") == "BUY" ? OrderSide.Buy : OrderSide.Sell,
        a.D("quantity"), a.D("triggerPrice"),
        a.S("algoStatus") switch
        {
            "NEW" => AlgoStatus.New,
            "TRIGGERING" or "TRIGGERED" => AlgoStatus.Triggered,
            "FINISHED" => AlgoStatus.Finished,
            "CANCELED" or "CANCELLED" => AlgoStatus.Canceled,
            "REJECTED" => AlgoStatus.Rejected,
            "EXPIRED" => AlgoStatus.Expired,
            _ => AlgoStatus.Unknown,
        },
        a.B("reduceOnly"), a.B("closePosition"), a.S("orderType") is { Length: > 0 } t ? t : a.S("type"), a.S("workingType"));

    // ------------------------------------------------------------------ Income / brackets

    public async Task<IReadOnlyList<IncomeRecord>> GetIncomeAsync(string symbol, DateTime since, CancellationToken ct = default)
    {
        var list = new List<IncomeRecord>();
        var start = J.Ms(since);
        for (int page = 0; page < 20; page++)
        {
            var arr = await _h.SignedAsync(HttpMethod.Get, "/fapi/v1/income",
                new[] { P("symbol", symbol), P("startTime", start.ToString()), P("limit", "1000") }, ct);
            int n = 0;
            long last = start;
            foreach (var i in arr.EnumerateArray())
            {
                n++;
                last = Math.Max(last, i.L("time"));
                list.Add(new IncomeRecord(J.T(i.L("time")), i.S("incomeType"), i.D("income"), i.S("symbol")));
            }
            if (n < 1000) break;
            start = last + 1;
        }
        return list;
    }

    public async Task<IReadOnlyList<MaintenanceTier>> GetLeverageBracketsAsync(string symbol, CancellationToken ct = default)
    {
        var r = await _h.SignedAsync(HttpMethod.Get, "/fapi/v1/leverageBracket", new[] { P("symbol", symbol) }, ct);
        var row = r.ValueKind == JsonValueKind.Array ? r[0] : r;
        return row.GetProperty("brackets").EnumerateArray()
            .Select(b => new MaintenanceTier(b.D("notionalFloor"), b.D("notionalCap"), b.D("maintMarginRatio"), b.D("cum"), (int)b.L("initialLeverage")))
            .OrderBy(t => t.NotionalFloor).ToList();
    }
}

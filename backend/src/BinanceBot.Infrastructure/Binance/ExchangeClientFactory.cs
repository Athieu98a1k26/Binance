using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Infrastructure.Binance;

public sealed class LiveTradingLockedException(string message) : Exception(message);

/// <summary>
/// Điểm DUY NHẤT tạo client có ký. Live chỉ được tạo khi <see cref="LiveGuard"/> trả Allowed = true —
/// không có đường nào khác để trỏ tới fapi.binance.com bằng API key.
/// </summary>
public static class ExchangeClientFactory
{
    public static BinanceFuturesClient CreateDemo(HttpClient http, BinanceOptions o, ILogger? log = null)
    {
        if (!o.HasCredentials) throw new InvalidOperationException("Chế độ DEMO cần Binance__ApiKey và Binance__ApiSecret (key của Binance Futures Demo).");
        if (Uri.TryCreate(o.DemoBaseUrl, UriKind.Absolute, out var u) && u.Host.Equals(new Uri(o.LiveBaseUrl).Host, StringComparison.OrdinalIgnoreCase))
            throw new LiveTradingLockedException("DemoBaseUrl đang trỏ tới máy chủ Live — từ chối.");
        return new BinanceFuturesClient(new BinanceHttp(http, o.DemoBaseUrl, o.ApiKey, o.ApiSecret, o.RecvWindowMs, log), TradingMode.Demo);
    }

    public static BinanceFuturesClient CreateLive(HttpClient http, BinanceOptions o, LiveGuardResult guard, ILogger? log = null)
    {
        if (!guard.Allowed) throw new LiveTradingLockedException(guard.Describe());
        if (!o.HasCredentials) throw new InvalidOperationException("Chế độ LIVE cần API key.");
        return new BinanceFuturesClient(new BinanceHttp(http, o.LiveBaseUrl, o.ApiKey, o.ApiSecret, o.RecvWindowMs, log), TradingMode.Live);
    }

    /// <summary>Dữ liệu thị trường: Demo dùng máy chủ Demo (giá khớp lệnh ở đó), còn lại dùng dữ liệu thật công khai.</summary>
    public static BinanceMarketDataClient CreateMarketData(HttpClient http, BinanceOptions o, TradingMode mode) =>
        new(new BinanceHttp(http, mode == TradingMode.Demo ? o.DemoBaseUrl : o.PublicBaseUrl));
}

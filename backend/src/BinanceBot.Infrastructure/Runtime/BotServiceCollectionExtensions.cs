using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Core.Research;
using BinanceBot.Infrastructure.Binance;
using BinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BinanceBot.Infrastructure.Runtime;

public static class BotServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký toàn bộ dịch vụ bot: DB, stores, notifier nội bộ, dữ liệu thị trường công khai.
    /// <paramref name="runLoop"/> = true thì chạy vòng lặp Paper (dùng cho Api/Worker loop).
    /// </summary>
    public static IServiceCollection AddBinanceBot(this IServiceCollection services, IConfiguration config, bool runLoop)
    {
        var symbols = BindSymbols(config);
        var settings = BindTradingSettings(config) with { Symbol = symbols[0] };
        var binance = BindBinanceOptions(config);
        var conn = config.GetConnectionString("Postgres")
                   ?? "Host=localhost;Port=5432;Database=binancebot;Username=binancebot;Password=binancebot";

        var priorityRaw = config["Trading:Priority"];
        var priority = string.IsNullOrWhiteSpace(priorityRaw)
            ? symbols
            : priorityRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => s.ToUpperInvariant()).ToList();
        var portfolio = config.GetValue("Trading:Portfolio", false);

        services.AddSingleton(settings);
        services.AddSingleton(binance);
        services.AddSingleton(new BotSymbolList(symbols, priority, portfolio));
        services.AddSingleton<BotHealth>();

        services.AddDbContextFactory<BotDbContext>(o => o.UseNpgsql(conn));

        services.AddHttpClient("binance-public", c => c.Timeout = TimeSpan.FromSeconds(binance.TimeoutSeconds));
        services.AddHttpClient("telegram", c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<IMarketDataClient>(sp =>
        {
            var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient("binance-public");
            return new BinanceMarketDataClient(new BinanceHttp(http, binance.PublicBaseUrl));
        });

        services.AddSingleton<EfOrderJournal>();
        services.AddSingleton<IOrderJournal>(sp => sp.GetRequiredService<EfOrderJournal>());
        services.AddSingleton<EfBotStateStore>();
        services.AddSingleton<TelegramNotifier>();
        services.AddSingleton<INotifier>(sp => sp.GetRequiredService<TelegramNotifier>());
        services.AddSingleton<PaperStateStore>();
        services.AddSingleton<ReportStore>();
        services.AddSingleton<DemoVerificationStore>();
        services.AddSingleton<LiveApprovalStore>();
        services.AddSingleton<IHoldoutLedger, DbHoldoutLedger>();
        services.AddSingleton<ResearchService>();

        if (runLoop && settings.Mode == TradingMode.Paper)
        {
            if (portfolio) services.AddHostedService<PortfolioLoop>();
            else services.AddHostedService<PaperTradingLoop>();
        }

        return services;
    }

    /// <summary>Danh sách symbol đa-coin. Ưu tiên Trading:Symbols (phân tách bằng dấu phẩy), nếu trống thì dùng Trading:Symbol.</summary>
    public static IReadOnlyList<string> BindSymbols(IConfiguration config)
    {
        var raw = config["Trading:Symbols"];
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(raw))
            list.AddRange(raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant()).Distinct());
        if (list.Count == 0)
        {
            var single = config["Trading:Symbol"];
            list.Add(string.IsNullOrWhiteSpace(single) ? "BTCUSDT" : single.ToUpperInvariant());
        }
        return list;
    }

    public static TradingSettings BindTradingSettings(IConfiguration config)
    {
        var s = new TradingSettings();
        var t = config.GetSection("Trading");
        if (t.Exists())
        {
            var mode = t["Mode"];
            if (!string.IsNullOrWhiteSpace(mode) && Enum.TryParse<TradingMode>(mode, true, out var m)) s = s with { Mode = m };
            if (t["Symbol"] is { Length: > 0 } sym) s = s with { Symbol = sym };
            if (t["Interval"] is { Length: > 0 } itv) s = s with { Interval = itv };
            if (decimal.TryParse(t["PaperInitialBalance"], out var bal)) s = s with { PaperInitialBalance = bal };
            if (int.TryParse(t["LoopSeconds"], out var loop) && loop > 0) s = s with { LoopSeconds = loop };
            var fam = t["StrategyFamily"];
            if (!string.IsNullOrWhiteSpace(fam))
            {
                var allowShort = !bool.TryParse(t["AllowShort"], out var sh) || sh;
                var spec = Core.Strategies.StrategyFactory.Grid(fam, allowShort).FirstOrDefault();
                if (spec is not null)
                {
                    var customParams = new Dictionary<string, decimal>(spec.Params);
                    var paramSection = t.GetSection("StrategyParams");
                    if (paramSection.Exists())
                    {
                        foreach (var child in paramSection.GetChildren())
                            if (decimal.TryParse(child.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pv))
                                customParams[child.Key] = pv;
                    }
                    s = s with { Strategy = spec with { Params = customParams } };
                }
            }
        }
        // Phạm vi hiện tại: chỉ chạy Paper (nến thật, mô phỏng). Không Demo/Live.
        if (s.Mode is TradingMode.Demo or TradingMode.Live) s = s with { Mode = TradingMode.Paper };
        return s;
    }

    public static BinanceOptions BindBinanceOptions(IConfiguration config)
    {
        var o = new BinanceOptions();
        config.GetSection("Binance").Bind(o);
        return o;
    }
}

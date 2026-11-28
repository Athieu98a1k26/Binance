using System.Net;
using System.Text;
using BinanceBot.Infrastructure.Runtime;

namespace BinanceBot.Worker;

/// <summary>
/// Endpoint sức khỏe tối giản trên 127.0.0.1 (chỉ nội bộ) cho Worker headless — để script deploy /
/// giám sát kiểm tra GET /health/ready. Không mở ra mạng ngoài.
/// </summary>
public sealed class HealthListenerService(BotHealth health, IConfiguration config, ILogger<HealthListenerService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var port = int.TryParse(config["Worker:HealthPort"], out var p) ? p : 5081;
        var prefix = $"http://127.0.0.1:{port}/";
        HttpListener listener;
        try
        {
            listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            listener.Start();
        }
        catch (Exception e)
        {
            logger.LogError(e, "Không mở được health listener tại {Prefix}", prefix);
            return;
        }

        logger.LogInformation("Health listener: GET {Prefix}health/ready", prefix);
        using var reg = stoppingToken.Register(() => { try { listener.Stop(); } catch { } });

        while (!stoppingToken.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogWarning(e, "Lỗi health listener"); continue; }

            try
            {
                var path = ctx.Request.Url?.AbsolutePath ?? "/";
                var ready = health.IsReady();
                int code; object body;
                if (path.StartsWith("/health/live")) { code = 200; body = new { status = "alive" }; }
                else if (path.StartsWith("/health/ready"))
                {
                    code = ready ? 200 : 503;
                    body = new { ready, started = health.Started, lastCycle = health.LastCycleUtc, lastError = health.LastError };
                }
                else { code = 404; body = new { error = "not found" }; }

                var json = System.Text.Json.JsonSerializer.Serialize(body);
                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.StatusCode = code;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes, stoppingToken);
            }
            catch (Exception e) { logger.LogWarning(e, "Lỗi phản hồi health"); }
            finally { try { ctx.Response.Close(); } catch { } }
        }
    }
}

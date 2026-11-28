using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Execution;
using BinanceBot.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Infrastructure.Runtime;

/// <summary>
/// Gửi cảnh báo qua Telegram Bot API (sendMessage) — gửi thẳng nội dung, không thêm tiền tố — có chống spam
/// (gộp tin trùng trong một khoảng thời gian + giãn cách tối thiểu giữa các lần gửi). Luôn ghi log và
/// lưu sự kiện vào DB cho dashboard. Nếu chưa cấu hình BotToken/ChatId thì bỏ qua phần gửi Telegram
/// (chỉ log + DB) — không gây lỗi.
/// Cấu hình: Telegram:BotToken, Telegram:ChatId, Telegram:Enabled, Telegram:DedupeSeconds, Telegram:MinIntervalMs.
/// </summary>
public sealed class TelegramNotifier : INotifier
{
    private readonly EfBotStateStore _state;
    private readonly ILogger<TelegramNotifier> _logger;
    private readonly IHttpClientFactory _httpFactory;
    private readonly string? _token;
    private readonly string? _chatId;
    private readonly bool _enabled;
    private readonly int _dedupeSeconds;
    private readonly int _minIntervalMs;

    private readonly ConcurrentDictionary<string, DateTime> _lastSent = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private DateTime _lastSendUtc = DateTime.MinValue;

    public TelegramNotifier(EfBotStateStore state, IConfiguration config, IHttpClientFactory httpFactory, ILogger<TelegramNotifier> logger)
    {
        _state = state;
        _logger = logger;
        _httpFactory = httpFactory;
        var tg = config.GetSection("Telegram");
        _token = tg["BotToken"];
        _chatId = tg["ChatId"];
        _enabled = tg.GetValue("Enabled", true) && !string.IsNullOrWhiteSpace(_token) && !string.IsNullOrWhiteSpace(_chatId);
        _dedupeSeconds = tg.GetValue("DedupeSeconds", 30);
        _minIntervalMs = tg.GetValue("MinIntervalMs", 1200);
        if (!_enabled)
            _logger.LogInformation("Telegram chưa bật (thiếu BotToken/ChatId) — chỉ ghi log + DB.");
    }

    public async Task NotifyAsync(TradingMode mode, AlertKind kind, string message, CancellationToken ct = default)
    {
        var level = Level(kind);
        // Gửi thẳng nội dung, KHÔNG thêm tiền tố [PAPER]/[DEMO]/[LIVE] (theo yêu cầu).
        if (level == "error") _logger.LogError("{Mode} {Msg}", mode, message);
        else if (level == "warn") _logger.LogWarning("{Mode} {Msg}", mode, message);
        else _logger.LogInformation("{Mode} {Msg}", mode, message);

        try { await _state.AddEventAsync(new BotEvent(DateTime.UtcNow, mode, kind, level, message), ct); }
        catch (Exception e) { _logger.LogWarning(e, "Không lưu được sự kiện vào DB"); }

        if (!_enabled) return;

        // Chống spam: bỏ qua tin trùng (cùng nội dung) trong cửa sổ dedupe.
        var key = $"{mode}|{kind}|{message}";
        var now = DateTime.UtcNow;
        if (_lastSent.TryGetValue(key, out var last) && (now - last).TotalSeconds < _dedupeSeconds)
            return;
        _lastSent[key] = now;
        PruneDedupe(now);

        await SendTelegramAsync(message, ct);
    }

    private async Task SendTelegramAsync(string text, CancellationToken ct)
    {
        await _sendGate.WaitAsync(ct);
        try
        {
            // Giãn cách tối thiểu giữa các lần gửi (tôn trọng giới hạn Telegram).
            var since = (DateTime.UtcNow - _lastSendUtc).TotalMilliseconds;
            if (since < _minIntervalMs) await Task.Delay(_minIntervalMs - (int)since, ct);

            var http = _httpFactory.CreateClient("telegram");
            var url = $"https://api.telegram.org/bot{_token}/sendMessage";
            var payload = JsonSerializer.Serialize(new
            {
                chat_id = _chatId,
                text = text.Length > 4000 ? text[..4000] : text,
                disable_web_page_preview = true,
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(url, content, ct);
            _lastSendUtc = DateTime.UtcNow;
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Gửi Telegram thất bại ({Code}): {Body}", (int)resp.StatusCode,
                    body.Length > 200 ? body[..200] : body);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Lỗi gửi Telegram");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>Gửi một tin TEST tới (botToken, chatId) truyền vào, hoặc cấu hình hiện tại nếu để trống. Trả về (ok, mô tả).</summary>
    public async Task<(bool Ok, string Detail)> SendTestAsync(string? botToken, string? chatId, CancellationToken ct = default)
    {
        var token = string.IsNullOrWhiteSpace(botToken) ? _token : botToken;
        var chat = string.IsNullOrWhiteSpace(chatId) ? _chatId : chatId;
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chat))
            return (false, "Chưa có BotToken/ChatId — nhập vào ô test hoặc đặt trong cấu hình server.");
        try
        {
            var http = _httpFactory.CreateClient("telegram");
            var url = $"https://api.telegram.org/bot{token}/sendMessage";
            var payload = JsonSerializer.Serialize(new
            {
                chat_id = chat,
                text = "✅ Bot Binance Futures — tin nhắn TEST. Nếu bạn nhận được tin này, Telegram đã cấu hình đúng.",
                disable_web_page_preview = true,
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(url, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode) return (true, "Đã gửi — kiểm tra Telegram của bạn.");
            return (false, $"Telegram trả lỗi {(int)resp.StatusCode}: {(body.Length > 200 ? body[..200] : body)}");
        }
        catch (Exception e)
        {
            return (false, "Lỗi gửi: " + e.Message);
        }
    }

    private void PruneDedupe(DateTime now)
    {
        if (_lastSent.Count < 200) return;
        foreach (var kv in _lastSent)
            if ((now - kv.Value).TotalSeconds > _dedupeSeconds * 4)
                _lastSent.TryRemove(kv.Key, out _);
    }

    private static string Level(AlertKind kind) => kind switch
    {
        AlertKind.OrderRejected or AlertKind.StopNotConfirmed or AlertKind.ConnectionLost => "warn",
        AlertKind.RiskLimit or AlertKind.LiveGuard => "warn",
        _ => "info",
    };
}

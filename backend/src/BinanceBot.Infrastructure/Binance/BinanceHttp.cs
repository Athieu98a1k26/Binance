using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BinanceBot.Core.Execution;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Infrastructure.Binance;

/// <summary>
/// Cấu hình Binance. KEY/SECRET chỉ đọc từ biến môi trường của backend (Binance__ApiKey, Binance__ApiSecret),
/// không bao giờ gửi xuống frontend.
/// </summary>
public sealed class BinanceOptions
{
    public string ApiKey { get; set; } = "";
    public string ApiSecret { get; set; } = "";
    /// <summary>Binance Futures Demo (demo trading).</summary>
    public string DemoBaseUrl { get; set; } = "https://demo-fapi.binance.com";
    /// <summary>Production — chỉ dùng khi LiveGuard cho phép.</summary>
    public string LiveBaseUrl { get; set; } = "https://fapi.binance.com";
    /// <summary>Dữ liệu thị trường công khai cho Paper / nghiên cứu.</summary>
    public string PublicBaseUrl { get; set; } = "https://fapi.binance.com";
    public int RecvWindowMs { get; set; } = 5000;
    public int TimeoutSeconds { get; set; } = 10;

    public bool HasCredentials => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret);
}

/// <summary>
/// HTTP thấp tầng cho Binance USDⓈ-M: ký HMAC-SHA256, đồng bộ thời gian, phân loại lỗi:
/// - 4xx có mã lỗi → <see cref="ExchangeRejectedException"/> (chắc chắn không thực hiện);
/// - 5xx / timeout / đứt kết nối khi đang gửi → <see cref="ExchangeTimeoutException"/> (không biết kết quả → phải đối soát);
/// - không kết nối được / bị giới hạn tốc độ (429/418) → <see cref="ExchangeUnavailableException"/>.
/// </summary>
public sealed class BinanceHttp
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string? _apiKey;
    private readonly byte[]? _secret;
    private readonly int _recvWindow;
    private readonly ILogger? _log;
    private readonly Func<DateTime> _now;
    private long _timeOffsetMs;
    private bool _timeSynced;

    public string BaseUrl => _baseUrl;

    public BinanceHttp(HttpClient http, string baseUrl, string? apiKey = null, string? apiSecret = null,
        int recvWindowMs = 5000, ILogger? logger = null, Func<DateTime>? clock = null)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _secret = string.IsNullOrWhiteSpace(apiSecret) ? null : Encoding.UTF8.GetBytes(apiSecret);
        _recvWindow = recvWindowMs;
        _log = logger;
        _now = clock ?? (() => DateTime.UtcNow);
    }

    public static string Num(decimal d) => d.ToString("0.##########", CultureInfo.InvariantCulture);

    public static string BuildQuery(IEnumerable<KeyValuePair<string, string?>> q) =>
        string.Join("&", q.Where(p => p.Value is not null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"));

    public static string Sign(string payload, byte[] secret)
    {
        using var h = new HMACSHA256(secret);
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    public Task<JsonElement> PublicGetAsync(string path, IEnumerable<KeyValuePair<string, string?>>? q = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, path, q?.ToList() ?? new(), signed: false, ct);

    public async Task<JsonElement> SignedAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? q = null, CancellationToken ct = default)
    {
        if (_apiKey is null || _secret is null)
            throw new ExchangeRejectedException(-2014, "Chưa cấu hình Binance API key/secret trên backend");
        if (!_timeSynced) await SyncTimeAsync(ct);
        var list = q?.ToList() ?? new();
        try
        {
            return await SendAsync(method, path, list, signed: true, ct);
        }
        catch (ExchangeRejectedException e) when (e.Code == -1021)
        {
            // Lệch đồng hồ: sàn đã TỪ CHỐI (không thực hiện) → đồng bộ lại rồi gửi lại an toàn
            _log?.LogWarning("Timestamp ngoài recvWindow, đồng bộ lại thời gian");
            await SyncTimeAsync(ct);
            return await SendAsync(method, path, list, signed: true, ct);
        }
    }

    public async Task SyncTimeAsync(CancellationToken ct)
    {
        var before = _now();
        var r = await SendAsync(HttpMethod.Get, "/fapi/v1/time", new(), signed: false, ct);
        var after = _now();
        var server = r.GetProperty("serverTime").GetInt64();
        var local = new DateTimeOffset(before + (after - before) / 2).ToUnixTimeMilliseconds();
        _timeOffsetMs = server - local;
        _timeSynced = true;
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, List<KeyValuePair<string, string?>> q, bool signed, CancellationToken ct)
    {
        var query = new List<KeyValuePair<string, string?>>(q);
        if (signed)
        {
            var ts = new DateTimeOffset(_now()).ToUnixTimeMilliseconds() + _timeOffsetMs;
            query.Add(new("recvWindow", _recvWindow.ToString(CultureInfo.InvariantCulture)));
            query.Add(new("timestamp", ts.ToString(CultureInfo.InvariantCulture)));
        }
        var qs = BuildQuery(query);
        if (signed) qs += (qs.Length > 0 ? "&" : "") + "signature=" + Sign(qs, _secret!);
        var url = _baseUrl + path + (qs.Length > 0 ? "?" + qs : "");

        using var req = new HttpRequestMessage(method, url);
        if (_apiKey is not null) req.Headers.Add("X-MBX-APIKEY", _apiKey);

        HttpResponseMessage resp;
        bool isWrite = method != HttpMethod.Get;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new ExchangeTimeoutException($"Timeout {method} {path}", e);
        }
        catch (HttpRequestException e)
        {
            // Lệnh ghi có thể đã tới sàn trước khi đứt → coi là "không biết kết quả"
            if (isWrite && e.HttpRequestError is not HttpRequestError.NameResolutionError and not HttpRequestError.ConnectionError)
                throw new ExchangeTimeoutException($"Đứt kết nối khi {method} {path}: {e.Message}", e);
            throw new ExchangeUnavailableException($"Không kết nối được {_baseUrl}: {e.Message}", e);
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            var code = (int)resp.StatusCode;
            if (resp.StatusCode is HttpStatusCode.TooManyRequests || code == 418)
                throw new ExchangeUnavailableException($"Bị giới hạn tốc độ ({code}) tại {path}");
            if (code >= 500)
                throw new ExchangeTimeoutException($"Lỗi máy chủ Binance {code} tại {method} {path} — trạng thái lệnh chưa rõ: {Trim(body)}");
            JsonElement json;
            try { json = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body).RootElement.Clone(); }
            catch (JsonException) { throw new ExchangeTimeoutException($"Phản hồi không hợp lệ {code} tại {path}: {Trim(body)}"); }

            if (code >= 400)
            {
                int errCode = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : -code;
                string msg = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("msg", out var m) ? m.GetString() ?? "" : Trim(body);
                throw new ExchangeRejectedException(errCode, msg);
            }
            // Một số endpoint trả 200 kèm {code,msg} khi lỗi
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("code", out var c2) && c2.ValueKind == JsonValueKind.Number
                && c2.GetInt32() < 0 && json.TryGetProperty("msg", out var m2))
                throw new ExchangeRejectedException(c2.GetInt32(), m2.GetString() ?? "");
            return json;
        }
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] : s;
}

internal static class J
{
    public static decimal D(this JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0m;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDecimal(),
            JsonValueKind.String => decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0m,
            _ => 0m,
        };
    }

    public static decimal D(this JsonElement arr, int i) => arr[i].ValueKind == JsonValueKind.Number
        ? arr[i].GetDecimal()
        : decimal.Parse(arr[i].GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);

    public static string S(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString() : "";

    public static long L(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.Number ? v.GetInt64() : long.TryParse(v.GetString(), out var l) ? l : 0 : 0;

    public static bool B(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && v.GetString() == "true"));

    public static DateTime T(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
    public static long Ms(DateTime t) => new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
}

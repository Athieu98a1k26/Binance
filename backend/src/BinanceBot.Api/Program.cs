using System.Text.Json.Serialization;
using BinanceBot.Api;
using BinanceBot.Infrastructure.Runtime;

var builder = WebApplication.CreateBuilder(args);

// Chạy được như Windows Service (SCM báo Running); no-op khi chạy thường/console/Linux.
builder.Services.AddWindowsService();

// Lắng nghe mặc định trên 127.0.0.1 (chỉ nội bộ) — frontend proxy server-side gọi vào.
// Có thể ghi đè bằng ASPNETCORE_URLS / cấu hình Kestrel.
builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// Toàn bộ dịch vụ bot + vòng lặp Paper (nến thật, mô phỏng).
builder.Services.AddBinanceBot(builder.Configuration, runLoop: true);

var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (corsOrigins.Length > 0) p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod();
    else p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
}));

var app = builder.Build();
app.UseCors();

app.MapBotEndpoints();

app.Run();

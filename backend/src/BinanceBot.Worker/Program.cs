using BinanceBot.Infrastructure.Runtime;
using BinanceBot.Worker;

// Worker headless: chạy vòng lặp Paper (nến thật, mô phỏng) + endpoint sức khỏe nội bộ.
// LƯU Ý: chỉ chạy MỘT tiến trình giữ vòng lặp (Api HOẶC Worker), không chạy cả hai cùng lúc
// vì chúng dùng chung trạng thái Paper trong DB.
var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService();
builder.Services.AddBinanceBot(builder.Configuration, runLoop: true);
builder.Services.AddHostedService<HealthListenerService>();

var host = builder.Build();
host.Run();

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BinanceBot.Infrastructure.Persistence;

/// <summary>
/// Factory cho công cụ `dotnet ef` (tạo migration khi thiết kế). Không cần DB thật đang chạy;
/// chỉ cần provider Npgsql để sinh SQL. Chuỗi kết nối thật lấy từ cấu hình lúc chạy.
/// </summary>
public sealed class BotDbContextDesignFactory : IDesignTimeDbContextFactory<BotDbContext>
{
    public BotDbContext CreateDbContext(string[] args)
    {
        var conn = Environment.GetEnvironmentVariable("BINANCEBOT_DB")
                   ?? "Host=localhost;Port=5432;Database=binancebot;Username=binancebot;Password=binancebot";
        var options = new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(conn).Options;
        return new BotDbContext(options);
    }
}

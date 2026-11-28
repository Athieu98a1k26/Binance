namespace BinanceBot.Infrastructure.Runtime;

/// <summary>Danh sách symbol + ưu tiên + chế độ danh mục. Singleton dùng chung cho loop và API.</summary>
public sealed class BotSymbolList(IReadOnlyList<string> symbols, IReadOnlyList<string> priority, bool portfolio)
{
    public IReadOnlyList<string> Symbols { get; } = symbols;
    /// <summary>Thứ tự ưu tiên khi chọn coin để đánh (chế độ danh mục). Đầu danh sách = ưu tiên cao nhất.</summary>
    public IReadOnlyList<string> Priority { get; } = priority;
    /// <summary>true = chế độ danh mục (túi tiền chung, mỗi lúc 1 lệnh); false = mỗi coin một tài khoản riêng.</summary>
    public bool Portfolio { get; } = portfolio;
}

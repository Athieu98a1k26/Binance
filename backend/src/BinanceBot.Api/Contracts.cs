namespace BinanceBot.Api;

public sealed record PauseRequest(string? Reason);

public sealed record TelegramTestRequest(string? BotToken, string? ChatId);

public sealed record ResearchRunRequest(string? Symbol, DateTime? From, DateTime? To);

public sealed record BacktestRequest(
    string? Symbol,
    string? Interval,
    DateTime From,
    DateTime To,
    string? Family,
    bool? AllowShort,
    Dictionary<string, decimal>? Params,
    decimal? InitialEquity);

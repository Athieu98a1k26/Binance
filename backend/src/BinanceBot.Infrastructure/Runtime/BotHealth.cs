namespace BinanceBot.Infrastructure.Runtime;

/// <summary>Trạng thái sức khỏe vòng lặp bot, cho /health/ready. Singleton.</summary>
public sealed class BotHealth
{
    private long _lastCycleTicks;
    public bool Started { get; set; }
    public string? LastError { get; set; }
    public int LoopSeconds { get; set; } = 15;

    public DateTime? LastCycleUtc
    {
        get { var t = Interlocked.Read(ref _lastCycleTicks); return t == 0 ? null : new DateTime(t, DateTimeKind.Utc); }
    }

    public void MarkCycle() => Interlocked.Exchange(ref _lastCycleTicks, DateTime.UtcNow.Ticks);

    /// <summary>Sẵn sàng = đã chạy ít nhất một vòng gần đây (trong 4 chu kỳ).</summary>
    public bool IsReady()
    {
        if (!Started) return false;
        var last = LastCycleUtc;
        if (last is null) return false;
        return (DateTime.UtcNow - last.Value).TotalSeconds <= Math.Max(60, LoopSeconds * 4);
    }
}

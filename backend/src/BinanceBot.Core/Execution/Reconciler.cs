using BinanceBot.Core.Domain;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Core.Execution;

public sealed record ReconcileReport(PositionInfo Position, IReadOnlyList<AlgoOrderResult> Stops, bool StopVerified, IReadOnlyList<string> Actions);

/// <summary>
/// Đối soát trạng thái sàn với nhật ký nội bộ — chạy khi khởi động và mỗi vòng lặp:
/// - Lệnh còn treo trong nhật ký (timeout/khởi động lại) → truy vấn theo clientOrderId để chốt trạng thái.
/// - Có vị thế mà thiếu stop / stop sai khối lượng / sai chiều → đặt lại stop (đặt mới trước, hủy cũ sau).
/// - Không có vị thế mà còn stop → hủy stop mồ côi.
/// </summary>
public sealed class Reconciler(IExchangeClient ex, IOrderJournal journal, IBotStateStore state, OrderExecutor executor,
    TradingSettings settings, INotifier notifier, ILogger logger, Func<DateTime>? clock = null)
{
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);

    public async Task<ReconcileReport> RunAsync(CancellationToken ct)
    {
        var actions = new List<string>();
        var sym = settings.Symbol;

        // 1) Lệnh treo
        foreach (var j in await journal.GetUnresolvedAsync(ex.Mode, sym, ct))
        {
            if (j.Kind == JournalKind.StopLoss)
            {
                AlgoOrderResult? a = null;
                try { a = await ex.QueryAlgoOrderAsync(sym, j.ClientOrderId, ct); } catch (ExchangeTimeoutException) { continue; }
                j.Status = a is null ? JournalStatus.NotSubmitted : a.Status == AlgoStatus.New ? JournalStatus.Active : JournalStatus.Canceled;
            }
            else
            {
                OrderResult? o;
                try { o = await ex.QueryOrderAsync(sym, j.ClientOrderId, ct); } catch (ExchangeTimeoutException) { continue; }
                if (o is null)
                {
                    // Không tồn tại trên sàn: lệnh chưa từng tới sàn
                    j.Status = JournalStatus.NotSubmitted;
                }
                else
                {
                    j.ExecutedQty = o.ExecutedQty; j.AvgPrice = o.AvgPrice; j.ExchangeOrderId = o.OrderId;
                    j.Status = o.Status switch
                    {
                        OrderStatus.Filled => JournalStatus.Filled,
                        OrderStatus.New or OrderStatus.PartiallyFilled => JournalStatus.Submitted,
                        OrderStatus.Rejected => JournalStatus.Rejected,
                        _ => o.ExecutedQty > 0 ? JournalStatus.Filled : JournalStatus.Canceled,
                    };
                }
            }
            j.UpdatedAt = _now();
            await journal.UpsertAsync(j, ct);
            actions.Add($"Đối soát {j.ClientOrderId}: {j.Status}");
        }

        // 2) Vị thế và stop
        var pos = await ex.GetPositionAsync(sym, ct);
        var open = await ex.GetOpenAlgoOrdersAsync(sym, ct);
        var protective = open.Where(o => o.ReduceOnly || o.ClosePosition).ToList();
        var control = await state.GetControlAsync(ex.Mode, ct);
        bool verified = false;

        if (pos.AbsQty == 0)
        {
            foreach (var o in protective)
            {
                await ex.CancelAlgoOrderAsync(sym, o.ClientAlgoId, ct);
                actions.Add($"Hủy stop mồ côi {o.ClientAlgoId}");
            }
            if (control.ActiveStopClientId is not null)
            {
                control.ActiveStopClientId = null; control.ActiveStopPrice = null;
                await state.SaveControlAsync(control, ct);
            }
        }
        else
        {
            var exitSide = pos.Side.ExitSide();
            var correct = protective.Where(o => o.Side == exitSide).ToList();
            var wrong = protective.Where(o => o.Side != exitSide).ToList();
            foreach (var o in wrong)
            {
                await ex.CancelAlgoOrderAsync(sym, o.ClientAlgoId, ct);
                actions.Add($"Hủy stop sai chiều {o.ClientAlgoId}");
            }
            var exact = correct.FirstOrDefault(o => o.ClosePosition || o.Quantity == pos.AbsQty);
            if (exact is not null)
            {
                verified = true;
                foreach (var o in correct.Where(o => o.ClientAlgoId != exact.ClientAlgoId))
                {
                    await ex.CancelAlgoOrderAsync(sym, o.ClientAlgoId, ct);
                    actions.Add($"Hủy stop thừa {o.ClientAlgoId}");
                }
                if (control.ActiveStopClientId != exact.ClientAlgoId)
                {
                    control.ActiveStopClientId = exact.ClientAlgoId; control.ActiveStopPrice = exact.TriggerPrice;
                    await state.SaveControlAsync(control, ct);
                }
            }
            else
            {
                // Thiếu stop hoặc sai khối lượng (vd. khớp một phần sau đó) → đặt lại cho khối lượng thực tế
                var price = correct.FirstOrDefault()?.TriggerPrice ?? control.ActiveStopPrice ?? executor.EmergencyStop(pos);
                bool priceValid = pos.Side == PositionSide.Long ? price < (pos.MarkPrice > 0 ? pos.MarkPrice : decimal.MaxValue) : price > pos.MarkPrice;
                if (!priceValid) price = executor.EmergencyStop(pos);
                actions.Add(correct.Count == 0
                    ? $"Vị thế {pos.Side.Vi()} {pos.AbsQty} KHÔNG có stop → đặt stop {price:0.##}"
                    : $"Stop sai khối lượng ({string.Join(",", correct.Select(c => c.Quantity))} ≠ {pos.AbsQty}) → đặt lại");
                logger.LogWarning("Reconcile: {Action}", actions[^1]);
                await notifier.NotifyAsync(ex.Mode, AlertKind.Info, $"🔧 Đối soát: {actions[^1]}", ct);
                var outcome = await executor.EnsureStopAsync(pos.Side, pos.AbsQty, price, "r" + _now().ToString("yyMMddHHmm"), ct);
                verified = outcome == StopOutcome.Verified;
                pos = await ex.GetPositionAsync(sym, ct);
                open = await ex.GetOpenAlgoOrdersAsync(sym, ct);
                protective = open.Where(o => o.ReduceOnly || o.ClosePosition).ToList();
            }
        }

        return new ReconcileReport(pos, protective, pos.AbsQty == 0 || verified, actions);
    }
}

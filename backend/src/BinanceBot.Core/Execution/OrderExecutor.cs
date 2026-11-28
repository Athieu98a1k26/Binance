using BinanceBot.Core.Domain;
using Microsoft.Extensions.Logging;

namespace BinanceBot.Core.Execution;

public sealed record ExecutionOptions
{
    public int MaxSubmitAttempts { get; init; } = 3;
    public int MaxQueryAttempts { get; init; } = 5;
    /// <summary>Số lần sàn xác nhận "không tồn tại" liên tiếp trước khi coi lệnh chưa từng tới sàn.</summary>
    public int NotFoundConfirmations { get; init; } = 2;
    public TimeSpan QueryDelay { get; init; } = TimeSpan.FromSeconds(1.5);
    public int FillPollAttempts { get; init; } = 10;
    public int MaxCloseRounds { get; init; } = 5;
}

public enum StopOutcome { Verified, Failed, ClosedBecauseTriggered }

public sealed record EntryOutcome(bool Opened, decimal FilledQty, decimal AvgPrice, StopOutcome? Stop, string Message);

/// <summary>
/// Đặt/đóng lệnh an toàn:
/// - clientOrderId xác định trước, ghi nhật ký TRƯỚC khi gửi.
/// - Timeout → đối soát theo clientOrderId; chỉ gửi lại khi sàn xác nhận lệnh không tồn tại.
/// - Stop-loss STOP_MARKET reduceOnly cho đúng khối lượng đã khớp; xác minh lại bằng truy vấn.
/// - Đóng vị thế bằng market reduceOnly theo khối lượng vị thế thực tế → không thể đảo chiều.
/// </summary>
public sealed class OrderExecutor(
    IExchangeClient ex, IOrderJournal journal, INotifier notifier, IBotStateStore state,
    TradingSettings settings, SymbolFilters filters, ILogger logger, ExecutionOptions? options = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTime>? clock = null)
{
    private readonly ExecutionOptions _o = options ?? new ExecutionOptions();
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private string Sym => settings.Symbol;
    private TradingMode Mode => ex.Mode;

    // ------------------------------------------------------------------ Market orders

    public async Task<OrderResult?> SubmitMarketAsync(string clientId, JournalKind kind, OrderSide side, decimal qty, bool reduceOnly, CancellationToken ct)
    {
        var j = await journal.GetAsync(clientId, ct);
        if (j is not null && !j.IsUnresolved && j.Status != JournalStatus.NotSubmitted)
        {
            logger.LogInformation("Lệnh {Id} đã xử lý trước đó ({Status}) — không gửi lại", clientId, j.Status);
            return await QueryOrderSafeAsync(clientId, ct);
        }
        if (j is not null && j.IsUnresolved)
        {
            // Khởi động lại giữa chừng: đối soát trước
            var found = await ReconcileOrderAsync(clientId, ct);
            if (found is not null) { await RecordAsync(j, found, ct); return found; }
        }

        j ??= new OrderJournalEntry
        {
            ClientOrderId = clientId, Mode = Mode, Symbol = Sym, Kind = kind, Side = side, Quantity = qty,
            ReduceOnly = reduceOnly, Status = JournalStatus.Pending, CreatedAt = _now(),
        };
        j.Status = JournalStatus.Pending;
        j.UpdatedAt = _now();
        await journal.UpsertAsync(j, ct);

        for (int attempt = 1; attempt <= _o.MaxSubmitAttempts; attempt++)
        {
            j.Attempts++;
            try
            {
                var r = await ex.PlaceMarketOrderAsync(Sym, side, qty, reduceOnly, clientId, ct);
                await RecordAsync(j, r, ct);
                return r;
            }
            catch (ExchangeRejectedException e) when (e.Code == BinanceErrorCodes.DuplicateClientOrderId)
            {
                // Lệnh với clientId này đã tồn tại trên sàn → lấy trạng thái, KHÔNG tạo lệnh mới
                var existing = await ReconcileOrderAsync(clientId, ct);
                if (existing is not null) { await RecordAsync(j, existing, ct); return existing; }
                throw new OrderOutcomeUnknownException(clientId);
            }
            catch (ExchangeRejectedException e)
            {
                j.Status = JournalStatus.Rejected; j.Error = e.Message; j.UpdatedAt = _now();
                await journal.UpsertAsync(j, ct);
                await notifier.NotifyAsync(Mode, AlertKind.OrderRejected,
                    $"❌ Lệnh bị TỪ CHỐI\n{kind} {side} {qty} {Sym}{(reduceOnly ? " (reduceOnly)" : "")}\nLý do: {e.Message}\nID: {clientId}", ct);
                return null;
            }
            catch (ExchangeTimeoutException e)
            {
                logger.LogWarning(e, "Timeout khi gửi {Id} (lần {Attempt}) — đối soát trước khi gửi lại", clientId, attempt);
                j.Status = JournalStatus.Unknown; j.Error = e.Message; j.UpdatedAt = _now();
                await journal.UpsertAsync(j, ct);
                var found = await ReconcileOrderAsync(clientId, ct); // ném OrderOutcomeUnknown nếu không xác định được
                if (found is not null) { await RecordAsync(j, found, ct); return found; }
                logger.LogInformation("Sàn xác nhận {Id} không tồn tại — an toàn để gửi lại với cùng clientOrderId", clientId);
            }
        }
        j.Status = JournalStatus.NotSubmitted; j.UpdatedAt = _now();
        await journal.UpsertAsync(j, ct);
        await notifier.NotifyAsync(Mode, AlertKind.OrderRejected, $"❌ Không gửi được lệnh {kind} {side} {qty} sau {_o.MaxSubmitAttempts} lần (mất kết nối).", ct);
        return null;
    }

    /// <summary>
    /// Truy vấn theo clientOrderId. Trả về lệnh nếu tồn tại; null nếu sàn xác nhận KHÔNG tồn tại đủ số lần;
    /// ném OrderOutcomeUnknownException nếu không xác định được (mất kết nối kéo dài).
    /// </summary>
    public async Task<OrderResult?> ReconcileOrderAsync(string clientId, CancellationToken ct)
    {
        int notFound = 0;
        for (int i = 0; i < _o.MaxQueryAttempts; i++)
        {
            await _delay(_o.QueryDelay, ct);
            try
            {
                var q = await ex.QueryOrderAsync(Sym, clientId, ct);
                if (q is not null) return q;
                if (++notFound >= _o.NotFoundConfirmations) return null;
            }
            catch (ExchangeTimeoutException e)
            {
                logger.LogWarning(e, "Đối soát {Id}: chưa truy vấn được", clientId);
            }
        }
        throw new OrderOutcomeUnknownException(clientId);
    }

    private async Task<OrderResult?> QueryOrderSafeAsync(string clientId, CancellationToken ct)
    {
        try { return await ex.QueryOrderAsync(Sym, clientId, ct); }
        catch (ExchangeTimeoutException) { return null; }
    }

    private async Task<OrderResult> WaitFinalAsync(OrderResult r, CancellationToken ct)
    {
        for (int i = 0; i < _o.FillPollAttempts && !r.IsFinal; i++)
        {
            await _delay(_o.QueryDelay, ct);
            try { r = await ex.QueryOrderAsync(Sym, r.ClientOrderId, ct) ?? r; }
            catch (ExchangeTimeoutException) { }
        }
        if (!r.IsFinal)
        {
            // Phần chưa khớp: hủy để trạng thái rõ ràng, rồi lấy lại khối lượng đã khớp
            try { r = await ex.CancelOrderAsync(Sym, r.ClientOrderId, ct) ?? r; } catch (Exception e) { logger.LogWarning(e, "Hủy phần còn lại thất bại"); }
        }
        return r;
    }

    private async Task RecordAsync(OrderJournalEntry j, OrderResult r, CancellationToken ct)
    {
        j.ExchangeOrderId = r.OrderId;
        j.ExecutedQty = r.ExecutedQty;
        j.AvgPrice = r.AvgPrice;
        j.Status = r.Status switch
        {
            OrderStatus.Filled => JournalStatus.Filled,
            OrderStatus.PartiallyFilled => JournalStatus.PartiallyFilled,
            OrderStatus.New => JournalStatus.Submitted,
            OrderStatus.Canceled => r.ExecutedQty > 0 ? JournalStatus.PartiallyFilled : JournalStatus.Canceled,
            OrderStatus.Expired => r.ExecutedQty > 0 ? JournalStatus.PartiallyFilled : JournalStatus.Expired,
            OrderStatus.Rejected => JournalStatus.Rejected,
            _ => JournalStatus.Unknown,
        };
        // Đã kết thúc trên sàn (khớp một phần rồi hết hạn) thì không còn "unresolved"
        if (r.IsFinal && j.Status == JournalStatus.PartiallyFilled) j.Note = "Khớp một phần, phần còn lại đã hủy/hết hạn";
        if (r.IsFinal && j.Status == JournalStatus.PartiallyFilled) j.Status = JournalStatus.Filled;
        j.UpdatedAt = _now();
        await journal.UpsertAsync(j, ct);
    }

    // ------------------------------------------------------------------ Entry

    public async Task<EntryOutcome> OpenPositionAsync(PositionSide side, decimal qty, decimal stopDistance, DateTime signalBar, string reason, CancellationToken ct)
    {
        var clientId = ClientIds.Entry(Mode, Sym, signalBar, side);
        var r = await SubmitMarketAsync(clientId, JournalKind.Entry, side.EntrySide(), qty, reduceOnly: false, ct);
        if (r is null) return new EntryOutcome(false, 0, 0, null, "Lệnh vào không được chấp nhận");
        r = await WaitFinalAsync(r, ct);
        var j = await journal.GetAsync(clientId, ct);
        if (j is not null) await RecordAsync(j, r, ct);

        if (r.ExecutedQty <= 0)
        {
            await notifier.NotifyAsync(Mode, AlertKind.OrderRejected, $"⚠️ Lệnh vào {side.Vi()} {qty} {Sym} không khớp (trạng thái {r.Status}).", ct);
            return new EntryOutcome(false, 0, 0, null, $"Không khớp ({r.Status})");
        }

        bool partial = r.ExecutedQty < qty;
        await notifier.NotifyAsync(Mode, AlertKind.OrderFilled,
            $"✅ KHỚP LỆNH VÀO {side.Vi()} {Sym}\nKhối lượng: {r.ExecutedQty}/{qty}{(partial ? " (KHỚP MỘT PHẦN)" : "")}\nGiá TB: {r.AvgPrice:0.##}\nLý do: {reason}", ct);

        // Stop cho khối lượng THỰC TẾ của vị thế (đã khớp)
        var pos = await ex.GetPositionAsync(Sym, ct);
        var protectQty = pos.Side == side ? pos.AbsQty : r.ExecutedQty;
        var stopPrice = filters.RoundPrice(side == PositionSide.Long ? r.AvgPrice - stopDistance : r.AvgPrice + stopDistance, up: side == PositionSide.Short);
        var tag = signalBar.ToString("yyMMddHH");
        var stop = await EnsureStopAsync(side, protectQty, stopPrice, tag, ct);
        return new EntryOutcome(true, r.ExecutedQty, r.AvgPrice, stop, partial ? "Khớp một phần" : "Đã khớp");
    }

    // ------------------------------------------------------------------ Protective stop

    /// <summary>
    /// Đặt STOP_MARKET reduceOnly cho đúng khối lượng và xác minh bằng truy vấn. Đặt mới TRƯỚC rồi mới hủy stop cũ.
    /// Thất bại → khóa mở mới, cảnh báo, thực hiện quy trình giảm rủi ro.
    /// </summary>
    public async Task<StopOutcome> EnsureStopAsync(PositionSide side, decimal qty, decimal stopPrice, string tag, CancellationToken ct)
    {
        var exitSide = side.ExitSide();
        string? lastError = null;
        for (int attempt = 1; attempt <= settings.StopPlacementAttempts; attempt++)
        {
            var algoId = ClientIds.Stop(Mode, Sym, tag, attempt);
            var j = new OrderJournalEntry
            {
                ClientOrderId = algoId, Mode = Mode, Symbol = Sym, Kind = JournalKind.StopLoss, Side = exitSide, Quantity = qty,
                TriggerPrice = stopPrice, ReduceOnly = true, Status = JournalStatus.Pending, CreatedAt = _now(), UpdatedAt = _now(),
            };
            await journal.UpsertAsync(j, ct);
            AlgoOrderResult? placed = null;
            try
            {
                placed = await ex.PlaceStopMarketAsync(Sym, exitSide, qty, stopPrice, settings.StopWorkingType, algoId, ct);
            }
            catch (ExchangeRejectedException e) when (e.Code == BinanceErrorCodes.OrderWouldImmediatelyTrigger)
            {
                // Giá đã vượt qua stop → đóng ngay
                j.Status = JournalStatus.Rejected; j.Error = e.Message; await journal.UpsertAsync(j, ct);
                await notifier.NotifyAsync(Mode, AlertKind.StopNotConfirmed, $"⚠️ Giá đã vượt stop {stopPrice:0.##} khi đặt — đóng vị thế ngay.", ct);
                await ClosePositionAsync("Giá vượt stop khi đặt", _now().ToString("yyMMddHHmm"), ct);
                return StopOutcome.ClosedBecauseTriggered;
            }
            catch (ExchangeRejectedException e)
            {
                lastError = e.Message;
                j.Status = JournalStatus.Rejected; j.Error = e.Message; await journal.UpsertAsync(j, ct);
                logger.LogWarning("Đặt stop bị từ chối (lần {A}): {E}", attempt, e.Message);
                continue;
            }
            catch (ExchangeTimeoutException e)
            {
                lastError = e.Message;
                logger.LogWarning(e, "Timeout khi đặt stop {Id} — đối soát", algoId);
            }

            // Xác minh: truy vấn lại trên sàn (kể cả khi đặt thành công)
            var verified = await VerifyStopAsync(algoId, exitSide, qty, ct);
            if (verified is not null)
            {
                j.Status = JournalStatus.Active; j.ExchangeOrderId = verified.AlgoId; j.UpdatedAt = _now();
                await journal.UpsertAsync(j, ct);
                var control = await state.GetControlAsync(Mode, ct);
                control.ActiveStopPrice = stopPrice;
                control.ActiveStopClientId = algoId;
                await state.SaveControlAsync(control, ct);
                await CancelOtherStopsAsync(keep: algoId, ct);
                logger.LogInformation("Stop {Id} đã xác minh: {Side} {Qty} @ {Price}", algoId, exitSide, qty, stopPrice);
                return StopOutcome.Verified;
            }
            j.Status = JournalStatus.Unknown; j.Error = lastError ?? "Không xác minh được"; j.UpdatedAt = _now();
            await journal.UpsertAsync(j, ct);
            // Nếu stop chưa xác minh nhưng có thể đã tồn tại, hủy để tránh trùng trước khi thử lại
            try { await ex.CancelAlgoOrderAsync(Sym, algoId, ct); } catch { /* không tồn tại hoặc mất kết nối */ }
        }

        await HandleStopFailureAsync(side, qty, stopPrice, lastError, ct);
        return StopOutcome.Failed;
    }

    private async Task<AlgoOrderResult?> VerifyStopAsync(string algoId, OrderSide exitSide, decimal qty, CancellationToken ct)
    {
        for (int i = 0; i < _o.MaxQueryAttempts; i++)
        {
            try
            {
                var q = await ex.QueryAlgoOrderAsync(Sym, algoId, ct);
                if (q is not null)
                {
                    bool ok = q.Status == AlgoStatus.New && q.Side == exitSide && (q.ReduceOnly || q.ClosePosition) && (q.ClosePosition || q.Quantity == qty);
                    return ok ? q : null;
                }
                return null;
            }
            catch (ExchangeTimeoutException) { await _delay(_o.QueryDelay, ct); }
        }
        return null;
    }

    private async Task CancelOtherStopsAsync(string keep, CancellationToken ct)
    {
        try
        {
            foreach (var o in await ex.GetOpenAlgoOrdersAsync(Sym, ct))
                if (o.ClientAlgoId != keep && (o.ReduceOnly || o.ClosePosition))
                {
                    await ex.CancelAlgoOrderAsync(Sym, o.ClientAlgoId, ct);
                    var oj = await journal.GetAsync(o.ClientAlgoId, ct);
                    if (oj is not null) { oj.Status = JournalStatus.Canceled; oj.UpdatedAt = _now(); await journal.UpsertAsync(oj, ct); }
                }
        }
        catch (Exception e) { logger.LogWarning(e, "Không hủy được stop cũ — reconciler sẽ xử lý"); }
    }

    private async Task HandleStopFailureAsync(PositionSide side, decimal qty, decimal stopPrice, string? error, CancellationToken ct)
    {
        var control = await state.GetControlAsync(Mode, ct);
        control.StopFailureLock = true;
        control.StopFailureReason = $"Không xác nhận được stop {side.Vi()} {qty} @ {stopPrice:0.##}: {error}";
        await state.SaveControlAsync(control, ct);
        await notifier.NotifyAsync(Mode, AlertKind.StopNotConfirmed,
            $"🚨 STOP-LOSS KHÔNG ĐƯỢC XÁC NHẬN\nVị thế {side.Vi()} {qty} {Sym}, stop {stopPrice:0.##}\nLỗi: {error}\n" +
            $"Đã CHẶN mở vị thế mới. Quy trình: {(settings.StopFailurePolicy == StopFailurePolicy.ClosePosition ? "ĐÓNG vị thế bằng lệnh reduceOnly" : "giữ vị thế, cần người vận hành xử lý")}.", ct);
        if (settings.StopFailurePolicy == StopFailurePolicy.ClosePosition)
            await ClosePositionAsync("Giảm rủi ro do stop thất bại", _now().ToString("yyMMddHHmm"), ct, ensureStopOnRemainder: false);
    }

    // ------------------------------------------------------------------ Exit

    /// <summary>
    /// Đóng vị thế bằng MARKET reduceOnly với khối lượng = vị thế thực tế trên sàn. Lặp nếu khớp một phần.
    /// reduceOnly + khối lượng lấy từ sàn đảm bảo lệnh thoát không thể mở vị thế ngược chiều.
    /// </summary>
    public async Task<bool> ClosePositionAsync(string reason, string tag, CancellationToken ct, bool ensureStopOnRemainder = true)
    {
        PositionInfo pos = await ex.GetPositionAsync(Sym, ct);
        var originalSide = pos.Side;
        decimal closedTotal = 0;
        for (int round = 1; round <= _o.MaxCloseRounds && pos.AbsQty > 0; round++)
        {
            var clientId = ClientIds.Exit(Mode, Sym, tag, round);
            var r = await SubmitMarketAsync(clientId, JournalKind.Exit, pos.Side.ExitSide(), pos.AbsQty, reduceOnly: true, ct);
            if (r is not null)
            {
                r = await WaitFinalAsync(r, ct);
                var j = await journal.GetAsync(clientId, ct);
                if (j is not null) await RecordAsync(j, r, ct);
                closedTotal += r.ExecutedQty;
                if (r.ExecutedQty > 0)
                    await notifier.NotifyAsync(Mode, AlertKind.OrderFilled,
                        $"✅ KHỚP LỆNH ĐÓNG {pos.Side.Vi()} {Sym}\nKhối lượng: {r.ExecutedQty}/{pos.AbsQty}{(r.ExecutedQty < pos.AbsQty ? " (KHỚP MỘT PHẦN)" : "")}\nGiá TB: {r.AvgPrice:0.##}\nLý do: {reason}", ct);
            }
            pos = await ex.GetPositionAsync(Sym, ct);
        }

        if (pos.AbsQty == 0)
        {
            await CancelOtherStopsAsync(keep: "", ct);
            var control = await state.GetControlAsync(Mode, ct);
            control.ActiveStopPrice = null; control.ActiveStopClientId = null;
            await state.SaveControlAsync(control, ct);
            return true;
        }

        await notifier.NotifyAsync(Mode, AlertKind.StopNotConfirmed,
            $"⚠️ Đóng vị thế CHƯA HẾT: còn {pos.SignedQty} {Sym} sau {_o.MaxCloseRounds} vòng. Lý do đóng: {reason}", ct);
        if (ensureStopOnRemainder && pos.Side == originalSide)
        {
            var control = await state.GetControlAsync(Mode, ct);
            var sp = control.ActiveStopPrice ?? EmergencyStop(pos);
            await EnsureStopAsync(pos.Side, pos.AbsQty, sp, $"{tag[..Math.Min(tag.Length, 8)]}r", ct);
        }
        return false;
    }

    public decimal EmergencyStop(PositionInfo pos)
    {
        var refPx = pos.EntryPrice > 0 ? pos.EntryPrice : pos.MarkPrice;
        var d = refPx * settings.EmergencyStopPct / 100m;
        return filters.RoundPrice(pos.Side == PositionSide.Long ? refPx - d : refPx + d, up: pos.Side == PositionSide.Short);
    }
}

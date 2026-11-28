"use client";

import { useCallback, useEffect, useState } from "react";
import { num, usd, pct, signClass, time, sideVi } from "@/lib/format";

type Dashboard = any;

export default function DashboardPage() {
  const [data, setData] = useState<Dashboard | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);
  const [tgToken, setTgToken] = useState("");
  const [tgChat, setTgChat] = useState("");
  const [tgMsg, setTgMsg] = useState<string | null>(null);
  const [tgBusy, setTgBusy] = useState(false);
  const [tgStatus, setTgStatus] = useState<any>(null);

  const load = useCallback(async () => {
    try {
      const res = await fetch("/api/dashboard", { cache: "no-store" });
      if (!res.ok) throw new Error("HTTP " + res.status);
      setData(await res.json());
      setError(null);
    } catch (e: any) {
      setError("Không kết nối được backend: " + (e?.message ?? e));
    }
  }, []);

  useEffect(() => {
    load();
    const id = setInterval(load, 5000);
    return () => clearInterval(id);
  }, [load]);

  useEffect(() => {
    fetch("/api/telegram/status", { cache: "no-store" })
      .then((r) => r.json())
      .then(setTgStatus)
      .catch(() => {});
  }, []);

  async function doAction(action: string, body?: object) {
    setBusy(action);
    setMsg(null);
    try {
      const res = await fetch(`/api/control/${action}`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body ?? {}),
      });
      const j = await res.json().catch(() => ({}));
      setMsg(res.ok ? "Đã thực hiện." : "Lỗi: " + (j?.error ?? res.status));
      await load();
    } catch (e: any) {
      setMsg("Lỗi: " + (e?.message ?? e));
    } finally {
      setBusy(null);
    }
  }

  async function testTelegram() {
    setTgBusy(true);
    setTgMsg(null);
    try {
      const res = await fetch("/api/telegram/test", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ botToken: tgToken || undefined, chatId: tgChat || undefined }),
      });
      const j = await res.json().catch(() => ({}));
      setTgMsg((j?.ok ? "✅ " : "❌ ") + (j?.detail ?? "Lỗi " + res.status));
    } catch (e: any) {
      setTgMsg("❌ Lỗi: " + (e?.message ?? e));
    } finally {
      setTgBusy(false);
    }
  }

  if (error && !data) return <p className="err-text mt">{error}</p>;
  if (!data) return <p className="spin mt">Đang tải…</p>;

  const health = data.health ?? {};
  const agg = data.aggregate ?? {};
  const coins: any[] = data.coins ?? [];
  const anyPaused = coins.some((c) => c.control?.entriesPaused);
  const anyStopLock = coins.some((c) => c.control?.stopFailureLock);
  const anyDdLock = coins.some((c) => c.control?.drawdownLock);

  return (
    <div className="mt">
      <div className="card" style={{ display: "flex", flexWrap: "wrap", gap: 14, alignItems: "center", justifyContent: "space-between" }}>
        <div>
          <span className="badge warn">{data.mode}</span>{" "}
          <strong style={{ fontSize: 18 }}>{(data.symbols ?? []).length} coin</strong>{" "}
          <span className="muted">· {data.interval} · {(data.symbols ?? []).join(", ")}</span>
          <div className="muted" style={{ marginTop: 4 }}>{data.strategy}</div>
        </div>
        <div style={{ textAlign: "right" }}>
          <span className={"badge " + (health.ready ? "ok" : "err")}>{health.ready ? "Đang chạy" : "Chưa sẵn sàng"}</span>
          <div className="muted" style={{ marginTop: 4, fontSize: 13 }}>Vòng gần nhất: {time(health.lastCycle)} · chu kỳ {num(health.loopSeconds, 0)}s</div>
        </div>
      </div>

      {/* Tổng danh mục */}
      <div className="grid mt">
        <div className="card">
          <h3>Tổng vốn (USDT)</h3>
          <div className="stat">{num(agg.totalEquity)}</div>
          {data.portfolio && <div className="row"><span className="k">Tiền mặt (túi chung)</span><span className="v">{num(agg.cash)}</span></div>}
          {data.portfolio && <div className="row"><span className="k">Đang</span><span className="v">{agg.active ?? "—"}</span></div>}
          <div className="row"><span className="k">Vị thế đang mở</span><span className="v">{num(agg.openPositions, 0)}/{data.portfolio ? 1 : num(agg.coins, 0)}</span></div>
        </div>
        <div className="card">
          <h3>Lãi/lỗ hôm nay (USDT)</h3>
          <div className={"stat " + signClass(agg.todayNetPnl)}>{usd(agg.todayNetPnl)}</div>
          <div className="row"><span className="k">Tổng ròng từ đầu</span><span className={"v " + signClass(agg.totalNetPnl)}>{usd(agg.totalNetPnl)}</span></div>
        </div>
        <div className="card">
          <h3>Điều khiển (tất cả coin)</h3>
          <div className="actions">
            {anyPaused ? (
              <button className="primary" disabled={busy !== null} onClick={() => doAction("resume")}>▶️ Tiếp tục</button>
            ) : (
              <button disabled={busy !== null} onClick={() => doAction("pause", { reason: "Tạm dừng thủ công" })}>⏸️ Tạm dừng</button>
            )}
            <button className="danger" disabled={busy !== null || !anyStopLock} onClick={() => doAction("reset-stop-lock")}>Gỡ khóa stop</button>
            <button className="danger" disabled={busy !== null || !anyDdLock} onClick={() => doAction("reset-drawdown-lock")}>Gỡ khóa DD</button>
          </div>
          {msg && <p className="muted mt" style={{ fontSize: 13 }}>{msg}</p>}
        </div>
      </div>

      {/* Bảng từng coin */}
      <div className="card mt">
        <h3>Chi tiết từng coin {data.portfolio && <span className="muted" style={{ fontWeight: 400, fontSize: 13 }}>· túi tiền chung, chỉ đánh 1 coin tốt nhất mỗi lúc</span>}</h3>
        <table>
          <thead>
            <tr>
              <th>Coin</th><th>Vị thế</th><th>Khối lượng</th><th>Giá vào</th><th>Mark</th>
              <th>Lãi/lỗ tạm tính</th>{!data.portfolio && <th>Vốn</th>}<th>Tín hiệu</th>
            </tr>
          </thead>
          <tbody>
            {coins.map((c) => {
              const s = c.snapshot;
              const side = sideVi(s?.positionSide);
              if (!s) return <tr key={c.symbol}><td>{c.symbol}</td><td colSpan={data.portfolio ? 6 : 7} className="muted">chờ vòng đầu…</td></tr>;
              const isActive = s.positionSide !== "Flat";
              return (
                <tr key={c.symbol} style={isActive ? { background: "rgba(22,199,132,.06)" } : undefined}>
                  <td><strong>{c.symbol}</strong></td>
                  <td className={side.cls}>{side.text}</td>
                  <td>{s.quantity > 0 ? num(s.quantity, 3) : "—"}</td>
                  <td>{s.entryPrice > 0 ? num(s.entryPrice) : "—"}</td>
                  <td>{num(s.markPrice)}</td>
                  <td className={signClass(s.unrealizedPnl)}>{s.quantity > 0 ? usd(s.unrealizedPnl) : "—"}</td>
                  {!data.portfolio && <td>{num(s.equity)}</td>}
                  <td className="muted" style={{ fontSize: 13 }}>{s.lastSignal ?? "—"}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      {/* Test Telegram */}
      <div className="card mt">
        <h3>Test Telegram</h3>
        {tgStatus && (
          <p style={{ fontSize: 13, marginTop: 0 }}>
            {tgStatus.enabled
              ? <span className="badge ok">✅ Đã cấu hình trên server · bot {tgStatus.token} · chat {tgStatus.chat}</span>
              : <span className="badge warn">⚠️ Chưa cấu hình token/chat trên server</span>}
          </p>
        )}
        <p className="muted" style={{ fontSize: 13, marginTop: 4 }}>
          {tgStatus?.enabled
            ? "Đã gắn sẵn token server — cứ bấm \"Gửi tin test\" (để trống 2 ô). Hoặc nhập token/chat khác để thử."
            : "Nhập BotToken + ChatId để thử ngay (chưa cần lưu)."}
        </p>
        <div className="form-grid">
          <div><label>BotToken (để trống = dùng server)</label><input value={tgToken} onChange={(e) => setTgToken(e.target.value)} placeholder={tgStatus?.enabled ? "(đang dùng token server)" : "123456:ABC..."} /></div>
          <div><label>ChatId (để trống = dùng server)</label><input value={tgChat} onChange={(e) => setTgChat(e.target.value)} placeholder={tgStatus?.enabled ? "(đang dùng chat server)" : "-100... hoặc id của bạn"} /></div>
        </div>
        <div className="actions mt">
          <button className="primary" disabled={tgBusy} onClick={testTelegram}>{tgBusy ? "Đang gửi…" : "Gửi tin test"}</button>
        </div>
        {tgMsg && <p className="mt" style={{ fontSize: 14 }}>{tgMsg}</p>}
      </div>
    </div>
  );
}

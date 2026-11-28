"use client";

import { useCallback, useEffect, useState } from "react";
import { num, pct } from "@/lib/format";

const COINS = ["ETHUSDT", "SOLUSDT", "XRPUSDT", "BNBUSDT", "DOGEUSDT", "BTCUSDT"];

export default function ResearchPage() {
  const [symbol, setSymbol] = useState("ETHUSDT");
  const [from, setFrom] = useState("2020-01-01");
  const [to, setTo] = useState(new Date().toISOString().slice(0, 10));
  const [running, setRunning] = useState(false);
  const [status, setStatus] = useState<string>("");
  const [report, setReport] = useState<any>(null);
  const [err, setErr] = useState<string | null>(null);

  const loadStatus = useCallback(async () => {
    try {
      const r = await fetch("/api/research/status", { cache: "no-store" });
      const j = await r.json();
      setRunning(!!j.running);
      setStatus(j.status ?? "");
    } catch {}
  }, []);

  const loadLatest = useCallback(async (sym: string) => {
    try {
      const r = await fetch(`/api/research/latest?symbol=${sym}`, { cache: "no-store" });
      const j = await r.json();
      setReport(j?.exists ? j.report : null);
    } catch {}
  }, []);

  useEffect(() => {
    loadStatus();
    const id = setInterval(loadStatus, 3000);
    return () => clearInterval(id);
  }, [loadStatus]);

  useEffect(() => {
    loadLatest(symbol);
  }, [symbol, loadLatest]);

  // Khi vừa chạy xong (running chuyển false) thì tự tải kết quả mới nhất
  const [wasRunning, setWasRunning] = useState(false);
  useEffect(() => {
    if (wasRunning && !running) loadLatest(symbol);
    setWasRunning(running);
  }, [running, wasRunning, symbol, loadLatest]);

  async function run() {
    setErr(null);
    try {
      const r = await fetch("/api/research/run", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ symbol, from: from + "T00:00:00Z", to: to + "T00:00:00Z" }),
      });
      const j = await r.json();
      if (!r.ok) setErr(j?.error ?? "Lỗi " + r.status);
      else if (!j.started) setErr("Đang có một nghiên cứu khác chạy — chờ xong rồi thử lại. (" + (j.status ?? "") + ")");
      else {
        setRunning(true);
        setStatus(j.status ?? "Đã bắt đầu…");
      }
    } catch (e: any) {
      setErr("Lỗi: " + (e?.message ?? e));
    }
  }

  const v = report?.Verdict;
  const cands: any[] = report?.Candidates ?? [];

  return (
    <div className="mt">
      <div className="card">
        <h3>Nghiên cứu (tự dò tham số tốt nhất + kiểm chứng ngoài mẫu)</h3>
        <p className="muted" style={{ fontSize: 13, marginTop: 0 }}>
          Thay vì backtest 1 bộ tham số (hay lỗ), quy trình này tự thử nhiều bộ trên dữ liệu phát triển (walk‑forward),
          rồi kiểm trên tập holdout khóa 1 lần để cho verdict trung thực. Mất vài phút.
        </p>
        <div className="form-grid">
          <div>
            <label>Cặp coin</label>
            <select value={symbol} onChange={(e) => setSymbol(e.target.value)}>
              {COINS.map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
          </div>
          <div><label>Từ ngày</label><input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></div>
          <div><label>Đến ngày</label><input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></div>
        </div>
        <div className="actions mt">
          <button className="primary" disabled={running} onClick={run}>{running ? "Đang chạy…" : "Chạy nghiên cứu"}</button>
        </div>
        {status && <p className="muted mt" style={{ fontSize: 13 }}>{running ? "⏳ " : ""}{status}</p>}
        {err && <p className="err-text mt">{err}</p>}
      </div>

      {report && (
        <>
          <div className="card mt">
            <h3>Kết luận — {symbol}</h3>
            <span className={"badge " + (v?.Passed ? "ok" : "warn")}>{v?.Passed ? "ĐẠT" : "Chưa đủ bằng chứng"}</span>
            <p className="mt" style={{ marginBottom: 4 }}>{v?.Message}</p>
            {v?.Selected && <p className="muted" style={{ fontSize: 13 }}>Chiến lược đề xuất: {v.Selected.Family} {v.Selected.AllowShort ? "L/S" : "chỉ Long"}</p>}
            <p className="muted" style={{ fontSize: 12 }}>
              Holdout: {String(report.HoldoutFrom).slice(0, 10)} → {String(report.HoldoutTo).slice(0, 10)} · {num(report.Bars, 0)} nến
            </p>
          </div>

          <div className="card mt">
            <h3>Kết quả ngoài mẫu (holdout) từng chiến lược</h3>
            <table>
              <thead>
                <tr><th>Chiến lược</th><th>Lợi nhuận</th><th>Hệ số lãi/lỗ</th><th>Thắng</th><th>Sụt vốn</th><th>Số lệnh</th><th></th></tr>
              </thead>
              <tbody>
                {cands.map((c, i) => {
                  const h = c.Holdout;
                  if (!h) return <tr key={i}><td>{c.Name}</td><td colSpan={6} className="muted">(đối chứng)</td></tr>;
                  return (
                    <tr key={i}>
                      <td>{c.Name}</td>
                      <td className={h.NetReturnPct > 0 ? "up" : "down"}>{pct(h.NetReturnPct)}</td>
                      <td>{num(h.ProfitFactor)}</td>
                      <td>{pct(h.WinRate * 100)}</td>
                      <td className="down">{pct(h.MaxDrawdownPct)}</td>
                      <td>{num(h.Trades, 0)}</td>
                      <td>{c.Passed ? <span className="badge ok">đạt</span> : ""}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
            <p className="muted mt" style={{ fontSize: 12 }}>
              "ĐẠT" = vượt toàn bộ tiêu chí ngoài mẫu (có lãi, hệ số lãi/lỗ ≥ 1,15, drawdown thấp, hơn đứng ngoài…). Vẫn cần xác minh trước khi Live.
            </p>
          </div>
        </>
      )}
    </div>
  );
}

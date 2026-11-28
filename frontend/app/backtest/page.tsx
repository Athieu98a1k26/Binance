"use client";

import { useState } from "react";
import { num, usd, pct, signClass } from "@/lib/format";

export default function BacktestPage() {
  const [symbol, setSymbol] = useState("BTCUSDT");
  const [from, setFrom] = useState("2023-01-01");
  const [to, setTo] = useState(new Date().toISOString().slice(0, 10));
  const [interval, setIntervalV] = useState("1h");
  const [family, setFamily] = useState("TrendFilter");
  const [allowShort, setAllowShort] = useState(true);
  const [equity, setEquity] = useState(300);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [r, setR] = useState<any>(null);

  async function run() {
    setBusy(true);
    setError(null);
    setR(null);
    try {
      const res = await fetch("/api/backtest", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ symbol, interval, from, to, family, allowShort, initialEquity: equity }),
      });
      const j = await res.json();
      if (!res.ok) setError(j?.error ?? "Lỗi " + res.status);
      else setR(j);
    } catch (e: any) {
      setError("Lỗi: " + (e?.message ?? e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="mt">
      <div className="card">
        <h3>Kiểm thử trên nến thật (tải từ Binance công khai)</h3>
        <div className="form-grid">
          <div>
            <label>Cặp coin</label>
            <select value={symbol} onChange={(e) => setSymbol(e.target.value)}>
              <option value="BTCUSDT">BTCUSDT</option>
              <option value="ETHUSDT">ETHUSDT</option>
              <option value="SOLUSDT">SOLUSDT</option>
              <option value="BNBUSDT">BNBUSDT</option>
              <option value="XRPUSDT">XRPUSDT</option>
              <option value="DOGEUSDT">DOGEUSDT</option>
            </select>
          </div>
          <div><label>Từ ngày (UTC)</label><input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></div>
          <div><label>Đến ngày (UTC)</label><input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></div>
          <div>
            <label>Khung nến</label>
            <select value={interval} onChange={(e) => setIntervalV(e.target.value)}>
              <option value="15m">15 phút</option>
              <option value="1h">1 giờ</option>
              <option value="4h">4 giờ</option>
              <option value="1d">1 ngày</option>
            </select>
          </div>
          <div>
            <label>Chiến lược</label>
            <select value={family} onChange={(e) => setFamily(e.target.value)}>
              <option value="TrendFilter">TrendFilter (lọc xu hướng)</option>
              <option value="Breakout">Breakout</option>
              <option value="MaCross">Giao cắt EMA</option>
            </select>
          </div>
          <div>
            <label>Cho phép Short</label>
            <label style={{ display: "flex", alignItems: "center", gap: 8, marginTop: 6 }}>
              <input type="checkbox" style={{ width: "auto" }} checked={allowShort} onChange={(e) => setAllowShort(e.target.checked)} />
              <span>{allowShort ? "Có (L/S)" : "Chỉ Long"}</span>
            </label>
          </div>
          <div>
            <label>Vốn ban đầu (USDT)</label>
            <input type="number" min={1} step={1} value={equity} onChange={(e) => setEquity(Number(e.target.value) || 0)} />
          </div>
        </div>
        <div className="actions mt">
          <button className="primary" disabled={busy} onClick={run}>{busy ? "Đang chạy… (tải nến)" : "Chạy backtest"}</button>
        </div>
        {error && <p className="err-text mt">{error}</p>}
        <p className="muted mt" style={{ fontSize: 13 }}>
          Lần đầu tải một khoảng dài có thể mất thời gian; dữ liệu được lưu đệm cho lần sau.
        </p>
      </div>

      {r && (
        <div className="card mt">
          <h3>Kết quả — {r.strategy}</h3>
          <div className="grid">
            <div>
              <div className="row"><span className="k">Khoảng</span><span className="v">{String(r.from).slice(0, 10)} → {String(r.to).slice(0, 10)}</span></div>
              <div className="row"><span className="k">Số nến</span><span className="v">{num(r.bars, 0)}</span></div>
              <div className="row"><span className="k">Mark price</span><span className="v">{r.hasMarkData ? "có" : "KHÔNG"}</span></div>
              <div className="row"><span className="k">Vốn</span><span className="v">{num(r.initialEquity)} → {num(r.finalEquity)}</span></div>
            </div>
            <div>
              <div className="row"><span className="k">Lãi/lỗ ròng</span><span className={"v " + signClass(r.netPnl)}>{usd(r.netPnl)} ({pct(r.netReturnPct)})</span></div>
              <div className="row"><span className="k">Sụt vốn tối đa</span><span className="v down">{pct(r.maxDrawdownPct)}</span></div>
              <div className="row"><span className="k">Số giao dịch</span><span className="v">{num(r.trades, 0)}</span></div>
              <div className="row"><span className="k">Tỷ lệ thắng</span><span className="v">{pct(r.winRate * 100)}</span></div>
              <div className="row"><span className="k">Hệ số lãi/lỗ (PF)</span><span className="v">{num(r.profitFactor)}</span></div>
            </div>
            <div>
              <div className="row"><span className="k">Long</span><span className="v">{num(r.long?.trades, 0)} lệnh · {usd(r.long?.netPnl)}</span></div>
              <div className="row"><span className="k">Short</span><span className="v">{num(r.short?.trades, 0)} lệnh · {usd(r.short?.netPnl)}</span></div>
              <div className="row"><span className="k">Phí</span><span className="v">{usd(r.totalFees)}</span></div>
              <div className="row"><span className="k">Funding</span><span className="v">{usd(r.totalFunding, 4)}</span></div>
              <div className="row"><span className="k">Thanh lý</span><span className="v">{num(r.liquidations, 0)}</span></div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

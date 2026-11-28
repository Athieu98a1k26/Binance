"use client";

import { useCallback, useEffect, useState } from "react";
import { time } from "@/lib/format";

export default function EventsPage() {
  const [events, setEvents] = useState<any[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const res = await fetch("/api/events?limit=200", { cache: "no-store" });
      if (!res.ok) throw new Error("HTTP " + res.status);
      setEvents(await res.json());
      setError(null);
    } catch (e: any) {
      setError("Không tải được sự kiện: " + (e?.message ?? e));
    }
  }, []);

  useEffect(() => {
    load();
    const id = setInterval(load, 7000);
    return () => clearInterval(id);
  }, [load]);

  function badge(level: string) {
    const cls = level === "error" ? "err" : level === "warn" ? "warn" : "muted";
    return <span className={"badge " + cls}>{level}</span>;
  }

  return (
    <div className="mt">
      <div className="card">
        <h3>Nhật ký sự kiện & cảnh báo</h3>
        {error && <p className="err-text">{error}</p>}
        {!events && !error && <p className="spin">Đang tải…</p>}
        {events && events.length === 0 && <p className="muted">Chưa có sự kiện nào.</p>}
        {events && events.length > 0 && (
          <table>
            <thead><tr><th style={{ width: 160 }}>Thời gian</th><th style={{ width: 70 }}>Mức</th><th>Loại</th><th>Nội dung</th></tr></thead>
            <tbody>
              {events.map((e) => (
                <tr key={e.id}>
                  <td className="muted">{time(e.time)}</td>
                  <td>{badge(e.level)}</td>
                  <td className="muted">{e.kind}</td>
                  <td style={{ whiteSpace: "pre-wrap" }}>{e.message}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}

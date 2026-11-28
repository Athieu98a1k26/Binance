export function num(v: number | null | undefined, d = 2): string {
  if (v === null || v === undefined || Number.isNaN(v)) return "—";
  return v.toLocaleString("vi-VN", { minimumFractionDigits: d, maximumFractionDigits: d });
}

export function usd(v: number | null | undefined, d = 2): string {
  // Bỏ hậu tố "USDT" cho gọn — đơn vị ghi ở tiêu đề thẻ khi cần.
  if (v === null || v === undefined || Number.isNaN(v)) return "—";
  return num(v, d);
}

export function pct(v: number | null | undefined, d = 2): string {
  if (v === null || v === undefined || Number.isNaN(v)) return "—";
  return num(v, d) + "%";
}

export function signClass(v: number | null | undefined): string {
  if (v === null || v === undefined || v === 0) return "";
  return v > 0 ? "up" : "down";
}

export function time(v: string | null | undefined): string {
  if (!v) return "—";
  const d = new Date(v);
  if (Number.isNaN(d.getTime())) return "—";
  return d.toLocaleString("vi-VN", { hour12: false });
}

export function sideVi(side: string | null | undefined): { text: string; cls: string } {
  switch (side) {
    case "Long":
      return { text: "LONG", cls: "pos-long" };
    case "Short":
      return { text: "SHORT", cls: "pos-short" };
    default:
      return { text: "ĐỨNG NGOÀI", cls: "pos-flat" };
  }
}

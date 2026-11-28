import { proxy } from "@/lib/backend";

export const dynamic = "force-dynamic";

export async function GET(req: Request) {
  const { searchParams } = new URL(req.url);
  const symbol = searchParams.get("symbol") ?? "BTCUSDT";
  return proxy(`/api/research/latest?symbol=${encodeURIComponent(symbol)}`);
}

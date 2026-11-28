import { proxy } from "@/lib/backend";

export const dynamic = "force-dynamic";

export async function GET(req: Request) {
  const { searchParams } = new URL(req.url);
  const limit = searchParams.get("limit") ?? "100";
  return proxy(`/api/events?limit=${encodeURIComponent(limit)}`);
}

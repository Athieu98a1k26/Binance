import { proxy } from "@/lib/backend";

export const dynamic = "force-dynamic";

export async function GET(req: Request) {
  const { searchParams } = new URL(req.url);
  const limit = searchParams.get("limit") ?? "20";
  return proxy(`/api/reports?limit=${encodeURIComponent(limit)}`);
}

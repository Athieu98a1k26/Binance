import { proxy } from "@/lib/backend";

export const dynamic = "force-dynamic";

export async function POST(req: Request) {
  const body = await req.text();
  return proxy("/api/research/run", { method: "POST", body: body || "{}", withAdmin: true });
}

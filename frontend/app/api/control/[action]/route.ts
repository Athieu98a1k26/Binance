import { proxy } from "@/lib/backend";

export const dynamic = "force-dynamic";

const ALLOWED = new Set(["pause", "resume", "reset-stop-lock", "reset-drawdown-lock"]);

export async function POST(req: Request, ctx: { params: Promise<{ action: string }> }) {
  const { action } = await ctx.params;
  if (!ALLOWED.has(action)) {
    return Response.json({ error: "Hành động không hợp lệ" }, { status: 400 });
  }
  let body = "";
  try {
    body = await req.text();
  } catch {
    body = "";
  }
  return proxy(`/api/control/${action}`, { method: "POST", body: body || "{}", withAdmin: true });
}

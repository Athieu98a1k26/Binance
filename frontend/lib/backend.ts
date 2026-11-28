// CHỈ chạy ở server (route handlers). Giữ ADMIN_TOKEN phía server, không bao giờ lộ xuống trình duyệt.
import "server-only";

export function backendUrl(): string {
  return process.env.BACKEND_URL ?? "http://127.0.0.1:5080";
}

function adminToken(): string {
  return process.env.ADMIN_TOKEN ?? "";
}

/** Proxy một request tới backend. Nếu withAdmin=true thì gắn X-Admin-Token từ env server. */
export async function proxy(
  path: string,
  init: RequestInit & { withAdmin?: boolean } = {},
): Promise<Response> {
  const { withAdmin, headers, ...rest } = init;
  const h = new Headers(headers);
  if (withAdmin) {
    const t = adminToken();
    if (t) h.set("X-Admin-Token", t);
  }
  if (rest.body && !h.has("Content-Type")) h.set("Content-Type", "application/json");

  const res = await fetch(backendUrl() + path, { ...rest, headers: h, cache: "no-store" });
  const text = await res.text();
  return new Response(text, {
    status: res.status,
    headers: { "Content-Type": res.headers.get("Content-Type") ?? "application/json" },
  });
}

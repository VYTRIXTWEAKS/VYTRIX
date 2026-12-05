// Supabase Edge Function: receives Lemon Squeezy subscription webhooks and records each account's
// VYTRIX Pro status in public.vytrix_pro. Deploy with "Verify JWT" OFF (Lemon Squeezy can't send a
// Supabase token); requests are authenticated by Lemon Squeezy's HMAC signature instead.
//
// Secrets (Supabase → Edge Functions → Secrets):
//   LEMONSQUEEZY_SIGNING_SECRET  the signing secret you typed when creating the webhook in Lemon Squeezy
// SUPABASE_URL and SUPABASE_SERVICE_ROLE_KEY are provided by Supabase automatically.

import { createClient } from "jsr:@supabase/supabase-js@2";

const encoder = new TextEncoder();

async function hmacHex(secret: string, body: string): Promise<string> {
  const key = await crypto.subtle.importKey("raw", encoder.encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const sig = await crypto.subtle.sign("HMAC", key, encoder.encode(body));
  return [...new Uint8Array(sig)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

// Constant-time comparison so the signature can't be guessed byte by byte.
function sameHex(a: string, b: string): boolean {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

Deno.serve(async (req) => {
  if (req.method !== "POST") return new Response("Method not allowed", { status: 405 });

  const secret = Deno.env.get("LEMONSQUEEZY_SIGNING_SECRET");
  if (!secret) return new Response("Not configured", { status: 500 });

  const raw = await req.text();
  const signature = (req.headers.get("X-Signature") ?? "").toLowerCase();
  if (!sameHex(signature, await hmacHex(secret, raw))) return new Response("Bad signature", { status: 401 });

  let body: any;
  try { body = JSON.parse(raw); } catch { return new Response("Bad JSON", { status: 400 }); }

  const event: string = body?.meta?.event_name ?? "";
  if (!event.startsWith("subscription_")) return new Response("Ignored", { status: 200 });

  const subscriptionId = String(body?.data?.id ?? "");
  const a = body?.data?.attributes ?? {};
  const db = createClient(Deno.env.get("SUPABASE_URL")!, Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!);

  // The checkout link carries the VYTRIX account id; later events are matched by subscription id.
  let userId: string | undefined = body?.meta?.custom_data?.user_id;
  if (!userId && subscriptionId) {
    const { data } = await db.from("vytrix_pro").select("user_id").eq("subscription_id", subscriptionId).maybeSingle();
    userId = data?.user_id;
  }
  if (!userId || !uuid.test(userId)) return new Response("No VYTRIX account on this subscription", { status: 200 });

  const { error } = await db.from("vytrix_pro").upsert({
    user_id: userId,
    subscription_id: subscriptionId,
    status: String(a.status ?? "unknown"),
    renews_at: a.renews_at ?? null,
    ends_at: a.ends_at ?? null,
    portal_url: a.urls?.customer_portal ?? null,
    updated_at: new Date().toISOString(),
  });
  if (error) return new Response(`Database error: ${error.message}`, { status: 500 });
  return new Response("OK", { status: 200 });
});

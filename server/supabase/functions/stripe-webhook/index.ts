// Supabase Edge Function: receives Stripe webhooks and records each account's VYTRIX Pro status in
// public.vytrix_pro. Deploy with "Verify JWT" OFF (Stripe can't send a Supabase token); every request
// is authenticated by Stripe's signature instead (Stripe-Signature header, HMAC-SHA256).
//
// Secrets (Supabase → Edge Functions → Secrets):
//   STRIPE_WEBHOOK_SECRET  the endpoint's signing secret from Stripe (starts with whsec_)
// SUPABASE_URL and SUPABASE_SERVICE_ROLE_KEY are provided by Supabase automatically.
//
// Events to send: checkout.session.completed, customer.subscription.created,
// customer.subscription.updated, customer.subscription.deleted.
//
// Stored statuses use VYTRIX's own words (the app reads them): active, on_trial, past_due,
// cancelled (Pro until ends_at), expired, unpaid, paused, incomplete.

import { createClient } from "jsr:@supabase/supabase-js@2";

const encoder = new TextEncoder();
const toleranceSeconds = 300;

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

// Stripe-Signature: "t=<unix time>,v1=<hex>[,v1=<hex>...]"; the signed text is "<t>.<raw body>".
async function validStripeSignature(header: string, raw: string, secret: string): Promise<boolean> {
  let t = "";
  const v1: string[] = [];
  for (const part of header.split(",")) {
    const [k, v] = part.split("=", 2);
    if (k === "t") t = v ?? "";
    else if (k === "v1" && v) v1.push(v.toLowerCase());
  }
  const ts = Number(t);
  if (!t || !Number.isFinite(ts) || v1.length === 0) return false;
  if (Math.abs(Date.now() / 1000 - ts) > toleranceSeconds) return false; // stops replays of old events
  const expected = await hmacHex(secret, `${t}.${raw}`);
  return v1.some((s) => sameHex(s, expected));
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const iso = (unix: unknown) => (typeof unix === "number" && unix > 0 ? new Date(unix * 1000).toISOString() : null);

/** Turns a Stripe subscription into the row VYTRIX reads. */
export function rowFromSubscription(sub: any) {
  // Newer Stripe API versions keep the billing period on the subscription item.
  const periodEnd = sub?.current_period_end ?? sub?.items?.data?.[0]?.current_period_end;
  const cancelAt = sub?.cancel_at ?? (sub?.cancel_at_period_end ? periodEnd : null);
  let status: string;
  switch (sub?.status) {
    case "active": status = cancelAt ? "cancelled" : "active"; break; // cancelled but paid up: Pro until ends_at
    case "trialing": status = cancelAt ? "cancelled" : "on_trial"; break;
    case "past_due": status = "past_due"; break;                         // Stripe is retrying the card
    case "canceled": status = "expired"; break;
    case "unpaid": status = "unpaid"; break;
    case "paused": status = "paused"; break;
    default: status = "incomplete"; break;                                // incomplete, incomplete_expired
  }
  return {
    subscription_id: String(sub?.id ?? ""),
    status,
    renews_at: cancelAt ? null : iso(periodEnd),
    ends_at: status === "cancelled" ? iso(cancelAt) : status === "expired" ? iso(sub?.ended_at) : null,
  };
}

Deno.serve(async (req) => {
  if (req.method !== "POST") return new Response("Method not allowed", { status: 405 });

  const secret = Deno.env.get("STRIPE_WEBHOOK_SECRET");
  if (!secret) return new Response("Not configured", { status: 500 });

  const raw = await req.text();
  if (!(await validStripeSignature(req.headers.get("Stripe-Signature") ?? "", raw, secret)))
    return new Response("Bad signature", { status: 401 });

  let event: any;
  try { event = JSON.parse(raw); } catch { return new Response("Bad JSON", { status: 400 }); }

  const db = createClient(Deno.env.get("SUPABASE_URL")!, Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!);
  const obj = event?.data?.object ?? {};
  const now = new Date().toISOString();

  if (event?.type === "checkout.session.completed") {
    // The payment link carries the VYTRIX account id as client_reference_id (no email or name).
    const userId = String(obj.client_reference_id ?? "");
    const subscriptionId = typeof obj.subscription === "string" ? obj.subscription : obj.subscription?.id;
    if (!uuid.test(userId) || !subscriptionId) return new Response("No VYTRIX account on this checkout", { status: 200 });
    // Don't overwrite a fuller status that a subscription event already wrote for this subscription.
    const { data: existing } = await db.from("vytrix_pro").select("subscription_id").eq("user_id", userId).maybeSingle();
    if (existing?.subscription_id === subscriptionId) return new Response("OK", { status: 200 });
    const { error } = await db.from("vytrix_pro").upsert({
      user_id: userId,
      subscription_id: subscriptionId,
      status: obj.payment_status === "paid" || obj.payment_status === "no_payment_required" ? "active" : "incomplete",
      renews_at: null,
      ends_at: null,
      portal_url: null,
      updated_at: now,
    });
    if (error) return new Response(`Database error: ${error.message}`, { status: 500 });
    return new Response("OK", { status: 200 });
  }

  if (typeof event?.type === "string" && event.type.startsWith("customer.subscription.")) {
    const row = rowFromSubscription(obj);
    if (!row.subscription_id) return new Response("Ignored", { status: 200 });
    // Matched by subscription id. Stripe often sends this just before checkout.session.completed (which
    // links the subscription to the account), so a fresh event with no row yet is refused and Stripe
    // retries it a few minutes later, when the row exists. Old unmatched events are dropped.
    const { data } = await db.from("vytrix_pro").select("user_id").eq("subscription_id", row.subscription_id).maybeSingle();
    const userId = data?.user_id;
    if (!userId || !uuid.test(userId)) {
      const fresh = typeof event.created === "number" && Date.now() / 1000 - event.created < 86400;
      return new Response("No VYTRIX account on this subscription yet", { status: fresh ? 409 : 200 });
    }
    const { error } = await db.from("vytrix_pro").upsert({ user_id: userId, ...row, updated_at: now });
    if (error) return new Response(`Database error: ${error.message}`, { status: 500 });
    return new Response("OK", { status: 200 });
  }

  return new Response("Ignored", { status: 200 });
});

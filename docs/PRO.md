# Setting up VYTRIX Pro (Lemon Squeezy)

VYTRIX Pro is $2 CAD a month and unlocks the Proof Lab, Stutter Flight Recorder, Game Session Reports and Driver Latency Detective. Every tweak stays free.

**How it works:** the person pays on Lemon Squeezy's checkout. Lemon Squeezy then calls a small function in the VYTRIX Supabase project (a webhook), which checks Lemon Squeezy's signature and records the subscription in the `vytrix_pro` table. The app only *reads* that table, so nobody can give themselves Pro by editing a file. Until `ProConfig.CheckoutUrl` is set, the Pro tools are free for everyone.

Lemon Squeezy is the **merchant of record**: it sells on your behalf, charges and pays sales tax (GST/HST and other countries), and sends receipts. You receive payouts.

## 1. Lemon Squeezy (you)
1. Create a Lemon Squeezy account and store, and complete its identity and payout setup. The account holder must be an adult.
2. **Products → New product**: name "VYTRIX Pro", pricing **Subscription**, **$2.00 CAD**, every **1 month**. Publish it.
3. Copy the product's **checkout link** (Share → checkout URL). It looks like `https://YOURSTORE.lemonsqueezy.com/buy/xxxxxxxx`.
4. Keep **Test mode** on while trying it out; Lemon Squeezy's test cards work then.

## 2. Supabase (database)
In Supabase → **SQL Editor**, run [`server/supabase/pro.sql`](../server/supabase/pro.sql). It creates `vytrix_pro` with Row Level Security: each account can read only its own row, and only the webhook (service role) can write.

## 3. Supabase (webhook function)
1. Supabase → **Edge Functions → Deploy a new function → Via editor**. Name it `lemonsqueezy-webhook` and paste [`server/supabase/functions/lemonsqueezy-webhook/index.ts`](../server/supabase/functions/lemonsqueezy-webhook/index.ts).
2. In the function's settings, turn **Verify JWT** **off** (Lemon Squeezy can't send a Supabase token; the signature check protects it instead).
3. Its URL is `https://<project-ref>.supabase.co/functions/v1/lemonsqueezy-webhook`.

## 4. Connect them
1. Lemon Squeezy → **Settings → Webhooks → +**: paste the function URL, type a long random **signing secret**, and tick the `subscription_created`, `subscription_updated`, `subscription_cancelled`, `subscription_resumed`, `subscription_expired`, `subscription_paused`, `subscription_unpaused` events.
2. Supabase → **Edge Functions → Secrets**: add `LEMONSQUEEZY_SIGNING_SECRET` with the same secret.

## 5. Turn it on in VYTRIX
Set `ProConfig.CheckoutUrl` in `src/Vytrix/Services/Pro.cs` to the checkout link and publish a new version. From then on the Pro tools need an active subscription. For testing without a release, set the environment variable `VYTRIX_PRO_CHECKOUT` to the link.

## Statuses
`active`, `on_trial` and `past_due` (Lemon Squeezy still retrying the card) keep Pro. `cancelled` keeps Pro until `ends_at`. `expired`, `unpaid` and `paused` don't.

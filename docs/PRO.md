# Setting up VYTRIX Pro (Stripe)

VYTRIX Pro is $2 CAD a month and unlocks the Proof Lab, Stutter Flight Recorder, Game Session Reports, Driver Latency Detective, Throttle Detective and Network Lab. Every tweak stays free.

**How it works:** the app opens a Stripe **Payment Link** with the account's random ID added as `client_reference_id` (no email or name). After paying, Stripe calls the `stripe-webhook` function in the VYTRIX Supabase project, which checks Stripe's signature and records the subscription in the `vytrix_pro` table. The app only *reads* that table, so nobody can give themselves Pro by editing a file. Until `ProConfig.CheckoutUrl` is set, the Pro tools are free for everyone.

The link uses **Stripe Managed Payments**: Stripe is the merchant of record, so it charges and pays sales tax (GST/HST and other countries) and sends receipts, for an extra 3.5% per payment. (Lemon Squeezy now signs new sellers up through Stripe, which is why this is Stripe.)

## What exists now (sandbox / test mode, 2026-12-05)
| Piece | Value |
|---|---|
| Stripe sandbox | "VYTRIX sandbox" |
| Product | VYTRIX Pro, CA$2.00 monthly, tax code txcd_10202001 (downloadable software, personal, non-recreational) |
| Test Payment Link | `https://buy.stripe.com/test_cNi3co1TCevHaYW7dO9AA00` |
| Test customer portal | `https://billing.stripe.com/p/login/test_cNi3co1TCevHaYW7dO9AA00` (cancel at end of period) |
| Webhook destination | `vytrix-pro-supabase` → `https://inlogccnzhtxxasmcjiq.supabase.co/functions/v1/stripe-webhook`, events `checkout.session.completed`, `customer.subscription.created/updated/deleted/paused/resumed` |
| Supabase | table `vytrix_pro` ([`server/supabase/pro.sql`](../server/supabase/pro.sql)); function `stripe-webhook` with Verify JWT **off**; secret `STRIPE_WEBHOOK_SECRET` = the destination's signing secret |

### Trying it without a release
Run a VYTRIX build with these environment variables, then Account → VYTRIX Pro → Get VYTRIX Pro, and pay with Stripe's test card `4242 4242 4242 4242` (any future date, any CVC):

```powershell
$env:VYTRIX_PRO_CHECKOUT = 'https://buy.stripe.com/test_cNi3co1TCevHaYW7dO9AA00'
$env:VYTRIX_PRO_PORTAL = 'https://billing.stripe.com/p/login/test_cNi3co1TCevHaYW7dO9AA00'
```

## Going live (needs the adult account holder)
1. Finish **Activate Payments** in Stripe (identity, bank account for payouts).
2. In the live account, recreate: the product (same price and tax code), a Payment Link with **Enable Managed Payments** on, the customer portal link, and a webhook destination with the same URL and events.
3. In Supabase → Edge Functions → Secrets, replace `STRIPE_WEBHOOK_SECRET` with the **live** destination's signing secret (the test one stops working then).
4. Set `ProConfig.CheckoutUrl` and `ProConfig.PortalUrl` in `src/Vytrix/Services/Pro.cs` to the live links and publish a new version. From then on the Pro tools need an active subscription.

## Statuses
The webhook stores VYTRIX's own words: `active`, `on_trial` and `past_due` (Stripe still retrying the card) keep Pro. `cancelled` (cancelled but paid up) keeps Pro until `ends_at`. `expired`, `unpaid`, `paused` and `incomplete` don't.

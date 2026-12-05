-- VYTRIX Pro: one row per account that has ever subscribed.
-- Written ONLY by the stripe-webhook Edge Function (service role). Accounts can read their own row.
-- Run this once in Supabase → SQL Editor.

create table if not exists public.vytrix_pro (
    user_id         uuid primary key references auth.users (id) on delete cascade,
    subscription_id text unique,
    status          text not null,          -- VYTRIX's words (the webhook maps Stripe's): active, on_trial, past_due, cancelled, expired, unpaid, paused
    renews_at       timestamptz,
    ends_at         timestamptz,            -- set when cancelled: Pro lasts until then
    portal_url      text,                   -- unused for now: the app opens the Stripe customer portal (ProConfig.PortalUrl)
    updated_at      timestamptz not null default now()
);

alter table public.vytrix_pro enable row level security;

drop policy if exists "read own pro" on public.vytrix_pro;
create policy "read own pro" on public.vytrix_pro
    for select using (auth.uid() = user_id);

-- No insert, update or delete policies: signed-in users can't grant themselves Pro.
-- The webhook uses the service role key, which bypasses Row Level Security.

using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>Where VYTRIX Pro is sold: a Stripe Payment Link (Stripe Managed Payments is the merchant of record). See docs/PRO.md.</summary>
public static class ProConfig
{
    /// <summary>The Stripe Payment Link for the $2 CAD/month VYTRIX Pro subscription. Empty = Pro tools free for everyone.</summary>
    public const string CheckoutUrl = "";
    public const string Price = "$2 CAD a month";

    /// <summary>The Stripe customer portal login link (Settings → Billing → Customer portal), where members manage or cancel.</summary>
    public const string PortalUrl = "";

    /// <summary>Overridable for testing.</summary>
    public static string Checkout => Environment.GetEnvironmentVariable("VYTRIX_PRO_CHECKOUT") is { Length: > 0 } v ? v : CheckoutUrl;

    public static string Portal => Environment.GetEnvironmentVariable("VYTRIX_PRO_PORTAL") is { Length: > 0 } v ? v : PortalUrl;

    /// <summary>True once the membership is on sale. Until then every Pro tool is open to everyone.</summary>
    public static bool Live => Checkout.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A subscription as the server recorded it (the Stripe webhook maps Stripe's statuses to these).</summary>
public sealed record ProStatus(string Status, DateTime? RenewsAt, DateTime? EndsAt, string PortalUrl)
{
    /// <summary>
    /// active, on_trial and past_due (Stripe still retrying payment) keep Pro; cancelled keeps it
    /// until the paid period ends; expired, unpaid and paused don't.
    /// </summary>
    public bool Active => Status switch
    {
        "active" or "on_trial" or "past_due" => true,
        "cancelled" => EndsAt is { } e && e > DateTime.UtcNow,
        _ => false,
    };
}

/// <summary>
/// VYTRIX Pro: the advanced tools (Proof Lab, Stutter Flight Recorder, Game Session Reports, Driver Latency
/// Detective, Throttle Detective, Network Lab). All tweaks, and the Interrupt Tuner, stay free. The server decides who has Pro; the app only reads it.
/// </summary>
public static class Pro
{
    public static ProStatus? Status { get; private set; }
    public static DateTime? CheckedAt { get; private set; }
    public static event Action? Changed;

    public static readonly string[] Tools = ["Proof Lab", "Stutter Flight Recorder", "Game Session Reports", "Driver Latency Detective", "Throttle Detective", "Network Lab", "Background Calm"];

    /// <summary>Whether the Pro tools can be used now: always before the membership launches, otherwise with an active subscription.</summary>
    public static bool Allowed => !ProConfig.Live || Status?.Active == true;

    public static async Task RefreshAsync()
    {
        if (!ProConfig.Live || !AccountService.Instance.SignedIn) return;
        try
        {
            Status = await AccountService.Instance.ProStatusAsync();
            CheckedAt = DateTime.Now;
            Log.Info("pro", Status is null ? "No Pro subscription." : $"Pro status: {Status.Status}.");
        }
        catch (Exception ex) { Log.Info("pro", $"Couldn't check Pro: {ex.GetType().Name}"); }
        Changed?.Invoke();
    }

    /// <summary>Opens the checkout in the browser, tagged with this account so the payment reaches the right person.</summary>
    public static bool OpenCheckout()
    {
        var s = AccountService.Instance.Session;
        if (!ProConfig.Live || s is null || s.UserId.Length == 0) return false;
        // Only the account's random ID is passed (the webhook needs it); no email or name goes in the link.
        var url = $"{ProConfig.Checkout}{(ProConfig.Checkout.Contains('?') ? '&' : '?')}client_reference_id={Uri.EscapeDataString(s.UserId)}";
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); return true; }
        catch (Exception ex) { Log.Warn("pro", $"Couldn't open the checkout: {ex.Message}"); return false; }
    }

    public static bool OpenPortal()
    {
        var u = Status?.PortalUrl is { Length: > 0 } p ? p : ProConfig.Portal;
        if (u.Length == 0 || !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true }); return true; }
        catch { return false; }
    }
}

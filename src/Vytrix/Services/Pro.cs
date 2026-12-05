using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>Where VYTRIX Pro is sold. Empty until the owner's Lemon Squeezy store exists (docs/PRO.md).</summary>
public static class ProConfig
{
    /// <summary>The Lemon Squeezy checkout link for the $2 CAD/month VYTRIX Pro variant ("Share" → checkout link).</summary>
    public const string CheckoutUrl = "";
    public const string Price = "$2 CAD a month";

    /// <summary>Overridable for testing.</summary>
    public static string Checkout => Environment.GetEnvironmentVariable("VYTRIX_PRO_CHECKOUT") is { Length: > 0 } v ? v : CheckoutUrl;

    /// <summary>True once the membership is on sale. Until then every Pro tool is open to everyone.</summary>
    public static bool Live => Checkout.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A subscription as Lemon Squeezy reported it to the server.</summary>
public sealed record ProStatus(string Status, DateTime? RenewsAt, DateTime? EndsAt, string PortalUrl)
{
    /// <summary>
    /// Lemon Squeezy statuses: active, on_trial and past_due (still retrying payment) keep Pro; cancelled keeps it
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
/// Detective). All tweaks stay free. The server decides who has Pro; the app only reads it.
/// </summary>
public static class Pro
{
    public static ProStatus? Status { get; private set; }
    public static DateTime? CheckedAt { get; private set; }
    public static event Action? Changed;

    public static readonly string[] Tools = ["Proof Lab", "Stutter Flight Recorder", "Game Session Reports", "Driver Latency Detective"];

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
        var url = $"{ProConfig.Checkout}?checkout[custom][user_id]={Uri.EscapeDataString(s.UserId)}";
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); return true; }
        catch (Exception ex) { Log.Warn("pro", $"Couldn't open the checkout: {ex.Message}"); return false; }
    }

    public static bool OpenPortal()
    {
        if (Status?.PortalUrl is not { Length: > 0 } u || !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true }); return true; }
        catch { return false; }
    }
}

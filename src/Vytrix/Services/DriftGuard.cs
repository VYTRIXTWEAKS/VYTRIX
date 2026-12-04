using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Windows.Threading;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>A setting VYTRIX applied that is no longer as VYTRIX left it.</summary>
public sealed record Drift(
    string Id, string Title, string Detail, DateTime NoticedAt, DateTime? LastOkAt,
    IReadOnlyList<string> LikelyCauses, Tweak? Tweak, PowerPlan? ExpectedPlan);

/// <summary>
/// Drift Guard: Windows updates, driver installs and other apps sometimes quietly undo settings.
/// Every so often VYTRIX re-reads the settings it applied (and the power plan a profile chose), and when
/// one has changed it says what changed, when it was last seen right, and what happened in Windows in
/// between (updates and driver installs from the event log). Nothing is changed back automatically.
/// </summary>
public static class DriftGuard
{
    private sealed class State
    {
        public Dictionary<string, DateTime> LastOk { get; set; } = [];
        public Dictionary<string, DateTime> Noticed { get; set; } = [];
    }

    private static string StateFile => Path.Combine(AppPaths.Root, "drift.json");
    private static readonly object Gate = new();
    private static DispatcherTimer? _timer;
    private static bool _busy;

    public static IReadOnlyList<Drift> Current { get; private set; } = [];
    public static DateTime? LastCheck { get; private set; }

    /// <summary>Raised after every check. The argument lists drifts noticed for the first time.</summary>
    public static event Action<IReadOnlyList<Drift>>? Checked;

    /// <summary>Checks shortly after start, then every 15 minutes while VYTRIX is open.</summary>
    public static void Start(Dispatcher dispatcher)
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer(TimeSpan.FromMinutes(15), DispatcherPriority.Background, async (_, _) => { if (Settings.Current.DriftGuard) await CheckAsync(); }, dispatcher);
        _timer.Start();
        var first = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(20) };
        first.Tick += async (_, _) => { first.Stop(); if (Settings.Current.DriftGuard) await CheckAsync(); };
        first.Start();
    }

    public static async Task<IReadOnlyList<Drift>> CheckAsync()
    {
        if (_busy) return Current;
        _busy = true;
        try
        {
            var (all, fresh) = await Task.Run(Scan);
            Current = all;
            LastCheck = DateTime.Now;
            Checked?.Invoke(fresh);
            if (fresh.Count > 0) Log.Info("drift", $"{fresh.Count} setting(s) changed since VYTRIX applied them: {string.Join(", ", fresh.Select(d => d.Id))}");
            return all;
        }
        finally { _busy = false; }
    }

    private static (List<Drift> All, List<Drift> Fresh) Scan()
    {
        State state;
        lock (Gate) state = Json.Load(StateFile, () => new State());
        var now = DateTime.Now;
        var all = new List<Drift>();
        var fresh = new List<Drift>();

        void Track(string id, bool ok, Func<DateTime, DateTime?, Drift> make)
        {
            if (ok) { state.LastOk[id] = now; state.Noticed.Remove(id); return; }
            bool isNew = !state.Noticed.ContainsKey(id);
            if (isNew) state.Noticed[id] = now;
            var d = make(state.Noticed[id], state.LastOk.TryGetValue(id, out var lo) ? lo : null);
            all.Add(d);
            if (isNew) fresh.Add(d);
        }

        // Tweaks VYTRIX turned on (they have an open journal record).
        foreach (var t in TweakCatalog.All.Where(t => t.AppliedByVytrix))
        {
            TweakState s;
            try { s = t.GetState(); } catch { continue; }
            if (s == TweakState.Unsupported) continue;
            Track("tweak:" + t.Id, s == TweakState.Applied, (noticed, lastOk) => new Drift(
                "tweak:" + t.Id, t.Name,
                s == TweakState.Partial ? "Part of this setting was changed back." : "This setting was changed back to how it was before VYTRIX.",
                noticed, lastOk, LikelyCauses(lastOk, noticed), t, null));
        }

        // The power plan a profile chose.
        if (Profiles.ById(Settings.Current.ActiveProfile) is { } p && Profiles.TargetPlan(p) is { } plan)
        {
            var active = PowerService.Active;
            Track("plan", active?.Guid == plan.Guid, (noticed, lastOk) => new Drift(
                "plan", $"Power plan ({p.Name} profile)",
                $"Your {p.Name} profile set \"{plan.Name}\", but \"{active?.Name ?? "another plan"}\" is active now.",
                noticed, lastOk, LikelyCauses(lastOk, noticed), null, plan));
        }

        // Forget items VYTRIX no longer guards.
        foreach (var id in state.Noticed.Keys.Where(k => all.All(d => d.Id != k)).ToList()) state.Noticed.Remove(id);
        lock (Gate) { try { Json.Save(StateFile, state); } catch (Exception ex) { Log.Warn("drift", $"Couldn't save drift state: {ex.Message}"); } }
        return (all, fresh);
    }

    /// <summary>
    /// Windows updates and driver installs between the last time the setting was right and when the change was noticed.
    /// These are the usual reasons settings change; VYTRIX says "around the same time", never "caused by".
    /// </summary>
    public static List<string> LikelyCauses(DateTime? from, DateTime to)
    {
        var start = (from ?? to.AddDays(-7)).AddMinutes(-5);
        var causes = new List<string>();
        string Window(string ids) =>
            $"*[System[({ids}) and TimeCreated[@SystemTime>='{start.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}' and @SystemTime<='{to.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}']]]";
        try
        {
            using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName,
                Window("Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and EventID=19")) { ReverseDirection = true });
            for (var e = r.ReadEvent(); e is not null && causes.Count < 4; e = r.ReadEvent())
                using (e)
                {
                    var title = e.Properties.Count > 0 ? e.Properties[0].Value?.ToString() : null;
                    if (IsNoise(title)) continue;
                    causes.Add($"{e.TimeCreated:d MMM, HH:mm}: Windows installed {title ?? "an update"}");
                }
        }
        catch (Exception ex) { Log.Info("drift", $"Update history unavailable: {ex.GetType().Name}"); }
        try
        {
            using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName,
                Window("Provider[@Name='Microsoft-Windows-UserPnp'] and EventID=20001")) { ReverseDirection = true });
            for (var e = r.ReadEvent(); e is not null && causes.Count < 7; e = r.ReadEvent())
                using (e)
                {
                    // 20001: "Driver Management concluded the process to install driver <inf> for Device Instance ID <id>..."
                    var desc = e.Properties.Count > 1 ? $"{e.Properties[1].Value} ({e.Properties[0].Value})" : "a driver";
                    causes.Add($"{e.TimeCreated:d MMM, HH:mm}: a driver was installed: {desc}");
                }
        }
        catch (Exception ex) { Log.Info("drift", $"Driver history unavailable: {ex.GetType().Name}"); }
        return causes;
    }

    /// <summary>
    /// Updates that arrive several times a day and never change system settings: Microsoft Store app updates
    /// (package IDs like 9WZDNCRFJBMP-…) and antivirus definition updates.
    /// </summary>
    public static bool IsNoise(string? title) =>
        title is not null && (System.Text.RegularExpressions.Regex.IsMatch(title, @"^9[A-Z0-9]{11}-", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || title.Contains("Security Intelligence Update", StringComparison.OrdinalIgnoreCase));

    /// <summary>Puts the setting back as VYTRIX had it (the original pre-VYTRIX value is still what "turn off" restores).</summary>
    public static async Task<(bool, string)> PutBackAsync(Drift d)
    {
        (bool, string) r;
        if (d.Tweak is { } t) r = await TweakEngine.ApplyAsync(t, "Put back by Drift Guard after it was changed");
        else if (d.ExpectedPlan is { } plan) r = PowerService.SetActive(plan, "Put back by Drift Guard after it was changed");
        else r = (false, "Nothing to put back.");
        if (r.Item1) await CheckAsync();
        return r;
    }

    /// <summary>Keeps the new value: VYTRIX stops guarding this setting (turning it off later won't restore anything).</summary>
    public static async Task AcceptAsync(Drift d)
    {
        if (d.Tweak is { } t)
        {
            Journal.CloseAll(ChangeKind.Tweak, t.Id);
            Journal.Add(new ChangeRecord { Kind = ChangeKind.Tweak, Target = t.Id + ":accepted", Title = $"Kept the change to: {t.Name}", Detail = "Drift Guard: you chose to keep the value Windows or another app set.", Reversible = false });
        }
        else if (d.ExpectedPlan is not null)
        {
            Settings.Current.ActiveProfile = "";
            Settings.Save();
        }
        Log.Info("drift", $"Kept the change to {d.Id}.");
        await CheckAsync();
    }
}

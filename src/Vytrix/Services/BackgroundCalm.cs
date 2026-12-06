using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>One time Background Calm stepped in.</summary>
public sealed record CalmEvent(DateTime Time, string App, double CpuPercent, string Game, bool Restored);

/// <summary>
/// Background Calm: while a game is running, an app in the background that suddenly takes a big share of the CPU
/// (an updater, a browser tab, an indexer) has its priority lowered to Below normal so the game's threads go first.
/// Its priority goes back to Normal as soon as it calms down, and always when the game exits. Nothing is ever closed,
/// and only apps running as you at Normal priority are touched.
/// </summary>
public static class BackgroundCalm
{
    /// <summary>Busy system share (all cores) above which VYTRIX starts looking for a culprit.</summary>
    public const double SystemBusyPercent = 60;
    /// <summary>Share of all cores one background app must use, for <see cref="SustainSeconds"/> in a row, to be calmed.</summary>
    public const double AppPercent = 10;
    public const int SustainSeconds = 3;
    /// <summary>A calmed app below this share for <see cref="ReleaseSeconds"/> gets Normal priority back.</summary>
    public const double ReleasePercent = 3;
    public const int ReleaseSeconds = 10;

    /// <summary>Apps never touched: Windows itself, voice and streaming tools (lowering them causes audio dropouts), anti-cheat and VYTRIX.</summary>
    public static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "audiodg", "ctfmon", "sihost", "fontdrvhost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost", "VYTRIX",
        "Discord", "obs64", "obs32", "Streamlabs OBS", "TeamSpeak", "ts3client_win64", "Spotify", "Medal", "nvcontainer", "NVIDIA Overlay", "NVIDIA App", "RadeonSoftware", "AMDRSServ", "steamwebhelper", "steam",
        "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "vgc", "vgtray", "FACEIT", "faceitservice", "EpicGamesLauncher",
    };

    private static DispatcherTimer? _timer;
    private static readonly Dictionary<int, (TimeSpan Cpu, int Busy, int Quiet, string Name)> _seen = [];
    private static readonly HashSet<int> _calmed = [];
    private static long _lastIdle, _lastKernel, _lastUser;
    private static DateTime _lastTick;
    private static readonly List<CalmEvent> _events = [];
    public static IReadOnlyList<CalmEvent> Events { get { lock (_events) return _events.ToList(); } }
    public static event Action<CalmEvent>? Changed;
    public static bool Running => _timer?.IsEnabled == true;

    /// <summary>Hooks the game watcher. Calm only acts when the setting is on and Pro allows it.</summary>
    public static void Start(Dispatcher d)
    {
        GameWatcher.Started += g => { if (Settings.Current.BackgroundCalm && Pro.Allowed) d.BeginInvoke(() => Begin(d)); };
        GameWatcher.Ended += _ => d.BeginInvoke(End);
        if (GameWatcher.Current is not null && Settings.Current.BackgroundCalm && Pro.Allowed) Begin(d);
    }

    /// <summary>Called when the setting changes.</summary>
    public static void SettingChanged(Dispatcher d)
    {
        if (Settings.Current.BackgroundCalm && Pro.Allowed && GameWatcher.Current is not null) Begin(d);
        else End();
    }

    private static void Begin(Dispatcher d)
    {
        if (Running) return;
        _seen.Clear();
        _lastTick = DateTime.UtcNow;
        GetSystemTimes(out _lastIdle, out _lastKernel, out _lastUser);
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), d);
        _timer.Start();
        Log.Info("calm", $"Watching background apps while {GameWatcher.Current?.Name} runs.");
    }

    /// <summary>Stops watching and gives every calmed app its Normal priority back.</summary>
    public static void End()
    {
        _timer?.Stop();
        _timer = null;
        foreach (var pid in _calmed.ToList()) Release(pid, "game closed");
        _calmed.Clear();
        _seen.Clear();
    }

    private static void Tick()
    {
        try
        {
            var game = GameWatcher.Current;
            if (game is null) { End(); return; }
            var now = DateTime.UtcNow;
            double elapsed = (now - _lastTick).TotalSeconds;
            _lastTick = now;
            if (elapsed <= 0.2) return;
            int cores = Environment.ProcessorCount;
            GetSystemTimes(out var idle, out var kernel, out var user);
            long total = kernel - _lastKernel + (user - _lastUser), idleD = idle - _lastIdle;
            (_lastIdle, _lastKernel, _lastUser) = (idle, kernel, user);
            double busy = total > 0 ? 100.0 * (total - idleD) / total : 0;

            int session = Process.GetCurrentProcess().SessionId, me = Environment.ProcessId;
            var alive = new HashSet<int>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.SessionId != session || p.Id == me || p.Id == game.Pid || Never.Contains(p.ProcessName)
                            || p.ProcessName.StartsWith(Path.GetFileNameWithoutExtension(game.Exe), StringComparison.OrdinalIgnoreCase)) continue;
                        var cpu = p.TotalProcessorTime;
                        alive.Add(p.Id);
                        if (!_seen.TryGetValue(p.Id, out var s)) { _seen[p.Id] = (cpu, 0, 0, p.ProcessName); continue; }
                        double share = 100.0 * (cpu - s.Cpu).TotalSeconds / (elapsed * cores);
                        int busyRun = share >= AppPercent && busy >= SystemBusyPercent ? s.Busy + 1 : 0;
                        int quietRun = share < ReleasePercent ? s.Quiet + 1 : 0;
                        _seen[p.Id] = (cpu, busyRun, quietRun, s.Name);
                        if (!_calmed.Contains(p.Id) && busyRun >= SustainSeconds && p.PriorityClass == ProcessPriorityClass.Normal)
                        {
                            p.PriorityClass = ProcessPriorityClass.BelowNormal;
                            _calmed.Add(p.Id);
                            Record(new CalmEvent(DateTime.Now, Friendly(p), share, game.Name, false));
                        }
                        else if (_calmed.Contains(p.Id) && quietRun >= ReleaseSeconds) Release(p.Id, "calmed down");
                    }
                    catch (Exception) { /* access denied or exited: skip */ }
                }
            }
            foreach (var gone in _seen.Keys.Where(k => !alive.Contains(k)).ToList()) { _seen.Remove(gone); _calmed.Remove(gone); }
        }
        catch (Exception ex) { Log.Info("calm", $"Tick failed: {ex.GetType().Name}"); }
    }

    private static void Release(int pid, string why)
    {
        _calmed.Remove(pid);
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.PriorityClass == ProcessPriorityClass.BelowNormal) p.PriorityClass = ProcessPriorityClass.Normal;
            Record(new CalmEvent(DateTime.Now, Friendly(p), 0, GameWatcher.Current?.Name ?? "", true));
            Log.Info("calm", $"{p.ProcessName} back to Normal priority ({why}).");
        }
        catch (Exception) { /* the app has exited */ }
    }

    private static string Friendly(Process p)
    {
        try { return p.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } d ? d : p.ProcessName; }
        catch (Exception) { return p.ProcessName; }
    }

    private static void Record(CalmEvent e)
    {
        lock (_events) { _events.Insert(0, e); if (_events.Count > 50) _events.RemoveAt(_events.Count - 1); }
        if (!e.Restored) Log.Info("calm", $"Lowered {e.App} to Below normal ({e.CpuPercent:0}% CPU) while {e.Game} runs.");
        Changed?.Invoke(e);
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}

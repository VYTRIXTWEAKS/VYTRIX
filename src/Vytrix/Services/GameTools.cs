using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>
/// Knows when a game is running, using Windows' own list of games it has detected on this PC
/// (HKCU\System\GameConfigStore, what Game Bar and Game Mode use). Checks running process names every
/// 10 seconds, which is cheap: no handles are opened.
/// </summary>
public static class GameWatcher
{
    public sealed record Game(int Pid, string Exe, string Name);

    private static DispatcherTimer? _timer;
    private static HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _knownAt;
    public static Game? Current { get; private set; }
    public static event Action<Game>? Started;
    public static event Action<Game>? Ended;

    /// <summary>
    /// Game executables Windows has recognised (tools like Roblox Studio are left out), plus Fortnite, Roblox,
    /// VALORANT and every game profile's game, so those count even before Windows has noticed them.
    /// </summary>
    public static HashSet<string> KnownGames()
    {
        var set = new HashSet<string>(WindowsGames(), StringComparer.OrdinalIgnoreCase);
        foreach (var e in GameProfiles.GameExes) set.Add(e);
        return set;
    }

    private static HashSet<string> WindowsGames()
    {
        if (DateTime.Now - _knownAt < TimeSpan.FromMinutes(10) && _known.Count > 0) return _known;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (var sub in root?.GetSubKeyNames() ?? [])
            {
                using var k = root!.OpenSubKey(sub);
                if (k?.GetValue("MatchedExeFullPath") is string path && path.Length > 0)
                {
                    var exe = Path.GetFileName(path);
                    if (!exe.Contains("Studio", StringComparison.OrdinalIgnoreCase) && !exe.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) && !exe.Contains("Crosshair", StringComparison.OrdinalIgnoreCase))
                        set.Add(exe);
                }
            }
        }
        catch (Exception ex) { Log.Info("games", $"Couldn't read Windows' game list: {ex.GetType().Name}"); }
        _known = set; _knownAt = DateTime.Now;
        return set;
    }

    /// <summary>A friendly name: "RobloxPlayerBeta.exe" → "Roblox", "FortniteClient-Win64-Shipping.exe" → "Fortnite".</summary>
    public static string FriendlyName(string exe)
    {
        var n = Path.GetFileNameWithoutExtension(exe);
        if (n.StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase)) return "Roblox";
        foreach (var cut in new[] { "Client-Win64-Shipping", "-Win64-Shipping", "_EAC_EOS", "-Win64", "_tb", ".x64" })
            n = n.Replace(cut, "", StringComparison.OrdinalIgnoreCase);
        return n.Length == 0 ? exe : n;
    }

    public static void Start(Dispatcher dispatcher)
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    private static void Check()
    {
        try
        {
            if (Current is { } c)
            {
                bool alive;
                try { using var p = Process.GetProcessById(c.Pid); alive = !p.HasExited; } catch { alive = false; }
                if (alive) return;
                Current = null;
                Log.Info("games", $"{c.Name} closed.");
                Ended?.Invoke(c);
                return;
            }
            var known = KnownGames();
            if (known.Count == 0) return;
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    var exe = p.ProcessName + ".exe";
                    if (!known.Contains(exe)) continue;
                    Current = new Game(p.Id, exe, FriendlyName(exe));
                    Log.Info("games", $"{Current.Name} started.");
                    Started?.Invoke(Current);
                    return;
                }
            }
        }
        catch (Exception ex) { Log.Info("games", $"Game check skipped: {ex.GetType().Name}"); }
    }
}

/// <summary>A saved Flight Recorder moment.</summary>
public sealed record FlightRecording(DateTime At, string? Game, bool HadFrames, double MedianFrameMs, int Stutters, List<StutterFinding> Findings, List<RecSample> Samples);

/// <summary>
/// Stutter Flight Recorder: keeps the last two minutes of activity in memory. Pressing the hotkey (Ctrl+Shift+F9)
/// saves that window and explains the stutters in the last 20 seconds.
/// </summary>
public static class FlightRecorder
{
    public const string HotkeyText = "Ctrl+Shift+F9";   // F12 is reserved for debuggers, so it can't be a global hotkey
    private static ActivityRecorder? _rec;
    private static string Dir => Directory.CreateDirectory(Path.Combine(AppPaths.Root, "recordings")).FullName;
    public static bool Running => _rec is not null;
    public static event Action<FlightRecording>? Saved;

    public static void SetEnabled(bool on)
    {
        if (on && _rec is null)
        {
            _rec = new ActivityRecorder(120);
            _rec.Start();
            if (GameWatcher.Current is { } g) _rec.WatchFrames(g.Pid);
            GameWatcher.Started += OnGame;
            GameWatcher.Ended += OnGameEnd;
            Log.Info("recorder", "Flight Recorder on.");
        }
        else if (!on && _rec is not null)
        {
            GameWatcher.Started -= OnGame;
            GameWatcher.Ended -= OnGameEnd;
            _rec.Dispose(); _rec = null;
            Log.Info("recorder", "Flight Recorder off.");
        }
    }

    private static void OnGame(GameWatcher.Game g) => _rec?.WatchFrames(g.Pid);
    private static void OnGameEnd(GameWatcher.Game g) => _rec?.StopFrames();
    public static bool MeasuringFrames => _rec?.MeasuringFrames == true;

    /// <summary>Saves the last two minutes and explains what went wrong in the last 20 seconds.</summary>
    public static FlightRecording? SaveMoment()
    {
        if (_rec is null) return null;
        var samples = _rec.Snapshot();
        if (samples.Count < 5) return null;
        bool frames = samples.Any(s => s.Frames.Length > 0);
        var findings = new List<StutterFinding>();
        int stutters = 0;
        if (frames)
        {
            var idx = StutterAnalysis.StutterIndexes(samples).Where(i => i >= samples.Count - 20).ToList();
            stutters = idx.Count;
            foreach (var i in idx.OrderByDescending(i => samples[i].FrameMax).Take(5).OrderBy(i => i))
                findings.Add(StutterAnalysis.Explain(samples, i, samples[i].FrameMax ?? 0));
        }
        else findings = StutterAnalysis.SpikesWithoutFrames(samples, 20);
        var r = new FlightRecording(DateTime.Now, GameWatcher.Current?.Name, frames, StutterAnalysis.MedianFrame(samples), stutters, findings, samples);
        try
        {
            Json.Save(Path.Combine(Dir, $"{r.At:yyyy-MM-dd_HH-mm-ss}.json"), r);
            foreach (var old in Directory.GetFiles(Dir, "*.json").OrderByDescending(f => f).Skip(20)) File.Delete(old);
        }
        catch (Exception ex) { Log.Warn("recorder", $"Couldn't save the recording: {ex.Message}"); }
        Log.Info("recorder", $"Moment saved: {stutters} stutter(s), {findings.Count} finding(s).");
        Saved?.Invoke(r);
        return r;
    }

    public static List<FlightRecording> Recordings() =>
        [.. Directory.GetFiles(Dir, "*.json").OrderByDescending(f => f).Select(f => Json.Load<FlightRecording?>(f, () => null)).Where(r => r is not null).Select(r => r!)];
}

/// <summary>The report card for one play session.</summary>
public sealed record SessionReport(
    string Game, DateTime Start, DateTime End, bool HadFrames,
    double AvgFps, double Low1Fps, int Stutters, List<StutterFinding> WorstStutters,
    double AvgCpu, double AvgGpu, double MaxGpuTemp,
    double? AvgFpsVsUsualPct, double? LowVsUsualPct)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Game Session Reports: when a game Windows knows starts, VYTRIX records the session in the background (frame
/// times need administrator mode), and when it closes, writes a report card and compares it with earlier sessions.
/// </summary>
public static class GameSessions
{
    private static ActivityRecorder? _rec;
    private static GameWatcher.Game? _game;
    private static DateTime _start;
    private static string File => Path.Combine(AppPaths.Root, "sessions.json");
    public static event Action<SessionReport>? Finished;
    public static bool Recording => _rec is not null;
    public static string? CurrentGame => _game?.Name;

    public static void SetEnabled(bool on)
    {
        GameWatcher.Started -= OnStarted;
        GameWatcher.Ended -= OnEnded;
        if (!on) { Abort(); return; }
        GameWatcher.Started += OnStarted;
        GameWatcher.Ended += OnEnded;
        if (GameWatcher.Current is { } g && _rec is null) OnStarted(g);
    }

    private static void OnStarted(GameWatcher.Game g)
    {
        _rec?.Dispose();
        _rec = new ActivityRecorder(0);
        _rec.Start();
        _rec.WatchFrames(g.Pid);
        _game = g; _start = DateTime.Now;
    }

    private static void Abort() { _rec?.Dispose(); _rec = null; _game = null; }

    private static void OnEnded(GameWatcher.Game g)
    {
        if (_rec is null || _game is null) return;
        var samples = _rec.Snapshot();
        var game = _game.Name;
        Abort();
        if (samples.Count < 60) { Log.Info("sessions", $"{game} session under a minute; no report."); return; }
        var report = Build(game, _start, DateTime.Now, samples, History());
        Save(report);
        Finished?.Invoke(report);
    }

    public static SessionReport Build(string game, DateTime start, DateTime end, IReadOnlyList<RecSample> samples, IReadOnlyList<SessionReport> history)
    {
        var frames = samples.SelectMany(s => s.Frames).Select(f => (double)f).ToList();
        var stats = FrameStats.From(frames);
        var idx = frames.Count > 0 ? StutterAnalysis.StutterIndexes(samples) : [];
        var worst = idx.OrderByDescending(i => samples[i].FrameMax).Take(5).OrderBy(i => i).Select(i => StutterAnalysis.Explain(samples, i, samples[i].FrameMax ?? 0)).ToList();
        static double Avg(IEnumerable<double> xs) { var a = xs.Where(x => x >= 0).ToList(); return a.Count == 0 ? -1 : a.Average(); }
        var earlier = history.Where(h => h.Game == game && h.HadFrames).Take(5).ToList();
        double? vsAvg = frames.Count > 0 && earlier.Count > 0 ? (stats.AvgFps - earlier.Average(e => e.AvgFps)) / earlier.Average(e => e.AvgFps) * 100 : null;
        double? vsLow = frames.Count > 0 && earlier.Count > 0 ? (stats.Low1Fps - earlier.Average(e => e.Low1Fps)) / earlier.Average(e => e.Low1Fps) * 100 : null;
        return new SessionReport(game, start, end, frames.Count > 0, stats.AvgFps, stats.Low1Fps, idx.Count, worst,
            Avg(samples.Select(s => s.Cpu)), Avg(samples.Select(s => s.Gpu)), samples.Select(s => s.GpuTemp).DefaultIfEmpty(-1).Max(), vsAvg, vsLow);
    }

    public static List<SessionReport> History() => Json.Load(File, () => new List<SessionReport>());

    private static void Save(SessionReport r)
    {
        var h = History(); h.Insert(0, r);
        try { Json.Save(File, h.Take(100).ToList()); } catch (Exception ex) { Log.Warn("sessions", $"Couldn't save the report: {ex.Message}"); }
        Log.Info("sessions", $"{r.Game}: {r.Duration.TotalMinutes:0} min, {(r.HadFrames ? $"{r.AvgFps:0} FPS avg, {r.Low1Fps:0} 1% low, {r.Stutters} stutters" : "no frame data")}.");
    }
}

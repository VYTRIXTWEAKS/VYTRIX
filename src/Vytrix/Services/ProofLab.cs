using System.Diagnostics;
using System.IO;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>
/// Real frame times from DirectX's own event tracing (the DXGI and Direct3D 9 providers PresentMon also uses):
/// the time between one Present call and the next is the frame time. Reading these needs administrator
/// rights, only observes, and never touches the game process, so it's safe with anti-cheat.
/// Vulkan and OpenGL games don't report through these providers and aren't measured.
/// </summary>
public sealed class FrameCapture : IDisposable
{
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static string NewSessionName() => $"VYTRIX-FrameCapture-{Guid.NewGuid():N}"[..36];   // unique, so several captures can run at once

    private readonly TraceEventSession _session;
    private readonly Thread _thread;
    private readonly object _gate = new();
    private readonly Dictionary<int, double> _lastPresent = [];
    private readonly Dictionary<int, List<double>> _frames = [];
    private readonly int? _pid;

    public static bool CanRun => Elevation.IsAdmin;

    /// <summary>Starts listening. With a process id only that process is recorded; otherwise every process (to find the game).</summary>
    public FrameCapture(int? pid = null)
    {
        _pid = pid;
        _session = new TraceEventSession(NewSessionName()) { StopOnDispose = true };
        _session.EnableProvider(Dxgi, TraceEventLevel.Informational);
        _session.EnableProvider(D3D9, TraceEventLevel.Informational);
        _session.Source.AllEvents += OnEvent;
        _thread = new Thread(() => { try { _session.Source.Process(); } catch { } }) { IsBackground = true, Name = "VYTRIX frame capture" };
        _thread.Start();
    }

    private void OnEvent(TraceEvent e)
    {
        if (e.Opcode != TraceEventOpcode.Start) return;
        // DXGI Present / PresentMultiplaneOverlay start (42, 55); Direct3D 9 Present start (1).
        bool present = (e.ProviderGuid == Dxgi && (int)e.ID is 42 or 55) || (e.ProviderGuid == D3D9 && (int)e.ID == 1);
        if (!present || (_pid is { } p && e.ProcessID != p)) return;
        double t = e.TimeStampRelativeMSec;
        lock (_gate)
        {
            if (_lastPresent.TryGetValue(e.ProcessID, out var last) && t > last)
            {
                if (!_frames.TryGetValue(e.ProcessID, out var list)) _frames[e.ProcessID] = list = [];
                list.Add(t - last);
            }
            _lastPresent[e.ProcessID] = t;
        }
    }

    /// <summary>Frame times (ms) recorded since the last call, and clears them.</summary>
    public List<double> Take(int pid)
    {
        lock (_gate)
        {
            if (!_frames.TryGetValue(pid, out var list)) return [];
            _frames[pid] = [];
            return list;
        }
    }

    /// <summary>Frames per process since the start (used to find which program is the game).</summary>
    public Dictionary<int, int> Counts() { lock (_gate) return _frames.ToDictionary(k => k.Key, v => v.Value.Count); }

    public void Dispose()
    {
        try { _session.Dispose(); } catch { }
        _thread.Join(2000);
    }

    /// <summary>Listens to every process for a few seconds and returns those presenting frames, busiest first.</summary>
    public static async Task<List<(int Pid, string Name, double Fps)>> FindGamesAsync(TimeSpan listen)
    {
        using var cap = new FrameCapture();
        await Task.Delay(listen);
        var counts = cap.Counts();
        var list = new List<(int, string, double)>();
        foreach (var (pid, n) in counts.Where(c => c.Value >= listen.TotalSeconds * 15))
        {
            string name;
            try { using var p = Process.GetProcessById(pid); name = p.ProcessName; } catch { continue; }
            if (name.Equals("dwm", StringComparison.OrdinalIgnoreCase) || name.Equals("VYTRIX", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add((pid, name, n / listen.TotalSeconds));
        }
        return list.OrderByDescending(x => x.Item3).ToList();
    }
}

/// <summary>Average FPS and 1% lows for a set of frame times.</summary>
public sealed record FrameStats(int Frames, double AvgFps, double Low1Fps, double MedianMs, double P99Ms)
{
    public static FrameStats From(IReadOnlyList<double> ms)
    {
        if (ms.Count == 0) return new(0, 0, 0, 0, 0);
        var sorted = ms.OrderBy(x => x).ToArray();
        double mean = sorted.Average();
        double p99 = Percentile(sorted, 0.99);
        return new(ms.Count, 1000 / mean, 1000 / p99, Percentile(sorted, 0.5), p99);
    }

    public static double Percentile(double[] sorted, double q)
    {
        if (sorted.Length == 0) return 0;
        double pos = (sorted.Length - 1) * q;
        int lo = (int)Math.Floor(pos), hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }
}

public enum ProofVerdict { Helps, NoDifference, Hurts, NotEnoughData }

/// <summary>The result of an A/B test: per-condition stats and confidence intervals for the change (B vs A).</summary>
public sealed record ProofResult(
    string TweakId, string TweakName, string Game, DateTime At, int Rounds, int PhaseSeconds,
    FrameStats Off, FrameStats On,
    double AvgChangePct, double AvgLowPct, double AvgHighPct,
    double LowChangePct, double LowLowPct, double LowHighPct,
    ProofVerdict Verdict)
{
    public string VerdictText => Verdict switch
    {
        ProofVerdict.Helps => "Helps on your PC",
        ProofVerdict.Hurts => "Makes it worse on your PC",
        ProofVerdict.NoDifference => "No measurable difference on your PC",
        _ => "Not enough data",
    };
}

/// <summary>
/// Statistics for the Proof Lab. Frame times are grouped into one-second blocks (frames next to each other aren't
/// independent), the blocks are resampled thousands of times (a block bootstrap), and the 95% range of the
/// change in average FPS and 1% lows decides the verdict: it only "helps" or "hurts" when the whole range
/// is above +1% or below −1%.
/// </summary>
public static class ProofStats
{
    public const double Threshold = 1.0;   // percent

    public static List<double[]> Blocks(IEnumerable<IReadOnlyList<double>> phases, double blockMs = 1000)
    {
        var blocks = new List<double[]>();
        foreach (var phase in phases)
        {
            var cur = new List<double>(); double acc = 0;
            foreach (var f in phase)
            {
                cur.Add(f); acc += f;
                if (acc >= blockMs) { blocks.Add([.. cur]); cur.Clear(); acc = 0; }
            }
        }
        return blocks;
    }

    private static double Avg(IEnumerable<double[]> blocks) { var all = blocks.SelectMany(b => b).ToArray(); return all.Length == 0 ? 0 : 1000 / all.Average(); }
    private static double Low(IEnumerable<double[]> blocks) { var all = blocks.SelectMany(b => b).OrderBy(x => x).ToArray(); return all.Length == 0 ? 0 : 1000 / FrameStats.Percentile(all, 0.99); }

    /// <summary>The percent change from A to B with a 95% bootstrap interval, for a statistic over blocks.</summary>
    public static (double Change, double Lo, double Hi) Compare(List<double[]> a, List<double[]> b, Func<IEnumerable<double[]>, double> stat, int iterations = 2000, int seed = 7)
    {
        double sa = stat(a), sb = stat(b);
        double change = sa == 0 ? 0 : (sb - sa) / sa * 100;
        var rng = new Random(seed);
        var diffs = new double[iterations];
        for (int i = 0; i < iterations; i++)
        {
            var ra = Enumerable.Range(0, a.Count).Select(_ => a[rng.Next(a.Count)]);
            var rb = Enumerable.Range(0, b.Count).Select(_ => b[rng.Next(b.Count)]);
            double x = stat(ra), y = stat(rb);
            diffs[i] = x == 0 ? 0 : (y - x) / x * 100;
        }
        Array.Sort(diffs);
        return (change, FrameStats.Percentile(diffs, 0.025), FrameStats.Percentile(diffs, 0.975));
    }

    public static ProofResult Analyze(string tweakId, string tweakName, string game, int rounds, int seconds, List<List<double>> offPhases, List<List<double>> onPhases)
    {
        var a = Blocks(offPhases); var b = Blocks(onPhases);
        var offStats = FrameStats.From(offPhases.SelectMany(x => x).ToList());
        var onStats = FrameStats.From(onPhases.SelectMany(x => x).ToList());
        if (a.Count < 10 || b.Count < 10)
            return new(tweakId, tweakName, game, DateTime.Now, rounds, seconds, offStats, onStats, 0, 0, 0, 0, 0, 0, ProofVerdict.NotEnoughData);
        var avg = Compare(a, b, Avg);
        var low = Compare(a, b, Low);
        bool helps = avg.Lo > Threshold || low.Lo > Threshold;
        bool hurts = avg.Hi < -Threshold || low.Hi < -Threshold;
        var verdict = hurts ? ProofVerdict.Hurts : helps ? ProofVerdict.Helps : ProofVerdict.NoDifference;
        return new(tweakId, tweakName, game, DateTime.Now, rounds, seconds, offStats, onStats, avg.Change, avg.Lo, avg.Hi, low.Change, low.Lo, low.Hi, verdict);
    }
}

/// <summary>Runs an A/B test (off, on, off, on…) on one tweak while you play, and keeps a history of verdicts.</summary>
public static class ProofLab
{
    private static string HistoryFile => Path.Combine(AppPaths.Root, "proofs.json");

    public static List<ProofResult> History() => Json.Load(HistoryFile, () => new List<ProofResult>());

    private static void Save(ProofResult r)
    {
        var h = History(); h.Insert(0, r);
        try { Json.Save(HistoryFile, h.Take(100).ToList()); } catch (Exception ex) { Log.Warn("prooflab", $"Couldn't save the result: {ex.Message}"); }
    }

    /// <summary>Tweaks that take effect immediately and can be switched during a test.</summary>
    public static IEnumerable<Tweak> Testable() =>
        TweakCatalog.All.Where(t => t.AppliesAfter is null && t.UnsupportedReason is null && t.Component != TweakComponent.Privacy)
            .OrderBy(t => t.ComponentLabel).ThenBy(t => t.Name);

    public sealed record Progress(string Phase, int Round, int Rounds, bool TweakOn, int SecondsLeft, double LiveFps);

    /// <summary>
    /// Runs rounds × (off, on). Each phase switches the tweak, waits 3 s for things to settle, then records for
    /// <paramref name="seconds"/>. A short sound marks each switch. The tweak ends as it was before the test.
    /// </summary>
    public static async Task<ProofResult> RunAsync(Tweak t, int pid, string game, int rounds, int seconds, IProgress<Progress> progress, CancellationToken ct)
    {
        bool wasOn = t.GetState() == TweakState.Applied;
        var off = new List<List<double>>(); var on = new List<List<double>>();
        using var cap = new FrameCapture(pid);
        try
        {
            for (int r = 1; r <= rounds; r++)
                foreach (bool state in new[] { false, true })
                {
                    var (ok, msg) = state ? await TweakEngine.ApplyAsync(t, "Proof Lab test") : await TweakEngine.RevertAsync(t);
                    if (!ok) throw new InvalidOperationException(msg);
                    System.Media.SystemSounds.Asterisk.Play();
                    for (int s = 3; s > 0; s--) { progress.Report(new("Settling", r, rounds, state, s, 0)); await Task.Delay(1000, ct); }
                    cap.Take(pid);   // discard frames from the switch
                    var frames = new List<double>();
                    for (int s = seconds; s > 0; s--)
                    {
                        await Task.Delay(1000, ct);
                        var got = cap.Take(pid);
                        frames.AddRange(got);
                        double live = got.Count == 0 ? 0 : 1000 / got.Average();
                        progress.Report(new("Recording", r, rounds, state, s - 1, live));
                    }
                    (state ? on : off).Add(frames);
                }
        }
        finally
        {
            // Leave the tweak as it was before the test.
            bool nowOn = t.GetState() == TweakState.Applied;
            if (nowOn != wasOn) { var _ = wasOn ? await TweakEngine.ApplyAsync(t, "Proof Lab: restored after the test") : await TweakEngine.RevertAsync(t); }
            System.Media.SystemSounds.Exclamation.Play();
        }
        var result = ProofStats.Analyze(t.Id, t.Name, game, rounds, seconds, off, on);
        Save(result);
        Log.Info("prooflab", $"{t.Id} in {game}: {result.Verdict} (avg {result.AvgChangePct:+0.0;-0.0}% [{result.AvgLowPct:0.0}, {result.AvgHighPct:0.0}], 1% low {result.LowChangePct:+0.0;-0.0}% [{result.LowLowPct:0.0}, {result.LowHighPct:0.0}])");
        return result;
    }
}

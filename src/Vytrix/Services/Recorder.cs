using System.Runtime.InteropServices;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>
/// Per-process CPU time for every process in one system call (NtQuerySystemInformation, SystemProcessInformation),
/// so the recorder can see which app spiked without opening a handle to each process.
/// </summary>
public static class ProcessCpu
{
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int cls, IntPtr buffer, int length, out int returned);
    private const int SystemProcessInformation = 5;
    private static int _bufferSize = 512 * 1024;

    /// <summary>pid → (name, total CPU time in 100 ns units, process creation time).</summary>
    public static Dictionary<int, (string Name, long Cpu, long Created)> Sample()
    {
        var result = new Dictionary<int, (string, long, long)>();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var buf = Marshal.AllocHGlobal(_bufferSize);
            try
            {
                int status = NtQuerySystemInformation(SystemProcessInformation, buf, _bufferSize, out int needed);
                if (status == unchecked((int)0xC0000004)) { _bufferSize = Math.Max(needed, _bufferSize * 2) + 64 * 1024; continue; }   // buffer too small
                if (status != 0) return result;
                long offset = 0;
                while (true)
                {
                    var p = buf + (nint)offset;
                    long created = Marshal.ReadInt64(p, 32), user = Marshal.ReadInt64(p, 40), kernel = Marshal.ReadInt64(p, 48);
                    short len = Marshal.ReadInt16(p, 56);
                    var namePtr = Marshal.ReadIntPtr(p, 64);
                    int pid = (int)Marshal.ReadIntPtr(p, 80);
                    string name = pid == 0 ? "System Idle" : namePtr == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(namePtr, len / 2);
                    if (pid != 0) result[pid] = (name, user + kernel, created);
                    int next = Marshal.ReadInt32(p, 0);
                    if (next == 0) break;
                    offset += next;
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return result;
    }
}

/// <summary>One second of the PC's activity, plus the game's frame times in that second when they're being measured.</summary>
public sealed record RecSample(
    DateTime At, double Cpu, double Gpu, double GpuTemp, double DiskMBps, double NetMBps, double RamFreeGB,
    IReadOnlyList<(string Name, double Cpu)> TopApps, IReadOnlyList<string> Started, float[] Frames)
{
    public double? FrameP99 => Frames.Length == 0 ? null : FrameStats.Percentile([.. Frames.Select(f => (double)f).OrderBy(x => x)], 0.99);
    public double? FrameMax => Frames.Length == 0 ? null : Frames.Max();
}

/// <summary>
/// Records the PC's activity once a second from VYTRIX's live readings (CPU, GPU, temperature, disk, network, free
/// RAM, the busiest apps, apps that just started) and, when a game is being measured, its frame times. Used by the
/// Stutter Flight Recorder (last two minutes, kept in memory) and Game Session Reports (a whole session).
/// </summary>
public sealed class ActivityRecorder : IDisposable
{
    private readonly int _keep;
    private readonly LinkedList<RecSample> _samples = new();
    private readonly object _gate = new();
    private Dictionary<int, (string Name, long Cpu, long Created)>? _lastProcs;
    private DateTime _lastProcAt;
    private FrameCapture? _frames;
    private int? _framePid;
    private bool _running;

    /// <summary>Raised (on the UI thread) after each new sample.</summary>
    public event Action<RecSample>? Sampled;

    /// <param name="keepSeconds">How many seconds to keep; 0 keeps everything.</param>
    public ActivityRecorder(int keepSeconds) { _keep = keepSeconds; }

    public void Start()
    {
        if (_running) return;
        _running = true;
        Telemetry.Instance.Updated += OnTick;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        Telemetry.Instance.Updated -= OnTick;
        StopFrames();
    }

    /// <summary>Also records this process's frame times (needs administrator mode).</summary>
    public bool WatchFrames(int pid)
    {
        if (!FrameCapture.CanRun) return false;
        if (_framePid == pid && _frames is not null) return true;
        StopFrames();
        try { _frames = new FrameCapture(pid); _framePid = pid; return true; }
        catch (Exception ex) { Log.Info("recorder", $"Frame capture unavailable: {ex.GetType().Name}"); return false; }
    }

    public void StopFrames()
    {
        _frames?.Dispose(); _frames = null; _framePid = null;
    }

    public bool MeasuringFrames => _frames is not null;

    public List<RecSample> Snapshot() { lock (_gate) return [.. _samples]; }

    private void OnTick()
    {
        try
        {
            var t = Telemetry.Instance;
            var s = t.Last;
            var m = t.Memory;
            var now = DateTime.Now;

            // Which apps used the most CPU since the last sample, and which started.
            var procs = ProcessCpu.Sample();
            var top = new List<(string, double)>();
            var started = new List<string>();
            if (_lastProcs is not null)
            {
                double wallMs = Math.Max(1, (now - _lastProcAt).TotalMilliseconds);
                int cores = Environment.ProcessorCount;
                foreach (var (pid, p) in procs)
                {
                    if (_lastProcs.TryGetValue(pid, out var before) && before.Created == p.Created)
                    {
                        double pct = (p.Cpu - before.Cpu) / 10_000.0 / wallMs / cores * 100;
                        if (pct >= 1) top.Add((p.Name, Math.Round(pct, 1)));
                    }
                    else if (!_lastProcs.ContainsKey(pid)) started.Add(p.Name);
                }
            }
            _lastProcs = procs; _lastProcAt = now;
            top = [.. top.OrderByDescending(x => x.Item2).Take(4)];

            float[] frames = _framePid is { } fp && _frames is not null ? [.. _frames.Take(fp).Select(f => (float)f)] : [];
            static double V(double v) => v < 0 ? -1 : v;
            var sample = new RecSample(now, V(s.CpuPercent), V(s.GpuPercent), V(s.GpuTempC),
                s.DiskReadBps < 0 ? -1 : (s.DiskReadBps + Math.Max(0, s.DiskWriteBps)) / 1048576.0,
                s.NetRecvBps < 0 ? -1 : (s.NetRecvBps + Math.Max(0, s.NetSendBps)) / 1048576.0,
                m.AvailPhys / 1073741824.0, top, started, frames);
            lock (_gate)
            {
                _samples.AddLast(sample);
                while (_keep > 0 && _samples.Count > _keep) _samples.RemoveFirst();
            }
            Sampled?.Invoke(sample);
        }
        catch (Exception ex) { Log.Info("recorder", $"Sample skipped: {ex.GetType().Name}"); }
    }

    public void Dispose() => Stop();
}

/// <summary>A stutter and what was happening on the PC at that moment.</summary>
public sealed record StutterFinding(DateTime At, double FrameMs, string Cause, string Detail);

/// <summary>
/// Finds stutters in recorded samples and explains them by comparing that second with the 30 seconds before it:
/// a CPU, disk, network or memory spike, an app that suddenly used CPU, or one that just started. When nothing on
/// the PC side changed, it says so: the cause is then likely inside the game (loading, shader compiling) or the network.
/// </summary>
public static class StutterAnalysis
{
    public static double MedianFrame(IEnumerable<RecSample> samples)
    {
        var all = samples.SelectMany(s => s.Frames).Select(f => (double)f).OrderBy(x => x).ToArray();
        return all.Length == 0 ? 0 : FrameStats.Percentile(all, 0.5);
    }

    /// <summary>Seconds that contain a stutter: a frame over 3× the typical frame time and over 25 ms.</summary>
    public static List<int> StutterIndexes(IReadOnlyList<RecSample> samples)
    {
        double med = MedianFrame(samples);
        var list = new List<int>();
        if (med <= 0) return list;
        double limit = Math.Max(25, med * 3);
        for (int i = 0; i < samples.Count; i++)
            if (samples[i].FrameMax is { } mx && mx > limit) list.Add(i);
        return list;
    }

    public static StutterFinding Explain(IReadOnlyList<RecSample> samples, int i, double frameMs)
    {
        var s = samples[i];
        var before = samples.Skip(Math.Max(0, i - 30)).Take(Math.Max(0, Math.Min(30, i))).ToList();
        static double Med(IEnumerable<double> xs) { var a = xs.Where(x => x >= 0).OrderBy(x => x).ToArray(); return a.Length == 0 ? 0 : FrameStats.Percentile(a, 0.5); }
        double cpu = Med(before.Select(b => b.Cpu)), disk = Med(before.Select(b => b.DiskMBps)), net = Med(before.Select(b => b.NetMBps));
        var reasons = new List<(string Cause, string Detail)>();

        // An app that suddenly used much more CPU than it usually does.
        foreach (var (name, pct) in s.TopApps)
        {
            double usual = Med(before.Select(b => b.TopApps.FirstOrDefault(a => a.Name == name).Cpu));
            if (pct >= 8 && pct >= usual + 6) reasons.Add(($"{name} used a burst of CPU", $"{pct:0}% of the CPU in that second, usually {usual:0}%."));
        }
        var nearStarts = samples.Skip(Math.Max(0, i - 2)).Take(3).SelectMany(x => x.Started).Distinct().ToList();
        if (nearStarts.Count > 0) reasons.Add(($"{string.Join(", ", nearStarts.Take(3))} started", "A program launching takes CPU and disk for a moment."));
        if (s.DiskMBps > Math.Max(20, disk * 5)) reasons.Add(("Heavy disk activity", $"{s.DiskMBps:0} MB/s, usually {disk:0} MB/s. Often an update, an antivirus scan, or the game loading data."));
        if (s.Cpu > cpu + 25 && s.Cpu > 70) reasons.Add(("The CPU was suddenly very busy", $"{s.Cpu:0}% in that second, usually {cpu:0}%."));
        if (s.RamFreeGB is >= 0 and < 0.6) reasons.Add(("Memory almost full", $"Only {s.RamFreeGB:0.0} GB free, so Windows was moving data to disk."));
        if (s.NetMBps > Math.Max(2, net * 8)) reasons.Add(("Network burst", $"{s.NetMBps:0.0} MB/s, usually {net:0.0} MB/s: a download or update in the background."));

        return reasons.Count == 0
            ? new(s.At, frameMs, "Nothing unusual on the PC", "CPU, disk, memory, network and other apps looked normal, so the cause is probably inside the game (loading or compiling shaders) or a network hiccup.")
            : new(s.At, frameMs, reasons[0].Cause, string.Join(" ", reasons.Select(r => r.Detail)) + (reasons.Count > 1 ? $" Also: {string.Join("; ", reasons.Skip(1).Select(r => r.Cause.ToLowerInvariant()))}." : ""));
    }

    /// <summary>Spikes (CPU, disk, an app) in the last seconds, for recordings without frame times.</summary>
    public static List<StutterFinding> SpikesWithoutFrames(IReadOnlyList<RecSample> samples, int lastSeconds = 15)
    {
        var list = new List<StutterFinding>();
        for (int i = Math.Max(1, samples.Count - lastSeconds); i < samples.Count; i++)
        {
            var f = Explain(samples, i, 0);
            if (f.Cause != "Nothing unusual on the PC") list.Add(f);
        }
        return list;
    }
}

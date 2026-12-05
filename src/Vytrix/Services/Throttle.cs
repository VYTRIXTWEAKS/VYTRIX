using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>
/// Why NVIDIA's driver is holding the GPU clock down, as NVML reports it (nvmlClocksEventReasons in nvml.h).
/// </summary>
[Flags]
public enum GpuLimit : ulong
{
    None = 0,
    Idle = 0x1,
    AppClocks = 0x2,
    PowerCap = 0x4,             // software power cap: the card reached its power budget (normal under full load)
    HwSlowdown = 0x8,           // hardware slowdown: overheating or the power supply signalled trouble
    SyncBoost = 0x10,
    ThermalTarget = 0x20,       // software thermal slowdown: the driver keeps the GPU under its temperature target
    HwThermal = 0x40,           // hardware thermal slowdown: the GPU is too hot
    HwPowerBrake = 0x80,        // external power brake (power supply / board asked it to slow down)
    DisplayClock = 0x100,
}

/// <summary>One second of the Throttle Detective's recording.</summary>
public sealed record ThrottleSample(
    double Second,
    double GpuUtil, double GpuClockMhz, double GpuTempC, double GpuPowerW, double GpuPowerLimitW, GpuLimit GpuLimits,
    double CpuUtility, double CpuPerformancePct, double CpuLimitPct);

public enum ThrottleVerdict { Good, Fine, Concern, Problem }

/// <summary>A finding, in plain words, with what it means and the fix.</summary>
public sealed record ThrottleFinding(string Title, string Detail, string Fix, ThrottleVerdict Severity, double Seconds);

public sealed record ThrottleReport(
    DateTime At, TimeSpan Duration, string GpuName, bool HasGpu, bool HasCpuCounters,
    int Samples, int GpuBusySamples, int CpuBusySamples,
    double GpuMaxTempC, double GpuAvgClockBusy, double GpuMaxClock, double GpuMaxPowerW, double GpuPowerLimitW,
    double CpuAvgPerfBusy, double CpuMaxPerf, double CpuMinLimit, int FirmwareLimitEvents,
    ThrottleVerdict Verdict, List<ThrottleFinding> Findings)
{
    public string VerdictText => Verdict switch
    {
        ThrottleVerdict.Good => "No throttling: your CPU and GPU ran at full speed",
        ThrottleVerdict.Fine => "Only normal limits: nothing is holding your PC back",
        ThrottleVerdict.Concern => "Some throttling: your PC slowed itself down at times",
        _ => "Real throttling: heat or power is cutting your performance",
    };
}

/// <summary>
/// Throttle Detective: records, once a second, whether the CPU and GPU are slowing themselves down and why.
/// The GPU's reasons come from NVIDIA's own driver (NVML); the CPU's from Windows' processor counters
/// ("% Performance Limit", "% Processor Performance") and the firmware-limit events Windows logs
/// (Kernel-Processor-Power, event 37). Only reads; nothing is changed.
/// </summary>
public static class ThrottleDetective
{
    // A GPU is "busy" above this load; idle clocks are low on purpose and aren't throttling.
    public const double BusyGpu = 60;
    public const double BusyCpu = 50;

    public static async Task<ThrottleReport> RecordAsync(TimeSpan duration, IProgress<(double Fraction, ThrottleSample? Last)>? progress, CancellationToken ct)
    {
        var samples = new List<ThrottleSample>();
        var start = DateTime.Now;
        using var gpu = NvmlGpu.TryOpen();
        using var cpu = CpuCounters.TryOpen();
        var sw = Stopwatch.StartNew();
        cpu?.Collect(); // rate counters need a first reading
        while (sw.Elapsed < duration && !ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
            var g = gpu?.Read();
            var c = cpu?.Read();
            var s = new ThrottleSample(sw.Elapsed.TotalSeconds,
                g?.Util ?? -1, g?.ClockMhz ?? -1, g?.TempC ?? -1, g?.PowerW ?? -1, g?.PowerLimitW ?? -1, g?.Limits ?? GpuLimit.None,
                c?.Utility ?? -1, c?.Performance ?? -1, c?.Limit ?? -1);
            samples.Add(s);
            progress?.Report((Math.Min(1, sw.Elapsed / duration), s));
        }
        int events = FirmwareLimitEvents(start, DateTime.Now);
        var report = Analyze(start, sw.Elapsed, gpu?.Name ?? "", gpu is not null, cpu is not null, samples, events);
        Log.Info("throttle", $"Recorded {sw.Elapsed.TotalSeconds:0}s ({samples.Count} samples, GPU busy {report.GpuBusySamples}): {report.Verdict}, {report.Findings.Count} finding(s).");
        return report;
    }

    /// <summary>Turns the samples into findings. Separate from the recording so it can be tested.</summary>
    public static ThrottleReport Analyze(DateTime at, TimeSpan duration, string gpuName, bool hasGpu, bool hasCpu, IReadOnlyList<ThrottleSample> samples, int firmwareEvents)
    {
        var findings = new List<ThrottleFinding>();
        var gBusy = samples.Where(s => s.GpuUtil >= BusyGpu).ToList();
        var cBusy = samples.Where(s => s.CpuUtility >= BusyCpu).ToList();
        int Count(GpuLimit flag) => gBusy.Count(s => (s.GpuLimits & flag) != 0);
        double Share(int n) => gBusy.Count == 0 ? 0 : n * 100.0 / gBusy.Count;

        int hwThermal = Count(GpuLimit.HwThermal), hwSlow = Count(GpuLimit.HwSlowdown), brake = Count(GpuLimit.HwPowerBrake);
        int thermalTarget = Count(GpuLimit.ThermalTarget), power = Count(GpuLimit.PowerCap);
        double maxTemp = samples.Select(s => s.GpuTempC).DefaultIfEmpty(-1).Max();

        if (hwThermal > 0)
            findings.Add(new("GPU overheating", $"The GPU's own hardware protection slowed it down for {hwThermal} s (peak {maxTemp:0} °C).",
                "Clean the dust out of the graphics card and case filters, make sure the case fans pull air through, and check the GPU fans spin. Repasting the GPU fixes old cards that run hot.", ThrottleVerdict.Problem, hwThermal));
        if (brake > 0)
            findings.Add(new("Power supply asked the GPU to slow down", $"The power brake was active for {brake} s.",
                "Check the GPU's power cables are fully seated (no adapters or daisy-chained splitters) and that the power supply is strong enough for this card.", ThrottleVerdict.Problem, brake));
        if (hwSlow > 0 && hwThermal == 0 && brake == 0)
            findings.Add(new("GPU hardware slowdown", $"The GPU's hardware slowed it down for {hwSlow} s. This is overheating or a power problem.",
                "Check temperatures and the GPU's power cables. If it keeps happening at normal temperatures, the power supply may be struggling.", ThrottleVerdict.Problem, hwSlow));
        if (thermalTarget > 0)
            findings.Add(new("GPU reached its temperature target", $"The driver lowered clocks to stay under its temperature limit for {thermalTarget} s ({Share(thermalTarget):0}% of the busy time, peak {maxTemp:0} °C).",
                "More airflow lets it boost higher: clean dust, add or speed up case fans, or set a more aggressive fan curve in your GPU maker's app.", Share(thermalTarget) >= 10 ? ThrottleVerdict.Concern : ThrottleVerdict.Fine, thermalTarget));
        if (power > 0)
            findings.Add(new("GPU at its power limit", $"The GPU used its full power budget for {power} s ({Share(power):0}% of the busy time). This is how NVIDIA's boost is designed to work under full load, not a fault.",
                "Nothing to fix. It means the card is giving everything it is allowed to.", ThrottleVerdict.Good, power));

        double minLimit = samples.Where(s => s.CpuLimitPct >= 0).Select(s => s.CpuLimitPct).DefaultIfEmpty(-1).Min();
        int limited = samples.Count(s => s.CpuLimitPct is >= 0 and < 100);
        if (limited > 0)
            findings.Add(new("CPU speed limited by the firmware", $"Windows reported the processor capped below full speed for {limited} s (as low as {minLimit:0}% of its maximum). This is the BIOS or Windows power management holding it back, usually for heat or power.",
                "Check the CPU cooler is mounted properly and its fan spins. Use the Balanced or High performance power plan (Gaming page), and look for a BIOS update.", limited >= 5 ? ThrottleVerdict.Concern : ThrottleVerdict.Fine, limited));
        if (firmwareEvents > 0)
            findings.Add(new("Windows logged a firmware speed limit", $"Windows recorded {firmwareEvents} \"processor speed is being limited by system firmware\" event(s) during the recording.",
                "This is the same cap as above, logged by Windows (Kernel-Processor-Power, event 37). A cooler fix or BIOS update is the usual cure.", ThrottleVerdict.Concern, firmwareEvents));

        double cpuAvgBusy = cBusy.Where(s => s.CpuPerformancePct > 0).Select(s => s.CpuPerformancePct).DefaultIfEmpty(-1).Average();
        double cpuMax = samples.Select(s => s.CpuPerformancePct).DefaultIfEmpty(-1).Max();
        // A CPU under full load running far below the speed it reached earlier, without a firmware cap, is
        // slowing itself down internally (heat or power limits inside the chip that Windows doesn't see).
        if (cBusy.Count >= 5 && cpuMax > 0 && cpuAvgBusy > 0 && cpuAvgBusy < cpuMax * 0.8 && limited == 0)
            findings.Add(new("CPU ran slower under load", $"Under load the CPU averaged {cpuAvgBusy:0}% of its base speed, but it reached {cpuMax:0}% earlier. The chip lowered its own clocks, usually because of heat or its power limits.",
                "Check the CPU temperature with your board maker's app. A better cooler or fresh thermal paste usually brings the speed back.", ThrottleVerdict.Concern, cBusy.Count));

        var verdict = findings.Count == 0 ? ThrottleVerdict.Good : findings.Max(f => f.Severity);
        if (verdict == ThrottleVerdict.Good && findings.Count > 0) verdict = ThrottleVerdict.Fine;
        findings.Sort((a, b) => b.Severity.CompareTo(a.Severity));

        return new ThrottleReport(at, duration, gpuName, hasGpu, hasCpu, samples.Count, gBusy.Count, cBusy.Count,
            maxTemp,
            gBusy.Select(s => s.GpuClockMhz).DefaultIfEmpty(-1).Average(),
            samples.Select(s => s.GpuClockMhz).DefaultIfEmpty(-1).Max(),
            samples.Select(s => s.GpuPowerW).DefaultIfEmpty(-1).Max(),
            samples.Select(s => s.GpuPowerLimitW).Where(w => w > 0).DefaultIfEmpty(-1).Max(),
            cpuAvgBusy, cpuMax, minLimit, firmwareEvents, verdict, findings);
    }

    /// <summary>Kernel-Processor-Power event 37: "The speed of processor N is being limited by system firmware."</summary>
    private static int FirmwareLimitEvents(DateTime from, DateTime to)
    {
        try
        {
            var q = new EventLogQuery("System", PathType.LogName,
                $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and EventID=37 and TimeCreated[@SystemTime>='{from.ToUniversalTime():o}' and @SystemTime<='{to.ToUniversalTime():o}']]]");
            using var reader = new EventLogReader(q);
            int n = 0;
            while (reader.ReadEvent() is { } e) { e.Dispose(); n++; }
            return n;
        }
        catch (Exception ex) { Log.Info("throttle", $"Event log read failed: {ex.GetType().Name}"); return 0; }
    }
}

/// <summary>NVIDIA Management Library, loaded from the driver at run time. Absent on AMD/Intel GPUs.</summary>
internal sealed class NvmlGpu : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Gpu, Memory; }
    private delegate int InitFn();
    private delegate int HandleFn(uint index, out IntPtr device);
    private delegate int NameFn(IntPtr device, byte[] name, uint length);
    private delegate int U64Fn(IntPtr device, out ulong value);
    private delegate int U32Fn(IntPtr device, out uint value);
    private delegate int ClockFn(IntPtr device, int type, out uint mhz);
    private delegate int TempFn(IntPtr device, int sensor, out uint c);
    private delegate int UtilFn(IntPtr device, out Utilization u);

    private readonly IntPtr _lib, _dev;
    private readonly InitFn _shutdown;
    private readonly U64Fn _reasons;
    private readonly ClockFn _clock;
    private readonly TempFn _temp;
    private readonly U32Fn? _power, _limit;
    private readonly UtilFn _util;
    public string Name { get; }

    private NvmlGpu(IntPtr lib, IntPtr dev, string name)
    {
        _lib = lib; _dev = dev; Name = name;
        T F<T>(string n) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, n));
        T? Opt<T>(string n) where T : Delegate => NativeLibrary.TryGetExport(lib, n, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
        _shutdown = F<InitFn>("nvmlShutdown");
        // Renamed from "throttle reasons" to "clocks event reasons" in newer drivers; same bits.
        _reasons = Opt<U64Fn>("nvmlDeviceGetCurrentClocksEventReasons") ?? F<U64Fn>("nvmlDeviceGetCurrentClocksThrottleReasons");
        _clock = F<ClockFn>("nvmlDeviceGetClockInfo");
        _temp = F<TempFn>("nvmlDeviceGetTemperature");
        _power = Opt<U32Fn>("nvmlDeviceGetPowerUsage");
        _limit = Opt<U32Fn>("nvmlDeviceGetEnforcedPowerLimit");
        _util = F<UtilFn>("nvmlDeviceGetUtilizationRates");
    }

    public static NvmlGpu? TryOpen()
    {
        foreach (var path in new[] { Path.Combine(Environment.SystemDirectory, "nvml.dll"), @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll" })
        {
            if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out var lib)) continue;
            try
            {
                var init = Marshal.GetDelegateForFunctionPointer<InitFn>(NativeLibrary.GetExport(lib, "nvmlInit_v2"));
                if (init() != 0) { NativeLibrary.Free(lib); continue; }
                var handle = Marshal.GetDelegateForFunctionPointer<HandleFn>(NativeLibrary.GetExport(lib, "nvmlDeviceGetHandleByIndex_v2"));
                if (handle(0, out var dev) != 0) { NativeLibrary.Free(lib); continue; }
                var nameFn = Marshal.GetDelegateForFunctionPointer<NameFn>(NativeLibrary.GetExport(lib, "nvmlDeviceGetName"));
                var buf = new byte[96];
                string name = nameFn(dev, buf, (uint)buf.Length) == 0 ? Encoding.UTF8.GetString(buf).TrimEnd('\0') : "NVIDIA GPU";
                return new NvmlGpu(lib, dev, name);
            }
            catch (Exception ex) { Log.Info("throttle", $"NVML unavailable: {ex.GetType().Name}"); NativeLibrary.Free(lib); }
        }
        return null;
    }

    public (double Util, double ClockMhz, double TempC, double PowerW, double PowerLimitW, GpuLimit Limits) Read()
    {
        double util = _util(_dev, out var u) == 0 ? u.Gpu : -1;
        double clock = _clock(_dev, 0 /*NVML_CLOCK_GRAPHICS*/, out var mhz) == 0 ? mhz : -1;
        double temp = _temp(_dev, 0 /*NVML_TEMPERATURE_GPU*/, out var t) == 0 ? t : -1;
        double power = _power is not null && _power(_dev, out var mw) == 0 ? mw / 1000.0 : -1;
        double limit = _limit is not null && _limit(_dev, out var lw) == 0 ? lw / 1000.0 : -1;
        var reasons = _reasons(_dev, out var r) == 0 ? (GpuLimit)r : GpuLimit.None;
        return (util, clock, temp, power, limit, reasons);
    }

    public void Dispose()
    {
        try { _shutdown(); } catch { }
        NativeLibrary.Free(_lib);
    }
}

/// <summary>
/// Windows' processor counters through PDH, by their English names so they work in every language:
/// % Processor Utility (load), % Processor Performance (speed vs. base, over 100 = boosting) and
/// % Performance Limit (below 100 = capped by firmware or power management).
/// </summary>
internal sealed class CpuCounters : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    [StructLayout(LayoutKind.Sequential)] private struct FmtValue { public uint Status; public double Value; }
    private const uint PdhFmtDouble = 0x200, PdhFmtNoCap100 = 0x8000;

    private readonly IntPtr _q, _util, _perf, _limit;

    private CpuCounters(IntPtr q, IntPtr util, IntPtr perf, IntPtr limit) { _q = q; _util = util; _perf = perf; _limit = limit; }

    public static CpuCounters? TryOpen()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0) return null;
        const string root = @"\Processor Information(_Total)\";
        if (PdhAddEnglishCounterW(q, root + "% Processor Utility", IntPtr.Zero, out var util) != 0 ||
            PdhAddEnglishCounterW(q, root + "% Processor Performance", IntPtr.Zero, out var perf) != 0)
        {
            PdhCloseQuery(q);
            return null;
        }
        if (PdhAddEnglishCounterW(q, root + "% Performance Limit", IntPtr.Zero, out var limit) != 0) limit = IntPtr.Zero;
        return new CpuCounters(q, util, perf, limit);
    }

    public void Collect() => PdhCollectQueryData(_q);

    private static double Value(IntPtr c) =>
        c != IntPtr.Zero && PdhGetFormattedCounterValue(c, PdhFmtDouble | PdhFmtNoCap100, out _, out var v) == 0 && v.Status == 0 ? v.Value : -1;

    public (double Utility, double Performance, double Limit) Read()
    {
        Collect();
        return (Math.Min(100, Value(_util)), Value(_perf), Value(_limit));
    }

    public void Dispose() => PdhCloseQuery(_q);
}

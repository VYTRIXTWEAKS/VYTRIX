using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>One driver's interrupt (ISR) and deferred-work (DPC) time during the measurement.</summary>
public sealed record DriverDelay(string File, string Description, string Company, int Count, double MaxMs, double TotalMs, int Over500us, int Over1ms)
{
    public string Advice => LatencyAdvice.For(File, Description);
}

public enum LatencyVerdict { Good, Fine, Concern, Problem }

public sealed record LatencyReport(DateTime At, TimeSpan Duration, double MaxMs, string? WorstDriver, LatencyVerdict Verdict, List<DriverDelay> Drivers)
{
    public string VerdictText => Verdict switch
    {
        LatencyVerdict.Good => "Your PC handles real-time audio and input smoothly",
        LatencyVerdict.Fine => "Fine for gaming; occasional small delays",
        LatencyVerdict.Concern => "Some driver delays could cause rare hitches or audio pops",
        _ => "A driver is causing delays long enough to stutter or crackle",
    };
}

/// <summary>
/// Driver Latency Detective: watches how long each driver's interrupt handlers (ISRs) and deferred procedure
/// calls (DPCs) hold a CPU core, using the kernel's own event tracing, and names the drivers behind long delays,
/// like LatencyMon does. Needs administrator mode. Only observes; nothing is changed.
/// </summary>
public static class DriverLatency
{
    [DllImport("psapi.dll", SetLastError = true)] private static extern bool EnumDeviceDrivers([Out] UIntPtr[] imageBase, uint cb, out uint needed);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode)] private static extern uint GetDeviceDriverBaseName(UIntPtr imageBase, StringBuilder name, uint size);

    public static bool CanRun => Elevation.IsAdmin;

    /// <summary>Loaded kernel drivers, sorted by base address (real addresses need administrator rights).</summary>
    private static (ulong Base, string Name)[] Drivers()
    {
        var bases = new UIntPtr[2048];
        if (!EnumDeviceDrivers(bases, (uint)(bases.Length * UIntPtr.Size), out var needed)) return [];
        int n = (int)Math.Min(bases.Length, needed / (uint)UIntPtr.Size);
        var list = new List<(ulong, string)>();
        for (int i = 0; i < n; i++)
        {
            var sb = new StringBuilder(260);
            if (GetDeviceDriverBaseName(bases[i], sb, 260) > 0 && bases[i] != UIntPtr.Zero) list.Add(((ulong)bases[i], sb.ToString()));
        }
        return [.. list.OrderBy(x => x.Item1)];
    }

    /// <summary>The driver whose image contains this address: the nearest base at or below it.</summary>
    public static string? DriverAt((ulong Base, string Name)[] drivers, ulong address)
    {
        int lo = 0, hi = drivers.Length - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (drivers[mid].Base <= address) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return found < 0 ? null : drivers[found].Name;
    }

    public static async Task<LatencyReport> MeasureAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct)
    {
        var drivers = Drivers();
        if (drivers.Length == 0) throw new InvalidOperationException("Windows didn't list the loaded drivers. Run VYTRIX as administrator.");
        var stats = new Dictionary<string, (int Count, double Max, double Total, int Over500, int Over1)>(StringComparer.OrdinalIgnoreCase);
        var gate = new object();
        void Add(ulong routine, double ms)
        {
            var name = DriverAt(drivers, routine) ?? "unknown";
            lock (gate)
            {
                stats.TryGetValue(name, out var s);
                stats[name] = (s.Count + 1, Math.Max(s.Max, ms), s.Total + ms, s.Over500 + (ms > 0.5 ? 1 : 0), s.Over1 + (ms > 1 ? 1 : 0));
            }
        }

        using var session = new TraceEventSession(KernelTraceEventParser.KernelSessionName) { StopOnDispose = true };
        session.EnableKernelProvider(KernelTraceEventParser.Keywords.DeferedProcedureCalls | KernelTraceEventParser.Keywords.Interrupt);
        session.Source.Kernel.PerfInfoDPC += d => Add(d.Routine, d.ElapsedTimeMSec);
        session.Source.Kernel.PerfInfoThreadedDPC += d => Add(d.Routine, d.ElapsedTimeMSec);
        session.Source.Kernel.PerfInfoTimerDPC += d => Add(d.Routine, d.ElapsedTimeMSec);
        session.Source.Kernel.PerfInfoISR += d => Add(d.Routine, d.ElapsedTimeMSec);
        var thread = new Thread(() => { try { session.Source.Process(); } catch { } }) { IsBackground = true, Name = "VYTRIX latency trace" };
        thread.Start();
        var sw = Stopwatch.StartNew();
        try
        {
            while (sw.Elapsed < duration)
            {
                await Task.Delay(250, ct);
                progress?.Report(Math.Min(1, sw.Elapsed / duration));
            }
        }
        finally
        {
            session.Dispose();
            thread.Join(3000);
        }

        List<DriverDelay> list;
        lock (gate)
            list = [.. stats.Select(kv =>
            {
                var (desc, company) = Describe(kv.Key);
                return new DriverDelay(kv.Key, desc, company, kv.Value.Count, kv.Value.Max, kv.Value.Total, kv.Value.Over500, kv.Value.Over1);
            }).OrderByDescending(d => d.MaxMs)];
        double max = list.Count == 0 ? 0 : list[0].MaxMs;
        var report = new LatencyReport(DateTime.Now, sw.Elapsed, max, list.FirstOrDefault()?.File, Verdict(max), list);
        Log.Info("latency", $"Measured {sw.Elapsed.TotalSeconds:0}s: worst {max:0.000} ms ({report.WorstDriver}), verdict {report.Verdict}.");
        return report;
    }

    /// <summary>Thresholds in the spirit of LatencyMon: audio buffers and input start to suffer above ~1–2 ms.</summary>
    public static LatencyVerdict Verdict(double maxMs) => maxMs switch
    {
        < 0.5 => LatencyVerdict.Good,
        < 1.0 => LatencyVerdict.Fine,
        < 2.0 => LatencyVerdict.Concern,
        _ => LatencyVerdict.Problem,
    };

    /// <summary>The driver file's own description and maker (from its version info), when Windows has it.</summary>
    private static (string Description, string Company) Describe(string file)
    {
        foreach (var dir in new[] { Path.Combine(Environment.SystemDirectory, "drivers"), Environment.SystemDirectory })
        {
            var path = Path.Combine(dir, file);
            if (!File.Exists(path)) continue;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                return (string.IsNullOrWhiteSpace(v.FileDescription) ? file : v.FileDescription.Trim(), v.CompanyName?.Trim() ?? "");
            }
            catch { }
        }
        return (LatencyAdvice.KnownName(file) ?? file, "");
    }
}

/// <summary>Plain-language names and fixes for the drivers that most often cause latency.</summary>
public static class LatencyAdvice
{
    public static string? KnownName(string file) => file.ToLowerInvariant() switch
    {
        "ntoskrnl.exe" => "Windows kernel",
        "ndis.sys" => "Windows network driver framework",
        "tcpip.sys" => "Windows network stack",
        "wdf01000.sys" => "Windows driver framework (shared by many drivers)",
        "dxgkrnl.sys" => "DirectX graphics kernel",
        "acpi.sys" => "ACPI power management (firmware)",
        "storport.sys" => "Windows storage driver",
        "stornvme.sys" => "Windows NVMe driver",
        "hdaudbus.sys" => "HD Audio bus",
        "usbxhci.sys" => "USB 3 controller",
        _ => null,
    };

    public static string For(string file, string description)
    {
        var f = file.ToLowerInvariant(); var d = description.ToLowerInvariant();
        if (f.StartsWith("nvlddmkm") || f.StartsWith("amdkmdag") || f.StartsWith("igdkmd") || f == "dxgkrnl.sys")
            return "Graphics driver. Install the latest driver from your GPU maker; a clean install often fixes long delays.";
        if (f is "ndis.sys" or "tcpip.sys" || d.Contains("network") || d.Contains("ethernet") || d.Contains("wireless") || d.Contains("wi-fi") || d.Contains("wlan"))
            return "Network adapter. Update its driver from the maker. Wi-Fi drivers are the most common cause; turning off adapter power saving and Energy-Efficient Ethernet (Network page) helps, and a cable avoids it.";
        if (f.StartsWith("hdaudbus") || d.Contains("audio") || d.Contains("sound"))
            return "Audio driver. Update it from your motherboard or headset maker, and unplug USB audio devices you aren't using.";
        if (f.StartsWith("usb") || d.Contains("usb"))
            return "USB controller. Unplug devices you don't need (especially hubs and RGB controllers) and try other ports.";
        if (f is "acpi.sys" || d.Contains("acpi"))
            return "Firmware power management. A BIOS update from your board maker is the usual fix (BIOS & Firmware page).";
        if (f is "storport.sys" or "stornvme.sys" or "storahci.sys" || d.Contains("storage") || d.Contains("nvme") || d.Contains("ahci"))
            return "Storage driver. Update your SSD's firmware and the chipset/storage driver from your board maker.";
        if (f is "wdf01000.sys")
            return "This is shared by many drivers, so the real cause is one of them. Update chipset, audio and USB drivers from your board maker.";
        if (f is "ntoskrnl.exe")
            return "Windows itself. Short kernel delays are normal; long ones usually come from power-saving states, so try the High performance power plan.";
        return "Update this driver from its maker's website, or disable the device in Device Manager if you don't use it.";
    }
}

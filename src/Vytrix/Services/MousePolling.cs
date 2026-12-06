using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Vytrix.Services;

/// <summary>
/// Measures a mouse's real polling rate: VYTRIX's window registers for raw mouse input and counts the
/// movement reports it receives while you move the mouse. Read-only; nothing is changed.
/// </summary>
public sealed class MousePollTest : IDisposable
{
    public static readonly int[] StandardRates = [125, 250, 500, 1000, 2000, 4000, 8000];

    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003, RIDEV_REMOVE = 0x1, RIM_TYPEMOUSE = 0;

    private readonly HwndSource _source;
    private readonly Dictionary<IntPtr, List<long>> _reports = [];
    private readonly byte[] _buffer = new byte[128];
    private bool _registered;

    public MousePollTest(Window window)
    {
        _source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle) ?? throw new InvalidOperationException("The window has no handle yet.");
    }

    /// <summary>Starts counting. Returns false if Windows refused the raw input registration.</summary>
    public bool Start()
    {
        _source.AddHook(Hook);
        var dev = new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = 0, Target = _source.Handle };
        _registered = RegisterRawInputDevices([dev], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        if (!_registered) _source.RemoveHook(Hook);
        return _registered;
    }

    /// <summary>Report timestamps (Stopwatch ticks) from the mouse that sent the most movement reports.</summary>
    public IReadOnlyList<long> Busiest() => _reports.Values.OrderByDescending(l => l.Count).FirstOrDefault() ?? [];

    public void Dispose()
    {
        if (!_registered) return;
        _registered = false;
        var dev = new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = RIDEV_REMOVE, Target = IntPtr.Zero };
        RegisterRawInputDevices([dev], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        _source.RemoveHook(Hook);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_INPUT) return IntPtr.Zero;
        long now = Stopwatch.GetTimestamp();
        uint size = (uint)_buffer.Length;
        int headerSize = IntPtr.Size == 8 ? 24 : 16;
        if (GetRawInputData(lParam, RID_INPUT, _buffer, ref size, (uint)headerSize) == uint.MaxValue) return IntPtr.Zero;
        if (BitConverter.ToUInt32(_buffer, 0) != RIM_TYPEMOUSE) return IntPtr.Zero;
        // RAWMOUSE follows the header: usFlags, pad, buttons (4), ulRawButtons (4), lLastX, lLastY.
        int x = BitConverter.ToInt32(_buffer, headerSize + 12), y = BitConverter.ToInt32(_buffer, headerSize + 16);
        if (x == 0 && y == 0) return IntPtr.Zero;   // a button or wheel report, not movement
        var device = IntPtr.Size == 8 ? (IntPtr)BitConverter.ToInt64(_buffer, 8) : (IntPtr)BitConverter.ToInt32(_buffer, 8);
        if (!_reports.TryGetValue(device, out var list)) _reports[device] = list = new List<long>(16_384);
        list.Add(now);
        return IntPtr.Zero;   // not handled: Windows still gets the message
    }

    /// <summary>
    /// Estimates the polling rate from report timestamps: counts per 100 ms window while the mouse was moving,
    /// taking a high percentile because a mouse only reports at its full rate while moving steadily.
    /// Returns (0, 0) with too little movement.
    /// </summary>
    public static (int MeasuredHz, int NearestStandardHz) Estimate(IReadOnlyList<long> stamps, long ticksPerSecond)
    {
        if (stamps.Count < 50) return (0, 0);
        long window = ticksPerSecond / 10;
        var counts = new List<int>();
        long start = stamps[0];
        int n = 0;
        foreach (var t in stamps)
        {
            while (t >= start + window) { counts.Add(n); n = 0; start += window; }
            n++;
        }
        var moving = counts.Where(c => c >= 5).OrderBy(c => c).ToList();   // windows where the mouse was clearly moving
        if (moving.Count < 3) return (0, 0);
        int measured = moving[(int)Math.Floor((moving.Count - 1) * 0.9)] * 10;
        int nearest = StandardRates.OrderBy(r => Math.Abs(Math.Log((double)measured / r))).First();
        return (measured, nearest);
    }

    /// <summary>Plain advice for a measured rate.</summary>
    public static string Advice(int nearest) => nearest switch
    {
        <= 125 => "125 Hz is the USB default, so the cursor updates only every 8 ms. If this is a gaming mouse, set its polling rate (sometimes called report rate) to 1000 Hz in its software, such as Logitech G HUB, Razer Synapse or SteelSeries GG. Movement gets smoother and up to 7 ms more responsive.",
        <= 500 => $"{nearest} Hz is fine for everyday use. If the mouse's software offers 1000 Hz, that's smoother and slightly more responsive, with no real downside.",
        1000 => "1000 Hz is the standard for gaming mice: a report every millisecond. Nothing to change.",
        _ => $"{nearest} Hz is very high. It can feel smoother on high-refresh monitors, but it costs CPU time, and some games stutter with it on slower CPUs. If you see stutter while moving the mouse, try 1000 or 2000 Hz.",
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, byte[] data, ref uint size, uint headerSize);
}

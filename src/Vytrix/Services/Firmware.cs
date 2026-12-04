using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>One installed memory module, as the firmware reports it (Win32_PhysicalMemory).</summary>
public sealed record RamModule(string Slot, string Bank, long Bytes, int RatedMts, int ConfiguredMts, int SmbiosType, string Maker, string Part)
{
    public string TypeName => SmbiosType switch { 26 => "DDR4", 34 => "DDR5", 24 => "DDR3", 35 => "LPDDR5", 30 => "LPDDR4", _ => "RAM" };

    /// <summary>The speed in the module's part number (most retail kits encode it), or null when it isn't recognisable.</summary>
    public int? PartRatedMts => Firmware.SpeedFromPartNumber(Part);

    /// <summary>The channel letter from the slot name (DIMM_A2, ChannelB-DIMM0, "P0 CHANNEL A"), or null.</summary>
    public char? Channel => Firmware.ChannelOf(Slot, Bank);

    public string Size => $"{Bytes / (1024.0 * 1024 * 1024):0} GB";
}

/// <summary>What Windows can read about the motherboard firmware (BIOS/UEFI) and the settings it controls.</summary>
public sealed record FirmwareReport(
    string BiosVendor, string BiosVersion, DateTime? BiosDate,
    string BoardMaker, string BoardModel,
    bool Uefi, bool? SecureBoot,
    bool? VirtualizationOn, string CpuName,
    IReadOnlyList<RamModule> Memory,
    string? GpuName, bool? ResizableBar, string ResizableBarNote)
{
    public bool IsAmdCpu => CpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase);
    public int? BiosAgeDays => BiosDate is { } d ? (int)(DateTime.Now - d).TotalDays : null;
    public long TotalMemory => Memory.Sum(m => m.Bytes);

    /// <summary>The board maker in short form for menu hints (ASUS, MSI, Gigabyte, ASRock), or "".</summary>
    public string Maker => Firmware.ShortMaker(BoardMaker);
}

public static class Firmware
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFirmwareType(out int firmwareType);   // 1 = legacy BIOS, 2 = UEFI

    public static async Task<FirmwareReport> ReadAsync()
    {
        string biosVendor = "", biosVersion = "", boardMaker = "", boardModel = "", cpu = "";
        DateTime? biosDate = null;
        bool? virt = null;
        var memory = new List<RamModule>();

        await Task.Run(() =>
        {
            Try(() =>
            {
                foreach (var o in Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
                {
                    biosVendor = Str(o["Manufacturer"]);
                    biosVersion = Str(o["SMBIOSBIOSVersion"]);
                    if (o["ReleaseDate"] is string d && d.Length >= 8) biosDate = ManagementDateTimeConverter.ToDateTime(d);
                }
            });
            Try(() =>
            {
                foreach (var o in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard")) { boardMaker = Str(o["Manufacturer"]); boardModel = Str(o["Product"]); }
            });
            Try(() =>
            {
                bool hyper = Query("SELECT HypervisorPresent FROM Win32_ComputerSystem").Any(o => o["HypervisorPresent"] is true);
                foreach (var o in Query("SELECT Name, VirtualizationFirmwareEnabled FROM Win32_Processor"))
                {
                    cpu = Str(o["Name"]);
                    // With a hypervisor running (Hyper-V, WSL2, memory integrity), Windows reports the CPU flag as off even though it's on.
                    virt = hyper || o["VirtualizationFirmwareEnabled"] is true;
                }
            });
            Try(() =>
            {
                foreach (var o in Query("SELECT BankLabel, DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, Manufacturer, PartNumber FROM Win32_PhysicalMemory"))
                    memory.Add(new RamModule(
                        Str(o["DeviceLocator"]), Str(o["BankLabel"]), Convert.ToInt64(o["Capacity"] ?? 0L),
                        Convert.ToInt32(o["Speed"] ?? 0), Convert.ToInt32(o["ConfiguredClockSpeed"] ?? 0), Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0),
                        Str(o["Manufacturer"]), Str(o["PartNumber"])));
            });
        });

        bool uefi = GetFirmwareType(out var ft) ? ft == 2 : Environment.GetEnvironmentVariable("firmware_type")?.Equals("UEFI", StringComparison.OrdinalIgnoreCase) == true;
        bool? secureBoot = Reg.Read(Hive.HKLM, @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is int sb ? sb == 1 : null;

        var gpu = SystemInfo.PrimaryGpu?.Name?.Trim();
        var (rebar, note) = await ResizableBarAsync(gpu);
        return new FirmwareReport(biosVendor, biosVersion, biosDate, boardMaker, boardModel, uefi, secureBoot, virt, cpu, memory, gpu, rebar, note);
    }

    /// <summary>
    /// Resizable BAR lets the CPU see all of the GPU's memory at once. NVIDIA's driver tool reports the BAR1
    /// window: about the size of VRAM when ReBAR is on, 256 MB when it's off. Other vendors don't expose it.
    /// </summary>
    private static async Task<(bool?, string)> ResizableBarAsync(string? gpu)
    {
        if (gpu is null) return (null, "No dedicated graphics card found.");
        if (!gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return (null, gpu.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                ? "Windows can't report this for AMD cards. AMD Software → Performance → Tuning shows \"Smart Access Memory\"."
                : "Windows can't report this for this graphics card. Your GPU's control panel shows whether it's on.");
        var smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(smi)) return (null, "NVIDIA's driver tool (nvidia-smi) isn't installed, so this can't be checked. NVIDIA Control Panel → System Information shows \"Resizable BAR\".");
        try
        {
            var (code, output) = await SysCmd.RunAsync(smi, ["-q", "-d", "MEMORY"], 15_000);
            if (code != 0) return (null, "NVIDIA's driver tool didn't answer.");
            var m = Regex.Match(output, @"BAR1 Memory Usage\s+Total\s*:\s*(\d+)\s*MiB", RegexOptions.IgnoreCase);
            if (!m.Success) return (null, "NVIDIA's driver tool didn't report the BAR1 size.");
            int mib = int.Parse(m.Groups[1].Value);
            return (mib > 512, $"BAR1 window: {mib:N0} MiB (about 256 MiB means off; about your VRAM size means on).");
        }
        catch (Exception ex) { Log.Info("firmware", $"nvidia-smi failed: {ex.GetType().Name}"); return (null, "NVIDIA's driver tool couldn't be run."); }
    }

    /// <summary>Whether the card generation supports Resizable BAR (NVIDIA RTX 30+, AMD RX 6000+, Intel Arc).</summary>
    public static bool GpuSupportsResizableBar(string? gpu)
    {
        if (gpu is null) return false;
        var nv = Regex.Match(gpu, @"RTX\s*(\d{2})\d{2}", RegexOptions.IgnoreCase);
        if (nv.Success) return int.Parse(nv.Groups[1].Value) >= 30;
        var amd = Regex.Match(gpu, @"RX\s*(\d)\d{3}", RegexOptions.IgnoreCase);
        if (amd.Success) return int.Parse(amd.Groups[1].Value) >= 6;
        return gpu.Contains("Arc", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The rated speed encoded in common retail part numbers: G.Skill (F4-3600C16…), Corsair (CMK16GX4M2B3200C16),
    /// TeamGroup and Patriot (…3600…), Kingston FURY (KF436C17… → 3600) and Crucial (BL2K16G36C16… → 3600).
    /// </summary>
    public static int? SpeedFromPartNumber(string part)
    {
        if (string.IsNullOrWhiteSpace(part)) return null;
        var p = part.Trim().ToUpperInvariant();
        static int? Ok(int v) => v is >= 1600 and <= 9600 ? v : null;
        var kf = Regex.Match(p, @"^KF[3-5](\d{2})C");
        if (kf.Success) return Ok(int.Parse(kf.Groups[1].Value) * 100);
        var crucial = Regex.Match(p, @"^(?:BL|CP|CT)\d*K?\d+G(\d{2})C");
        if (crucial.Success) return Ok(int.Parse(crucial.Groups[1].Value) * 100);
        foreach (Match m in Regex.Matches(p, @"(?<!\d)(\d{4})(?!\d)"))
            if (Ok(int.Parse(m.Value)) is { } v && v % 100 is 0 or 33 or 66) return v;
        return null;
    }

    public static char? ChannelOf(string slot, string bank)
    {
        foreach (var s in new[] { slot, bank })
        {
            if (string.IsNullOrWhiteSpace(s)) continue;
            var m = Regex.Match(s, @"CHANNEL\s*([A-H])\b", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(s, @"DIMM[\s_-]?([A-H])\d", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(s, @"^([A-H])\d$", RegexOptions.IgnoreCase);
            if (m.Success) return char.ToUpperInvariant(m.Groups[1].Value[0]);
        }
        return null;
    }

    public static string ShortMaker(string maker)
    {
        var m = maker.ToUpperInvariant();
        if (m.Contains("ASUS")) return "ASUS";
        if (m.Contains("MICRO-STAR") || m.Contains("MSI")) return "MSI";
        if (m.Contains("GIGABYTE")) return "Gigabyte";
        if (m.Contains("ASROCK")) return "ASRock";
        return "";
    }

    // ───────────────────────── Restart into the BIOS setup

    /// <summary>
    /// Restarts straight into the UEFI firmware setup (Windows' documented "shutdown /r /fw"). Needs administrator
    /// rights, so Windows asks for permission when VYTRIX isn't elevated. Returns false when it couldn't start.
    /// </summary>
    public static (bool Ok, string Message) RestartToFirmware()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(SysCmd.SystemExe("shutdown.exe"), "/r /fw /t 5 /c \"VYTRIX: restarting into BIOS setup\"")
            {
                UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                Verb = Elevation.IsAdmin ? "" : "runas",
            };
            System.Diagnostics.Process.Start(psi);
            Log.Info("firmware", "Restart into firmware setup requested.");
            return (true, "Restarting into BIOS setup in 5 seconds…");
        }
        catch (System.ComponentModel.Win32Exception) { return (false, "Administrator permission wasn't given, so the PC won't restart."); }
        catch (Exception ex) { return (false, $"Windows couldn't schedule the restart: {ex.Message}"); }
    }

    // ───────────────────────── Helpers

    private static IEnumerable<ManagementObject> Query(string wql)
    {
        using var s = new ManagementObjectSearcher(wql);
        return s.Get().Cast<ManagementObject>().ToList();
    }

    private static string Str(object? o) => (o as string)?.Trim() ?? "";

    private static void Try(Action a) { try { a(); } catch (Exception ex) { Log.Info("firmware", $"Read failed: {ex.GetType().Name}"); } }
}

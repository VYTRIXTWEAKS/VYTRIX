using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Vytrix.Core;

namespace Vytrix.Services;

public enum SuggestionLevel { Important, Recommended, Optional }

/// <summary>How a suggestion is acted on.</summary>
public enum SuggestionAction { None, Tweak, Page, Uri, Firmware }

/// <summary>
/// One finding from the advisor. Everything is based on a reading from this PC; the text says what was
/// measured, why it matters, and exactly what to do. Nothing is changed automatically.
/// </summary>
public sealed record Suggestion(
    string Id, string Area, SuggestionLevel Level, string Title, string Finding, string Why,
    IReadOnlyList<string> Steps, SuggestionAction Action = SuggestionAction.None, string? Target = null, string? ActionLabel = null);

public static class Advisor
{
    /// <summary>Runs every check. Slow parts (WMI, nvidia-smi, netsh) run off the UI thread.</summary>
    public static async Task<List<Suggestion>> AnalyzeAsync(FirmwareReport? fw = null)
    {
        fw ??= await Firmware.ReadAsync();
        var list = new List<Suggestion>();
        list.AddRange(FirmwareChecks(fw));
        list.AddRange(await Task.Run(() =>
        {
            var more = new List<Suggestion>();
            Safe(() => more.AddRange(DisplayChecks()));
            Safe(() => more.AddRange(NetworkChecks()));
            Safe(() => more.AddRange(StorageChecks()));
            Safe(() => more.AddRange(DriverChecks()));
            Safe(() => more.AddRange(PerformanceChecks()));
            return more;
        }));
        list.AddRange(await WifiChecksAsync());
        try { if (await DriveOptimizationCheckAsync() is { } d) list.Add(d); }
        catch (Exception ex) { Log.Info("advisor", $"Drive optimization check skipped: {ex.GetType().Name}"); }
        return list.OrderBy(s => s.Level).ThenBy(s => s.Area).ToList();
    }

    // ───────────────────────── Scheduled drive optimization

    public const string DefragTask = @"\Microsoft\Windows\Defrag\ScheduledDefrag";

    /// <summary>True when a task's XML (schtasks /query /xml) says the task is turned off.</summary>
    public static bool TaskXmlDisabled(string xml)
    {
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        var ns = doc.Root?.Name.Namespace ?? System.Xml.Linq.XNamespace.None;
        return doc.Root?.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>Windows' weekly Optimize Drives task, which some "optimizers" switch off. On SSDs it sends TRIM; on hard drives it defragments.</summary>
    public static async Task<Suggestion?> DriveOptimizationCheckAsync()
    {
        var (code, xml) = await SysCmd.RunAsync(SysCmd.SystemExe("schtasks.exe"), ["/query", "/tn", DefragTask, "/xml"], 15_000);
        if (code != 0 || !xml.Contains("<Task", StringComparison.Ordinal) || !TaskXmlDisabled(xml[xml.IndexOf('<')..])) return null;
        return new("storage.scheduledoptimize", "Storage", SuggestionLevel.Recommended, "Turn scheduled drive optimization back on",
            "Windows' weekly Optimize Drives task is turned off on this PC.",
            "On an SSD this doesn't defragment: it re-sends TRIM, which tells the drive which blocks are free so writes stay fast as it fills up. On a hard drive it defragments files so games and apps load faster. Some optimizer tools switch it off by mistake.",
            ["In Optimize Drives, under Scheduled optimization, click Turn on (or Change settings).", "Tick \"Run on a schedule (recommended)\", leave it on Weekly and click OK."],
            SuggestionAction.Uri, "dfrgui.exe", "Open Optimize Drives");
    }

    // ───────────────────────── Firmware (BIOS settings)

    public static List<Suggestion> FirmwareChecks(FirmwareReport fw)
    {
        var list = new List<Suggestion>();
        var mods = fw.Memory.Where(m => m.Bytes > 0).ToList();

        // Memory running below its rated speed: XMP / EXPO / DOCP is off.
        if (mods.Count > 0)
        {
            int configured = mods.Min(m => m.ConfiguredMts > 0 ? m.ConfiguredMts : m.RatedMts);
            int? rated = mods.Select(m => m.PartRatedMts).Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty(0).Min() is var r && r > 0 ? r : null;
            if (rated is null && mods.Max(m => m.RatedMts) is var w && w > configured) rated = w;
            string type = mods[0].TypeName;
            string profile = fw.IsAmdCpu ? (type == "DDR5" ? "EXPO (or XMP)" : "XMP (ASUS calls it D.O.C.P.)") : "XMP";
            if (configured > 0 && rated is { } rr && rr > configured * 1.04)
                list.Add(new("fw.xmp", "Memory", SuggestionLevel.Important, $"Turn on {profile} in the BIOS",
                    $"Your {type} is rated {rr} MT/s but running at {configured} MT/s.",
                    "Without its memory profile, RAM runs at a slow, safe default. Turning the profile on is the single biggest free performance gain on many gaming PCs: higher minimum FPS and less stutter, especially on Ryzen.",
                    [.. Steps(fw.Maker, "xmp"), "Save and exit (usually F10). If the PC won't boot, it resets itself after a few tries, or clear CMOS as your manual describes."],
                    SuggestionAction.Firmware, null, "Restart to BIOS"));
            else if (configured > 0 && rated is null && ((type == "DDR4" && configured <= 2666) || (type == "DDR5" && configured <= 4800)))
                list.Add(new("fw.xmp-maybe", "Memory", SuggestionLevel.Recommended, $"Check whether {profile} is on",
                    $"Your {type} runs at {configured} MT/s, the standard baseline speed. VYTRIX couldn't read its rated speed from the part number ({(mods[0].Part.Length > 0 ? mods[0].Part : "not reported")}).",
                    $"Most {type} sold for gaming is rated faster ({(type == "DDR4" ? "3000–3600" : "5600–6400")} MT/s) and only runs at that speed with its memory profile on.",
                    ["Check the speed on your RAM's label or store listing.", .. Steps(fw.Maker, "xmp")],
                    SuggestionAction.Firmware, null, "Restart to BIOS"));

            // Single channel: one module, or two modules on the same channel.
            if (mods.Count == 1)
                list.Add(new("fw.singlechannel", "Memory", SuggestionLevel.Recommended, "Add a second memory module for dual-channel",
                    $"Only one module is installed ({mods[0].Size} in {Slot(mods[0])}).",
                    "One module means single-channel memory: half the bandwidth. Games, integrated graphics and Ryzen CPUs lose a noticeable amount of performance.",
                    ["Buy a module that matches the one you have (same size, speed and ideally the same kit).", "Install the pair in the slots your manual marks for two modules (usually A2 and B2, the 2nd and 4th from the CPU)."]));
            else if (mods.All(m => m.Channel is not null) && mods.Select(m => m.Channel).Distinct().Count() == 1 && mods.Count == 2)
                list.Add(new("fw.samechannel", "Memory", SuggestionLevel.Important, "Move a memory module to the other channel",
                    $"Both modules are in channel {mods[0].Channel} ({string.Join(" and ", mods.Select(Slot))}).",
                    "Two modules in the same channel still run single-channel: half the memory bandwidth of the same sticks in the right slots.",
                    ["Shut down and unplug the PC.", "Move one module so they sit in different channels, usually slots A2 and B2 (check the manual's \"recommended configuration\").", "Turn the PC on; the first boot can take a minute while memory is trained."]));
            if (mods.Select(m => (m.Bytes, m.Part)).Distinct().Count() > 1)
                list.Add(new("fw.mismatch", "Memory", SuggestionLevel.Optional, "Your memory modules don't match",
                    $"Installed: {string.Join(", ", mods.Select(m => $"{m.Size} {m.Part}".Trim()))}.",
                    "Mixed modules all run at the slowest one's speed and timings, and mixed sizes can lose dual-channel for part of the memory. It works, but a matched kit is faster.",
                    ["Nothing to do unless you're upgrading: next time, buy a matched kit."]));
        }

        // Resizable BAR / Smart Access Memory.
        if (fw.ResizableBar == false && Firmware.GpuSupportsResizableBar(fw.GpuName))
            list.Add(new("fw.rebar", "Graphics", SuggestionLevel.Recommended, "Turn on Resizable BAR",
                $"Your {fw.GpuName} supports Resizable BAR, but it's off. {fw.ResizableBarNote}",
                "Resizable BAR lets the CPU reach all of the graphics memory at once. Supported games gain a few percent; your GPU driver turns it off per game where it doesn't help.",
                [.. (fw.Uefi ? [] : new[] { "Your PC boots in legacy (CSM) mode, which blocks Resizable BAR. Converting the system disk to UEFI boot is an advanced job; don't turn off CSM until that's done." }), .. Steps(fw.Maker, "rebar")],
                SuggestionAction.Firmware, null, "Restart to BIOS"));

        if (!fw.Uefi)
            list.Add(new("fw.legacy", "Firmware", SuggestionLevel.Optional, "Windows boots in legacy BIOS mode",
                "The firmware starts Windows the old (CSM/legacy) way instead of UEFI.",
                "Legacy boot rules out Secure Boot and Resizable BAR, and Windows 11 expects UEFI. It isn't broken, so only change it if you need those.",
                ["Back up first. Microsoft's MBR2GPT tool converts the system disk; afterwards turn off CSM in the BIOS. This is an advanced change, so follow Microsoft's MBR2GPT guide exactly."]));

        if (fw.BiosAgeDays is > 730)
            list.Add(new("fw.biosage", "Firmware", SuggestionLevel.Optional, "Check for a BIOS update",
                $"Your BIOS ({fw.BiosVersion}) is from {fw.BiosDate:MMMM yyyy}, about {fw.BiosAgeDays / 365} years ago.",
                "Board makers fix memory compatibility, stability and security issues in BIOS updates. If everything works, there's no rush.",
                [$"Find the {fw.BoardModel} support page on {(fw.BoardMaker.Length > 0 ? fw.BoardMaker : "your board maker")}'s website and compare versions.",
                 "Follow the maker's instructions exactly, and never turn the PC off during a BIOS update."]));

        if (fw.VirtualizationOn == false)
            list.Add(new("fw.virt", "Firmware", SuggestionLevel.Optional, $"CPU virtualization is off ({(fw.IsAmdCpu ? "SVM Mode" : "Intel VT-x")})",
                "Hardware virtualization is turned off in the BIOS.",
                "Only matters if you use virtual machines, WSL 2, Windows Sandbox or Android emulators like BlueStacks; they need it. It doesn't affect game performance.",
                Steps(fw.Maker, fw.IsAmdCpu ? "svm" : "vtx"), SuggestionAction.Firmware, null, "Restart to BIOS"));

        return list;
    }

    private static string Slot(RamModule m) => m.Slot.Length > 0 ? m.Slot : m.Bank;

    /// <summary>Where each setting lives in the common board makers' BIOS menus.</summary>
    public static string[] Steps(string maker, string setting)
    {
        string enter = "Restart into the BIOS setup (the button on this page does it, or press Delete/F2 while the PC starts).";
        string adv = "Switch to Advanced Mode if the BIOS opens in a simple view (usually F7).";
        string path = (maker, setting) switch
        {
            ("ASUS", "xmp") => "Ai Tweaker → Ai Overclock Tuner → D.O.C.P., EXPO or XMP I.",
            ("MSI", "xmp") => "OC → Extreme Memory Profile (XMP) or A-XMP/EXPO → Enabled (or the XMP button on the main screen).",
            ("Gigabyte", "xmp") => "Tweaker → Extreme Memory Profile (X.M.P.) → Profile 1 (EXPO on newer AMD boards).",
            ("ASRock", "xmp") => "OC Tweaker → DRAM Configuration → Load XMP/EXPO Setting → Profile 1.",
            (_, "xmp") => "Look for Extreme Memory Profile (XMP), EXPO, D.O.C.P. or A-XMP in the overclocking or memory menu and pick profile 1.",
            ("ASUS", "rebar") => "Advanced → PCI Subsystem Settings → Above 4G Decoding: Enabled, then Re-Size BAR Support: Auto. Boot → CSM: Disabled.",
            ("MSI", "rebar") => "Settings → Advanced → PCI Subsystem Settings → Above 4G memory: Enabled, Re-Size BAR Support: Enabled. CSM must be off.",
            ("Gigabyte", "rebar") => "Settings → IO Ports → Above 4G Decoding: Enabled, Re-Size BAR Support: Auto. Boot → CSM Support: Disabled.",
            ("ASRock", "rebar") => "Advanced → Chipset Configuration → Above 4G Decoding: Enabled, C.A.M. Clever Access Memory: Enabled. CSM off.",
            (_, "rebar") => "Enable Above 4G Decoding and Re-Size BAR Support (or Smart Access Memory), and make sure CSM is disabled.",
            ("ASUS", "svm") => "Advanced → CPU Configuration → SVM Mode: Enabled.",
            ("MSI", "svm") => "OC → Advanced CPU Configuration → SVM Mode: Enabled.",
            ("Gigabyte", "svm") => "Tweaker → Advanced CPU Settings → SVM Mode: Enabled.",
            ("ASRock", "svm") => "Advanced → CPU Configuration → SVM Mode: Enabled.",
            (_, "svm") => "Find SVM Mode (sometimes \"AMD-V\" or \"Virtualization\") in the CPU settings and enable it.",
            ("ASUS", "vtx") => "Advanced → CPU Configuration → Intel (VMX) Virtualization Technology: Enabled.",
            ("MSI", "vtx") => "OC → Advanced CPU Configuration → Intel Virtualization Tech: Enabled.",
            ("Gigabyte", "vtx") => "Tweaker → Advanced CPU Settings → Intel Virtualization Technology: Enabled.",
            ("ASRock", "vtx") => "Advanced → CPU Configuration → Intel Virtualization Technology: Enabled.",
            _ => "Find Intel Virtualization Technology (VT-x) in the CPU settings and enable it.",
        };
        return [enter, adv, path];
    }

    // ───────────────────────── Display

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

    private const int AttachedToDesktop = 0x1, PrimaryDevice = 0x4, EnumCurrentSettings = -1;

    /// <summary>Each monitor in use: the graphics adapter driving it, its current refresh rate and the highest it offers at that resolution.</summary>
    public static List<(string Adapter, int Width, int Height, int Hz, int MaxHz, bool Primary)> Displays()
    {
        var result = new List<(string, int, int, int, int, bool)>();
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++, dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>())
        {
            if ((dd.StateFlags & AttachedToDesktop) == 0) continue;
            var cur = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(dd.DeviceName, EnumCurrentSettings, ref cur)) continue;
            int max = cur.dmDisplayFrequency;
            var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            for (int m = 0; EnumDisplaySettings(dd.DeviceName, m, ref mode); m++)
                if (mode.dmPelsWidth == cur.dmPelsWidth && mode.dmPelsHeight == cur.dmPelsHeight && mode.dmDisplayFrequency > max) max = mode.dmDisplayFrequency;
            result.Add((dd.DeviceString.Trim(), cur.dmPelsWidth, cur.dmPelsHeight, cur.dmDisplayFrequency, max, (dd.StateFlags & PrimaryDevice) != 0));
        }
        return result;
    }

    private static bool IsIntegrated(string adapter) =>
        Regex.IsMatch(adapter, @"Intel\(R\) (UHD|HD|Iris)|Radeon\(TM\) Graphics|Radeon Graphics|Radeon \d{3}M|Vega \d+ Graphics", RegexOptions.IgnoreCase)
        && !adapter.Contains("Arc", StringComparison.OrdinalIgnoreCase);

    private static bool IsDiscrete(string adapter) =>
        Regex.IsMatch(adapter, @"GeForce|RTX|GTX|Quadro|Radeon RX|Radeon Pro|\bArc\b", RegexOptions.IgnoreCase);

    public static List<Suggestion> DisplayChecks()
    {
        var list = new List<Suggestion>();
        var displays = Displays();
        foreach (var d in displays.Where(d => d.MaxHz >= d.Hz + 3 && d.Hz > 0))
            list.Add(new($"display.hz.{d.Width}x{d.Height}.{d.MaxHz}", "Display", SuggestionLevel.Important, $"Run your {(d.Primary ? "main " : "")}display at {d.MaxHz} Hz",
                $"A {d.Width}×{d.Height} display is running at {d.Hz} Hz, but it offers {d.MaxHz} Hz.",
                "A higher refresh rate makes everything smoother, from games to the mouse pointer, at no cost. Monitors often stay at 60 Hz after setup, a driver update or a cable change.",
                ["Open Settings → System → Display → Advanced display (the button below goes there).", $"Choose {d.MaxHz} Hz under \"Choose a refresh rate\". If it isn't offered, use a DisplayPort or high-speed HDMI cable."],
                SuggestionAction.Uri, "ms-settings:display-advanced", "Open display settings"));

        bool hasDiscrete = SystemInfo.Gpus.Any(g => g.IsSoftware == 0 && IsDiscrete(g.Name));
        var onIgpu = displays.Where(d => IsIntegrated(d.Adapter)).ToList();
        if (hasDiscrete && onIgpu.Count > 0 && !SystemInfo.IsLaptop)
            list.Add(new("display.igpu", "Display", SuggestionLevel.Important, "Plug your monitor into the graphics card",
                $"{(onIgpu.Count == 1 ? "A monitor is" : $"{onIgpu.Count} monitors are")} connected to the motherboard's video output ({onIgpu[0].Adapter}), not your graphics card.",
                "Games then run on the graphics card but every frame is copied through the CPU's graphics, adding lag and costing FPS, and you can lose high refresh rates, G-SYNC/FreeSync and HDR.",
                ["Shut down the PC.", "Move the monitor cable from the ports near the USB/audio ports (motherboard) to the lower ports on the graphics card.", "Turn the PC on and set the refresh rate again if needed."]));
        return list;
    }

    // ───────────────────────── Network

    public static List<Suggestion> NetworkChecks()
    {
        var list = new List<Suggestion>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet) continue;
            var desc = nic.Description;
            if (Regex.IsMatch(desc, "Virtual|Hyper-V|VPN|TAP|Loopback|VMware|VirtualBox|WireGuard|Tailscale|ZeroTier|Bluetooth", RegexOptions.IgnoreCase)) continue;
            if (!nic.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any))) continue;   // only the adapter you actually use
            long mbps = nic.Speed / 1_000_000;
            if (mbps is > 0 and <= 100)
                list.Add(new("net.linkspeed", "Network", SuggestionLevel.Important, "Your wired connection is stuck at 100 Mbps",
                    $"{desc} is connected at {mbps} Mbps.",
                    "Modern network ports and routers run at 1,000 Mbps or more. 100 Mbps almost always means a damaged cable, an old Cat5 cable, a loose plug or a slow switch port. It caps downloads and can add lag.",
                    ["Try a different Cat5e, Cat6 or better cable.", "Plug straight into the router, and try another port on it.", "Check the plug clicks in fully at both ends."]));
        }
        return list;
    }

    /// <summary>Wi-Fi band, from Windows' own netsh report (only when connected).</summary>
    private static async Task<List<Suggestion>> WifiChecksAsync()
    {
        var list = new List<Suggestion>();
        try
        {
            var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("netsh.exe"), ["wlan", "show", "interfaces"], 8000);
            if (code != 0 || !Regex.IsMatch(output, @"State\s*:\s*connected", RegexOptions.IgnoreCase)) return list;
            var band = Regex.Match(output, @"Band\s*:\s*([\d.]+)\s*GHz", RegexOptions.IgnoreCase);
            var channel = Regex.Match(output, @"Channel\s*:\s*(\d+)", RegexOptions.IgnoreCase);
            bool on24 = band.Success ? band.Groups[1].Value.StartsWith("2.4") : channel.Success && int.Parse(channel.Groups[1].Value) <= 14;
            if (on24)
                list.Add(new("net.wifi24", "Network", SuggestionLevel.Recommended, "You're on 2.4 GHz Wi-Fi",
                    $"Connected on the 2.4 GHz band{(channel.Success ? $" (channel {channel.Groups[1].Value})" : "")}.",
                    "2.4 GHz is slower and far more crowded than 5 or 6 GHz: neighbours, Bluetooth and microwaves all share it, which shows up as lag spikes and packet loss in games.",
                    ["If your router has a 5 GHz or 6 GHz network, connect to that instead (it may have \"5G\" in its name).", "For gaming, an Ethernet cable is better still."]));
        }
        catch (Exception ex) { Log.Info("advisor", $"Wi-Fi check skipped: {ex.GetType().Name}"); }
        return list;
    }

    // ───────────────────────── Storage and memory

    public static List<Suggestion> StorageChecks()
    {
        var list = new List<Suggestion>();
        char sys = Environment.SystemDirectory[0];
        try
        {
            using var parts = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{sys}'");
            var disk = parts.Get().Cast<ManagementObject>().Select(p => Convert.ToUInt32(p["DiskNumber"])).FirstOrDefault(uint.MaxValue);
            if (disk != uint.MaxValue)
            {
                using var pd = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT FriendlyName, MediaType FROM MSFT_PhysicalDisk WHERE DeviceId = '{disk}'");
                foreach (ManagementObject d in pd.Get())
                    if (Convert.ToInt32(d["MediaType"]) == 3)
                        list.Add(new("storage.hdd", "Storage", SuggestionLevel.Important, "Windows is on a hard drive",
                            $"Drive {sys}: is on {d["FriendlyName"]}, a spinning hard drive.",
                            "This is the biggest bottleneck a PC can have: startup, app launches, game loading and updates are several times slower than on any SSD.",
                            ["Move Windows to an SSD (an NVMe SSD if your board has an M.2 slot). Cloning tools from SSD makers copy Windows over, or do a fresh install.", "Keep the hard drive for bulk files like videos."]));
            }
        }
        catch (Exception ex) { Log.Info("advisor", $"Disk type check skipped: {ex.GetType().Name}"); }

        try
        {
            bool auto = new ManagementObjectSearcher("SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem").Get().Cast<ManagementObject>().Any(o => o["AutomaticManagedPagefile"] is true);
            int files = new ManagementObjectSearcher("SELECT Name FROM Win32_PageFileUsage").Get().Count;
            if (!auto && files == 0)
                list.Add(new("storage.nopagefile", "Memory", SuggestionLevel.Important, "Turn the page file back on",
                    "Windows has no page file.",
                    "Without a page file, Windows can't grow memory past your RAM. Games and browsers then crash with out-of-memory errors even when plenty of RAM looks free, and crash dumps can't be written.",
                    ["Open Advanced system settings → Performance → Settings → Advanced → Virtual memory → Change.", "Tick \"Automatically manage paging file size for all drives\" and restart."],
                    SuggestionAction.Uri, "SystemPropertiesPerformance.exe", "Open performance options"));
        }
        catch (Exception ex) { Log.Info("advisor", $"Page file check skipped: {ex.GetType().Name}"); }
        return list;
    }

    // ───────────────────────── Drivers

    public static List<Suggestion> DriverChecks()
    {
        var list = new List<Suggestion>();
        foreach (var d in GpuDrivers.Read().Where(d => d.Freshness == 2))
            list.Add(new($"driver.gpu.{d.Vendor}", "Graphics", SuggestionLevel.Recommended, $"Update your {d.Vendor} graphics driver",
                $"{d.Name} uses driver {d.DisplayVersion}, {d.AgeText}.",
                "GPU drivers include per-game performance fixes; a year-old driver misses them all and can crash in newer games.",
                [$"Download the latest driver from {d.Vendor}'s website or app, and install it."],
                d.DownloadUrl.Length > 0 ? SuggestionAction.Uri : SuggestionAction.None, d.DownloadUrl, "Get the driver"));
        return list;
    }

    // ───────────────────────── Hidden performance caps

    public const string BestEfficiencyOverlay = "961cc777-2547-4f9d-8174-7d86181b8a7a";   // Settings → Power mode → Best power efficiency
    private const string FileSystemKey = @"SYSTEM\CurrentControlSet\Control\FileSystem";

    public static List<Suggestion> PerformanceChecks()
    {
        var list = new List<Suggestion>();
        var plan = PowerService.Active;
        Safe(() =>
        {
            var (max, boost) = TweakCatalog.CpuCaps();
            if (CpuCapCheck(max, boost, plan?.Name) is { } s) list.Add(s);
        });
        Safe(() =>
        {
            if (!PowerCaps.OnAc || plan is null) return;
            if (plan.Guid.Equals(PowerService.PowerSaver, StringComparison.OrdinalIgnoreCase))
                list.Add(new("power.saverplan", "Power", SuggestionLevel.Recommended, "Switch off the Power saver plan while plugged in",
                    "The active power plan is Power saver, and this PC is on mains power.",
                    "Power saver lowers the processor's top speed and turns parts of the PC off sooner. That suits a laptop on battery; plugged in, it only makes games and apps slower.",
                    ["In Power Options, choose Balanced (or High performance)."],
                    SuggestionAction.Uri, "powercfg.cpl", "Open Power Options"));
            else if (plan.Guid.Equals(PowerService.Balanced, StringComparison.OrdinalIgnoreCase)
                     && Reg.Read(Hive.HKLM, @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes", "ActiveOverlayAcPowerScheme") is string o
                     && o.Equals(BestEfficiencyOverlay, StringComparison.OrdinalIgnoreCase))
                list.Add(new("power.efficiencymode", "Power", SuggestionLevel.Recommended, "Change the power mode from Best power efficiency",
                    "Settings → Power mode is set to \"Best power efficiency\" for when the PC is plugged in.",
                    "That mode caps the processor's speed to save energy, even on mains power. Balanced is Windows' default; \"Best performance\" is faster again but runs warmer.",
                    ["In Settings → System → Power & battery, set Power mode (plugged in) to Balanced or Best performance."],
                    SuggestionAction.Uri, "ms-settings:powersleep", "Open Power settings"));
        });
        Safe(() =>
        {
            if (Reg.Read(Hive.HKLM, FileSystemKey, "DisableDeleteNotification") is not 1) return;
            using var pd = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT MediaType FROM MSFT_PhysicalDisk WHERE MediaType = 4");
            if (pd.Get().Count == 0) return;
            list.Add(new("storage.trimoff", "Storage", SuggestionLevel.Important, "Turn TRIM back on",
                "TRIM is turned off for NTFS drives, and this PC has an SSD.",
                "TRIM tells an SSD which blocks are free. Without it the drive has to clear old data while it writes, so it gets slower as it fills up and wears faster. Some optimizer tools switch it off by mistake.",
                ["Right-click Start and open Terminal (Admin).", "Run: fsutil behavior set DisableDeleteNotify 0", "Then open Optimize Drives and click Optimize on each SSD once, so the space freed meanwhile is trimmed."],
                SuggestionAction.Uri, "dfrgui.exe", "Open Optimize Drives"));
        });
        Safe(() =>
        {
            if (Reg.Read(Hive.HKLM, TweakCatalog.Fth, "Enabled") is 0) return;
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(TweakCatalog.Fth + @"\State");
            if (FthCheck(key?.GetValueNames() ?? []) is { } s) list.Add(s);
        });
        return list;
    }

    /// <summary>A processor capped below 100% or with boost off on mains power.</summary>
    public static Suggestion? CpuCapCheck(uint? maxState, uint? boostMode, string? planName)
    {
        var what = new List<string>();
        if (maxState is { } m && m < 100) what.Add($"the maximum processor state is {m}%");
        if (boostMode is 0) what.Add("processor boost is turned off");
        if (what.Count == 0) return null;
        return new("cpu.capped", "CPU", SuggestionLevel.Important, "Your CPU is held below full speed",
            $"On the {planName ?? "active"} power plan, when plugged in, {string.Join(" and ", what)}.",
            "Either one keeps the processor off its boost clocks. It's a common trick for lower temperatures, and it often costs 20–40% of CPU performance in games and apps.",
            ["Turn on \"Remove CPU speed caps when plugged in\" in Tweaks. It changes only the capped settings, and turning it off puts them back.",
             "If you capped it on purpose to keep a laptop cool or quiet, you can ignore this."],
            SuggestionAction.Tweak, "cpu.fullspeed", "Show the tweak");
    }

    /// <summary>Apps Windows has switched to the slower Fault Tolerant Heap after repeated crashes.</summary>
    public static Suggestion? FthCheck(IReadOnlyList<string> apps)
    {
        var names = apps.Select(a => System.IO.Path.GetFileName(a.TrimEnd('\\'))).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0) return null;
        string shown = names.Count <= 4 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(4))} and {names.Count - 4} more";
        return new("apps.fth", "Apps", SuggestionLevel.Recommended, names.Count == 1 ? "Windows is slowing down an app that crashed" : $"Windows is slowing down {names.Count} apps that crashed",
            $"After repeated crashes, the Fault Tolerant Heap was applied to: {shown}.",
            "The Fault Tolerant Heap keeps a crash-prone app running by handling its memory more carefully, which makes it slower. It stays on for that app even after the problem is fixed, for example after an update or removing a broken mod.",
            ["To give them their normal speed back, open Terminal (Admin) and run: rundll32.exe fthsvc.dll,FthSysprepSpecialize",
             "If an app keeps crashing, update or reinstall it. To stop Windows doing this at all, turn on \"Don't slow down apps after they crash\" in Tweaks."],
            SuggestionAction.Tweak, "perf.fth", "Show the tweak");
    }

    private static void Safe(Action a) { try { a(); } catch (Exception ex) { Log.Info("advisor", $"Check failed: {ex.GetType().Name}"); } }
}

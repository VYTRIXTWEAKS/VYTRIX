using System.ServiceProcess;
using Microsoft.Win32;
using Vytrix.Core;

namespace Vytrix.Services;

public enum DoctorLevel { Security, Recommended, Optional }

/// <summary>One leftover from another optimizer tool, with Windows' default as the fix.</summary>
public sealed record DoctorFinding(string Id, DoctorLevel Level, string Title, string Found, string Why, string AppliesAfter, bool NeedsAdmin = true);

/// <summary>
/// Tweak Doctor: finds settings other "optimizer" tools commonly change that slow Windows down, break features
/// or weaken security, and puts Windows' default back. Every fix is journaled and can be undone in the Restore Center.
/// Never touches Defender, the firewall or Windows Update.
/// </summary>
public static class TweakDoctor
{
    private const string MemMgmt = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";
    private const string Services = @"SYSTEM\CurrentControlSet\Services\";
    private const string MouseKey = @"Control Panel\Mouse";
    private const string FileSystemKey = @"SYSTEM\CurrentControlSet\Control\FileSystem";
    public static readonly string[] MouseThrottleValues = ["RawMouseThrottleEnabled", "RawMouseThrottleForced", "RawMouseThrottleDuration", "RawMouseThrottleLeeway"];
    public static readonly string[] BootTimerValues = ["useplatformclock", "useplatformtick", "disabledynamictick"];

    /// <summary>Services some tools disable that Windows features depend on, with Windows 11's default start type.</summary>
    public static readonly (string Name, string Label, string ScStart, string Breaks, DoctorLevel Level)[] ServiceDefaults =
    [
        ("W32Time", "Windows Time", "demand", "Your clock stops syncing with the internet and drifts. A clock that's off by a few minutes breaks secure websites, sign-ins and some games' anti-cheat.", DoctorLevel.Recommended),
        ("AppXSvc", "AppX Deployment Service", "demand", "Microsoft Store apps, the Xbox app and Game Pass games can't install or update.", DoctorLevel.Recommended),
        ("TokenBroker", "Web Account Manager", "demand", "Signing in with a Microsoft account inside apps (Store, Xbox, Office, Minecraft Launcher) fails.", DoctorLevel.Recommended),
        ("WSearch", "Windows Search", "delayed-auto", "Searching the Start menu and File Explorer is slow and can't look inside files, and Outlook's search stops working. Some people turn it off on purpose; if you don't search, you can leave it.", DoctorLevel.Optional),
    ];

    // ───────────────────────── Scan

    public static async Task<(List<DoctorFinding> Findings, bool CheckedAdminOnly)> ScanAsync()
    {
        var list = new List<DoctorFinding>();
        void Try(Action a) { try { a(); } catch (Exception ex) { Log.Info("doctor", $"Check failed: {ex.GetType().Name}: {ex.Message}"); } }

        Try(() => { if (SpectreFinding(Reg.Read(Hive.HKLM, MemMgmt, "FeatureSettingsOverride") as int?, Reg.Read(Hive.HKLM, MemMgmt, "FeatureSettingsOverrideMask") as int?) is { } f) list.Add(f); });
        Try(() =>
        {
            foreach (var (name, label, _, breaks, level) in ServiceDefaults)
                if (Reg.Read(Hive.HKLM, Services + name, "Start") is 4)
                    list.Add(new("doctor.svc." + name, level, $"{label} is disabled", $"The {label} service ({name}) is set to Disabled.", breaks, "Right away"));
        });
        Try(() =>
        {
            if (Reg.Read(Hive.HKLM, MemMgmt, "LargeSystemCache") is 1)
                list.Add(new("doctor.largecache", DoctorLevel.Recommended, "Large system cache is on", "LargeSystemCache is set to 1, a setting meant for file servers.",
                    "It makes Windows favour its file cache over the memory your apps and games need, which can cause stutter and slowdowns on a desktop PC. Windows' default is 0.", "Restart"));
        });
        Try(() =>
        {
            if (Reg.Read(Hive.HKLM, MemMgmt + @"\PrefetchParameters", "EnablePrefetcher") is 0)
                list.Add(new("doctor.prefetch", DoctorLevel.Optional, "The app prefetcher is off", "EnablePrefetcher is 0, so Windows doesn't learn which files your apps load at startup.",
                    "Windows starts and apps open more slowly, by a lot on a hard drive and a little on an SSD. Windows' default is 3.", "Restart"));
        });
        Try(() =>
        {
            if (Reg.Read(Hive.HKLM, FileSystemKey, "DisableDeleteNotification") is 1)
                list.Add(new("doctor.trim", DoctorLevel.Recommended, "TRIM is turned off", "TRIM is disabled for NTFS drives.",
                    "TRIM tells an SSD which blocks are free. Without it the drive gets slower as it fills up and wears faster.", "Right away"));
        });
        Try(() =>
        {
            using var b = Reg.Base(Hive.HKCU);
            using var k = b.OpenSubKey(MouseKey);
            var present = MouseThrottleValues.Where(v => k?.GetValue(v) is not null).ToList();
            if (present.Count > 0)
                list.Add(new("doctor.mousethrottle", DoctorLevel.Optional, "Custom raw mouse throttle values", $"{string.Join(", ", present)} are set under Control Panel\\Mouse.",
                    "Microsoft doesn't document these values. Tweak lists add them to change how often background apps receive mouse input; community testing found they don't affect the game you're playing. So there's little to gain, and an undocumented value can behave differently after a Windows update.", "Sign out", NeedsAdmin: false));
        });
        if (await DefragDisabledAsync())
            list.Add(new("doctor.defrag", DoctorLevel.Recommended, "Scheduled drive optimization is off", "Windows' weekly Optimize Drives task is disabled.",
                "On an SSD it re-sends TRIM so writes stay fast; on a hard drive it defragments so games and apps load faster.", "Right away"));

        bool admin = Elevation.IsAdmin;
        if (admin)
        {
            var timers = await BootTimersAsync();
            if (BootTimerFinding(timers) is { } bt) list.Add(bt);
            if (await MemoryCompressionAsync() == false)
                list.Add(new("doctor.memcompression", DoctorLevel.Optional, "Memory compression is off", "Windows' memory compression is disabled.",
                    "When RAM runs short, Windows compresses memory instead of writing it to disk, which is much faster. Turning it off only helps in rare edge cases; with a lot of RAM it rarely matters either way.", "Restart"));
        }
        return (list.OrderBy(f => f.Level).ThenBy(f => f.Title).ToList(), admin);
    }

    /// <summary>FeatureSettingsOverride bits 0 and 1 turn off Spectre variant 2 and Meltdown protections.</summary>
    public static DoctorFinding? SpectreFinding(int? overrideValue, int? mask)
    {
        if (overrideValue is not { } o || (o & 3) == 0 || mask is null) return null;
        return new("doctor.spectre", DoctorLevel.Security, "CPU security protections are turned off",
            "FeatureSettingsOverride is set, which turns off Windows' Spectre and Meltdown protections.",
            "These protect passwords and other data in memory from malicious code, including scripts on websites. Tools turn them off for speed, but on modern CPUs (Ryzen 3000 and newer, Intel 10th gen and newer) keeping them on costs little: a few percent at most, and often nothing measurable in games. Turning them back on removes the override so Windows decides.", "Restart");
    }

    public static DoctorFinding? BootTimerFinding(IReadOnlyDictionary<string, string> set)
    {
        var bad = BootTimerValues.Where(set.ContainsKey).ToList();
        if (bad.Count == 0) return null;
        bool hpet = set.TryGetValue("useplatformclock", out var pc) && pc.StartsWith("Yes", StringComparison.OrdinalIgnoreCase);
        return new("doctor.boottimers", hpet ? DoctorLevel.Recommended : DoctorLevel.Optional, "Boot timer tweaks are set",
            $"The boot configuration has: {string.Join(", ", bad.Select(b => $"{b} = {set[b]}"))}.",
            (hpet ? "useplatformclock forces the slow HPET timer for everything that reads the time, which lowers FPS and raises input latency in many games. " : "")
            + "These timer settings come from old tweak guides; Windows picks the best timer for your hardware by itself, and no test has shown the others help.", "Restart");
    }

    // ───────────────────────── Fix and undo

    public static Task<(bool, string)> FixAsync(DoctorFinding f) => Task.Run(async () =>
    {
        if (f.NeedsAdmin && !Elevation.IsAdmin) return (false, "This fix changes machine-wide settings. Click \"Run as admin\" at the bottom of the sidebar first.");
        try
        {
            var rec = new ChangeRecord { Kind = ChangeKind.Doctor, Target = f.Id, Title = $"Tweak Doctor: {f.Title} → Windows default", Detail = f.Found };
            switch (f.Id)
            {
                case "doctor.spectre":
                    rec.Snapshots = [Reg.Capture(Hive.HKLM, MemMgmt, "FeatureSettingsOverride"), Reg.Capture(Hive.HKLM, MemMgmt, "FeatureSettingsOverrideMask")];
                    Reg.DeleteValue(Hive.HKLM, MemMgmt, "FeatureSettingsOverride");
                    Reg.DeleteValue(Hive.HKLM, MemMgmt, "FeatureSettingsOverrideMask");
                    break;
                case var id when id.StartsWith("doctor.svc.", StringComparison.Ordinal):
                {
                    var (name, label, start, _, _) = ServiceDefaults.First(s => "doctor.svc." + s.Name == id);
                    rec.Snapshots = [Reg.Capture(Hive.HKLM, Services + name, "Start"), Reg.Capture(Hive.HKLM, Services + name, "DelayedAutostart")];
                    var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("sc.exe"), ["config", name, "start=", start], 30_000);
                    if (code != 0) return (false, $"Windows refused to change {label}: {output}");
                    try { using var sc = new ServiceController(name); if (sc.Status == ServiceControllerStatus.Stopped) sc.Start(); }
                    catch (Exception ex) { Log.Info("doctor", $"{name} set to {start} but didn't start now: {ex.Message}"); }
                    if (name == "W32Time") await SysCmd.RunAsync(SysCmd.SystemExe("w32tm.exe"), ["/resync", "/nowait"], 15_000);
                    break;
                }
                case "doctor.largecache":
                    rec.Snapshots = [Reg.Capture(Hive.HKLM, MemMgmt, "LargeSystemCache")];
                    Reg.Write(Hive.HKLM, MemMgmt, "LargeSystemCache", 0, RegistryValueKind.DWord);
                    break;
                case "doctor.prefetch":
                    rec.Snapshots = [Reg.Capture(Hive.HKLM, MemMgmt + @"\PrefetchParameters", "EnablePrefetcher")];
                    Reg.Write(Hive.HKLM, MemMgmt + @"\PrefetchParameters", "EnablePrefetcher", 3, RegistryValueKind.DWord);
                    break;
                case "doctor.trim":
                {
                    rec.Snapshots = [Reg.Capture(Hive.HKLM, FileSystemKey, "DisableDeleteNotification")];
                    var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("fsutil.exe"), ["behavior", "set", "DisableDeleteNotify", "0"], 30_000);
                    if (code != 0) return (false, $"fsutil couldn't turn TRIM on: {output}");
                    rec.Extra["undo"] = "fsutil:1";
                    break;
                }
                case "doctor.mousethrottle":
                    rec.Snapshots = MouseThrottleValues.Select(v => Reg.Capture(Hive.HKCU, MouseKey, v)).ToList();
                    foreach (var v in MouseThrottleValues) Reg.DeleteValue(Hive.HKCU, MouseKey, v);
                    break;
                case "doctor.defrag":
                {
                    var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("schtasks.exe"), ["/change", "/tn", Advisor.DefragTask, "/enable"], 30_000);
                    if (code != 0) return (false, $"Windows refused to turn the task on: {output}");
                    rec.Extra["undo"] = "schtasks:disable";
                    break;
                }
                case "doctor.boottimers":
                {
                    var before = await BootTimersAsync();
                    foreach (var v in BootTimerValues.Where(before.ContainsKey))
                    {
                        var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("bcdedit.exe"), ["/deletevalue", "{current}", v], 30_000);
                        if (code != 0) return (false, $"bcdedit couldn't remove {v}: {output}");
                    }
                    rec.Extra["undo"] = "bcd:" + string.Join("|", BootTimerValues.Where(before.ContainsKey).Select(v => $"{v}={BcdValue(before[v])}"));
                    break;
                }
                case "doctor.memcompression":
                {
                    var (code, output) = await SysCmd.RunAsync(PowerShellExe, ["-NoProfile", "-NonInteractive", "-Command", "Enable-MMAgent -MemoryCompression"], 60_000);
                    if (code != 0) return (false, $"Windows couldn't turn memory compression on: {output}");
                    rec.Extra["undo"] = "mmagent:off";
                    break;
                }
                default:
                    return (false, "Unknown finding.");
            }
            Journal.Add(rec);
            return (true, f.AppliesAfter == "Right away" ? $"Fixed: {f.Title}." : $"Fixed: {f.Title}. Takes effect after you {f.AppliesAfter.ToLowerInvariant().Replace("restart", "restart the PC")}.");
        }
        catch (Exception ex)
        {
            Log.Error("doctor", $"Fix failed: {f.Id}", ex);
            return (false, $"The fix failed: {ex.Message}");
        }
    });

    /// <summary>Undoes a Tweak Doctor fix: restores the registry snapshots and reverses any command it ran.</summary>
    public static async Task<(bool, string)> RollbackAsync(ChangeRecord r)
    {
        if (!Elevation.IsAdmin && (r.Snapshots.Any(s => s.Hive == Hive.HKLM) || r.Extra.ContainsKey("undo")))
            return (false, "Undoing this needs administrator rights. Click \"Run as admin\" first.");
        foreach (var s in r.Snapshots.AsEnumerable().Reverse()) Reg.Restore(s);
        if (r.Extra.TryGetValue("undo", out var undo))
        {
            var (code, output) = undo switch
            {
                "fsutil:1" => await SysCmd.RunAsync(SysCmd.SystemExe("fsutil.exe"), ["behavior", "set", "DisableDeleteNotify", "1"], 30_000),
                "schtasks:disable" => await SysCmd.RunAsync(SysCmd.SystemExe("schtasks.exe"), ["/change", "/tn", Advisor.DefragTask, "/disable"], 30_000),
                "mmagent:off" => await SysCmd.RunAsync(PowerShellExe, ["-NoProfile", "-NonInteractive", "-Command", "Disable-MMAgent -MemoryCompression"], 60_000),
                _ when undo.StartsWith("bcd:", StringComparison.Ordinal) => await RestoreBootTimersAsync(undo[4..]),
                _ => (0, ""),
            };
            if (code != 0) return (false, $"Couldn't fully undo it: {output}");
        }
        Journal.MarkRolledBack(r);
        Log.Change("rollback", $"Rolled back: {r.Title}");
        return (true, $"Undone: {r.Title}");
    }

    private static async Task<(int, string)> RestoreBootTimersAsync(string spec)
    {
        foreach (var pair in spec.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length != 2 || !BootTimerValues.Contains(kv[0])) continue;
            var r = await SysCmd.RunAsync(SysCmd.SystemExe("bcdedit.exe"), ["/set", "{current}", kv[0], kv[1]], 30_000);
            if (r.Code != 0) return r;
        }
        return (0, "");
    }

    // ───────────────────────── Readers

    private static string PowerShellExe => SysCmd.SystemExe(@"WindowsPowerShell\v1.0\powershell.exe");

    /// <summary>bcdedit prints Yes/No; /set wants yes/no (or the raw value for anything else).</summary>
    private static string BcdValue(string shown) => shown.Trim().ToLowerInvariant() switch { "yes" => "yes", "no" => "no", var s => s };

    private static async Task<bool> DefragDisabledAsync()
    {
        try
        {
            var (code, xml) = await SysCmd.RunAsync(SysCmd.SystemExe("schtasks.exe"), ["/query", "/tn", Advisor.DefragTask, "/xml"], 15_000);
            return code == 0 && xml.Contains("<Task", StringComparison.Ordinal) && Advisor.TaskXmlDisabled(xml[xml.IndexOf('<')..]);
        }
        catch (Exception) { return false; }
    }

    /// <summary>Timer-related values present in the current boot entry (needs admin to read).</summary>
    public static async Task<Dictionary<string, string>> BootTimersAsync()
    {
        var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("bcdedit.exe"), ["/enum", "{current}"], 15_000);
        return code == 0 ? ParseBcd(output) : [];
    }

    public static Dictionary<string, string> ParseBcd(string output)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Trim().Split((char[])[' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && BootTimerValues.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
                d[parts[0].ToLowerInvariant()] = parts[1].Trim();
        }
        return d;
    }

    private static async Task<bool?> MemoryCompressionAsync()
    {
        var (code, output) = await SysCmd.RunAsync(PowerShellExe, ["-NoProfile", "-NonInteractive", "-Command", "(Get-MMAgent).MemoryCompression"], 30_000);
        if (code != 0) return null;
        var t = output.Trim();
        return t.Equals("True", StringComparison.OrdinalIgnoreCase) ? true : t.Equals("False", StringComparison.OrdinalIgnoreCase) ? false : null;
    }
}

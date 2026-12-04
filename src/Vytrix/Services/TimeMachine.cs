using System.IO;
using System.Management;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>What the PC's setup looked like on one day.</summary>
public sealed record MachineSnapshot
{
    public DateTime At { get; init; }
    public string WindowsVersion { get; init; } = "";
    public string BiosVersion { get; init; } = "";
    public string PowerPlan { get; init; } = "";
    public List<string> Updates { get; init; } = [];
    public Dictionary<string, string> Drivers { get; init; } = [];
    public Dictionary<string, string> Apps { get; init; } = [];
    public Dictionary<string, string> Services { get; init; } = [];
    public Dictionary<string, bool> Startup { get; init; } = [];
    public Dictionary<string, string> Settings { get; init; } = [];
}

public enum UndoKind { None, TweakOn, TweakOff, StartupEnable, StartupDisable, ServiceStartType, PowerPlan, OpenUri, OpenPage }

/// <summary>One difference between then and now, with how to undo it (when VYTRIX can).</summary>
public sealed record MachineChange(string Group, string Text, string Detail, UndoKind Undo = UndoKind.None, string? Target = null, string? Value = null, string? UndoLabel = null);

/// <summary>
/// Time Machine: a quiet daily snapshot of drivers, Windows updates, installed apps, services, startup apps,
/// every setting VYTRIX knows and the power plan. Comparing any earlier day with today answers
/// "what changed since it was fast?". Only VYTRIX-managed things are undone in one click; drivers and
/// Windows updates link to the Windows tools that roll them back.
/// </summary>
public static class TimeMachine
{
    public const int KeepDays = 60;
    private static string Dir => Directory.CreateDirectory(Path.Combine(AppPaths.Root, "snapshots")).FullName;
    private static readonly string[] DriverClasses = ["DISPLAY", "NET", "MEDIA", "SYSTEM", "HDC", "SCSIADAPTER", "BLUETOOTH", "USB", "AUDIOENDPOINT", "MOUSE", "KEYBOARD", "HIDCLASS"];

    public static List<DateTime> Dates() =>
        Directory.GetFiles(Dir, "????-??-??.json").Select(f => DateTime.TryParse(Path.GetFileNameWithoutExtension(f), out var d) ? d : (DateTime?)null)
            .Where(d => d is not null).Select(d => d!.Value).OrderByDescending(d => d).ToList();

    public static MachineSnapshot? Load(DateTime day)
    {
        var f = Path.Combine(Dir, $"{day:yyyy-MM-dd}.json");
        return File.Exists(f) ? Json.Load<MachineSnapshot?>(f, () => null) : null;
    }

    /// <summary>Takes today's snapshot (replacing an earlier one from today) and prunes old ones.</summary>
    public static async Task<MachineSnapshot> SnapshotAsync()
    {
        var s = await Task.Run(Capture);
        try
        {
            Json.Save(Path.Combine(Dir, $"{s.At:yyyy-MM-dd}.json"), s);
            foreach (var old in Dates().Skip(KeepDays)) File.Delete(Path.Combine(Dir, $"{old:yyyy-MM-dd}.json"));
            Log.Info("timemachine", $"Snapshot saved: {s.Drivers.Count} drivers, {s.Apps.Count} apps, {s.Services.Count} services, {s.Updates.Count} updates.");
        }
        catch (Exception ex) { Log.Warn("timemachine", $"Couldn't save the snapshot: {ex.Message}"); }
        return s;
    }

    /// <summary>Takes the day's snapshot if there isn't one yet (called a minute after VYTRIX starts).</summary>
    public static async Task EnsureDailyAsync()
    {
        if (!Settings.Current.TimeMachine || Dates().FirstOrDefault() == DateTime.Today) return;
        await SnapshotAsync();
    }

    public static MachineSnapshot Capture()
    {
        var s = new MachineSnapshot { At = DateTime.Now };
        Try(() =>
        {
            var cv = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            s = s with { WindowsVersion = $"{Reg.Read(Hive.HKLM, cv, "DisplayVersion")} (build {Reg.Read(Hive.HKLM, cv, "CurrentBuild")}.{Reg.Read(Hive.HKLM, cv, "UBR")})" };
        });
        Try(() =>
        {
            foreach (ManagementObject o in new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS").Get()) s = s with { BiosVersion = o["SMBIOSBIOSVersion"]?.ToString() ?? "" };
        });
        Try(() => s = s with { PowerPlan = PowerService.Active?.Name ?? "" });
        Try(() =>
        {
            foreach (ManagementObject o in new ManagementObjectSearcher("SELECT HotFixID FROM Win32_QuickFixEngineering").Get())
                if (o["HotFixID"] is string id && id.Length > 0) s.Updates.Add(id);
        });
        Try(() =>
        {
            foreach (ManagementObject o in new ManagementObjectSearcher("SELECT DeviceName, DriverVersion, DeviceClass FROM Win32_PnPSignedDriver").Get())
            {
                if (o["DeviceName"] is not string name || o["DriverVersion"] is not string ver || name.Length == 0) continue;
                if (!DriverClasses.Contains((o["DeviceClass"] as string ?? "").ToUpperInvariant())) continue;
                var key = name; int n = 2;
                while (s.Drivers.ContainsKey(key)) key = $"{name} #{n++}";
                s.Drivers[key] = ver;
            }
        });
        Try(() => { foreach (var a in InstalledApps.List()) s.Apps.TryAdd(a.Name, a.Version); });
        Try(() =>
        {
            // Per-user service instances (name_1a2b3) get new names each sign-in, so they're left out.
            foreach (var sv in WinServices.List().Where(x => !x.Name.Contains('_'))) s.Services[sv.Name] = sv.StartType;
        });
        Try(() => { foreach (var i in StartupService.List()) s.Startup[$"{i.Name}|{i.Source}"] = i.Enabled; });
        Try(() =>
        {
            foreach (var t in TweakCatalog.All)
            {
                try { s.Settings[t.Id] = t.GetState().ToString(); } catch { }
            }
        });
        return s;
    }

    /// <summary>Everything that differs between an earlier snapshot and now, grouped and in plain language.</summary>
    public static List<MachineChange> Compare(MachineSnapshot then, MachineSnapshot now)
    {
        var list = new List<MachineChange>();
        if (then.WindowsVersion != now.WindowsVersion && then.WindowsVersion.Length > 0)
            list.Add(new("Windows", $"Windows updated to {now.WindowsVersion}", $"Was {then.WindowsVersion}.", UndoKind.OpenUri, "ms-settings:windowsupdate-history", null, "Update history"));
        foreach (var kb in now.Updates.Except(then.Updates))
            list.Add(new("Windows", $"Update {kb} installed", "Settings → Windows Update → Update history lists it, and can uninstall it if it caused a problem.", UndoKind.OpenUri, "ms-settings:windowsupdate-history", null, "Update history"));
        if (then.BiosVersion != now.BiosVersion && then.BiosVersion.Length > 0)
            list.Add(new("Firmware", $"BIOS updated to {now.BiosVersion}", $"Was {then.BiosVersion}. A BIOS update can reset BIOS settings such as XMP/EXPO; check the BIOS & Firmware page."));

        foreach (var (name, ver) in now.Drivers)
        {
            if (!then.Drivers.TryGetValue(name, out var old)) list.Add(new("Drivers", $"New driver: {name}", $"Version {ver}.", UndoKind.OpenUri, "devmgmt.msc", null, "Device Manager"));
            else if (old != ver) list.Add(new("Drivers", $"{name} driver changed", $"{old} → {ver}. Device Manager → this device → Driver → Roll Back Driver undoes it.", UndoKind.OpenUri, "devmgmt.msc", null, "Device Manager"));
        }
        foreach (var name in then.Drivers.Keys.Except(now.Drivers.Keys))
            list.Add(new("Drivers", $"Driver removed: {name}", $"Was version {then.Drivers[name]}."));

        foreach (var (name, ver) in now.Apps)
        {
            if (!then.Apps.TryGetValue(name, out var old)) list.Add(new("Apps", $"Installed: {name}", ver.Length > 0 ? $"Version {ver}." : "", UndoKind.OpenPage, "apps", null, "Installed apps"));
            else if (old != ver && ver.Length > 0) list.Add(new("Apps", $"Updated: {name}", $"{old} → {ver}."));
        }
        foreach (var name in then.Apps.Keys.Except(now.Apps.Keys)) list.Add(new("Apps", $"Uninstalled: {name}", ""));

        foreach (var (name, type) in now.Services)
            if (then.Services.TryGetValue(name, out var old) && old != type && old.Length > 0)
                list.Add(new("Services", $"Service {name}: {old} → {type}", "Its startup type changed.", UndoKind.ServiceStartType, name, old, $"Set back to {old}"));
        foreach (var name in now.Services.Keys.Except(then.Services.Keys))
            list.Add(new("Services", $"New service: {name}", $"Startup type: {now.Services[name]}. Usually added by an app or driver install."));

        foreach (var (key, on) in now.Startup)
        {
            var name = key.Split('|')[0];
            if (!then.Startup.TryGetValue(key, out var was))
            { if (on) list.Add(new("Startup", $"New startup app: {name}", "It now starts with Windows.", UndoKind.StartupDisable, key, null, "Disable")); }
            else if (was != on)
                list.Add(on ? new("Startup", $"Startup app turned on: {name}", "", UndoKind.StartupDisable, key, null, "Disable")
                            : new("Startup", $"Startup app turned off: {name}", "", UndoKind.StartupEnable, key, null, "Enable"));
        }

        foreach (var (id, st) in now.Settings)
        {
            if (!then.Settings.TryGetValue(id, out var old) || old == st || TweakCatalog.ById(id) is not { } t) continue;
            if (old == nameof(TweakState.Unsupported) || st == nameof(TweakState.Unsupported)) continue;
            bool onNow = st == nameof(TweakState.Applied), onThen = old == nameof(TweakState.Applied);
            if (onNow == onThen) continue;
            list.Add(onThen
                ? new("Settings", $"Turned off: {t.Name}", "This was on before.", UndoKind.TweakOn, id, null, "Turn back on")
                : new("Settings", $"Turned on: {t.Name}", "This was off before.", UndoKind.TweakOff, id, null, "Turn off"));
        }
        if (then.PowerPlan != now.PowerPlan && then.PowerPlan.Length > 0)
            list.Add(new("Power", $"Power plan: {then.PowerPlan} → {now.PowerPlan}", "", UndoKind.PowerPlan, then.PowerPlan, null, $"Switch back to {then.PowerPlan}"));
        return list;
    }

    /// <summary>Undoes one change, where VYTRIX can do so safely.</summary>
    public static async Task<(bool, string)> UndoAsync(MachineChange c)
    {
        switch (c.Undo)
        {
            case UndoKind.TweakOn when TweakCatalog.ById(c.Target!) is { } t: return await TweakEngine.ApplyAsync(t, "Turned back on from Time Machine");
            case UndoKind.TweakOff when TweakCatalog.ById(c.Target!) is { } t: return await TweakEngine.RevertAsync(t);
            case UndoKind.StartupEnable or UndoKind.StartupDisable:
                var item = StartupService.List().FirstOrDefault(i => $"{i.Name}|{i.Source}" == c.Target);
                if (item is null) return (false, "That startup app isn't there any more.");
                if (item.NeedsAdmin && !Elevation.IsAdmin) return (false, "This startup app is set for all users; changing it needs administrator mode.");
                return await StartupService.SetEnabledAsync(item, c.Undo == UndoKind.StartupEnable);
            case UndoKind.ServiceStartType:
                var svc = WinServices.List().FirstOrDefault(s => s.Name == c.Target);
                if (svc is null) return (false, "That service isn't installed any more.");
                if (svc.Safety == SvcSafety.Protected) return (false, "This is a core Windows or security service, which VYTRIX never changes.");
                if (!Elevation.IsAdmin) return (false, "Changing a service needs administrator mode.");
                return await WinServices.SetStartTypeAsync(svc, c.Value!);
            case UndoKind.PowerPlan:
                var plan = PowerService.List().FirstOrDefault(p => p.Name == c.Target);
                return plan is null ? (false, $"The \"{c.Target}\" power plan no longer exists.") : PowerService.SetActive(plan, "Switched back from Time Machine");
            default: return (false, "VYTRIX can't undo this one itself.");
        }
    }

    private static void Try(Action a) { try { a(); } catch (Exception ex) { Log.Info("timemachine", $"Part of the snapshot was skipped: {ex.GetType().Name}"); } }
}

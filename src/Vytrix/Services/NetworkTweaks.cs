using System.Text.RegularExpressions;
using Microsoft.Win32;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>A physical network adapter's driver key (Wi-Fi or Ethernet), read from the network class in the registry.</summary>
internal sealed record NetAdapterKey(string KeyPath, string Guid, string Name, int IfType)
{
    public bool Wired => IfType == 6;
    public bool Wireless => IfType == 71;
}

internal static class NetAdapterKeys
{
    public const string ClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    /// <summary>Physical Ethernet and Wi-Fi adapters (NCF_PHYSICAL), excluding Bluetooth and virtual ones.</summary>
    public static List<NetAdapterKey> Physical()
    {
        var list = new List<NetAdapterKey>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(ClassPath);
            if (root is null) return list;
            foreach (var sub in root.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\d{4}$")))
            {
                try
                {
                    using var k = root.OpenSubKey(sub);
                    if (k is null) continue;
                    int characteristics = ToInt(k.GetValue("Characteristics"));
                    int ifType = ToInt(k.GetValue("*IfType"));
                    string name = k.GetValue("DriverDesc") as string ?? "";
                    string guid = k.GetValue("NetCfgInstanceId") as string ?? "";
                    if ((characteristics & 0x4) == 0 || ifType is not (6 or 71) || guid.Length == 0) continue;
                    if (Regex.IsMatch(name, "Bluetooth|Virtual|Hyper-V|VPN|TAP-|Wi-Fi Direct|Loopback", RegexOptions.IgnoreCase)) continue;
                    list.Add(new NetAdapterKey($@"{ClassPath}\{sub}", guid, name, ifType));
                }
                catch { /* a key we can't read is skipped */ }
            }
        }
        catch (Exception ex) { Log.Info("network", $"Adapter enumeration failed: {ex.GetType().Name}"); }
        return list;
    }

    /// <summary>The existing value's registry kind, so a write keeps the driver's own type (most advanced properties are strings).</summary>
    public static RegistryValueKind? KindOf(string keyPath, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(keyPath);
            return k?.GetValue(name) is null ? null : k.GetValueKind(name);
        }
        catch { return null; }
    }

    private static int ToInt(object? v) => v switch { int i => i, string s when int.TryParse(s, out var n) => n, _ => 0 };
}

/// <summary>Cached reads of `netsh int tcp show global` (10 minutes), so the Overview's once-a-minute state refresh doesn't start netsh each time.</summary>
internal static class TcpGlobals
{
    private static (DateTime At, string Text)? _cache;
    private static readonly object Gate = new();

    public static string Read(bool fresh = false)
    {
        lock (Gate)
        {
            // TCP globals rarely change, and VYTRIX invalidates this itself after changing them.
            if (!fresh && _cache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(10)) return c.Text;
            string text = "";
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(SysCmd.SystemExe("netsh.exe"), "int tcp show global")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = System.Diagnostics.Process.Start(psi)!;
                text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
            }
            catch (Exception ex) { Log.Info("network", $"netsh failed: {ex.GetType().Name}"); }
            _cache = (DateTime.UtcNow, text);
            return text;
        }
    }

    public static string? Value(string label) =>
        Regex.Match(Read(), label + @"\s*:\s*([\w-]+)", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    public static void Invalidate() { lock (Gate) _cache = null; }
}

public static partial class TweakCatalog
{
    private static List<Tweak> BuildNetwork()
    {
        var adapters = NetAdapterKeys.Physical();
        var wired = adapters.Where(a => a.Wired).ToList();

        // One op per adapter that has the setting, written with the driver's own value type.
        List<RegOp> AdapterOps(IEnumerable<NetAdapterKey> which, string keyword, string value) =>
            which.Select(a => (a, kind: NetAdapterKeys.KindOf(a.KeyPath, keyword))).Where(x => x.kind is not null)
                .Select(x => x.kind == RegistryValueKind.DWord
                    ? RegOp.DWord(Hive.HKLM, x.a.KeyPath, keyword, int.Parse(value), null)
                    : RegOp.Str(Hive.HKLM, x.a.KeyPath, keyword, value, null)).ToList();
        string Names(IEnumerable<NetAdapterKey> which) => which.Any() ? string.Join(", ", which.Select(a => a.Name)) : "none found";

        var eee = AdapterOps(wired, "*EEE", "0");
        var intMod = AdapterOps(wired, "*InterruptModeration", "0");
        var power = adapters.Select(a => RegOp.DWord(Hive.HKLM, a.KeyPath, "PnPCapabilities", 24, null)).ToList();
        var netbios = adapters.Select(a => RegOp.DWord(Hive.HKLM, $@"SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_{a.Guid}", "NetbiosOptions", 2, 0)).ToList();

        return
        [
            new()
            {
                Id = "net.adapterpower", Name = "Don't let Windows turn off network adapters to save power", Category = TweakCategory.Network,
                Description = "Stops Windows switching your Ethernet and Wi-Fi adapters off when it thinks they're idle.",
                ExpectedEffect = "Fixes connections that drop, or take a few seconds to come back, after the PC has been idle or woken from sleep. Slightly higher power use; Wake-on-LAN stops working.",
                Explanation = $"Same as Device Manager → your adapter → Power Management → untick \"Allow the computer to turn off this device to save power\", for each physical adapter ({Names(adapters)}). Microsoft documents PnPCapabilities = 24 for this.",
                RequiresAdmin = true, AppliesAfter = "Restart", Risk = Risk.Low,
                Ops = power,
                SupportCheck = () => adapters.Count == 0 ? "No physical Ethernet or Wi-Fi adapter was found." : null,
            },
            new()
            {
                Id = "net.eee", Name = "Turn off Energy-Efficient Ethernet", Category = TweakCategory.Network,
                Description = "Your wired adapter stops dropping into low-power mode between packets.",
                ExpectedEffect = "Fixes random disconnects and short lag spikes some adapters and switches have with it on. Intel I225/I226 adapters are known for this. Uses a watt or so more.",
                Explanation = $"Sets the standard driver setting *EEE (Device Manager → adapter → Advanced → Energy Efficient Ethernet) to Off on: {Names(wired.Where(w => eee.Any(o => o.Path == w.KeyPath)))}. Only adapters whose driver offers it are changed.",
                RequiresAdmin = true, AppliesAfter = "Restart", Risk = Risk.Low,
                Ops = eee,
                SupportCheck = () => eee.Count == 0 ? "No wired adapter on this PC offers Energy-Efficient Ethernet." : null,
            },
            new()
            {
                Id = "net.intmod", Name = "Turn off interrupt moderation on wired adapters", Category = TweakCategory.Network,
                Description = "Your wired adapter signals the CPU for every packet instead of batching them.",
                ExpectedEffect = "Packets reach your game a few dozen microseconds sooner. That's far below anything you can feel, and it costs more CPU at high download speeds. Only worth it for the last bit of latency.",
                Explanation = $"Sets the standard driver setting *InterruptModeration (Device Manager → adapter → Advanced → Interrupt Moderation) to Disabled on: {Names(wired.Where(w => intMod.Any(o => o.Path == w.KeyPath)))}.",
                RequiresAdmin = true, AppliesAfter = "Restart", Risk = Risk.Advanced,
                Ops = intMod,
                SupportCheck = () => intMod.Count == 0 ? "No wired adapter on this PC offers interrupt moderation." : null,
            },
            new()
            {
                Id = "net.netbios", Name = "Turn off NetBIOS over TCP/IP", Category = TweakCategory.Network,
                Description = "Your adapters stop using the old NetBIOS protocol for names and file sharing.",
                ExpectedEffect = "Less broadcast chatter and a smaller attack surface on public networks. Very old devices that only speak NetBIOS (some NAS boxes and printers) can't find this PC by name.",
                Explanation = $"Same as adapter → Internet Protocol Version 4 → Properties → Advanced → WINS → \"Disable NetBIOS over TCP/IP\", for: {Names(adapters)}. Modern Windows file sharing works without it.",
                RequiresAdmin = true, AppliesAfter = "Reconnect or restart", Risk = Risk.Moderate,
                Ops = netbios,
                SupportCheck = () => adapters.Count == 0 ? "No physical Ethernet or Wi-Fi adapter was found." : null,
            },
            new()
            {
                Id = "net.preferipv4", Name = "Prefer IPv4 over IPv6", Category = TweakCategory.Network,
                Description = "When a server has both, Windows connects over IPv4 first. IPv6 stays on.",
                ExpectedEffect = "Can fix slow first connections and higher ping on networks where the IPv6 route is worse than IPv4. Changes nothing on IPv4-only networks.",
                Explanation = "Sets DisabledComponents = 0x20, which Microsoft documents as \"prefer IPv4 over IPv6 in prefix policies\". It doesn't disable IPv6; Microsoft advises against disabling it completely.",
                RequiresAdmin = true, AppliesAfter = "Restart", Risk = Risk.Advanced,
                Ops = [RegOp.DWord(Hive.HKLM, @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters", "DisabledComponents", 0x20, null)],
            },
            new()
            {
                Id = "net.doh", Name = "Use encrypted DNS when your DNS server supports it", Category = TweakCategory.Network,
                Description = "Windows encrypts DNS lookups (DNS over HTTPS) whenever your DNS server is one it knows supports it.",
                ExpectedEffect = "Your network and ISP can't read or tamper with the sites you look up. Only works with servers like Cloudflare, Google or Quad9 (set them on the Network page); otherwise nothing changes.",
                Explanation = "Sets the documented policy \"Configure DNS over HTTPS (DoH) name resolution\" to Allow DoH (DoHPolicy = 2). Windows falls back to normal DNS if encrypted DNS isn't available, so nothing breaks.",
                RequiresAdmin = true, MinBuild = 22000, Compatibility = "Windows 11 only.",
                Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "DoHPolicy", 2, null)],
            },
            new()
            {
                Id = "net.autotuning", Name = "Make sure TCP receive window auto-tuning is on", Category = TweakCategory.Network,
                Description = "Restores Windows' default \"normal\" auto-tuning if something turned it down or off.",
                ExpectedEffect = "Fixes downloads stuck far below your connection's speed, a common side effect of old \"internet optimizer\" tweaks. If it's already normal (Windows' default), nothing changes.",
                Explanation = "Runs netsh int tcp set global autotuninglevel=normal, Windows' default. Auto-tuning grows the TCP receive window so fast connections can reach full speed. Turning this off restores the level that was there before.",
                RequiresAdmin = true, Compatibility = "Windows 10 and Windows 11.",
                ChangesText = "netsh int tcp set global autotuninglevel=normal (the previous level is recorded and restored)",
                CustomState = () => TcpGlobals.Value("Auto-Tuning Level") is { } v ? v == "normal" : null,
                CustomApply = () => SetTcpGlobal("net.autotuning", "autotuninglevel", "Auto-Tuning Level", "normal"),
                CustomRevert = () => RevertTcpGlobal("net.autotuning", "autotuninglevel"),
            },
            new()
            {
                Id = "net.rss", Name = "Make sure Receive-Side Scaling is on", Category = TweakCategory.Network,
                Description = "Restores Windows' default of spreading network work across CPU cores.",
                ExpectedEffect = "Without it, all network processing lands on one core, which can bottleneck fast downloads and add latency under load. If it's already on (Windows' default), nothing changes.",
                Explanation = "Runs netsh int tcp set global rss=enabled, Windows' default. Turning this off restores the previous state.",
                RequiresAdmin = true, Compatibility = "Windows 10 and Windows 11.",
                ChangesText = "netsh int tcp set global rss=enabled (the previous state is recorded and restored)",
                CustomState = () => TcpGlobals.Value("Receive-Side Scaling State") is { } v ? v == "enabled" : null,
                CustomApply = () => SetTcpGlobal("net.rss", "rss", "Receive-Side Scaling State", "enabled"),
                CustomRevert = () => RevertTcpGlobal("net.rss", "rss"),
            },
        ];
    }

    private static readonly string[] AllowedTcpValues = ["normal", "disabled", "highlyrestricted", "restricted", "experimental", "enabled"];

    /// <summary>Sets a netsh TCP global, journaling the previous value so turning the tweak off restores it.</summary>
    private static async Task<(bool, string)> SetTcpGlobal(string id, string setting, string label, string value)
    {
        var before = TcpGlobals.Value(label);
        var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("netsh.exe"), ["int", "tcp", "set", "global", $"{setting}={value}"], 15_000);
        TcpGlobals.Invalidate();
        if (code != 0) return (false, $"Windows refused the change: {output}");
        if (before is not null && before != value)
            Journal.Add(new ChangeRecord
            {
                Kind = ChangeKind.Tweak, Target = id + ":raw", Reversible = false,
                Title = $"TCP {setting}: {before} → {value}", Detail = "Previous value recorded; turning the tweak off restores it.",
                Extra = { ["previous"] = before },
            });
        return (true, $"TCP {setting} set to {value}.");
    }

    private static async Task<(bool, string)> RevertTcpGlobal(string id, string setting)
    {
        var rec = Journal.All.FirstOrDefault(r => r.Target == id + ":raw" && !r.RolledBack);
        var previous = rec?.Extra.GetValueOrDefault("previous");
        if (previous is null || !AllowedTcpValues.Contains(previous))
            return (true, "It was already at Windows' default before VYTRIX, so there's nothing to restore.");
        var (code, output) = await SysCmd.RunAsync(SysCmd.SystemExe("netsh.exe"), ["int", "tcp", "set", "global", $"{setting}={previous}"], 15_000);
        TcpGlobals.Invalidate();
        if (code != 0) return (false, $"Windows refused the change: {output}");
        Journal.MarkRolledBack(rec!);
        return (true, $"TCP {setting} restored to {previous}.");
    }
}

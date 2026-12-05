using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>A PCI device and how it signals the CPU: shared line interrupts (old) or message-signaled interrupts (MSI/MSI-X).</summary>
public sealed record IrqDevice(string InstanceId, string Name, string Class, int Interrupts, bool UsesMsiNow, int? MsiSetting, bool ChangedByVytrix, string? CantChange)
{
    public bool CanChange => CantChange is null;

    /// <summary>MSI is set but the device still uses a line interrupt: either a restart is pending or the device can't do MSI.</summary>
    public bool Pending => MsiSetting == 1 && !UsesMsiNow;

    public string ModeText => UsesMsiNow
        ? Interrupts > 1 ? $"MSI mode, {Interrupts} interrupt messages" : "MSI mode"
        : "Line-based (shared IRQ)";

    public string ClassText => Class switch
    {
        "Display" => "Graphics card",
        "Net" => "Network adapter",
        "USB" => "USB controller",
        "MEDIA" => "Audio",
        "SCSIAdapter" or "HDC" => "Storage controller",
        _ => Class,
    };
}

/// <summary>
/// Interrupt Tuner: shows whether each graphics, network, USB, audio and storage controller uses message-signaled
/// interrupts (MSI), and can switch the first four to MSI mode. MSI avoids shared interrupt lines, which can lower
/// DPC latency on devices whose driver still defaults to line interrupts. Most modern drivers already use MSI.
/// The change is the documented MSISupported value under the device's Interrupt Management key; it is journaled
/// and undone from here or the Restore Center, and takes effect after a restart.
/// </summary>
public static class InterruptTuner
{
    public const string MsiKey = @"Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
    private static readonly string[] Classes = ["Display", "Net", "USB", "MEDIA", "SCSIAdapter", "HDC"];

    public static string KeyPath(string instanceId) => $@"SYSTEM\CurrentControlSet\Enum\{instanceId}\{MsiKey}";
    public static string JournalTarget(string instanceId) => "msi:" + instanceId;

    /// <summary>Windows reports message-signaled interrupts with IRQ numbers counted down from 0xFFFFFFFF; line interrupts are small numbers.</summary>
    public static bool IsMessageSignaled(long irq) => irq >= 0x80000000L;

    /// <summary>Parses a Win32_PnPAllocatedResource row: the IRQ number and the device instance id it belongs to.</summary>
    public static (long Irq, string DeviceId)? ParseAllocation(string antecedent, string dependent)
    {
        var irq = Regex.Match(antecedent, @"Win32_IRQResource\.IRQNumber=(\d+)");
        var dev = Regex.Match(dependent, "DeviceID=\"(.*)\"\\s*$");
        if (!irq.Success || !dev.Success) return null;
        return (long.Parse(irq.Groups[1].Value), dev.Groups[1].Value.Replace(@"\\", @"\"));
    }

    public static List<IrqDevice> List()
    {
        var irqs = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var res = new ManagementObjectSearcher(@"root\cimv2", "SELECT Antecedent, Dependent FROM Win32_PnPAllocatedResource");
            foreach (ManagementObject mo in res.Get())
                using (mo)
                    if (ParseAllocation(mo["Antecedent"]?.ToString() ?? "", mo["Dependent"]?.ToString() ?? "") is { } a)
                    {
                        if (!irqs.TryGetValue(a.DeviceId, out var l)) irqs[a.DeviceId] = l = [];
                        l.Add(a.Irq);
                    }
        }
        catch (Exception ex) { Log.Info("interrupts", $"Resource query failed: {ex.GetType().Name}"); }

        var list = new List<IrqDevice>();
        try
        {
            using var dev = new ManagementObjectSearcher(@"root\cimv2", "SELECT DeviceID, Name, PNPClass FROM Win32_PnPEntity WHERE DeviceID LIKE 'PCI%'");
            foreach (ManagementObject mo in dev.Get())
                using (mo)
                {
                    string id = mo["DeviceID"]?.ToString() ?? "", cls = mo["PNPClass"]?.ToString() ?? "";
                    if (!Classes.Contains(cls) || !irqs.TryGetValue(id, out var mine) || mine.Count == 0) continue;
                    int? setting = Reg.Read(Hive.HKLM, KeyPath(id), "MSISupported") is int v ? v : null;
                    string? why = cls is "SCSIAdapter" or "HDC"
                        ? "Storage controllers are left alone: a wrong interrupt setting on the drive Windows starts from can stop it booting. NVMe drives use MSI-X by default anyway."
                        : null;
                    list.Add(new IrqDevice(id, mo["Name"]?.ToString() ?? id, cls, mine.Count, mine.All(IsMessageSignaled), setting,
                        Journal.ActiveFor(ChangeKind.Tweak, JournalTarget(id)) is not null, why));
                }
        }
        catch (Exception ex) { Log.Info("interrupts", $"Device query failed: {ex.GetType().Name}"); }
        return [.. list.OrderBy(d => Array.IndexOf(Classes, d.Class)).ThenBy(d => d.Name)];
    }

    /// <summary>Sets MSISupported = 1 for a device, journaled with the previous state so it can be undone exactly.</summary>
    public static Task<(bool, string)> EnableAsync(IrqDevice d) => Task.Run<(bool, string)>(() =>
    {
        if (!d.CanChange) return (false, d.CantChange!);
        if (!Elevation.IsAdmin) return (false, "Changing interrupt settings needs administrator mode.");
        try
        {
            var path = KeyPath(d.InstanceId);
            var snap = Reg.Capture(Hive.HKLM, path, "MSISupported");
            Reg.Write(Hive.HKLM, path, "MSISupported", 1, RegistryValueKind.DWord);
            Journal.Add(new ChangeRecord
            {
                Kind = ChangeKind.Tweak, Target = JournalTarget(d.InstanceId), Title = $"MSI mode on: {d.Name}",
                Detail = $@"HKLM\{path}\MSISupported = 1. Takes effect after a restart.", Snapshots = [snap],
            });
            Log.Change("interrupts", $"MSI mode on for {d.Name} ({d.InstanceId}).");
            return (true, $"MSI mode is set for {d.Name}. Restart your PC to use it.");
        }
        catch (UnauthorizedAccessException) { return (false, "Windows denied access to this device's settings."); }
        catch (Exception ex) { Log.Error("interrupts", "Enable MSI failed", ex); return (false, ex.Message); }
    });

    /// <summary>Restores what was there before VYTRIX changed it.</summary>
    public static async Task<(bool, string)> UndoAsync(IrqDevice d)
    {
        var rec = Journal.ActiveFor(ChangeKind.Tweak, JournalTarget(d.InstanceId));
        if (rec is null) return (false, "VYTRIX didn't change this device, so there's nothing to undo here.");
        var r = await TweakEngine.RollbackRecordAsync(rec);
        return r.Ok ? (true, $"{d.Name} is back to its previous interrupt setting. Restart your PC to use it.") : r;
    }
}

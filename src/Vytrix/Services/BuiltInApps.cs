using System.Text.Json;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>A preinstalled Store app that's safe to remove, and whether it's installed for this user.</summary>
public sealed record BuiltInApp(string Name, string Label, string Note, string FullName, string FamilyName);

/// <summary>
/// Removes apps that come with Windows but that many people never use (Clipchamp, News, Solitaire and so on), for the
/// current user only. Only apps on a reviewed list are offered; the Store, Xbox apps, frameworks and everyday tools
/// (Photos, Calculator, Notepad, Terminal, Snipping Tool) are never listed. Every removed app can be reinstalled from
/// the Microsoft Store.
/// </summary>
public static class BuiltInApps
{
    public static readonly (string Name, string Label, string Note)[] Removable =
    [
        ("Clipchamp.Clipchamp", "Clipchamp", "Video editor."),
        ("Microsoft.BingNews", "News", "News feed app."),
        ("Microsoft.BingWeather", "Weather", "Weather app. The taskbar weather comes from Widgets, not this app."),
        ("Microsoft.BingSearch", "Bing Search", "Bing search app."),
        ("Microsoft.GetHelp", "Get Help", "Microsoft support chat. Some troubleshooters in Settings open it."),
        ("Microsoft.Getstarted", "Tips", "Windows tips and tutorials."),
        ("Microsoft.MicrosoftSolitaireCollection", "Solitaire & Casual Games", "Card games with ads."),
        ("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office)", "A launcher for Office web apps. Installed Office apps aren't affected."),
        ("Microsoft.People", "People", "Contacts app."),
        ("Microsoft.PowerAutomateDesktop", "Power Automate", "Desktop automation tool."),
        ("Microsoft.Todos", "Microsoft To Do", "Task list app."),
        ("Microsoft.WindowsFeedbackHub", "Feedback Hub", "Sends feedback to Microsoft."),
        ("Microsoft.WindowsMaps", "Maps", "Offline maps app."),
        ("Microsoft.549981C3F5F10", "Cortana", "The retired Cortana assistant."),
        ("Microsoft.YourPhone", "Phone Link", "Connects an Android phone or iPhone. Remove it only if you don't use it."),
        ("Microsoft.OutlookForWindows", "Outlook (new)", "Mail and calendar. Remove it only if you use another mail app."),
        ("MSTeams", "Microsoft Teams", "Chat and meetings. Remove it only if you don't use Teams."),
        ("Microsoft.ZuneVideo", "Movies & TV", "Video player and store."),
        ("Microsoft.MixedReality.Portal", "Mixed Reality Portal", "For Windows Mixed Reality headsets, which Microsoft has retired."),
        ("Microsoft.SkypeApp", "Skype", "Retired by Microsoft in 2025."),
        ("Microsoft.Windows.DevHome", "Dev Home", "Developer dashboard, retired by Microsoft."),
        ("Microsoft.Copilot", "Copilot", "Microsoft's AI chat app."),
        ("MicrosoftCorporationII.QuickAssist", "Quick Assist", "Lets someone control your PC remotely. Scammers often ask people to open it; remove it if you never use it."),
    ];

    private static string PowerShellExe => SysCmd.SystemExe(@"WindowsPowerShell\v1.0\powershell.exe");

    /// <summary>The removable apps installed for this user.</summary>
    public static async Task<List<BuiltInApp>> ListAsync()
    {
        var names = string.Join(",", Removable.Select(r => $"'{r.Name}'"));
        var (code, output) = await SysCmd.RunAsync(PowerShellExe,
            ["-NoProfile", "-NonInteractive", "-Command", $"$n=@({names}); @(Get-AppxPackage | Where-Object {{ $n -contains $_.Name -and -not $_.NonRemovable }} | Select-Object Name,PackageFullName,PackageFamilyName) | ConvertTo-Json -Compress"], 60_000);
        if (code != 0) throw new InvalidOperationException(output.Length > 0 ? output : "Windows didn't list the installed apps.");
        return Parse(output);
    }

    public static List<BuiltInApp> Parse(string json)
    {
        var list = new List<BuiltInApp>();
        json = json.Trim();
        if (json.Length == 0) return list;
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
        foreach (var e in items)
        {
            var name = e.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
            var known = Removable.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (known.Name is null) continue;
            if (list.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new(known.Name, known.Label, known.Note, e.GetProperty("PackageFullName").GetString() ?? "", e.GetProperty("PackageFamilyName").GetString() ?? ""));
        }
        return list.OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Removes one app for the current user, through Windows' own Remove-AppxPackage.</summary>
    public static async Task<(bool, string)> RemoveAsync(BuiltInApp app)
    {
        if (!Removable.Any(r => r.Name == app.Name)) return (false, "That app isn't on VYTRIX's list of safe removals.");
        if (app.FullName.Length == 0 || app.FullName.IndexOfAny(['\'', '"', '`', ';', '$']) >= 0) return (false, "Unexpected package name.");
        var (code, output) = await SysCmd.RunAsync(PowerShellExe, ["-NoProfile", "-NonInteractive", "-Command", $"Remove-AppxPackage -Package '{app.FullName}'"], 120_000);
        if (code != 0) return (false, $"Windows couldn't remove {app.Label}: {output}");
        Journal.Add(new ChangeRecord
        {
            Kind = ChangeKind.AppRemoval, Target = app.Name, Reversible = false,
            Title = $"Removed built-in app: {app.Label}",
            Detail = "Reinstall it any time from the Microsoft Store (Apps & services → Built-in apps lists it with a button).",
            Extra = { ["family"] = app.FamilyName, ["label"] = app.Label },
        });
        return (true, $"Removed {app.Label}.");
    }

    /// <summary>Apps VYTRIX removed that aren't installed again, with their Store family name for reinstalling.</summary>
    public static List<(string Label, string Family, DateTime When)> Removed(IEnumerable<BuiltInApp> installed)
    {
        var have = installed.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Journal.All.Where(r => r.Kind == ChangeKind.AppRemoval && !have.Contains(r.Target))
            .GroupBy(r => r.Target).Select(g => g.First())
            .Select(r => (r.Extra.GetValueOrDefault("label") ?? r.Target, r.Extra.GetValueOrDefault("family") ?? "", r.Time))
            .Where(x => x.Item2.Length > 0).ToList();
    }

    public static string StoreLink(string family) => $"ms-windows-store://pdp/?PFN={Uri.EscapeDataString(family)}";
}

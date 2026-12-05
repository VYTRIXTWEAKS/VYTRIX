using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>A popular game VYTRIX knows how to find and start through its own launcher.</summary>
public sealed record GamePreset(string Id, string Name, string GameProcess, string Launcher, string AntiCheat);

/// <summary>Where a preset game is installed and how to start it: a launcher exe with arguments, or a URI the launcher handles.</summary>
public sealed record PresetInstall(bool Installed, string? Exe, string Args, string? Uri, string Where);

/// <summary>
/// Fortnite (Epic Games Launcher), Roblox and VALORANT (Riot Client). These games start through their launchers,
/// which start the real game process later, so VYTRIX starts the launcher the documented way and then follows
/// the game process itself. Nothing is changed in the games or launchers.
/// </summary>
public static class GamePresets
{
    public static readonly GamePreset[] All =
    [
        new("fortnite", "Fortnite", "FortniteClient-Win64-Shipping.exe", "Epic Games Launcher", "Easy Anti-Cheat and BattlEye"),
        new("roblox", "Roblox", "RobloxPlayerBeta.exe", "the Roblox website", "Hyperion"),
        new("valorant", "VALORANT", "VALORANT-Win64-Shipping.exe", "Riot Client", "Riot Vanguard"),
    ];

    public static GamePreset? ById(string? id) => All.FirstOrDefault(p => p.Id == id);

    internal static string EpicManifests = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
    internal static string RiotInstalls = @"C:\ProgramData\Riot Games\RiotClientInstalls.json";
    internal static string RiotMetadata = @"C:\ProgramData\Riot Games\Metadata";

    public static PresetInstall Detect(GamePreset p)
    {
        try
        {
            return p.Id switch
            {
                "fortnite" => Epic("Fortnite") ?? NotFound("Fortnite isn't installed through the Epic Games Launcher on this PC."),
                "valorant" => Riot() ?? Epic("VALORANT") ?? NotFound("VALORANT isn't installed through the Riot Client on this PC."),
                "roblox" => Roblox(),
                _ => NotFound("Unknown game."),
            };
        }
        catch (Exception ex)
        {
            Log.Info("games", $"Couldn't look for {p.Name}: {ex.GetType().Name}");
            return NotFound($"VYTRIX couldn't check whether {p.Name} is installed.");
        }
    }

    private static PresetInstall NotFound(string why) => new(false, null, "", null, why);

    /// <summary>The Epic launcher URI for a game, built from its install manifest (namespace:item:app), or null.</summary>
    public static string? EpicUri(string manifestJson, string displayName)
    {
        using var doc = JsonDocument.Parse(manifestJson);
        var r = doc.RootElement;
        string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        if (!S("DisplayName").Equals(displayName, StringComparison.OrdinalIgnoreCase)) return null;
        string ns = S("CatalogNamespace"), item = S("CatalogItemId"), app = S("AppName");
        if (ns.Length == 0 || item.Length == 0 || app.Length == 0) return null;
        return $"com.epicgames.launcher://apps/{Uri.EscapeDataString(ns)}%3A{Uri.EscapeDataString(item)}%3A{Uri.EscapeDataString(app)}?action=launch&silent=true";
    }

    private static PresetInstall? Epic(string displayName)
    {
        if (!Directory.Exists(EpicManifests)) return null;
        foreach (var file in Directory.EnumerateFiles(EpicManifests, "*.item"))
        {
            string json;
            try { json = File.ReadAllText(file); } catch { continue; }
            string? uri;
            try { uri = EpicUri(json, displayName); } catch (JsonException) { continue; }
            if (uri is null) continue;
            using var doc = JsonDocument.Parse(json);
            var where = doc.RootElement.TryGetProperty("InstallLocation", out var w) ? w.GetString() ?? "" : "";
            if (where.Length > 0 && !Directory.Exists(where)) continue;
            return new(true, null, "", uri, $"Epic Games Launcher ({where})");
        }
        return null;
    }

    /// <summary>The Riot Client from RiotClientInstalls.json, when VALORANT's live install metadata exists.</summary>
    public static string? RiotClientFrom(string installsJson)
    {
        using var doc = JsonDocument.Parse(installsJson);
        foreach (var key in new[] { "rc_default", "rc_live" })
            if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
                return s.Replace('/', '\\');
        return null;
    }

    private static PresetInstall? Riot()
    {
        if (!File.Exists(RiotInstalls) || !Directory.Exists(Path.Combine(RiotMetadata, "valorant.live"))) return null;
        var client = RiotClientFrom(File.ReadAllText(RiotInstalls));
        if (client is null || !File.Exists(client)) return null;
        return new(true, client, "--launch-product=valorant --launch-patchline=live", null, "Riot Client");
    }

    /// <summary>
    /// Roblox games are picked on the Roblox website, which starts the player through the roblox-player link
    /// (Roblox's own player or a launcher like Bloxstrap). VYTRIX opens the website and applies the profile
    /// when the player starts.
    /// </summary>
    private static PresetInstall Roblox()
    {
        using var k = Registry.ClassesRoot.OpenSubKey(@"roblox-player\shell\open\command");
        var cmd = k?.GetValue(null) as string;
        if (string.IsNullOrWhiteSpace(cmd)) return NotFound("Roblox isn't installed on this PC (no Roblox player is registered).");
        var handler = cmd.Trim().StartsWith('"') ? cmd.Trim().Split('"')[1] : cmd.Split(' ')[0];
        return new(true, null, "", "https://www.roblox.com/home", $"Roblox player ({Path.GetFileNameWithoutExtension(handler)})");
    }
}

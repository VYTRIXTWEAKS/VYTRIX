using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>One recommended in-game setting: what it is now, what VYTRIX suggests, and the file edits that apply it.</summary>
public sealed record GameSettingRow(string Id, string Label, string Current, string Recommended, string Why, bool NeedsChange, IReadOnlyList<(string Section, string Key, string Value)> Edits);

/// <summary>A game whose own settings file VYTRIX can read and tune.</summary>
public sealed record GameConfig(string Id, string Name, string FilePath, string[] Processes, IReadOnlyList<GameSettingRow> Rows)
{
    public bool Running => Processes.Any(p => Process.GetProcessesByName(p).Length > 0);
}

/// <summary>
/// Game settings optimizer: reads a game's own settings file and recommends the settings that cost the most FPS
/// or add input lag. It backs the file up before changing anything; undo restores the backup.
/// </summary>
public static class GameSettings
{
    public static string FortnitePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FortniteGame\Saved\Config\WindowsClient\GameUserSettings.ini");
    public static string RobloxPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Roblox\GlobalBasicSettings_13.xml");

    /// <summary>The frame rate limits Fortnite's menu offers (0 = unlimited).</summary>
    public static readonly int[] FortniteLimits = [30, 45, 60, 90, 120, 144, 160, 165, 180, 200, 240, 360];
    public static readonly int[] RobloxCaps = [30, 60, 144, 240];

    /// <summary>Every supported game that's installed (its settings file exists).</summary>
    public static List<GameConfig> Detect()
    {
        var list = new List<GameConfig>();
        int hz = MonitorHz();
        bool nvidia = SystemInfo.Gpus.Any(g => g.IsSoftware == 0 && g.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
        try { if (File.Exists(FortnitePath)) list.Add(new("fortnite", "Fortnite", FortnitePath, ["FortniteClient-Win64-Shipping"], FortniteRows(File.ReadAllText(FortnitePath), hz, nvidia))); }
        catch (Exception ex) { Log.Info("games", $"Fortnite settings unreadable: {ex.Message}"); }
        try { if (File.Exists(RobloxPath)) list.Add(new("roblox", "Roblox", RobloxPath, ["RobloxPlayerBeta"], RobloxRows(File.ReadAllText(RobloxPath), hz))); }
        catch (Exception ex) { Log.Info("games", $"Roblox settings unreadable: {ex.Message}"); }
        return list;
    }

    public static int MonitorHz()
    {
        try
        {
            var d = Advisor.Displays();
            var p = d.FirstOrDefault(x => x.Primary);
            if (p == default && d.Count > 0) p = d[0];
            return Math.Max(p.MaxHz, p.Hz);
        }
        catch (Exception) { return 60; }
    }

    // ───────────────────────── Fortnite

    private const string FortUser = "/Script/FortniteGame.FortGameUserSettings";

    public static List<GameSettingRow> FortniteRows(string ini, int monitorHz, bool nvidia)
    {
        string? Get(string section, string key) => IniGet(ini, section, key);
        var rows = new List<GameSettingRow>();

        var level = Get("D3DRHIPreference", "PreferredFeatureLevel") ?? "";
        bool perf = level.Equals("es31", StringComparison.OrdinalIgnoreCase);
        rows.Add(new("fn.rendermode", "Rendering mode", perf ? "Performance" : level.Length > 0 ? $"DirectX ({level})" : "DirectX (default)", "Performance",
            "Epic's lightweight renderer for competitive play. It gives much higher and steadier FPS than DirectX 11/12 on most PCs, at plainer visuals. Takes effect next time Fortnite starts.",
            !perf, [("D3DRHIPreference", "PreferredFeatureLevel", "es31")]));

        var mode = Get(FortUser, "FullscreenMode");
        rows.Add(new("fn.fullscreen", "Window mode", mode switch { "0" => "Fullscreen", "1" => "Windowed fullscreen", "2" => "Windowed", _ => "Unknown" }, "Fullscreen",
            "In Fortnite, fullscreen has the lowest input lag of the three window modes.",
            mode != "0", [(FortUser, "FullscreenMode", "0"), (FortUser, "PreferredFullscreenMode", "0")]));

        bool vsync = Get(FortUser, "bUseVSync")?.Equals("True", StringComparison.OrdinalIgnoreCase) == true;
        rows.Add(new("fn.vsync", "V-Sync", vsync ? "On" : "Off", "Off",
            "V-Sync waits for the monitor before showing each frame, which adds noticeable input lag. G-SYNC/FreeSync (if your monitor has it) prevents tearing without that delay.",
            vsync, [(FortUser, "bUseVSync", "False")]));

        bool blur = Get(FortUser, "bMotionBlur")?.Equals("True", StringComparison.OrdinalIgnoreCase) == true;
        rows.Add(new("fn.motionblur", "Motion blur", blur ? "On" : "Off", "Off", "Blurs the screen when you turn, which makes targets harder to see and costs a little FPS.",
            blur, [(FortUser, "bMotionBlur", "False")]));

        double.TryParse(Get(FortUser, "FrameRateLimit") ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out var limit);
        int target = FortniteLimits.FirstOrDefault(l => l >= monitorHz - 1, 0);
        bool lowCap = limit > 0 && limit < monitorHz - 1;
        rows.Add(new("fn.fpscap", "Frame rate limit", limit <= 0 ? "Unlimited" : $"{limit:0} FPS", target == 0 ? "Unlimited" : $"{target} FPS or higher",
            $"Your monitor refreshes {monitorHz} times a second. A cap below that throws away frames it could show.",
            lowCap, [(FortUser, "FrameRateLimit", target == 0 ? "0.000000" : $"{target}.000000")]));

        if (nvidia)
        {
            var reflex = Get(FortUser, "LatencyTweak2");
            rows.Add(new("fn.reflex", "NVIDIA Reflex", reflex switch { "1" => "On", "2" => "On + Boost", "0" => "Off", _ => "Unknown" }, "On",
                "Reflex keeps the CPU from queuing frames ahead of your GPU, cutting input lag noticeably when the GPU is busy, with little or no effect on FPS.",
                reflex == "0", [(FortUser, "LatencyTweak2", "1")]));
        }

        string[] heavy = ["sg.ShadowQuality", "sg.PostProcessQuality", "sg.EffectsQuality", "sg.FoliageQuality", "sg.GlobalIlluminationQuality", "sg.ReflectionQuality"];
        var high = heavy.Where(k => int.TryParse(Get("ScalabilityGroups", k), out var v) && v > 0).ToList();
        rows.Add(new("fn.heavy", "Shadows, effects and post-processing", high.Count == 0 ? "Low" : $"Raised: {string.Join(", ", high.Select(k => k[3..].Replace("Quality", "")))}", "Low",
            "These cost the most FPS and, apart from looks, don't help you see opponents. Shadows in particular can hide players.",
            high.Count > 0, heavy.Select(k => ("ScalabilityGroups", k, "0")).ToList()));

        bool grass = Get(FortUser, "bShowGrass")?.Equals("True", StringComparison.OrdinalIgnoreCase) == true;
        rows.Add(new("fn.grass", "Show grass", grass ? "On" : "Off", "Off", "Grass costs FPS and can hide players lying in it.",
            grass, [(FortUser, "bShowGrass", "False")]));
        return rows;
    }

    // ───────────────────────── Roblox

    public static List<GameSettingRow> RobloxRows(string xml, int monitorHz)
    {
        var rows = new List<GameSettingRow>();
        if (XmlGet(xml, "int", "FramerateCap") is { } capText && int.TryParse(capText, out var cap))
        {
            int target = RobloxCaps.FirstOrDefault(c => c >= monitorHz - 1, RobloxCaps[^1]);
            rows.Add(new("rbx.fpscap", "Maximum frame rate", $"{cap} FPS", $"{target} FPS",
                $"Roblox caps the frame rate at 60 by default. Your monitor refreshes {monitorHz} times a second, so frames above the cap are thrown away.",
                cap > 0 && cap < monitorHz - 1 && cap < target, [("int", "FramerateCap", target.ToString(CultureInfo.InvariantCulture))]));
        }
        return rows;
    }

    // ───────────────────────── Apply and undo

    public static Task<(bool, string)> ApplyAsync(GameConfig g, IEnumerable<GameSettingRow> rows) => Task.Run<(bool, string)>(() =>
    {
        var chosen = rows.Where(r => r.NeedsChange).ToList();
        if (chosen.Count == 0) return (true, "Nothing to change.");
        if (g.Running) return (false, $"Close {g.Name} first: it rewrites its settings file when it exits.");
        try
        {
            if (new FileInfo(g.FilePath).IsReadOnly) return (false, $"{g.Name}'s settings file is read-only (another tool may have locked it). Clear the read-only flag and try again.");
            var backup = Path.Combine(AppPaths.Backups, $"{DateTime.Now:yyyyMMdd-HHmmss}-{g.Id}-{Path.GetFileName(g.FilePath)}");
            File.Copy(g.FilePath, backup, true);
            var text = File.ReadAllText(g.FilePath);
            foreach (var r in chosen)
                foreach (var (section, key, value) in r.Edits)
                    text = g.Id == "roblox" ? XmlSet(text, section, key, value) : IniSet(text, section, key, value);
            File.WriteAllText(g.FilePath, text);
            Journal.Add(new ChangeRecord
            {
                Kind = ChangeKind.GameSettings, Target = g.Id,
                Title = $"{g.Name} settings: {string.Join(", ", chosen.Select(r => $"{r.Label} → {r.Recommended}"))}",
                Detail = "The previous settings file was backed up; undo puts it back.",
                Extra = { ["file"] = g.FilePath, ["backup"] = backup },
                BackupFiles = [backup],
            });
            return (true, $"Updated {chosen.Count} {g.Name} setting{(chosen.Count == 1 ? "" : "s")}. They apply next time you start the game.");
        }
        catch (Exception ex)
        {
            Log.Error("games", $"Couldn't update {g.Name} settings", ex);
            return (false, $"Couldn't update {g.Name}'s settings: {ex.Message}");
        }
    });

    public static Task<(bool, string)> RollbackAsync(ChangeRecord r) => Task.Run<(bool, string)>(() =>
    {
        if (!r.Extra.TryGetValue("file", out var file) || !r.Extra.TryGetValue("backup", out var backup) || !File.Exists(backup))
            return (false, "The backup of the game's settings file is missing.");
        var procs = r.Target switch { "fortnite" => "FortniteClient-Win64-Shipping", "roblox" => "RobloxPlayerBeta", _ => "" };
        if (procs.Length > 0 && Process.GetProcessesByName(procs).Length > 0) return (false, "Close the game first: it rewrites its settings file when it exits.");
        File.Copy(backup, file, true);
        Journal.MarkRolledBack(r);
        Log.Change("rollback", $"Rolled back: {r.Title}");
        return (true, "The game's previous settings are back.");
    });

    // ───────────────────────── Minimal, format-preserving file edits

    public static string? IniGet(string ini, string section, string key)
    {
        bool inSection = false;
        foreach (var raw in ini.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.StartsWith('[')) { inSection = line.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inSection) continue;
            int eq = line.IndexOf('=');
            if (eq > 0 && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return line[(eq + 1)..].Trim();
        }
        return null;
    }

    /// <summary>Sets key=value inside [section], adding the key (or the section) if missing. Other lines are untouched.</summary>
    public static string IniSet(string ini, string section, string key, string value)
    {
        string nl = ini.Contains("\r\n") ? "\r\n" : "\n";
        var lines = ini.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        int start = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            lines.AddRange(["", $"[{section}]", $"{key}={value}", ""]);
            return string.Join(nl, lines);
        }
        int end = lines.FindIndex(start + 1, l => l.TrimStart().StartsWith('['));
        if (end < 0) end = lines.Count;
        for (int i = start + 1; i < end; i++)
        {
            int eq = lines[i].IndexOf('=');
            if (eq > 0 && lines[i][..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { lines[i] = $"{lines[i][..eq]}={value}"; return string.Join(nl, lines); }
        }
        int insert = end;
        while (insert > start + 1 && lines[insert - 1].Trim().Length == 0) insert--;
        lines.Insert(insert, $"{key}={value}");
        return string.Join(nl, lines);
    }

    public static string? XmlGet(string xml, string type, string name) =>
        Regex.Match(xml, $"<{type} name=\"{Regex.Escape(name)}\">([^<]*)</{type}>") is { Success: true } m ? m.Groups[1].Value : null;

    public static string XmlSet(string xml, string type, string name, string value) =>
        Regex.Replace(xml, $"(<{type} name=\"{Regex.Escape(name)}\">)[^<]*(</{type}>)", m => m.Groups[1].Value + value + m.Groups[2].Value);
}

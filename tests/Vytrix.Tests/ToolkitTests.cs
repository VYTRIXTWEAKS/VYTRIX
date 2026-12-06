using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>Tweak Doctor, game settings, Windows Repair, built-in apps and Background Calm.</summary>
public class TweakDoctorTests
{
    [Theory]
    [InlineData(3, 3, true)]     // the classic "disable Spectre and Meltdown" tweak
    [InlineData(1, 3, true)]
    [InlineData(0, 3, false)]    // 0 turns protections ON (an enterprise hardening setting)
    [InlineData(null, null, false)]
    [InlineData(3, null, false)] // without a mask the override does nothing
    public void Spectre_override_is_flagged_only_when_it_turns_protections_off(int? value, int? mask, bool flagged) =>
        Assert.Equal(flagged, TweakDoctor.SpectreFinding(value, mask) is not null);

    [Fact]
    public void Boot_timer_values_are_read_from_bcdedit()
    {
        const string output = """
            Windows Boot Loader
            -------------------
            identifier              {current}
            device                  partition=C:
            useplatformclock        Yes
            disabledynamictick      Yes
            nx                      OptIn
            """;
        var d = TweakDoctor.ParseBcd(output);
        Assert.Equal(2, d.Count);
        Assert.Equal("Yes", d["useplatformclock"]);
        var f = TweakDoctor.BootTimerFinding(d)!;
        Assert.Equal(DoctorLevel.Recommended, f.Level);   // HPET forced: a real FPS cost
        Assert.Null(TweakDoctor.BootTimerFinding(TweakDoctor.ParseBcd("identifier {current}\nnx OptIn")));
    }

    [Fact]
    public void Doctor_never_touches_defender_firewall_or_update()
    {
        string[] off = ["WinDefend", "WdNisSvc", "MpsSvc", "wuauserv", "UsoSvc", "WaaSMedicSvc", "BITS"];
        Assert.DoesNotContain(TweakDoctor.ServiceDefaults, s => off.Contains(s.Name));
    }

    [Fact]
    public async Task Scan_never_throws() => await TweakDoctor.ScanAsync();
}

public class GameSettingsTests
{
    private const string Ini = "[/Script/FortniteGame.FortGameUserSettings]\r\nbUseVSync=True\r\nFullscreenMode=1\r\nFrameRateLimit=60.000000\r\nbMotionBlur=False\r\nLatencyTweak2=0\r\nbShowGrass=True\r\n\r\n[ScalabilityGroups]\r\nsg.ShadowQuality=3\r\nsg.EffectsQuality=0\r\n\r\n[D3DRHIPreference]\r\nPreferredFeatureLevel=sm6\r\n";

    [Fact]
    public void Fortnite_rows_find_what_costs_fps()
    {
        var rows = GameSettings.FortniteRows(Ini, 165, nvidia: true).ToDictionary(r => r.Id);
        Assert.True(rows["fn.rendermode"].NeedsChange);
        Assert.True(rows["fn.vsync"].NeedsChange);
        Assert.True(rows["fn.fullscreen"].NeedsChange);
        Assert.False(rows["fn.motionblur"].NeedsChange);
        Assert.True(rows["fn.fpscap"].NeedsChange);
        Assert.Contains(rows["fn.fpscap"].Edits, e => e.Value == "165.000000");
        Assert.True(rows["fn.reflex"].NeedsChange);
        Assert.True(rows["fn.heavy"].NeedsChange);
        Assert.True(rows["fn.grass"].NeedsChange);
        Assert.DoesNotContain(GameSettings.FortniteRows(Ini, 165, nvidia: false), r => r.Id == "fn.reflex");
    }

    [Fact]
    public void An_unlimited_or_high_cap_is_left_alone()
    {
        var unlimited = GameSettings.IniSet(Ini, "/Script/FortniteGame.FortGameUserSettings", "FrameRateLimit", "0.000000");
        Assert.False(GameSettings.FortniteRows(unlimited, 165, true).Single(r => r.Id == "fn.fpscap").NeedsChange);
        var high = GameSettings.IniSet(Ini, "/Script/FortniteGame.FortGameUserSettings", "FrameRateLimit", "240.000000");
        Assert.False(GameSettings.FortniteRows(high, 180, true).Single(r => r.Id == "fn.fpscap").NeedsChange);
    }

    [Fact]
    public void Ini_edits_change_only_the_key_and_keep_line_endings()
    {
        var s = GameSettings.IniSet(Ini, "ScalabilityGroups", "sg.ShadowQuality", "0");
        Assert.Equal("0", GameSettings.IniGet(s, "ScalabilityGroups", "sg.ShadowQuality"));
        Assert.Equal("True", GameSettings.IniGet(s, "/Script/FortniteGame.FortGameUserSettings", "bUseVSync"));
        Assert.Equal(Ini.Length, s.Length + 0);   // "3" → "0": same length, nothing else touched
        Assert.DoesNotContain("\n\n[", s.Replace("\r\n", "\n").Replace("\n\n[", "|"));
        var added = GameSettings.IniSet(Ini, "ScalabilityGroups", "sg.FoliageQuality", "0");
        Assert.Equal("0", GameSettings.IniGet(added, "ScalabilityGroups", "sg.FoliageQuality"));
        Assert.Contains("\r\nsg.FoliageQuality=0\r\n", added);
        var newSection = GameSettings.IniSet(Ini, "performancemode", "meshquality", "0");
        Assert.Equal("0", GameSettings.IniGet(newSection, "performancemode", "meshquality"));
    }

    [Fact]
    public void Roblox_frame_cap_is_raised_to_the_monitor()
    {
        const string xml = "<Item><Properties><int name=\"FramerateCap\">60</int><bool name=\"Fullscreen\">true</bool></Properties></Item>";
        var row = GameSettings.RobloxRows(xml, 144).Single();
        Assert.True(row.NeedsChange);
        Assert.Equal("144", row.Edits[0].Value);
        Assert.Contains("<int name=\"FramerateCap\">144</int>", GameSettings.XmlSet(xml, "int", "FramerateCap", "144"));
        Assert.False(GameSettings.RobloxRows(xml.Replace(">60<", ">240<"), 180).Single().NeedsChange);
    }

    [Fact]
    public void Detect_never_throws() => GameSettings.Detect();
}

public class RepairAndAppsTests
{
    [Theory]
    [InlineData("Windows Resource Protection did not find any integrity violations.", RepairOutcome.Healthy)]
    [InlineData("Windows Resource Protection found corrupt files and successfully repaired them.", RepairOutcome.Repaired)]
    [InlineData("Windows Resource Protection found corrupt files but was unable to fix some of them.", RepairOutcome.NotRepaired)]
    [InlineData("Windows Resource Protection could not perform the requested operation.", RepairOutcome.Failed)]
    public void Sfc_results_are_explained(string output, RepairOutcome outcome) =>
        Assert.Equal(outcome, SystemRepair.SfcResult(0, output).Outcome);

    [Fact]
    public void Dism_results_are_explained()
    {
        Assert.Equal(RepairOutcome.Healthy, SystemRepair.DismResult(0, "The restore operation completed successfully.").Outcome);
        Assert.Equal(RepairOutcome.Repaired, SystemRepair.DismResult(0, "The component store corruption was repaired.").Outcome);
        Assert.Equal(RepairOutcome.NotRepaired, SystemRepair.DismResult(-2146498529, "Error: 0x800f081f The source files could not be found.").Outcome);
    }

    [Fact]
    public void Only_listed_apps_are_offered_for_removal()
    {
        const string json = """[{"Name":"Clipchamp.Clipchamp","PackageFullName":"Clipchamp.Clipchamp_3.0_x64__yxz","PackageFamilyName":"Clipchamp.Clipchamp_yxz"},{"Name":"Microsoft.WindowsStore","PackageFullName":"Microsoft.WindowsStore_1_x64__8we","PackageFamilyName":"Microsoft.WindowsStore_8we"}]""";
        var apps = BuiltInApps.Parse(json);
        Assert.Single(apps);
        Assert.Equal("Clipchamp", apps[0].Label);
        Assert.Single(BuiltInApps.Parse("""{"Name":"Microsoft.BingNews","PackageFullName":"a","PackageFamilyName":"b"}"""));   // one result is a bare object
        string[] keep = ["Microsoft.WindowsStore", "Microsoft.DesktopAppInstaller", "Microsoft.GamingApp", "Microsoft.XboxGamingOverlay", "Microsoft.Windows.Photos", "Microsoft.WindowsCalculator", "Microsoft.WindowsNotepad", "Microsoft.WindowsTerminal"];
        Assert.DoesNotContain(BuiltInApps.Removable, r => keep.Contains(r.Name));
    }

    [Fact]
    public void Background_calm_never_touches_voice_streaming_or_anti_cheat()
    {
        foreach (var n in new[] { "Discord", "obs64", "audiodg", "explorer", "EasyAntiCheat", "vgc", "BEService", "VYTRIX" })
            Assert.Contains(n, BackgroundCalm.Never);
        Assert.False(new Vytrix.Core.AppSettings().BackgroundCalm);   // opt-in
    }
}

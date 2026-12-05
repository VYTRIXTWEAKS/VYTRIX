using System.Diagnostics;
using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>Pro status rules, the recorder's stutter analysis, driver lookup and game names.</summary>
public class ProToolsTests
{
    [Theory]
    [InlineData("active", null, true)]
    [InlineData("on_trial", null, true)]
    [InlineData("past_due", null, true)]          // Lemon Squeezy is still retrying the payment
    [InlineData("cancelled", 5, true)]            // keeps Pro until the paid period ends
    [InlineData("cancelled", -1, false)]
    [InlineData("expired", null, false)]
    [InlineData("unpaid", null, false)]
    [InlineData("paused", null, false)]
    public void Pro_status_follows_lemon_squeezy(string status, int? endsInDays, bool active) =>
        Assert.Equal(active, new ProStatus(status, null, endsInDays is { } d ? DateTime.UtcNow.AddDays(d) : null, "").Active);

    [Fact]
    public void Pro_tools_are_open_until_the_membership_launches()
    {
        Assert.False(ProConfig.Live);   // no checkout link yet
        Assert.True(Pro.Allowed);
    }

    [Fact]
    public void Process_cpu_sample_includes_this_process()
    {
        var all = ProcessCpu.Sample();
        var me = Process.GetCurrentProcess();
        Assert.True(all.ContainsKey(me.Id));
        Assert.Equal(me.ProcessName, all[me.Id].Name.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), ignoreCase: true);
        Assert.True(all[me.Id].Cpu > 0);
    }

    private static RecSample S(int sec, double cpu, float[] frames, double disk = 1, (string, double)[]? top = null, string[]? started = null) =>
        new(new DateTime(2026, 12, 4, 20, 0, 0).AddSeconds(sec), cpu, 50, 60, disk, 0.1, 8, top ?? [("game", 40)], started ?? [], frames);

    private static float[] Smooth() => [.. Enumerable.Repeat(6.9f, 140)];

    [Fact]
    public void A_stutter_is_found_and_blamed_on_the_app_that_spiked()
    {
        var samples = Enumerable.Range(0, 40).Select(i => S(i, 30, Smooth(), top: [("game", 40), ("Discord", 1)])).ToList();
        samples[35] = S(35, 55, [.. Smooth(), 80f], top: [("game", 40), ("Discord", 22)]);
        var idx = StutterAnalysis.StutterIndexes(samples);
        Assert.Equal([35], idx);
        var f = StutterAnalysis.Explain(samples, 35, 80);
        Assert.Contains("Discord", f.Cause);
    }

    [Fact]
    public void Disk_bursts_and_new_programs_are_explained()
    {
        var samples = Enumerable.Range(0, 40).Select(i => S(i, 30, Smooth())).ToList();
        samples[30] = S(30, 30, [.. Smooth(), 60f], disk: 180);
        Assert.Contains("disk", StutterAnalysis.Explain(samples, 30, 60).Cause, StringComparison.OrdinalIgnoreCase);
        samples[20] = S(20, 30, [.. Smooth(), 60f], started: ["MsMpEng.exe"]);
        Assert.Contains("MsMpEng.exe started", StutterAnalysis.Explain(samples, 20, 60).Cause);
    }

    [Fact]
    public void A_quiet_pc_points_at_the_game_itself()
    {
        var samples = Enumerable.Range(0, 40).Select(i => S(i, 30, Smooth())).ToList();
        samples[30] = S(30, 30, [.. Smooth(), 60f]);
        Assert.Equal("Nothing unusual on the PC", StutterAnalysis.Explain(samples, 30, 60).Cause);
    }

    [Fact]
    public void Session_report_compares_with_earlier_sessions()
    {
        var samples = Enumerable.Range(0, 120).Select(i => S(i, 30, Smooth())).ToList();
        var earlier = new List<SessionReport> { new("Roblox", DateTime.Now.AddDays(-1), DateTime.Now.AddDays(-1).AddHours(1), true, 160, 120, 0, [], 30, 50, 60, null, null) };
        var r = GameSessions.Build("Roblox", DateTime.Now.AddMinutes(-2), DateTime.Now, samples, earlier);
        Assert.InRange(r.AvgFps, 144, 146);   // 6.9 ms frames
        Assert.True(r.AvgFpsVsUsualPct < -5);  // slower than the earlier 160 FPS session
        Assert.Equal(0, r.Stutters);
    }

    [Fact]
    public void Driver_addresses_map_to_the_nearest_driver_below()
    {
        (ulong, string)[] drivers = [(0x1000, "ntoskrnl.exe"), (0x5000, "ndis.sys"), (0x9000, "nvlddmkm.sys")];
        Assert.Equal("ntoskrnl.exe", DriverLatency.DriverAt(drivers, 0x1234));
        Assert.Equal("ndis.sys", DriverLatency.DriverAt(drivers, 0x5000));
        Assert.Equal("nvlddmkm.sys", DriverLatency.DriverAt(drivers, 0xFFFFF));
        Assert.Null(DriverLatency.DriverAt(drivers, 0x10));
    }

    [Theory]
    [InlineData(0.2, LatencyVerdict.Good)]
    [InlineData(0.8, LatencyVerdict.Fine)]
    [InlineData(1.5, LatencyVerdict.Concern)]
    [InlineData(4.0, LatencyVerdict.Problem)]
    public void Latency_verdicts_follow_the_thresholds(double ms, LatencyVerdict v) => Assert.Equal(v, DriverLatency.Verdict(ms));

    [Fact]
    public void Latency_advice_names_the_usual_fix()
    {
        Assert.Contains("Graphics driver", LatencyAdvice.For("nvlddmkm.sys", "NVIDIA Windows Kernel Mode Driver"));
        Assert.Contains("Wi-Fi", LatencyAdvice.For("mtkwl6ex.sys", "MediaTek Wi-Fi 6E Wireless LAN"));
        Assert.Contains("BIOS", LatencyAdvice.For("ACPI.sys", "ACPI Driver for NT"));
    }

    [Theory]
    [InlineData("RobloxPlayerBeta.exe", "Roblox")]
    [InlineData("FortniteClient-Win64-Shipping.exe", "Fortnite")]
    [InlineData("VALORANT-Win64-Shipping.exe", "VALORANT")]
    [InlineData("AimLab_tb.exe", "AimLab")]
    [InlineData("GeometryDash.exe", "GeometryDash")]
    public void Game_names_are_friendly(string exe, string name) => Assert.Equal(name, GameWatcher.FriendlyName(exe));
}

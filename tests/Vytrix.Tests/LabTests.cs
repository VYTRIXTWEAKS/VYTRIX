using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>Proof Lab statistics, Time Machine comparisons and Drift Guard's event-log lookup.</summary>
public class LabTests
{
    /// <summary>Frame times around a mean with deterministic noise (and an occasional stutter).</summary>
    private static List<double> Frames(double meanMs, int seconds, int seed, double stutterMs = 0)
    {
        var rng = new Random(seed);
        var list = new List<double>();
        double t = 0;
        while (t < seconds * 1000)
        {
            double f = meanMs * (0.9 + rng.NextDouble() * 0.2);
            if (stutterMs > 0 && rng.Next(100) == 0) f += stutterMs;
            list.Add(f); t += f;
        }
        return list;
    }

    [Fact]
    public void Frame_stats_give_fps_and_one_percent_lows()
    {
        var s = FrameStats.From([.. Enumerable.Repeat(10.0, 99), 50.0]);
        Assert.Equal(100, s.Frames);
        Assert.InRange(s.AvgFps, 96, 96.3);     // mean 10.4 ms = 96.15 FPS
        Assert.InRange(s.Low1Fps, 20, 100);     // the 99th percentile frame sits between 10 and 50 ms
        Assert.Equal(10, s.MedianMs, 3);
    }

    [Fact]
    public void A_real_improvement_is_called_helps()
    {
        var off = new List<List<double>> { Frames(16.7, 30, 1), Frames(16.7, 30, 2), Frames(16.7, 30, 3) };
        var on = new List<List<double>> { Frames(14.0, 30, 4), Frames(14.0, 30, 5), Frames(14.0, 30, 6) };
        var r = ProofStats.Analyze("x", "X", "game", 3, 30, off, on);
        Assert.Equal(ProofVerdict.Helps, r.Verdict);
        Assert.True(r.AvgChangePct > 10 && r.AvgLowPct > 1);
    }

    [Fact]
    public void A_regression_is_called_hurts()
    {
        var off = new List<List<double>> { Frames(10, 30, 1), Frames(10, 30, 2) };
        var on = new List<List<double>> { Frames(12, 30, 3), Frames(12, 30, 4) };
        Assert.Equal(ProofVerdict.Hurts, ProofStats.Analyze("x", "X", "game", 2, 30, off, on).Verdict);
    }

    [Fact]
    public void The_same_performance_is_no_measurable_difference()
    {
        var off = new List<List<double>> { Frames(16.7, 30, 1, 30), Frames(16.7, 30, 2, 30), Frames(16.7, 30, 3, 30) };
        var on = new List<List<double>> { Frames(16.7, 30, 4, 30), Frames(16.7, 30, 5, 30), Frames(16.7, 30, 6, 30) };
        var r = ProofStats.Analyze("x", "X", "game", 3, 30, off, on);
        Assert.Equal(ProofVerdict.NoDifference, r.Verdict);
        Assert.True(r.AvgLowPct < 0 && r.AvgHighPct > 0);   // the range spans zero
    }

    [Fact]
    public void Too_little_data_says_so()
    {
        var r = ProofStats.Analyze("x", "X", "game", 1, 5, [Frames(16.7, 3, 1)], [Frames(14, 3, 2)]);
        Assert.Equal(ProofVerdict.NotEnoughData, r.Verdict);
    }

    [Fact]
    public void Only_immediate_non_privacy_tweaks_can_be_tested()
    {
        Assert.All(ProofLab.Testable(), t =>
        {
            Assert.Null(t.AppliesAfter);
            Assert.NotEqual(TweakComponent.Privacy, t.Component);
        });
    }

    private static MachineSnapshot Snap(Action<MachineSnapshot> edit)
    {
        var s = new MachineSnapshot
        {
            At = DateTime.Now, WindowsVersion = "25H2 (build 26200.100)", BiosVersion = "3634", PowerPlan = "Balanced",
            Updates = ["KB1"], Drivers = { ["NVIDIA GeForce RTX 5060"] = "32.0.15.1" }, Apps = { ["Steam"] = "1.0" },
            Services = { ["SysMain"] = "Automatic" }, Startup = { ["Discord|UserRun"] = false }, Settings = { ["gaming.gamemode"] = "Applied" },
        };
        edit(s);
        return s;
    }

    [Fact]
    public void Time_machine_finds_every_kind_of_change_with_an_undo()
    {
        var then = Snap(_ => { });
        var now = Snap(s =>
        {
            s.Updates.Add("KB2");
            s.Drivers["NVIDIA GeForce RTX 5060"] = "32.0.15.9";
            s.Apps["Fortnite"] = "30.0";
            s.Services["SysMain"] = "Disabled";
            s.Startup["Discord|UserRun"] = true;
            s.Settings["gaming.gamemode"] = "NotApplied";
        }) with { PowerPlan = "Power saver", BiosVersion = "3701" };
        var c = TimeMachine.Compare(then, now);
        Assert.Contains(c, x => x.Group == "Windows" && x.Text.Contains("KB2"));
        Assert.Contains(c, x => x.Group == "Firmware" && x.Text.Contains("3701"));
        Assert.Contains(c, x => x.Group == "Drivers" && x.Detail.Contains("32.0.15.1 → 32.0.15.9"));
        Assert.Contains(c, x => x.Group == "Apps" && x.Text.Contains("Fortnite"));
        Assert.Contains(c, x => x.Undo == UndoKind.ServiceStartType && x.Value == "Automatic");
        Assert.Contains(c, x => x.Undo == UndoKind.StartupDisable && x.Target == "Discord|UserRun");
        Assert.Contains(c, x => x.Undo == UndoKind.TweakOn && x.Target == "gaming.gamemode");
        Assert.Contains(c, x => x.Undo == UndoKind.PowerPlan && x.Target == "Balanced");
    }

    [Fact]
    public void Time_machine_reports_nothing_when_nothing_changed()
    {
        Assert.Empty(TimeMachine.Compare(Snap(_ => { }), Snap(_ => { })));
    }

    [Theory]
    [InlineData("9WZDNCRFJBMP-MICROSOFT.WINDOWSSTORE", true)]
    [InlineData("Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.463.590.0)", true)]
    [InlineData("2026-11 Cumulative Update for Windows 11 Version 25H2 for x64-based Systems (KB5127694)", false)]
    [InlineData("NVIDIA - Display - 32.0.15.9144", false)]
    public void Drift_guard_ignores_store_and_definition_updates(string title, bool noise) =>
        Assert.Equal(noise, DriftGuard.IsNoise(title));

    [Fact]
    public void Drift_guard_reads_update_and_driver_history_without_throwing()
    {
        var causes = DriftGuard.LikelyCauses(DateTime.Now.AddDays(-30), DateTime.Now);
        Assert.NotNull(causes);
        Assert.True(causes.Count <= 7);
    }
}

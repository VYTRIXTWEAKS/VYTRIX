using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>The 2.6 additions: new tweaks, the per-game GPU choice and the scheduled drive optimization check.</summary>
public class Tweaks26Tests
{
    [Theory]
    [InlineData("win.folderdiscovery")]
    [InlineData("startup.chromebg")]
    [InlineData("win.edgeextras")]
    [InlineData("privacy.apptelemetry")]
    [InlineData("privacy.pwshtelemetry")]
    [InlineData("win.bsoddetails")]
    [InlineData("win.batterypercent")]
    [InlineData("net.standbybattery")]
    [InlineData("cpu.fullspeed")]
    [InlineData("win.widgets")]
    [InlineData("perf.fth")]
    [InlineData("input.pointer1to1")]
    [InlineData("input.mousekeys")]
    [InlineData("input.touchpadoff")]
    public void New_tweaks_are_in_the_catalog_with_a_component(string id)
    {
        var t = TweakCatalog.ById(id);
        Assert.NotNull(t);
        Assert.True(TweakCatalog.HasComponent(id));
        Assert.True(TweakCatalog.IsNew(t!));
        Assert.True(t!.Ops.Count > 0 || t.CustomApply is not null);
    }

    [Fact]
    public void Gpu_choice_keeps_other_settings_in_the_value()
    {
        Assert.Equal("GpuPreference=2;SwapEffectUpgradeEnable=1;", GpuPreference.Merge("SwapEffectUpgradeEnable=1;", true));
        Assert.Equal("GpuPreference=2;", GpuPreference.Merge("GpuPreference=1;", true));
        Assert.Equal("GpuPreference=2;", GpuPreference.Merge(null, true));
        Assert.Equal("SwapEffectUpgradeEnable=1;", GpuPreference.Merge("GpuPreference=2;SwapEffectUpgradeEnable=1;", false));
        Assert.Equal("", GpuPreference.Merge("GpuPreference=2;", false));
        Assert.True(GpuPreference.IsHighPerformance("SwapEffectUpgradeEnable=1;GpuPreference=2;"));
        Assert.False(GpuPreference.IsHighPerformance("GpuPreference=1;"));
        Assert.False(GpuPreference.IsHighPerformance(null));
    }

    [Fact]
    public void Gpu_choice_is_not_turned_on_by_default()
    {
        var gp = new GameProfile { Name = "Test", ExePath = @"C:\Games\game.exe" };
        Assert.False(gp.HighPerformanceGpu);
        Assert.Empty(GameProfiles.SyncGpu(gp, persist: false));   // nothing to undo, nothing written
    }

    private const string TaskXml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.6" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Settings>
            <Enabled>{0}</Enabled>
            <IdleSettings><StopOnIdleEnd>true</StopOnIdleEnd></IdleSettings>
          </Settings>
          <Triggers><TimeTrigger><Enabled>true</Enabled></TimeTrigger></Triggers>
        </Task>
        """;

    [Fact]
    public void Disabled_drive_optimization_task_is_recognised()
    {
        Assert.True(Advisor.TaskXmlDisabled(string.Format(TaskXml, "false")));
        Assert.False(Advisor.TaskXmlDisabled(string.Format(TaskXml, "true")));
        // No <Enabled> in Settings means the task is on.
        Assert.False(Advisor.TaskXmlDisabled("""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Settings /></Task>"""));
    }

    [Fact]
    public async Task Drive_optimization_check_never_throws()
    {
        var s = await Advisor.DriveOptimizationCheckAsync();
        if (s is not null) Assert.Equal("dfrgui.exe", s.Target);
    }
}

public class LaptopTweakTests
{
    [Fact]
    public void Laptop_tweaks_are_only_offered_with_a_battery()
    {
        foreach (var id in new[] { "win.batterypercent", "net.standbybattery" })
        {
            var reason = TweakCatalog.ById(id)!.SupportCheck!();
            if (!PowerCaps.HasBattery) Assert.Equal("This PC has no battery.", reason);
        }
        if (PowerCaps.HasBattery && !PowerCaps.ModernStandby)
            Assert.NotNull(TweakCatalog.ById("net.standbybattery")!.SupportCheck!());
    }

    [Fact]
    public void Battery_matches_what_windows_reports()
    {
        using var s = new System.Management.ManagementObjectSearcher("SELECT DeviceID FROM Win32_Battery");
        int batteries = s.Get().Count;
        if (batteries == 0) Assert.False(PowerCaps.HasBattery);
    }
}

public class PerformanceCheckTests
{
    [Fact]
    public void New_tweaks_that_need_custom_code_have_it()
    {
        var t = TweakCatalog.ById("cpu.fullspeed")!;
        Assert.NotNull(t.CustomState);
        Assert.NotNull(t.CustomApply);
        Assert.NotNull(t.CustomRevert);
    }

    [Theory]
    [InlineData(100u, 2u, false)]
    [InlineData(100u, 4u, false)]   // Efficient Aggressive still boosts
    [InlineData(null, null, false)] // unreadable: say nothing
    [InlineData(99u, 2u, true)]     // the classic "turn off turbo" trick
    [InlineData(100u, 0u, true)]
    public void Cpu_caps_are_flagged_only_when_set(uint? max, uint? boost, bool flagged)
    {
        var s = Advisor.CpuCapCheck(max, boost, "Balanced");
        Assert.Equal(flagged, s is not null);
        if (s is not null) Assert.Equal("cpu.fullspeed", s.Target);
    }

    [Fact]
    public void Apps_under_the_fault_tolerant_heap_are_named()
    {
        Assert.Null(Advisor.FthCheck([]));
        var one = Advisor.FthCheck([@"C:\Games\Skyrim\SkyrimSE.exe"])!;
        Assert.Contains("SkyrimSE.exe", one.Finding);
        Assert.Equal("perf.fth", one.Target);
        var many = Advisor.FthCheck([@"C:\a\1.exe", @"C:\a\2.exe", @"C:\a\3.exe", @"C:\a\4.exe", @"C:\a\5.exe", @"C:\b\1.exe"])!;
        Assert.Contains("and 1 more", many.Finding);   // 1.exe is counted once
    }

    [Fact]
    public void Performance_checks_never_throw() => Advisor.PerformanceChecks();
}

public class MousePollingTests
{
    private const long Freq = 10_000_000;

    /// <summary>Reports at a steady rate for the given seconds, with an optional pause in the middle.</summary>
    private static List<long> Reports(int hz, double seconds, double pauseAt = -1, double pause = 0)
    {
        var list = new List<long>();
        for (double t = 0; t < seconds; t += 1.0 / hz)
        {
            if (pauseAt >= 0 && t >= pauseAt && t < pauseAt + pause) continue;
            list.Add((long)(t * Freq));
        }
        return list;
    }

    [Theory]
    [InlineData(125)]
    [InlineData(500)]
    [InlineData(1000)]
    [InlineData(4000)]
    [InlineData(8000)]
    public void Steady_movement_gives_the_standard_rate(int hz) =>
        Assert.Equal(hz, MousePollTest.Estimate(Reports(hz, 5), Freq).NearestStandardHz);

    [Fact]
    public void Pauses_in_movement_do_not_lower_the_result() =>
        Assert.Equal(1000, MousePollTest.Estimate(Reports(1000, 5, pauseAt: 1, pause: 2), Freq).NearestStandardHz);

    [Fact]
    public void Too_little_movement_gives_no_answer() =>
        Assert.Equal((0, 0), MousePollTest.Estimate(Reports(1000, 0.02), Freq));

    [Fact]
    public void Advice_matches_the_rate()
    {
        Assert.Contains("1000 Hz", MousePollTest.Advice(125));
        Assert.Contains("Nothing to change", MousePollTest.Advice(1000));
        Assert.Contains("CPU", MousePollTest.Advice(8000));
    }

    [Fact]
    public void Laptop_only_mouse_tweak_says_why_on_a_desktop()
    {
        var reason = TweakCatalog.ById("input.touchpadoff")!.SupportCheck!();
        if (!PowerCaps.HasBattery) Assert.Equal("This PC has no battery, so it has no built-in touchpad.", reason);
    }
}

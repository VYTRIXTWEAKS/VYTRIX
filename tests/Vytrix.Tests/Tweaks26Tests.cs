using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>The 2.6 additions: six tweaks, the per-game GPU choice and the scheduled drive optimization check.</summary>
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
    public void New_tweaks_are_in_the_catalog_with_a_component(string id)
    {
        var t = TweakCatalog.ById(id);
        Assert.NotNull(t);
        Assert.True(TweakCatalog.HasComponent(id));
        Assert.True(TweakCatalog.IsNew(t!));
        Assert.NotEmpty(t!.Ops);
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

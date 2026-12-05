using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>Throttle Detective's findings, Network Lab's statistics and grading, and the Interrupt Tuner's parsing.</summary>
public class AdvancedToolsTests
{
    private static ThrottleSample G(double util, GpuLimit limits, double temp = 70, double cpuUtil = 20, double cpuPerf = 110, double cpuLimit = 100) =>
        new(0, util, 2700, temp, 140, 145, limits, cpuUtil, cpuPerf, cpuLimit);

    private static ThrottleReport Analyze(IEnumerable<ThrottleSample> s, int events = 0) =>
        ThrottleDetective.Analyze(DateTime.Now, TimeSpan.FromMinutes(2), "Test GPU", true, true, [.. s], events);

    [Fact]
    public void A_gpu_at_its_power_limit_is_normal_not_a_problem()
    {
        var r = Analyze(Enumerable.Repeat(G(98, GpuLimit.PowerCap), 60));
        Assert.Equal(ThrottleVerdict.Fine, r.Verdict);
        var f = Assert.Single(r.Findings);
        Assert.Equal(ThrottleVerdict.Good, f.Severity);
        Assert.Contains("power limit", f.Title);
    }

    [Fact]
    public void Hardware_thermal_slowdown_is_a_problem()
    {
        var s = Enumerable.Repeat(G(98, GpuLimit.None), 50).Concat(Enumerable.Repeat(G(98, GpuLimit.HwThermal | GpuLimit.HwSlowdown, temp: 92), 10));
        var r = Analyze(s);
        Assert.Equal(ThrottleVerdict.Problem, r.Verdict);
        Assert.Equal("GPU overheating", r.Findings[0].Title);
        Assert.Equal(92, r.GpuMaxTempC);
        // Hardware slowdown is explained by the overheating, so it isn't reported twice.
        Assert.DoesNotContain(r.Findings, f => f.Title == "GPU hardware slowdown");
    }

    [Fact]
    public void Idle_limits_are_ignored()
    {
        // A GPU at rest reports "idle" and low clocks on purpose; that isn't throttling.
        var r = Analyze(Enumerable.Repeat(G(3, GpuLimit.Idle | GpuLimit.ThermalTarget), 60));
        Assert.Empty(r.Findings);
        Assert.Equal(ThrottleVerdict.Good, r.Verdict);
        Assert.Equal(0, r.GpuBusySamples);
    }

    [Fact]
    public void A_firmware_cpu_cap_is_reported()
    {
        var s = Enumerable.Repeat(G(10, GpuLimit.None, cpuUtil: 90, cpuPerf: 80, cpuLimit: 70), 20);
        var r = Analyze(s, events: 2);
        Assert.Equal(ThrottleVerdict.Concern, r.Verdict);
        Assert.Contains(r.Findings, f => f.Title.StartsWith("CPU speed limited"));
        Assert.Contains(r.Findings, f => f.Title.StartsWith("Windows logged"));
        Assert.Equal(70, r.CpuMinLimit);
    }

    [Fact]
    public void Latency_stats_count_loss_jitter_and_spikes()
    {
        List<double?> rtts = [10, 12, 10, 12, null, 10, 12, 10, 80, 10];
        var s = LatencyStats.From(rtts);
        Assert.Equal(10, s.Sent);
        Assert.Equal(9, s.Received);
        Assert.Equal(10, s.LossPct, 3);
        Assert.Equal(10, s.Median);
        Assert.Equal(1, s.Spikes);   // the 80 ms reply
        Assert.False(LatencyStats.From([null, null]).Any);
    }

    [Theory]
    [InlineData(2, BloatGrade.APlus)]
    [InlineData(20, BloatGrade.A)]
    [InlineData(45, BloatGrade.B)]
    [InlineData(150, BloatGrade.C)]
    [InlineData(300, BloatGrade.D)]
    [InlineData(900, BloatGrade.F)]
    public void Bufferbloat_grades_follow_the_added_latency(double ms, BloatGrade g) => Assert.Equal(g, NetworkLab.Grade(ms));

    private static LatencyStats Steady(double ms, double jitter = 1, int lost = 0, int spikes = 0) => new(75, 75 - lost, ms, ms + 3, jitter, spikes);

    [Fact]
    public void An_unstable_wifi_link_is_blamed_on_wifi_not_the_provider()
    {
        var f = NetworkLab.Findings(true, true, Steady(4, jitter: 12, spikes: 5), Steady(20, jitter: 14, spikes: 6), null, null, null, 0, 0);
        Assert.Equal("Your Wi-Fi link is unstable", f[0].Title);
        Assert.DoesNotContain(f, x => x.Title.Contains("beyond your home"));
    }

    [Fact]
    public void Loss_after_a_clean_router_points_at_the_provider()
    {
        var f = NetworkLab.Findings(true, false, Steady(1), Steady(20, lost: 4), null, null, null, 0, 0);
        Assert.Contains(f, x => x.Title.Contains("beyond your home") && x.Problem);
    }

    [Fact]
    public void Bad_bufferbloat_recommends_sqm()
    {
        var f = NetworkLab.Findings(true, false, Steady(1), Steady(20), Steady(180), Steady(30), NetworkLab.Grade(160), 300, 20);
        var b = Assert.Single(f, x => x.Title.StartsWith("Bufferbloat"));
        Assert.Contains("SQM", b.Fix);
        Assert.Contains("downloading", b.Detail);
    }

    [Fact]
    public void A_healthy_connection_says_so()
    {
        var f = NetworkLab.Findings(true, false, Steady(1), Steady(18), Steady(20), Steady(21), BloatGrade.APlus, 500, 50);
        var only = Assert.Single(f);
        Assert.Equal("Your connection is healthy", only.Title);
        Assert.Contains("A+", only.Detail);
    }

    [Theory]
    [InlineData(4294967266L, true)]
    [InlineData(0x80000000L, true)]
    [InlineData(16L, false)]
    [InlineData(0L, false)]
    public void Message_signaled_irqs_are_recognised(long irq, bool msi) => Assert.Equal(msi, InterruptTuner.IsMessageSignaled(irq));

    [Fact]
    public void Wmi_allocation_rows_are_parsed()
    {
        var a = InterruptTuner.ParseAllocation(
            @"\\PC\root\cimv2:Win32_IRQResource.IRQNumber=4294967266",
            @"\\PC\root\cimv2:Win32_PnPEntity.DeviceID=""PCI\\VEN_10DE&DEV_2D05&SUBSYS_41A21458&REV_A1\\4&1D81E16&0&0019""");
        Assert.NotNull(a);
        Assert.Equal(4294967266L, a.Value.Irq);
        Assert.Equal(@"PCI\VEN_10DE&DEV_2D05&SUBSYS_41A21458&REV_A1\4&1D81E16&0&0019", a.Value.DeviceId);
        Assert.Null(InterruptTuner.ParseAllocation(@"\\PC\root\cimv2:Win32_DMAChannel.DMAChannel=4", "x"));
    }

    [Fact]
    public void Storage_controllers_are_never_offered_for_change()
    {
        foreach (var d in InterruptTuner.List())
        {
            if (d.Class is "SCSIAdapter" or "HDC") Assert.False(d.CanChange);
            Assert.StartsWith("PCI", d.InstanceId);
        }
    }

    [Fact]
    public void Msi_settings_live_under_the_documented_key() =>
        Assert.Equal(@"SYSTEM\CurrentControlSet\Enum\PCI\X\1\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties", InterruptTuner.KeyPath(@"PCI\X\1"));
}

using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Throttle Detective: is heat or power slowing the CPU or GPU down while you play, and why.</summary>
public sealed class ThrottlePage : PageBase
{
    public override string PageTitle => "Throttle Detective";
    public override string PageSubtitle => "Find out whether heat or power limits are slowing your CPU or graphics card down while you play, and what to do about it.";

    private readonly StackPanel _result = new();
    private readonly ComboBox _length = new() { Width = 160 };
    private Button _run = null!, _stop = null!;
    private CancellationTokenSource? _cts;

    protected override void Build()
    {
        bool allowed = ProGate.Banner(Body, Shell, "The Throttle Detective");

        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "Start it, then play a demanding game for a few minutes. Throttling only happens under load, so a quiet desktop always looks fine. You can switch to the game; VYTRIX keeps recording in the background.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        foreach (var (label, s) in new[] { ("2 minutes", 120), ("5 minutes", 300), ("10 minutes", 600), ("20 minutes", 1200) })
            _length.Items.Add(new ComboBoxItem { Content = label, Tag = s });
        _length.SelectedIndex = 1;
        _run = Ui.IconButton("IcoPlay", "Start recording", "Primary");
        _run.Margin = new Thickness(10, 0, 0, 0);
        _run.IsEnabled = allowed;
        _run.Click += async (_, _) => await RunAsync();
        _stop = new Button { Content = "Stop and show results", Style = Ui.Style("Ghost"), Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
        _stop.Click += (_, _) => _cts?.Cancel();
        sp.Children.Add(Kit.Row(_length, _run, _stop));
        Body.Children.Add(Kit.Card(sp, "Record a gaming session"));
        Body.Children.Add(_result);
        Body.Children.Add(Kit.Section("How it works"));
        Body.Children.Add(new TextBlock
        {
            Text = "Once a second VYTRIX asks NVIDIA's driver why the GPU clock is where it is (power limit, temperature target, overheating, power-supply brake), and reads Windows' processor counters for the CPU's speed and any firmware cap. It also checks the event log for Windows' \"processor speed limited by firmware\" warnings. AMD and Intel graphics don't report their reasons through a public API, so only the CPU is checked on those. VYTRIX only reads; nothing is changed.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    public override void OnHidden() { /* keeps recording while you play */ }

    private async Task RunAsync()
    {
        int seconds = (int)((ComboBoxItem)_length.SelectedItem).Tag;
        _cts = new CancellationTokenSource();
        _run.IsEnabled = false;
        _stop.Visibility = Visibility.Visible;
        _result.Children.Clear();
        var bar = new Meter { Height = 6, Fill = Ui.Res("AccentBrush"), Margin = new Thickness(0, 8, 0, 0) };
        var label = new TextBlock { Text = "Recording…", Style = Ui.Style("Dim") };
        var live = new TextBlock { Style = Ui.Style("Muted"), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        var p = new StackPanel(); p.Children.Add(label); p.Children.Add(bar); p.Children.Add(live);
        var card = Kit.Card(p); card.Margin = new Thickness(0, 14, 0, 0);
        _result.Children.Add(card);
        try
        {
            var progress = new Progress<(double Fraction, ThrottleSample? Last)>(x =>
            {
                bar.Value = x.Fraction * 100;
                int left = (int)(seconds * (1 - x.Fraction));
                label.Text = $"Recording… {left / 60}:{left % 60:00} left";
                if (x.Last is { } s) live.Text = LiveText(s);
            });
            var report = await ThrottleDetective.RecordAsync(TimeSpan.FromSeconds(seconds), progress, _cts.Token);
            _result.Children.Clear();
            _result.Children.Add(Report(report));
        }
        catch (Exception ex)
        {
            Log.Warn("throttle", $"Recording failed: {ex.GetType().Name}: {ex.Message}");
            _result.Children.Clear();
            _result.Children.Add(Kit.Notice($"The recording couldn't run: {ex.Message}", "warn"));
        }
        finally
        {
            _run.IsEnabled = true;
            _stop.Visibility = Visibility.Collapsed;
        }
    }

    private static string LiveText(ThrottleSample s)
    {
        var parts = new List<string>();
        if (s.GpuUtil >= 0) parts.Add($"GPU {s.GpuUtil:0}% load, {s.GpuClockMhz:0} MHz, {s.GpuTempC:0} °C" + (s.GpuPowerW > 0 ? $", {s.GpuPowerW:0} W" : ""));
        if (s.CpuUtility >= 0) parts.Add($"CPU {s.CpuUtility:0}% load at {s.CpuPerformancePct:0}% of base speed");
        return string.Join("   ·   ", parts);
    }

    private static FrameworkElement Report(ThrottleReport r)
    {
        var sp = new StackPanel();
        var (fg, bg) = r.Verdict switch { ThrottleVerdict.Good or ThrottleVerdict.Fine => ("GoodBrush", "GoodSoftBrush"), ThrottleVerdict.Concern => ("WarnBrush", "WarnSoftBrush"), _ => ("BadBrush", "BadSoftBrush") };
        var badge = Ui.Badge(r.VerdictText, fg, bg); badge.Margin = new Thickness(0, 0, 0, 8);
        sp.Children.Add(badge);
        sp.Children.Add(new TextBlock { Text = $"Recorded for {(int)r.Duration.TotalMinutes} min {r.Duration.Seconds} s at {r.At:HH:mm}.", Style = Ui.Style("Muted"), Margin = new Thickness(0, 0, 0, 10) });

        if (r.GpuBusySamples < 10 && r.CpuBusySamples < 10)
            sp.Children.Add(Kit.Notice("Your PC was mostly idle during the recording, so there wasn't enough load to show throttling. Record again while playing a demanding game.", "info"));

        var facts = Kit.Grid(220, 4, 10);
        void Fact(string title, string value) { var f = new StackPanel(); f.Children.Add(new TextBlock { Text = title, Style = Ui.Style("Muted") }); f.Children.Add(new TextBlock { Text = value, Style = Ui.Style("H3"), FontSize = 15 }); facts.Children.Add(new Border { Style = Ui.Style("Inset"), Child = f }); }
        if (r.HasGpu)
        {
            Fact("GPU peak temperature", r.GpuMaxTempC >= 0 ? $"{r.GpuMaxTempC:0} °C" : "—");
            Fact("GPU clock under load", r.GpuAvgClockBusy > 0 ? $"{r.GpuAvgClockBusy:0} MHz (peak {r.GpuMaxClock:0})" : "Not under load");
            Fact("GPU peak power", r.GpuMaxPowerW > 0 ? $"{r.GpuMaxPowerW:0} W" + (r.GpuPowerLimitW > 0 ? $" of {r.GpuPowerLimitW:0} W" : "") : "—");
        }
        if (r.HasCpuCounters)
            Fact("CPU speed under load", r.CpuAvgPerfBusy > 0 ? $"{r.CpuAvgPerfBusy:0}% of base (peak {r.CpuMaxPerf:0}%)" : "Not under load");
        sp.Children.Add(facts);
        if (!r.HasGpu)
            sp.Children.Add(new TextBlock { Text = "Your graphics card doesn't report its throttle reasons through a public API (only NVIDIA's driver does), so only the CPU was checked.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });

        foreach (var f in r.Findings)
        {
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var tag = f.Severity switch
            {
                ThrottleVerdict.Problem => Ui.Badge("Problem", "BadBrush", "BadSoftBrush"),
                ThrottleVerdict.Concern => Ui.Badge("Worth fixing", "WarnBrush", "WarnSoftBrush"),
                ThrottleVerdict.Fine => Ui.Badge("Minor", "TextDimBrush", "Surface3Brush"),
                _ => Ui.Badge("Normal", "GoodBrush", "GoodSoftBrush"),
            };
            DockPanel.SetDock(tag, Dock.Right); tag.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(tag);
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = f.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            t.Children.Add(new TextBlock { Text = f.Detail, Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            t.Children.Add(new TextBlock { Text = f.Fix, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) });
            row.Children.Add(t);
            sp.Children.Add(row);
        }
        if (r.Findings.Count == 0 && (r.GpuBusySamples >= 10 || r.CpuBusySamples >= 10))
            sp.Children.Add(new TextBlock { Text = "Nothing slowed your CPU or GPU down. If games still stutter, try the Latency Detective or Flight Recorder.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });

        var c = Kit.Card(sp, "Result"); c.Margin = new Thickness(0, 14, 0, 0);
        return c;
    }
}

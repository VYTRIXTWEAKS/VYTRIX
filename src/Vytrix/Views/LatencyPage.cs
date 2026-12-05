using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Driver Latency Detective: which driver is behind stutters, audio crackles and mouse hitches.</summary>
public sealed class LatencyPage : PageBase
{
    public override string PageTitle => "Latency Detective";
    public override string PageSubtitle => "Crackling audio, mouse hitches and micro-stutters are often a driver holding up the CPU. VYTRIX measures every driver and names the one causing trouble.";

    private readonly StackPanel _result = new();
    private readonly ComboBox _length = new() { Width = 160 };
    private Button _run = null!;

    protected override void Build()
    {
        bool allowed = ProGate.Banner(Body, Shell, "The Latency Detective");
        if (!DriverLatency.CanRun)
            Body.Children.Add(Kit.Notice("Measuring drivers uses Windows' kernel event tracing, which needs administrator mode. Click \"Run as admin\" at the bottom of the sidebar first.", "warn"));

        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "Use your PC normally while it measures: play music or a video, move the mouse, or play a game. Problems only show up while the drivers are busy.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        foreach (var (label, s) in new[] { ("30 seconds", 30), ("1 minute", 60), ("3 minutes", 180) })
            _length.Items.Add(new ComboBoxItem { Content = label, Tag = s });
        _length.SelectedIndex = 1;
        _run = Ui.IconButton("IcoPlay", "Start measuring", "Primary");
        _run.Margin = new Thickness(10, 0, 0, 0);
        _run.IsEnabled = allowed && DriverLatency.CanRun;
        _run.Click += async (_, _) => await RunAsync();
        sp.Children.Add(Kit.Row(_length, _run));
        Body.Children.Add(Kit.Card(sp, "Measure driver delays"));
        Body.Children.Add(_result);
        Body.Children.Add(Kit.Section("How it works"));
        Body.Children.Add(new TextBlock
        {
            Text = "Every time hardware needs attention, its driver briefly takes over a CPU core (an interrupt, then deferred work called a DPC). VYTRIX reads Windows' own kernel tracing of these and adds them up per driver. Delays under 0.5 ms are normal; over 1 ms can pop audio; over 2 ms can stutter games and input. VYTRIX only measures, it doesn't change anything.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    private async Task RunAsync()
    {
        int seconds = (int)((ComboBoxItem)_length.SelectedItem).Tag;
        _run.IsEnabled = false;
        _result.Children.Clear();
        var bar = new Meter { Height = 6, Fill = Ui.Res("AccentBrush"), Margin = new Thickness(0, 8, 0, 0) };
        var label = new TextBlock { Text = "Measuring…", Style = Ui.Style("Dim") };
        var p = new StackPanel(); p.Children.Add(label); p.Children.Add(bar);
        var card = Kit.Card(p); card.Margin = new Thickness(0, 14, 0, 0);
        _result.Children.Add(card);
        try
        {
            var report = await DriverLatency.MeasureAsync(TimeSpan.FromSeconds(seconds), new Progress<double>(f => { bar.Value = f * 100; label.Text = $"Measuring… {(int)(seconds * (1 - f))} s left"; }), CancellationToken.None);
            _result.Children.Clear();
            _result.Children.Add(Report(report));
        }
        catch (Exception ex)
        {
            Log.Warn("latency", $"Measurement failed: {ex.GetType().Name}: {ex.Message}");
            _result.Children.Clear();
            _result.Children.Add(Kit.Notice($"The measurement couldn't run: {ex.Message} If another tool is tracing (LatencyMon, Process Monitor, a capture tool), close it and try again.", "warn"));
        }
        finally { _run.IsEnabled = true; }
    }

    private static FrameworkElement Report(LatencyReport r)
    {
        var sp = new StackPanel();
        var (fg, bg) = r.Verdict switch { LatencyVerdict.Good or LatencyVerdict.Fine => ("GoodBrush", "GoodSoftBrush"), LatencyVerdict.Concern => ("WarnBrush", "WarnSoftBrush"), _ => ("BadBrush", "BadSoftBrush") };
        var badge = Ui.Badge(r.VerdictText, fg, bg); badge.Margin = new Thickness(0, 0, 0, 8);
        sp.Children.Add(badge);
        sp.Children.Add(new TextBlock { Text = r.WorstDriver is null ? "No driver activity was recorded." : $"Longest delay: {r.MaxMs:0.000} ms, by {r.WorstDriver}", Style = Ui.Style("H3"), FontSize = 14.5 });
        sp.Children.Add(new TextBlock { Text = $"Measured for {r.Duration.TotalSeconds:0} seconds at {r.At:HH:mm}.", Style = Ui.Style("Muted"), Margin = new Thickness(0, 2, 0, 12) });

        foreach (var d in r.Drivers.Take(8))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var tag = d.MaxMs >= 2 ? Ui.Badge($"{d.MaxMs:0.00} ms", "BadBrush", "BadSoftBrush") : d.MaxMs >= 1 ? Ui.Badge($"{d.MaxMs:0.00} ms", "WarnBrush", "WarnSoftBrush") : Ui.Badge($"{d.MaxMs:0.000} ms", "TextDimBrush", "Surface3Brush");
            DockPanel.SetDock(tag, Dock.Right); tag.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(tag);
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = d.Description == d.File ? d.File : $"{d.Description} ({d.File})", FontSize = 13, TextWrapping = TextWrapping.Wrap });
            t.Children.Add(new TextBlock { Text = $"{d.Count:N0} calls · {d.TotalMs:0} ms in total · {d.Over1ms:N0} over 1 ms" + (d.Company.Length > 0 ? $" · {d.Company}" : ""), Style = Ui.Style("Muted") });
            if (d.MaxMs >= 1) t.Children.Add(new TextBlock { Text = d.Advice, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) });
            row.Children.Add(t);
            sp.Children.Add(row);
        }
        var c = Kit.Card(sp, "Result"); c.Margin = new Thickness(0, 14, 0, 0);
        return c;
    }
}

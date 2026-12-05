using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Network Lab: ping, jitter, loss and lag spikes at rest and under load (bufferbloat), with where the problem is.</summary>
public sealed class NetworkLabPage : PageBase
{
    public override string PageTitle => "Network Lab";
    public override string PageSubtitle => "Find out why games lag online: an unstable Wi-Fi link, your internet provider, or \"bufferbloat\" (lag whenever something else uses the connection).";

    private readonly StackPanel _result = new();
    private readonly TextBox _host = new() { Width = 220 };
    private readonly CheckBox _load = new() { Content = "Include the load test (bufferbloat)", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
    private Button _run = null!;
    private CancellationTokenSource? _cts;

    protected override void Build()
    {
        bool allowed = ProGate.Banner(Body, Shell, "The Network Lab");

        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "Close games, streams and downloads first, so the test measures your connection rather than them. It takes about 40 seconds.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var hostLabel = new TextBlock { Text = "Game server (optional)", Style = Ui.Style("Dim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        _host.ToolTip = "An IP address or name of a server you play on. Leave empty to test against Cloudflare's nearest server.";
        _run = Ui.IconButton("IcoPlay", "Start the test", "Primary");
        _run.Margin = new Thickness(10, 0, 0, 0);
        _run.IsEnabled = allowed;
        _run.Click += async (_, _) => await RunAsync();
        sp.Children.Add(Kit.Row(hostLabel, _host, _run));
        sp.Children.Add(_load);
        sp.Children.Add(new TextBlock { Text = "The load test downloads and uploads test data from Cloudflare's public speed-test server for about 24 seconds. On a fast connection that can be a few hundred megabytes, so skip it on a capped or mobile plan.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        Body.Children.Add(Kit.Card(sp, "Test your connection"));
        Body.Children.Add(_result);
        Body.Children.Add(Kit.Section("How it works"));
        Body.Children.Add(new TextBlock
        {
            Text = "VYTRIX pings your router and an internet server five times a second. Comparing the two shows whether a problem is inside your home (Wi-Fi, cable) or beyond it (your provider). Then it pings again while the connection is busy downloading and uploading: if ping jumps, your router is letting downloads queue up in front of game packets. That is bufferbloat, and a router setting called SQM or Smart QoS fixes it. Only your connection is measured; nothing is changed.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    public override void OnHidden() => _cts?.Cancel();

    private async Task RunAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _run.IsEnabled = false;
        _result.Children.Clear();
        var bar = new Meter { Height = 6, Fill = Ui.Res("AccentBrush"), Margin = new Thickness(0, 8, 0, 0) };
        var label = new TextBlock { Text = "Starting…", Style = Ui.Style("Dim") };
        var p = new StackPanel(); p.Children.Add(label); p.Children.Add(bar);
        var card = Kit.Card(p); card.Margin = new Thickness(0, 14, 0, 0);
        _result.Children.Add(card);
        try
        {
            var report = await NetworkLab.RunAsync(_host.Text, _load.IsChecked == true, new Progress<(string Phase, double Fraction)>(x => { label.Text = x.Phase + "…"; bar.Value = x.Fraction * 100; }), _cts.Token);
            _result.Children.Clear();
            if (_cts.IsCancellationRequested) return;
            _result.Children.Add(Report(report));
        }
        catch (Exception ex)
        {
            Log.Warn("netlab", $"Test failed: {ex.GetType().Name}: {ex.Message}");
            _result.Children.Clear();
            _result.Children.Add(Kit.Notice($"The test couldn't run: {ex.Message}", "warn"));
        }
        finally { _run.IsEnabled = true; }
    }

    private static FrameworkElement Report(NetLabReport r)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = $"Tested over {r.Connection} at {r.At:HH:mm}.", Style = Ui.Style("Muted"), Margin = new Thickness(0, 0, 0, 10) });

        if (r.Grade is { } g)
        {
            var (fg, bg) = g switch { BloatGrade.APlus or BloatGrade.A => ("GoodBrush", "GoodSoftBrush"), BloatGrade.B => ("WarnBrush", "WarnSoftBrush"), _ => ("BadBrush", "BadSoftBrush") };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var big = Ui.Badge($"Bufferbloat grade {NetLabReport.GradeText(g)}", fg, bg);
            row.Children.Add(big);
            row.Children.Add(new TextBlock { Text = $"   Download {r.DownMbps:0} Mbps · Upload {r.UpMbps:0} Mbps", Style = Ui.Style("Dim"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(row);
        }

        var grid = Kit.Grid(200, 4, 10);
        void Box(string title, LatencyStats? s, string host)
        {
            var b = new StackPanel();
            b.Children.Add(new TextBlock { Text = title, Style = Ui.Style("Muted") });
            if (s is null || !s.Any) b.Children.Add(new TextBlock { Text = s is null ? "Not measured" : "No replies", Style = Ui.Style("H3"), FontSize = 15 });
            else
            {
                b.Children.Add(new TextBlock { Text = $"{s.Median:0} ms", Style = Ui.Style("H3"), FontSize = 18 });
                b.Children.Add(new TextBlock { Text = $"jitter {s.Jitter:0.0} ms · loss {s.LossPct:0.#}%", Style = Ui.Style("Muted") });
                b.Children.Add(new TextBlock { Text = $"95% under {s.P95:0} ms · {s.Spikes} spike(s)", Style = Ui.Style("Muted") });
            }
            if (host.Length > 0) b.Children.Add(new TextBlock { Text = host, Style = Ui.Style("Muted"), Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0) });
            grid.Children.Add(new Border { Style = Ui.Style("Inset"), Child = b });
        }
        if (r.RouterHost.Length > 0) Box("Your router", r.Router, r.RouterHost);
        Box(r.TargetLabel + ", at rest", r.Idle, r.TargetHost);
        if (r.Download is not null || r.Upload is not null)
        {
            Box("While downloading", r.Download, "");
            Box("While uploading", r.Upload, "");
        }
        sp.Children.Add(grid);

        foreach (var f in r.Findings)
        {
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var tag = f.Problem ? Ui.Badge("Problem", "BadBrush", "BadSoftBrush") : Ui.Badge("Note", "TextDimBrush", "Surface3Brush");
            DockPanel.SetDock(tag, Dock.Right); tag.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(tag);
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = f.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            t.Children.Add(new TextBlock { Text = f.Detail, Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            t.Children.Add(new TextBlock { Text = f.Fix, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) });
            row.Children.Add(t);
            sp.Children.Add(row);
        }
        var c = Kit.Card(sp, "Result"); c.Margin = new Thickness(0, 14, 0, 0);
        return c;
    }
}

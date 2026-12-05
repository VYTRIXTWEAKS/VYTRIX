using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Stutter Flight Recorder: press a hotkey after a stutter and see what caused it.</summary>
public sealed class FlightRecorderPage : PageBase
{
    public override string PageTitle => "Flight Recorder";
    public override string PageSubtitle => $"VYTRIX keeps the last two minutes of your PC's activity in memory. When a game stutters, press {FlightRecorder.HotkeyText} and it saves that moment and shows what caused it.";

    private readonly TextBlock _status = new() { Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _list = new();
    private bool _allowed;

    protected override void Build()
    {
        _allowed = ProGate.Banner(Body, Shell, "The Flight Recorder");
        var save = Ui.IconButton("IcoPlus", "Save a moment now", "Ghost");
        save.Click += (_, _) =>
        {
            if (FlightRecorder.SaveMoment() is null) Shell.Toast(FlightRecorder.Running ? "Not enough recorded yet; wait a few seconds." : "Turn the Flight Recorder on first.", ToastKind.Info);
        };
        HeaderActions.Children.Add(save);

        var row = new DockPanel();
        var toggle = Kit.Switch(Settings.Current.FlightRecorder && _allowed, "Flight Recorder");
        toggle.IsEnabled = _allowed;
        DockPanel.SetDock(toggle, Dock.Right);
        toggle.Click += (_, _) =>
        {
            Settings.Current.FlightRecorder = toggle.IsChecked == true;
            Settings.Save();
            FlightRecorder.SetEnabled(Settings.Current.FlightRecorder);
            Update();
        };
        row.Children.Add(toggle);
        var t = new StackPanel();
        t.Children.Add(new TextBlock { Text = "Record in the background", FontWeight = FontWeights.SemiBold });
        t.Children.Add(new TextBlock { Text = $"Uses VYTRIX's once-a-second readings plus which apps use CPU. Nothing leaves your PC. Press {FlightRecorder.HotkeyText} any time, even in a fullscreen game.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap });
        t.Children.Add(_status);
        row.Children.Add(t);
        Body.Children.Add(Kit.Card(row));
        Body.Children.Add(Kit.Section("Saved moments"));
        Body.Children.Add(_list);
        FlightRecorder.Saved += _ => Dispatcher.BeginInvoke(Render);
    }

    public override void OnShown() { Update(); Render(); }

    private void Update() => _status.Text = !FlightRecorder.Running ? "Off."
        : FlightRecorder.MeasuringFrames ? $"Recording, including {GameWatcher.Current?.Name}'s frame times."
        : GameWatcher.Current is { } g ? $"Recording. {g.Name} is running, but frame times need administrator mode (Run as admin)."
        : "Recording. Start a game to include its frame times (administrator mode needed for those).";

    private void Render()
    {
        _list.Children.Clear();
        var recs = FlightRecorder.Recordings();
        if (recs.Count == 0) { _list.Children.Add(Kit.EmptyState("IcoClock", "No saved moments yet", $"Turn the recorder on, play, and press {FlightRecorder.HotkeyText} right after a stutter.")); return; }
        foreach (var r in recs.Take(10)) _list.Children.Add(Card(r));
    }

    private static Border Card(FlightRecording r)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = $"{r.At:ddd d MMM, HH:mm:ss}{(r.Game is { } g ? $" · {g}" : "")}", Style = Ui.Style("H3"), FontSize = 14.5 });
        sp.Children.Add(new TextBlock
        {
            Text = r.HadFrames ? $"{r.Stutters} stutter{(r.Stutters == 1 ? "" : "s")} in the last 20 seconds (typical frame {r.MedianFrameMs:0.0} ms)." : "No frame times in this recording, so VYTRIX looked for spikes in the last 20 seconds instead.",
            Style = Ui.Style("Muted"), Margin = new Thickness(0, 2, 0, 8),
        });
        var chart = new Sparkline { Height = 46, Stroke = Ui.Res("AccentBrush"), AutoScale = true, Margin = new Thickness(0, 0, 0, 8) };
        chart.SetValues(r.HadFrames ? [.. r.Samples.Select(s => s.FrameMax ?? 0)] : [.. r.Samples.Select(s => Math.Max(0, s.Cpu))]);
        sp.Children.Add(chart);
        sp.Children.Add(new TextBlock { Text = r.HadFrames ? "Longest frame each second over the last two minutes" : "CPU use over the last two minutes", Style = Ui.Style("Muted"), FontSize = 11, Margin = new Thickness(0, 0, 0, 10) });
        if (r.Findings.Count == 0)
            sp.Children.Add(new TextBlock { Text = r.HadFrames ? "No stutters in the last 20 seconds before you pressed the hotkey." : "Nothing unusual happened on the PC in the last 20 seconds.", TextWrapping = TextWrapping.Wrap });
        foreach (var f in r.Findings)
        {
            var line = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            line.Children.Add(new TextBlock { Text = (f.FrameMs > 0 ? $"{f.At:HH:mm:ss} · {f.FrameMs:0} ms frame · " : $"{f.At:HH:mm:ss} · ") + f.Cause, FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap });
            line.Children.Add(new TextBlock { Text = f.Detail, Style = Ui.Style("Dim"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(line);
        }
        var c = Kit.Card(sp); c.Margin = new Thickness(0, 0, 0, 10);
        return c;
    }
}

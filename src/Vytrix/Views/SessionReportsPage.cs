using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Game Session Reports: a report card after every game, compared with your earlier sessions.</summary>
public sealed class SessionReportsPage : PageBase
{
    public override string PageTitle => "Session Reports";
    public override string PageSubtitle => "VYTRIX notices when a game starts, records the session quietly, and gives you a report card when you quit.";

    private readonly TextBlock _status = new() { Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _list = new();

    protected override void Build()
    {
        bool allowed = ProGate.Banner(Body, Shell, "Session Reports");
        var row = new DockPanel();
        var toggle = Kit.Switch(Settings.Current.SessionReports && allowed, "Session Reports");
        toggle.IsEnabled = allowed;
        DockPanel.SetDock(toggle, Dock.Right);
        toggle.Click += (_, _) =>
        {
            Settings.Current.SessionReports = toggle.IsChecked == true;
            Settings.Save();
            GameSessions.SetEnabled(Settings.Current.SessionReports);
            Update();
        };
        row.Children.Add(toggle);
        var t = new StackPanel();
        t.Children.Add(new TextBlock { Text = "Report on my game sessions", FontWeight = FontWeights.SemiBold });
        t.Children.Add(new TextBlock { Text = "Games are recognised from Windows' own game list. FPS, 1% lows and stutters need administrator mode; without it you still get time played, CPU, GPU and temperatures. Reports stay on this PC.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap });
        t.Children.Add(_status);
        row.Children.Add(t);
        Body.Children.Add(Kit.Card(row));
        var known = GameWatcher.KnownGames();
        Body.Children.Add(new TextBlock { Text = known.Count == 0 ? "Windows hasn't recognised any games on this PC yet." : $"Games Windows recognises here: {string.Join(", ", known.Select(GameWatcher.FriendlyName).Distinct().OrderBy(x => x))}.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10, 0, 0) });
        Body.Children.Add(Kit.Section("Your sessions"));
        Body.Children.Add(_list);
        GameSessions.Finished += _ => Dispatcher.BeginInvoke(Render);
    }

    public override void OnShown() { Update(); Render(); }

    private void Update() => _status.Text = !Settings.Current.SessionReports ? "Off."
        : GameSessions.Recording ? $"Recording {GameSessions.CurrentGame} now{(FrameCapture.CanRun ? ", including frame times" : " (frame times need administrator mode)")}."
        : "Waiting for a game to start.";

    private void Render()
    {
        _list.Children.Clear();
        var h = GameSessions.History();
        if (h.Count == 0) { _list.Children.Add(Kit.EmptyState("IcoGaming", "No sessions yet", "Play a game for at least a minute with this on, and your first report card appears here when you quit.")); return; }
        foreach (var r in h.Take(15)) _list.Children.Add(Card(r));
    }

    private static Border Card(SessionReport r)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = $"{r.Game} · {r.Start:ddd d MMM, HH:mm} · {(int)r.Duration.TotalHours}h {r.Duration.Minutes:00}m", Style = Ui.Style("H3"), FontSize = 14.5 });
        var stats = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 10, 0, 8) };
        void Stat(string value, string label, string? delta = null)
        {
            var s = new StackPanel();
            s.Children.Add(new TextBlock { Text = value, FontSize = 19, FontWeight = FontWeights.SemiBold });
            s.Children.Add(new TextBlock { Text = label + (delta is null ? "" : $"  {delta}"), Style = Ui.Style("Muted"), FontSize = 11.5 });
            stats.Children.Add(s);
        }
        static string? Delta(double? pct) => pct is { } p ? $"{p:+0;-0}% vs usual" : null;
        if (r.HadFrames)
        {
            Stat($"{r.AvgFps:0}", "average FPS", Delta(r.AvgFpsVsUsualPct));
            Stat($"{r.Low1Fps:0}", "1% low FPS", Delta(r.LowVsUsualPct));
            Stat($"{r.Stutters}", "stutters");
        }
        else Stat("–", "FPS (needs admin)");
        Stat(r.MaxGpuTemp >= 0 ? $"{r.MaxGpuTemp:0} °C" : "–", "hottest GPU");
        sp.Children.Add(stats);
        sp.Children.Add(new TextBlock { Text = $"Average CPU {Math.Max(0, r.AvgCpu):0}% · GPU {Math.Max(0, r.AvgGpu):0}%", Style = Ui.Style("Muted") });
        if (r.AvgFpsVsUsualPct is <= -10 || r.LowVsUsualPct is <= -15)
            sp.Children.Add(Kit.Notice("This session ran noticeably worse than your usual. The worst stutters below, a heat check (hottest GPU), or Restore Center → Time Machine can show what changed.", "warn"));
        if (r.WorstStutters.Count > 0)
        {
            sp.Children.Add(new TextBlock { Text = "WORST STUTTERS", Style = Ui.Style("Label"), Margin = new Thickness(0, 10, 0, 4) });
            foreach (var f in r.WorstStutters)
            {
                sp.Children.Add(new TextBlock { Text = $"{f.At:HH:mm:ss} · {f.FrameMs:0} ms · {f.Cause}", FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(new TextBlock { Text = f.Detail, Style = Ui.Style("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            }
        }
        var c = Kit.Card(sp); c.Margin = new Thickness(0, 0, 0, 10);
        return c;
    }
}

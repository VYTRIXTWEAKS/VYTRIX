using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>
/// Tweak Proof Lab: measures a game's real frame times with a tweak off and on (several alternating rounds),
/// then says, with statistics, whether it helps on this PC.
/// </summary>
public sealed class ProofLabPage : PageBase
{
    public override string PageTitle => "Proof Lab";
    public override string PageSubtitle => "Find out whether a tweak really helps on your PC. VYTRIX measures your game's frame times with it off and on, several times, and runs the statistics.";

    private readonly StackPanel _games = new();
    private readonly ComboBox _tweak = new() { Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _rounds = new() { Width = 120 };
    private readonly ComboBox _seconds = new() { Width = 120 };
    private readonly TextBlock _estimate = new() { Style = Ui.Style("Muted"), Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _run = new();
    private readonly StackPanel _history = new();
    private Button _start = null!;
    private (int Pid, string Name)? _game;
    private CancellationTokenSource? _cts;

    protected override void Build()
    {
        bool allowed = ProGate.Banner(Body, Shell, "The Proof Lab");
        if (!FrameCapture.CanRun)
            Body.Children.Add(Kit.Notice("Measuring frame times uses Windows' event tracing, which needs administrator mode. Click \"Run as admin\" at the bottom of the sidebar first.", "warn"));

        // 1. Game
        var s1 = new StackPanel();
        s1.Children.Add(new TextBlock { Text = "Open your game and go somewhere you can repeat exactly: a built-in benchmark is best, or stand still looking at the same busy view. Then come back and click Find my game.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var find = Ui.IconButton("IcoSearch", "Find my game", "Ghost");
        find.IsEnabled = FrameCapture.CanRun && allowed;
        find.HorizontalAlignment = HorizontalAlignment.Left;
        find.Click += async (_, _) => await FindAsync(find);
        s1.Children.Add(find);
        s1.Children.Add(_games);
        Body.Children.Add(Step(s1, "1. Your game", "DirectX 9, 10, 11 and 12 games. Vulkan and OpenGL games can't be measured this way."));

        // 2. Tweak
        var s2 = new StackPanel();
        foreach (var t in ProofLab.Testable())
            _tweak.Items.Add(new ComboBoxItem { Content = $"{t.Name}  ·  {t.ComponentLabel}{(t.GetState() == TweakState.Applied ? "  ·  on now" : "")}", Tag = t });
        if (_tweak.Items.Count > 0) _tweak.SelectedIndex = 0;
        s2.Children.Add(_tweak);
        s2.Children.Add(new TextBlock { Text = "Only tweaks that take effect immediately are listed, so they can be switched during the test. It ends exactly as it was before.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        Body.Children.Add(Step(s2, "2. The tweak to test", null));

        // 3. Length
        var s3 = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var r in new[] { 2, 3, 4 }) _rounds.Items.Add(new ComboBoxItem { Content = $"{r} rounds", Tag = r });
        foreach (var s in new[] { 30, 45, 60 }) _seconds.Items.Add(new ComboBoxItem { Content = $"{s} s each", Tag = s });
        _rounds.SelectedIndex = 1; _seconds.SelectedIndex = 0;
        _rounds.SelectionChanged += (_, _) => Estimate(); _seconds.SelectionChanged += (_, _) => Estimate();
        row.Children.Add(_rounds);
        _seconds.Margin = new Thickness(10, 0, 0, 0);
        row.Children.Add(_seconds);
        s3.Children.Add(row);
        s3.Children.Add(_estimate);
        _start = Ui.IconButton("IcoPlay", "Start the test", "Primary");
        _start.Margin = new Thickness(0, 14, 0, 0);
        _start.HorizontalAlignment = HorizontalAlignment.Left;
        _start.IsEnabled = false;
        _start.Click += async (_, _) => await StartAsync();
        s3.Children.Add(_start);
        Body.Children.Add(Step(s3, "3. Test length", "Each round records with the tweak off, then on. More rounds give a more certain answer."));
        Estimate();

        Body.Children.Add(_run);
        Body.Children.Add(Kit.Section("Past results"));
        Body.Children.Add(_history);
        Body.Children.Add(Kit.Section("How the verdict works"));
        Body.Children.Add(new TextBlock
        {
            Text = "VYTRIX records the time between frames straight from DirectX (the same events Microsoft's PresentMon tool uses), alternating the tweak off and on so slow changes like heat-up affect both sides equally. The first 3 seconds after each switch are ignored. Frames are grouped into one-second blocks and resampled 2,000 times to find the 95% range of the change in average FPS and 1% lows. It only says \"helps\" or \"makes it worse\" when that whole range is beyond ±1%; otherwise the honest answer is \"no measurable difference\".",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
        RenderHistory();
    }

    private static Border Step(UIElement content, string title, string? subtitle)
    {
        var c = Kit.Card(content, title, subtitle);
        c.Margin = new Thickness(0, 12, 0, 0);
        return c;
    }

    private void Estimate()
    {
        int r = (int)((ComboBoxItem)_rounds.SelectedItem).Tag, s = (int)((ComboBoxItem)_seconds.SelectedItem).Tag;
        int total = r * 2 * (s + 3);
        _estimate.Text = $"About {total / 60} min {total % 60:00} s in total, while you keep playing the same scene.";
    }

    private async Task FindAsync(Button find)
    {
        find.IsEnabled = false;
        _games.Children.Clear();
        _games.Children.Add(new TextBlock { Text = "Listening for frames for 4 seconds…", Style = Ui.Style("Muted"), Margin = new Thickness(0, 10, 0, 0) });
        List<(int Pid, string Name, double Fps)> found;
        try { found = await FrameCapture.FindGamesAsync(TimeSpan.FromSeconds(4)); }
        catch (Exception ex)
        {
            Log.Warn("prooflab", $"Frame capture failed: {ex.GetType().Name}: {ex.Message}");
            _games.Children.Clear();
            _games.Children.Add(Kit.Notice($"Windows didn't allow frame tracing: {ex.Message}", "warn"));
            find.IsEnabled = true;
            return;
        }
        _games.Children.Clear();
        if (found.Count == 0)
            _games.Children.Add(Kit.Notice("No game is drawing frames right now. Make sure it's running and not minimized (it can be in the background). Vulkan and OpenGL games can't be measured.", "warn"));
        foreach (var g in found.Take(5))
        {
            var rb = new RadioButton { Content = $"{g.Name}  ·  about {g.Fps:0} FPS", GroupName = "game", Margin = new Thickness(0, 8, 0, 0) };
            rb.Checked += (_, _) => { _game = (g.Pid, g.Name); _start.IsEnabled = FrameCapture.CanRun; };
            _games.Children.Add(rb);
            if (_games.Children.Count == 1) rb.IsChecked = true;
        }
        find.IsEnabled = true;
    }

    private async Task StartAsync()
    {
        if (_game is not { } game || _tweak.SelectedItem is not ComboBoxItem { Tag: Tweak t }) return;
        int rounds = (int)((ComboBoxItem)_rounds.SelectedItem).Tag, seconds = (int)((ComboBoxItem)_seconds.SelectedItem).Tag;
        var body = new StackPanel { MaxWidth = 460 };
        body.Children.Add(new TextBlock { Text = $"VYTRIX will turn \"{t.Name}\" off and on {rounds * 2} times while recording {game.Name}.", TextWrapping = TextWrapping.Wrap, Style = Ui.Style("Dim"), Margin = new Thickness(0, 0, 0, 8) });
        body.Children.Add(new TextBlock { Text = "1. Click Start, then switch to your game.\n2. Keep doing exactly the same thing (run the benchmark again, or stand still) until you hear the final sound.\n3. You'll hear a short sound each time the tweak switches.", TextWrapping = TextWrapping.Wrap, FontSize = 12.5 });
        if (t.Risk != Risk.Low) body.Children.Add(Kit.Notice($"This is a {t.RiskLabel.ToLowerInvariant()} tweak. It's switched on only during the test unless you keep it afterwards.", "warn"));
        if (!await Shell.ConfirmAsync("Start the test?", body, "Start")) return;

        _start.IsEnabled = false;
        _cts = new CancellationTokenSource();
        _run.Children.Clear();
        var phase = new TextBlock { Style = Ui.Style("H2"), FontSize = 18 };
        var detail = new TextBlock { Style = Ui.Style("Muted"), Margin = new Thickness(0, 4, 0, 0) };
        var live = new TextBlock { FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        var cancel = new Button { Content = "Stop the test", Style = Ui.Style("Ghost"), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        cancel.Click += (_, _) => _cts.Cancel();
        var sp = new StackPanel();
        sp.Children.Add(phase); sp.Children.Add(detail); sp.Children.Add(live); sp.Children.Add(cancel);
        var card = Kit.Card(sp, "Testing");
        card.Margin = new Thickness(0, 14, 0, 0);
        _run.Children.Add(card);

        var progress = new Progress<ProofLab.Progress>(p =>
        {
            phase.Text = $"Round {p.Round} of {p.Rounds}: tweak {(p.TweakOn ? "ON" : "OFF")}";
            detail.Text = p.Phase == "Settling" ? $"Letting things settle… {p.SecondsLeft}" : $"Recording… {p.SecondsLeft} s left";
            live.Text = p.LiveFps > 0 ? $"{p.LiveFps:0} FPS" : "";
        });
        try
        {
            var result = await ProofLab.RunAsync(t, game.Pid, game.Name, rounds, seconds, progress, _cts.Token);
            _run.Children.Clear();
            _run.Children.Add(ResultCard(result, t, fresh: true));
        }
        catch (OperationCanceledException) { _run.Children.Clear(); Shell.Toast("Test stopped. The tweak is back how it was.", ToastKind.Info); }
        catch (Exception ex) { _run.Children.Clear(); _run.Children.Add(Kit.Notice($"The test stopped: {ex.Message}", "warn")); }
        finally { _start.IsEnabled = _game is not null; RenderHistory(); }
    }

    private Border ResultCard(ProofResult r, Tweak? t, bool fresh)
    {
        var sp = new StackPanel();
        var (fg, bg) = r.Verdict switch { ProofVerdict.Helps => ("GoodBrush", "GoodSoftBrush"), ProofVerdict.Hurts => ("BadBrush", "BadSoftBrush"), _ => ("TextDimBrush", "Surface3Brush") };
        var badge = Ui.Badge(r.VerdictText, fg, bg);
        badge.Margin = new Thickness(0, 0, 0, 8);
        sp.Children.Add(badge);
        sp.Children.Add(new TextBlock { Text = $"{r.TweakName} in {r.Game}", Style = Ui.Style("H3"), FontSize = 14.5 });
        sp.Children.Add(new TextBlock { Text = $"{r.At:ddd d MMM, HH:mm} · {r.Rounds} rounds × {r.PhaseSeconds} s · {r.Off.Frames + r.On.Frames:N0} frames", Style = Ui.Style("Muted"), Margin = new Thickness(0, 2, 0, 10) });
        if (r.Verdict != ProofVerdict.NotEnoughData)
        {
            sp.Children.Add(Kit.KeyValue("Average FPS", $"{r.Off.AvgFps:0.0} → {r.On.AvgFps:0.0}   ({r.AvgChangePct:+0.0;-0.0}%, 95% range {r.AvgLowPct:+0.0;-0.0}% to {r.AvgHighPct:+0.0;-0.0}%)"));
            sp.Children.Add(Kit.KeyValue("1% lows", $"{r.Off.Low1Fps:0.0} → {r.On.Low1Fps:0.0}   ({r.LowChangePct:+0.0;-0.0}%, 95% range {r.LowLowPct:+0.0;-0.0}% to {r.LowHighPct:+0.0;-0.0}%)"));
        }
        else sp.Children.Add(new TextBlock { Text = "Too few frames were recorded. Make sure the game keeps running (not minimized) for the whole test.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap });
        string advice = r.Verdict switch
        {
            ProofVerdict.Helps => "This tweak made a real difference in this game. Keeping it on is worth it.",
            ProofVerdict.Hurts => "This tweak made this game run worse. Leave it off.",
            ProofVerdict.NoDifference => "Any effect is smaller than the normal run-to-run variation. Keep it only if you want it for another reason.",
            _ => "",
        };
        if (advice.Length > 0) sp.Children.Add(new TextBlock { Text = advice, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        if (fresh && t is not null && r.Verdict != ProofVerdict.NotEnoughData)
        {
            var on = new Button { Content = "Turn it on", Style = Ui.Style(r.Verdict == ProofVerdict.Helps ? "Primary" : "Ghost") };
            on.Click += async (_, _) => await Kit.RunAsync(on, () => TweakEngine.ApplyAsync(t, $"Kept on after the Proof Lab: {r.VerdictText.ToLowerInvariant()}"));
            var off = new Button { Content = "Turn it off", Style = Ui.Style(r.Verdict == ProofVerdict.Helps ? "Ghost" : "Primary"), Margin = new Thickness(8, 0, 0, 0) };
            off.Click += async (_, _) => await Kit.RunAsync(off, () => TweakEngine.RevertAsync(t));
            var buttons = Kit.Row(on, off);
            buttons.Margin = new Thickness(0, 12, 0, 0);
            sp.Children.Add(buttons);
        }
        var card = Kit.Card(sp, fresh ? "Result" : null);
        card.Margin = new Thickness(0, fresh ? 14 : 0, 0, fresh ? 0 : 10);
        return card;
    }

    private void RenderHistory()
    {
        _history.Children.Clear();
        var h = ProofLab.History();
        if (h.Count == 0) { _history.Children.Add(new TextBlock { Text = "No tests yet.", Style = Ui.Style("Muted") }); return; }
        foreach (var r in h.Take(10)) _history.Children.Add(ResultCard(r, null, fresh: false));
    }
}

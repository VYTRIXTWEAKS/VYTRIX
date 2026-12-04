using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>
/// The Tweak Library: a filter rail on the left (component, "new", state), a summary of what's on,
/// and compact rows grouped by component. Rows expand for the full explanation, and a
/// selection mode turns several tweaks on or off at once after one review.
/// </summary>
public sealed class TweaksPage : PageBase
{
    public override string PageTitle => "Tweak Library";
    public override string PageSubtitle => "Documented Windows settings only. Each one shows its real effect and risk, and turns off with one click.";

    private sealed class Group
    {
        public TweakComponent Component;
        public FrameworkElement Root = null!;
        public TextBlock Summary = null!;
        public StackPanel Rows = null!;
        public List<TweakView> Views = [];
        public FrameworkElement? NoTweaks;
    }

    private sealed record RailEntry(RadioButton Button, TextBlock Count, Meter? Bar);

    private readonly List<TweakView> _views = [];
    private readonly List<Group> _groups = [];
    private readonly Dictionary<string, RailEntry> _rail = [];
    private readonly StackPanel _list = new();
    private readonly TextBlock _shownCount = new() { Style = Ui.Style("Muted"), Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private string _query = "";
    private string _scope = "all";            // "all", "new" or a component name
    private string _stateFilter = "any";      // "any", "on", "off", "unsupported"
    private TextBox _search = null!;
    private Border? _empty;
    private bool _selecting;
    private Button _selectButton = null!;

    // Summary
    private readonly RingGauge _ring = new() { Width = 74, Height = 74, Thickness = 7 };
    private readonly TextBlock _ringText = new() { FontSize = 17, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _headline = new() { Style = Ui.Style("H2"), FontSize = 18 };
    private readonly TextBlock _sumByUs = Stat(), _sumAlready = Stat(), _sumOff = Stat(), _sumAdmin = Stat();

    // Selection bar
    private readonly Border _selectionBar;
    private readonly TextBlock _selectionText = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    public TweaksPage()
    {
        var bar = new DockPanel();
        _selectionText.Margin = new Thickness(4, 0, 18, 0);
        DockPanel.SetDock(_selectionText, Dock.Left);
        bar.Children.Add(_selectionText);
        var on = Ui.IconButton("IcoCheck", "Turn on", "Primary");
        var off = new Button { Content = "Turn off", Style = Ui.Style("Ghost"), Margin = new Thickness(8, 0, 0, 0) };
        var clear = new Button { Content = "Clear", Style = Ui.Style("Ghost"), Margin = new Thickness(8, 0, 0, 0) };
        on.Click += async (_, _) => await BatchAsync(true);
        off.Click += async (_, _) => await BatchAsync(false);
        clear.Click += (_, _) => { foreach (var v in _views) v.IsSelected = false; };
        var buttons = Kit.Row(on, off, clear);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Children.Add(buttons);
        _selectionBar = new Border
        {
            Style = Ui.Style("Card"), Background = Ui.Res("Surface2Brush"), BorderBrush = Ui.Res("BorderStrongBrush"),
            Padding = new Thickness(16, 10, 12, 10), Margin = new Thickness(0, 0, 0, 22), MinWidth = 520,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 0, Opacity = 0.55, Color = Colors.Black }, Child = bar,
        };
    }

    private static TextBlock Stat() => new() { FontSize = 20, FontWeight = FontWeights.SemiBold };

    protected override void Build()
    {
        _search = Kit.Search("Search 100+ tweaks…", q => { _query = q.Trim(); Filter(); }, 300);
        _selectButton = new Button { Content = "Select", Style = Ui.Style("Ghost"), Margin = new Thickness(10, 0, 0, 0), ToolTip = "Select several tweaks and turn them on or off together" };
        _selectButton.Click += (_, _) => SetSelecting(!_selecting);
        HeaderActions.Children.Add(_search);
        HeaderActions.Children.Add(_selectButton);

        // Layout: rail | list, with the selection bar floating over the list.
        var root = (DockPanel)Content;
        root.Children.Remove(Scroller);
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        split.ColumnDefinitions.Add(new ColumnDefinition());
        var railScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = BuildRail(), Focusable = false, Margin = new Thickness(24, 4, 0, 16) };
        split.Children.Add(railScroll);
        var right = new Grid();
        Grid.SetColumn(right, 1);
        Body.Margin = new Thickness(16, 4, 32, 96);
        right.Children.Add(Scroller);
        right.Children.Add(_selectionBar);
        split.Children.Add(right);
        root.Children.Add(split);

        Body.Children.Add(BuildSummary());
        var listHead = new DockPanel { Margin = new Thickness(0, 22, 0, 6) };
        listHead.Children.Add(_shownCount);
        Body.Children.Add(listHead);
        Body.Children.Add(_list);

        foreach (var c in Components.All)
        {
            var grp = new Group { Component = c.Id };
            var rootPanel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            var head = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
            var ico = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = Ui.Res("AccentSoftBrush"), Child = Ui.IconPath(c.Icon, 15, "AccentHoverBrush") };
            DockPanel.SetDock(ico, Dock.Left);
            head.Children.Add(ico);
            var titles = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var tl = new StackPanel { Orientation = Orientation.Horizontal };
            tl.Children.Add(new TextBlock { Text = c.Label, Style = Ui.Style("H2"), FontSize = 15.5 });
            grp.Summary = new TextBlock { Style = Ui.Style("Muted"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 1) };
            tl.Children.Add(grp.Summary);
            titles.Children.Add(tl);
            titles.Children.Add(new TextBlock { Text = c.Blurb, Style = Ui.Style("Muted") });
            head.Children.Add(titles);
            rootPanel.Children.Add(head);

            grp.Rows = new StackPanel();
            foreach (var t in TweakCatalog.All.Where(t => t.Component == c.Id).OrderBy(t => t.Risk).ThenBy(t => t.Name))
            {
                var v = new TweakView(t, row: true);
                v.SelectionChanged += _ => UpdateSelectionBar();
                grp.Views.Add(v);
                _views.Add(v);
                grp.Rows.Children.Add(v);
            }
            if (grp.Views.Count > 0)
                rootPanel.Children.Add(new Border { Style = Ui.Style("Card"), Padding = new Thickness(0, 4, 0, 4), Child = grp.Rows });
            else
                rootPanel.Children.Add(grp.NoTweaks = NoTweaksNote(c.Id));
            grp.Root = rootPanel;
            _groups.Add(grp);
            _list.Children.Add(rootPanel);
        }
        _empty = Kit.EmptyState("IcoSearch", "No tweaks match", "Try a different search, category or state.");
        _list.Children.Add(_empty);
        TweakEngine.TweakChanged += _ => Dispatcher.BeginInvoke(() => { RefreshCounts(); });
        Filter();
    }

    // ───────────────────────── Rail

    private StackPanel BuildRail()
    {
        var rail = new StackPanel();
        rail.Children.Add(RailLabel("BROWSE"));
        rail.Children.Add(RailItem("all", "All tweaks", "IcoTweaks", "scope", withBar: false));
        rail.Children.Add(RailItem("new", "New in VYTRIX 2", "IcoSparkle", "scope", withBar: false));
        rail.Children.Add(RailLabel("BY PART OF YOUR PC"));
        foreach (var c in Components.All) rail.Children.Add(RailItem(c.Id.ToString(), c.Label, c.Icon, "scope", withBar: true, tip: c.Blurb));
        rail.Children.Add(RailLabel("STATE"));
        rail.Children.Add(RailItem("any", "Any state", "IcoList", "state", withBar: false, count: false));
        rail.Children.Add(RailItem("on", "On", "IcoCheck", "state", withBar: false, count: false));
        rail.Children.Add(RailItem("off", "Off", "IcoClose", "state", withBar: false, count: false));
        rail.Children.Add(RailItem("unsupported", "Not supported here", "IcoInfo", "state", withBar: false, count: false));
        _rail["all"].Button.IsChecked = true;
        _rail["any"].Button.IsChecked = true;
        return rail;
    }

    private static TextBlock RailLabel(string text) => new() { Text = text, Style = Ui.Style("Label"), Margin = new Thickness(12, 16, 0, 6) };

    private RadioButton RailItem(string key, string label, string icon, string group, bool withBar, string? tip = null, bool count = true)
    {
        var content = new StackPanel();
        var line = new DockPanel();
        var n = new TextBlock { FontSize = 11.5, Foreground = Ui.Res("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center, Visibility = count ? Visibility.Visible : Visibility.Collapsed };
        DockPanel.SetDock(n, Dock.Right);
        line.Children.Add(n);
        line.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis });
        content.Children.Add(line);
        Meter? bar = null;
        if (withBar)
        {
            bar = new Meter { Height = 3, Margin = new Thickness(0, 6, 0, 0), Fill = Ui.Res("AccentBrush") };
            content.Children.Add(bar);
        }
        var rb = new RadioButton
        {
            Content = content, Tag = Ui.Icon(icon.StartsWith("Ico") && Application.Current.Resources.Contains(icon) ? icon : "IcoTweaks"),
            Style = Ui.Style("RailItem"), GroupName = "rail-" + group, ToolTip = tip,
        };
        System.Windows.Automation.AutomationProperties.SetName(rb, label);
        rb.Checked += (_, _) =>
        {
            if (group == "scope") _scope = key; else _stateFilter = key;
            Filter();
            Scroller.ScrollToTop();
        };
        _rail[key] = new RailEntry(rb, n, bar);
        return rb;
    }

    // ───────────────────────── Summary

    private Border BuildSummary()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        _ring.Stroke = Ui.Res("AccentBrush");
        var ringHost = new Grid { Width = 74, Height = 74, VerticalAlignment = VerticalAlignment.Center };
        ringHost.Children.Add(_ring);
        ringHost.Children.Add(_ringText);
        g.Children.Add(ringHost);

        var right = new StackPanel { Margin = new Thickness(22, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_headline);
        right.Children.Add(new TextBlock { Text = "Everything VYTRIX turns on is recorded first, so any tweak goes back to exactly how it was.", Style = Ui.Style("Muted"), Margin = new Thickness(0, 3, 0, 12), TextWrapping = TextWrapping.Wrap });
        var stats = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        stats.Children.Add(StatBlock(_sumByUs, "Applied by VYTRIX", "AccentHoverBrush"));
        stats.Children.Add(StatBlock(_sumAlready, "Already on in Windows", "GoodBrush"));
        stats.Children.Add(StatBlock(_sumOff, "Available to turn on", "TextBrush"));
        stats.Children.Add(StatBlock(_sumAdmin, "Need administrator", "WarnBrush"));
        right.Children.Add(stats);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);

        var card = new Border { Style = Ui.Style("Card"), Padding = new Thickness(22, 18, 22, 18), Child = g };
        card.Background = new LinearGradientBrush(((SolidColorBrush)Ui.Res("SurfaceBrush")).Color, ((SolidColorBrush)Ui.Res("Surface2Brush")).Color, 0);
        return card;
    }

    private static StackPanel StatBlock(TextBlock value, string label, string brush)
    {
        value.Foreground = Ui.Res(brush);
        var sp = new StackPanel();
        sp.Children.Add(value);
        sp.Children.Add(new TextBlock { Text = label, Style = Ui.Style("Muted"), FontSize = 11.5 });
        return sp;
    }

    private void RefreshCounts()
    {
        foreach (var v in _views) v.Sync();
        int total = _views.Count;
        int supported = _views.Count(v => v.LastState != TweakState.Unsupported);
        int on = _views.Count(v => v.LastState == TweakState.Applied);
        int byUs = _views.Count(v => v.LastState == TweakState.Applied && v.Tweak.AppliedByVytrix);
        int off = _views.Count(v => v.LastState is TweakState.NotApplied or TweakState.Partial);
        int admin = _views.Count(v => v.LastState is TweakState.NotApplied or TweakState.Partial && v.Tweak.RequiresAdmin && !Elevation.IsAdmin);
        _ring.Value = supported == 0 ? 0 : on * 100.0 / supported;
        _ringText.Text = $"{(supported == 0 ? 0 : (int)Math.Round(on * 100.0 / supported))}%";
        _headline.Text = $"{on} of {supported} tweaks are on";
        _sumByUs.Text = byUs.ToString();
        _sumAlready.Text = (on - byUs).ToString();
        _sumOff.Text = off.ToString();
        _sumAdmin.Text = admin.ToString();

        _rail["all"].Count.Text = total.ToString();
        _rail["new"].Count.Text = _views.Count(v => TweakCatalog.IsNew(v.Tweak)).ToString();
        foreach (var c in Components.All)
        {
            var mine = _views.Where(v => v.Tweak.Component == c.Id).ToList();
            var e = _rail[c.Id.ToString()];
            int sup = mine.Count(v => v.LastState != TweakState.Unsupported), onHere = mine.Count(v => v.LastState == TweakState.Applied);
            e.Count.Text = mine.Count == 0 ? "–" : $"{onHere}/{sup}";
            if (e.Bar is not null) { e.Bar.Value = sup == 0 ? 0 : onHere * 100.0 / sup; e.Bar.Visibility = mine.Count == 0 ? Visibility.Collapsed : Visibility.Visible; }
        }
        foreach (var grp in _groups)
        {
            int sup = grp.Views.Count(v => v.LastState != TweakState.Unsupported), onHere = grp.Views.Count(v => v.LastState == TweakState.Applied);
            grp.Summary.Text = grp.Views.Count == 0 ? "no tweaks, by design" : $"{onHere} of {sup} on";
        }
    }

    // ───────────────────────── Filtering

    public override void OnShown() { RefreshCounts(); Filter(); }

    private bool Matches(Tweak t, TweakState st) =>
        (_stateFilter == "any" || (_stateFilter == "on" && st == TweakState.Applied) || (_stateFilter == "off" && st is TweakState.NotApplied or TweakState.Partial) || (_stateFilter == "unsupported" && st == TweakState.Unsupported))
        && (_scope == "all" || (_scope == "new" && TweakCatalog.IsNew(t)) || _scope == t.Component.ToString())
        && (_query.Length == 0 || t.Name.Contains(_query, StringComparison.OrdinalIgnoreCase) || t.Description.Contains(_query, StringComparison.OrdinalIgnoreCase)
            || t.ExpectedEffect.Contains(_query, StringComparison.OrdinalIgnoreCase) || t.Explanation.Contains(_query, StringComparison.OrdinalIgnoreCase)
            || t.ComponentLabel.Contains(_query, StringComparison.OrdinalIgnoreCase));

    private void Filter()
    {
        if (_views.Count == 0) return;
        int shown = 0;
        bool browsing = _query.Length == 0 && _stateFilter == "any";
        foreach (var grp in _groups)
        {
            TweakView? last = null;
            int visible = 0;
            foreach (var v in grp.Views)
            {
                bool ok = Matches(v.Tweak, v.LastState);
                v.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
                v.ShowDivider = true;
                if (ok) { visible++; last = v; }
            }
            if (last is not null) last.ShowDivider = false;
            shown += visible;
            bool inScope = _scope == "all" || _scope == grp.Component.ToString();
            // A part with no tweaks still explains why when you browse it, not when searching.
            bool show = visible > 0 || (grp.Views.Count == 0 && browsing && inScope);
            grp.Root.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        _shownCount.Text = shown == _views.Count ? $"All {shown} tweaks" : $"{shown} of {_views.Count} tweaks shown";
        if (_empty is not null) _empty.Visibility = _groups.Any(g => g.Root.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Explains, honestly, why a component has no tweaks.</summary>
    private Border NoTweaksNote(TweakComponent c)
    {
        string text = c switch
        {
            TweakComponent.Memory => "There are no memory tweaks, by design. Windows already uses spare RAM as a cache and frees it instantly when an app needs it. \"RAM cleaners\", standby-list purges and paging-file tricks make things slower, not faster. The Memory page shows what is really using your RAM.",
            _ => "No documented, measurable tweaks are available for this area.",
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = text, Style = Ui.Style("Dim"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        if (c == TweakComponent.Memory)
        {
            var open = new Button { Content = "Open Memory page", Style = Ui.Style("Ghost"), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += (_, _) => Shell.Navigate("memory");
            sp.Children.Add(open);
        }
        return new Border { Style = Ui.Style("Card"), Child = sp };
    }

    // ───────────────────────── Selection

    private void SetSelecting(bool on)
    {
        _selecting = on;
        _selectButton.Content = on ? "Done" : "Select";
        foreach (var v in _views) v.Selectable = on;
        UpdateSelectionBar();
    }

    private void UpdateSelectionBar()
    {
        int n = _views.Count(v => v.IsSelected);
        _selectionText.Text = n == 0 ? "Tick tweaks to turn them on or off together" : $"{n} selected";
        _selectionBar.Visibility = _selecting ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task BatchAsync(bool on)
    {
        var picked = _views.Where(v => v.IsSelected).Select(v => v.Tweak).ToList();
        if (picked.Count == 0) { Shell.Toast("Tick at least one tweak first.", ToastKind.Info); return; }
        var change = picked.Where(t => t.GetState() is var s && s != TweakState.Unsupported && (on ? s != TweakState.Applied : s == TweakState.Applied)).ToList();
        var needAdmin = change.Where(t => t.RequiresAdmin && !Elevation.IsAdmin).ToList();
        change = change.Except(needAdmin).ToList();
        if (!on) change = change.Where(t => t.AppliedByVytrix).ToList();   // only undo what VYTRIX did; settings you chose in Windows stay
        if (change.Count == 0)
        {
            Shell.Toast(needAdmin.Count > 0 ? "Those tweaks need administrator mode. Click \"Run as admin\" at the bottom of the sidebar." : on ? "All selected tweaks are already on." : "None of the selected tweaks were turned on by VYTRIX, so there's nothing to undo.", ToastKind.Info);
            return;
        }

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = on ? "These tweaks will be turned on. Each previous value is saved first." : "These tweaks will be turned off and their previous values restored.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var list = new StackPanel();
        foreach (var t in change)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var badge = on && t.Risk != Risk.Low ? Kit.RiskBadge(t.Risk) : null;
            if (badge is not null) { DockPanel.SetDock(badge, Dock.Right); row.Children.Add(badge); }
            row.Children.Add(new TextBlock { Text = "• " + t.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 });
            list.Children.Add(row);
        }
        body.Children.Add(new Border { Style = Ui.Style("Inset"), Child = new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list } });
        if (needAdmin.Count > 0) body.Children.Add(Kit.Notice($"{needAdmin.Count} selected tweak(s) need administrator mode and will be skipped.", "warn"));
        if (on && change.Any(t => t.Risk != Risk.Low)) body.Children.Add(Kit.Notice("Some of these are Moderate or Advanced. Open each one's details if you're unsure what it does.", "warn"));
        var after = change.Select(t => t.AppliesAfter).Where(a => a is not null).Distinct().ToList();
        if (after.Count > 0) body.Children.Add(new TextBlock { Text = $"Some changes take effect after: {string.Join(", ", after).ToLowerInvariant()}.", Style = Ui.Style("Muted"), Margin = new Thickness(0, 8, 0, 0) });
        if (!await Shell.ConfirmAsync(on ? $"Turn on {change.Count} tweak{(change.Count == 1 ? "" : "s")}?" : $"Turn off {change.Count} tweak{(change.Count == 1 ? "" : "s")}?", body, on ? "Turn on" : "Turn off", danger: on && change.Any(t => t.Risk == Risk.Advanced))) return;

        int ok = 0;
        var failed = new List<string>();
        foreach (var t in change)
        {
            var (good, msg) = on ? await TweakEngine.ApplyAsync(t, "Turned on together from the Tweak Library") : await TweakEngine.RevertAsync(t);
            if (good) ok++; else { failed.Add(t.Name); Log.Warn("tweaks", $"Batch {(on ? "apply" : "revert")} failed for {t.Id}: {msg}"); }
        }
        RefreshCounts();
        Filter();
        foreach (var v in _views) v.IsSelected = false;
        Shell.Toast(failed.Count == 0
            ? $"{(on ? "Turned on" : "Turned off")} {ok} tweak{(ok == 1 ? "" : "s")}."
            : $"{(on ? "Turned on" : "Turned off")} {ok}; {failed.Count} didn't work: {string.Join(", ", failed.Take(3))}{(failed.Count > 3 ? "…" : "")}. Details are in the log.",
            failed.Count == 0 ? ToastKind.Success : ToastKind.Warning);
    }

    /// <summary>Shows only the tweaks added in 2.0 (from the What's new window).</summary>
    public void ShowNew()
    {
        _search.Text = "";
        _rail["any"].Button.IsChecked = true;
        _rail["new"].Button.IsChecked = true;
    }

    /// <summary>Scrolls to a tweak and expands its details (used by search and recommendations).</summary>
    public void Focus(string id)
    {
        _search.Text = "";
        _rail["all"].Button.IsChecked = true;
        _rail["any"].Button.IsChecked = true;
        var v = _views.FirstOrDefault(x => x.Tweak.Id == id);
        if (v is null) return;
        v.ExpandDetails();
        Dispatcher.BeginInvoke(() => v.BringIntoView(new Rect(0, 0, 10, 200)), System.Windows.Threading.DispatcherPriority.Loaded);
        v.Background = Ui.Res("AccentSoftBrush");
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) => { timer.Stop(); v.Background = Brushes.Transparent; };
        timer.Start();
    }
}

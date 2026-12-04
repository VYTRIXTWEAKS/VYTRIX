using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>
/// One tweak: state, risk, explanation, toggle and restore. Shown either as a card
/// (Gaming and Optimization pages) or as a compact list row (the Tweak Library).
/// The toggle always reflects the real registry state after an operation.
/// </summary>
public sealed class TweakView : Border
{
    public Tweak Tweak { get; }
    private readonly CheckBox _toggle;
    private readonly CheckBox? _select;
    private readonly ContentControl _stateBadge = new() { Focusable = false };
    private readonly StackPanel _details;
    private readonly TextBlock _expander;
    private readonly bool _row;
    private bool _syncing;

    /// <summary>Raised when the row's selection checkbox changes (Tweak Library multi-select).</summary>
    public event Action<TweakView>? SelectionChanged;

    public TweakView(Tweak t, bool compact = false, bool row = false)
    {
        Tweak = t;
        _row = row;
        if (row)
        {
            Background = Brushes.Transparent;
            BorderBrush = Ui.Res("BorderBrush");
            BorderThickness = new Thickness(0, 0, 0, 1);
            Padding = new Thickness(18, 13, 18, 13);
            MouseEnter += (_, _) => Background = Ui.Res("Surface2Brush");
            MouseLeave += (_, _) => Background = Brushes.Transparent;
        }
        else
        {
            Style = Ui.Style("Card");
            Padding = new Thickness(18, 16, 18, 16);
        }

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (row)
        {
            _select = new CheckBox { Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, ToolTip = "Select" };
            System.Windows.Automation.AutomationProperties.SetName(_select, $"Select {t.Name}");
            _select.Checked += (_, _) => SelectionChanged?.Invoke(this);
            _select.Unchecked += (_, _) => SelectionChanged?.Invoke(this);
            g.Children.Add(_select);
        }

        var left = new StackPanel();
        var title = new WrapPanel();
        title.Children.Add(new TextBlock
        {
            Text = t.Name, Style = Ui.Style("H3"), FontSize = row ? 13.5 : 14,
            Margin = new Thickness(0, 0, 10, row ? 2 : 4), VerticalAlignment = VerticalAlignment.Center,
        });
        void Badge(Border b) { b.Margin = new Thickness(0, 0, 6, row ? 2 : 4); title.Children.Add(b); }
        if (TweakCatalog.IsNew(t)) { var n = Ui.Badge("New", "AccentHoverBrush", "AccentSoftBrush"); n.ToolTip = "Added in VYTRIX 2"; Badge(n); }
        if (!row || t.Risk != Risk.Low) Badge(Kit.RiskBadge(t.Risk));
        _stateBadge.Margin = new Thickness(0, 0, 6, row ? 2 : 4); title.Children.Add(_stateBadge);
        if (t.RequiresAdmin) { var a = Ui.Badge("Admin", "TextDimBrush", "Surface3Brush"); a.ToolTip = "Changes a machine-wide setting; requires administrator mode."; Badge(a); }
        if (t.AppliesAfter is not null) { var r = Ui.Badge(t.AppliesAfter, "TextDimBrush", "Surface3Brush"); r.ToolTip = "When the change takes effect."; Badge(r); }
        left.Children.Add(title);
        left.Children.Add(new TextBlock
        {
            Text = t.Description, Style = Ui.Style("Dim"), FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = row ? TextWrapping.NoWrap : TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = row ? t.Description : null,
        });
        if (!compact && !row) left.Children.Add(EffectLine(t));

        _expander = new TextBlock { Text = "Show details", Foreground = Ui.Res("AccentHoverBrush"), FontSize = 12, Margin = new Thickness(0, row ? 6 : 8, 0, 0), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left };
        _expander.MouseLeftButtonUp += (_, _) => ToggleDetails();
        left.Children.Add(_expander);

        _details = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
        if (row) _details.Children.Add(EffectLine(t, bottom: 10));
        _details.Children.Add(new Border { Style = Ui.Style("Inset"), Child = BuildDetails(t) });
        left.Children.Add(_details);
        Grid.SetColumn(left, 1);
        g.Children.Add(left);

        _toggle = Kit.Switch(false);
        _toggle.Margin = new Thickness(18, 2, 0, 0);
        _toggle.VerticalAlignment = VerticalAlignment.Top;
        System.Windows.Automation.AutomationProperties.SetName(_toggle, t.Name);
        _toggle.Checked += async (_, _) => await OnToggle(true);
        _toggle.Unchecked += async (_, _) => await OnToggle(false);
        Grid.SetColumn(_toggle, 2);
        g.Children.Add(_toggle);
        Child = g;
        Sync();
        TweakEngine.TweakChanged += x => { if (x.Id == t.Id) Dispatcher.BeginInvoke(Sync); };
    }

    private static TextBlock EffectLine(Tweak t, double bottom = 0)
    {
        var eff = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 6, 0, bottom) };
        eff.Inlines.Add(new System.Windows.Documents.Run("Effect  ") { Foreground = Ui.Res("TextMutedBrush"), FontWeight = FontWeights.SemiBold });
        eff.Inlines.Add(new System.Windows.Documents.Run(t.ExpectedEffect));
        return eff;
    }

    private static StackPanel BuildDetails(Tweak t)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = t.Explanation, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 19 });
        sp.Children.Add(Spacer());
        sp.Children.Add(Kit.KeyValue("Component", t.ComponentLabel));
        sp.Children.Add(Kit.KeyValue("Category", t.CategoryLabel));
        sp.Children.Add(Kit.KeyValue("Risk", t.RiskLabel));
        sp.Children.Add(Kit.KeyValue("Compatibility", t.Compatibility));
        sp.Children.Add(Kit.KeyValue("Takes effect", t.AppliesAfter ?? "Immediately"));
        sp.Children.Add(Kit.KeyValue("Requires admin", t.RequiresAdmin ? "Yes" : "No"));
        sp.Children.Add(Kit.KeyValue("Restore", "The exact previous value is recorded before any change and restored when you turn this off. Registry keys are also exported to a .reg backup."));
        sp.Children.Add(Spacer());
        sp.Children.Add(new TextBlock { Text = "CHANGES", Style = Ui.Style("Label"), Margin = new Thickness(0, 0, 0, 4) });
        sp.Children.Add(new TextBox { Text = t.ChangesSummary, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Background = Ui.Res("SurfaceBrush") });
        return sp;
    }

    private static FrameworkElement Spacer() => new Border { Height = 10 };

    private void ToggleDetails()
    {
        bool show = _details.Visibility != Visibility.Visible;
        _details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _expander.Text = show ? "Hide details" : "Show details";
        if (show) Kit.FadeIn(_details);
    }

    public void ExpandDetails() { if (_details.Visibility != Visibility.Visible) ToggleDetails(); }

    /// <summary>Shows or hides the selection checkbox (rows only).</summary>
    public bool Selectable
    {
        set
        {
            if (_select is null) return;
            _select.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (!value) _select.IsChecked = false;
        }
    }

    public bool IsSelected
    {
        get => _select?.IsChecked == true;
        set { if (_select is not null) _select.IsChecked = value; }
    }

    /// <summary>The row's bottom divider (hidden on the last row of a group).</summary>
    public bool ShowDivider { set { if (_row) BorderThickness = new Thickness(0, 0, 0, value ? 1 : 0); } }

    public TweakState LastState { get; private set; }

    public void Sync()
    {
        TweakState s;
        try { s = Tweak.GetState(); } catch { s = TweakState.NotApplied; }
        LastState = s;
        _syncing = true;
        _toggle.IsChecked = s == TweakState.Applied;
        _toggle.IsEnabled = s != TweakState.Unsupported;
        _toggle.ToolTip = s == TweakState.Unsupported ? Tweak.UnsupportedReason : (Tweak.RequiresAdmin && !Elevation.IsAdmin ? "Requires administrator mode" : null);
        _syncing = false;
        if (s == TweakState.Applied)
        {
            bool byUs = Tweak.AppliedByVytrix;
            var badge = byUs ? Ui.Badge("Applied by VYTRIX", "AccentHoverBrush", "AccentSoftBrush") : Ui.Badge("Already on", "GoodBrush", "GoodSoftBrush");
            badge.ToolTip = byUs
                ? "VYTRIX turned this on. Turning it off restores your previous value."
                : Tweak.IsOnElsewhere() && Tweak.AlsoOnSource is { } src
                    ? $"This was already on before VYTRIX, through {src}."
                    : "This was already on before VYTRIX, through Windows Settings or Windows' default. VYTRIX left it as it was.";
            _stateBadge.Content = badge;
        }
        else _stateBadge.Content = _row && s == TweakState.NotApplied ? null : Kit.StateBadge(s);
        _stateBadge.ToolTip = s == TweakState.Unsupported ? Tweak.UnsupportedReason : null;
    }

    private async Task OnToggle(bool on)
    {
        if (_syncing) return;
        var win = (MainWindow)Application.Current.MainWindow;
        if (Tweak.RequiresAdmin && !Elevation.IsAdmin)
        {
            win.Toast($"\"{Tweak.Name}\" needs administrator mode. Click \"Run as admin\" at the bottom of the sidebar.", ToastKind.Warning);
            Sync();
            return;
        }
        if (on && (Settings.Current.ConfirmBeforeApplying || Tweak.Risk != Risk.Low))
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = Tweak.ExpectedEffect, Style = Ui.Style("Dim"), Margin = new Thickness(0, 0, 0, 10) });
            if (Tweak.Risk != Risk.Low) body.Children.Add(Kit.Notice($"{Tweak.RiskLabel}: {Tweak.Explanation}", "warn"));
            body.Children.Add(new TextBlock { Text = "VYTRIX will change:", Style = Ui.Style("Label"), Margin = new Thickness(0, 0, 0, 4) });
            body.Children.Add(new TextBlock { Text = Tweak.ChangesSummary, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = "The previous value is saved so you can turn this off at any time.", Style = Ui.Style("Muted"), Margin = new Thickness(0, 10, 0, 0) });
            if (!await win.ConfirmAsync($"Apply \"{Tweak.Name}\"?", body, "Apply", danger: Tweak.Risk != Risk.Low)) { Sync(); return; }
        }
        _toggle.IsEnabled = false;
        await Kit.RunAsync(null, () => on ? TweakEngine.ApplyAsync(Tweak) : TweakEngine.RevertAsync(Tweak));
        Sync();
    }
}
